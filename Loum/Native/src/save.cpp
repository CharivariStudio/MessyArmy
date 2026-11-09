// loum_save.h: a save's blocks through Blosc2 and XXH64, the native buffers holding them (decision 385),
// and what a reader asks of a path before opening it. Blosc2 is used by its contexts alone, which its documentation
// gives for use from several threads at once: never blosc2_init, whose process-wide state a context doesn't need, and
// no plugin is ever registered, so a chunk naming one is refused rather than loaded.

#include <algorithm>
#include <array>
#include <bit>
#include <climits>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <map>
#include <memory>
#include <mutex>
#include <shared_mutex>
#include <span>
#include <string>
#include <string_view>
#include <system_error>
#include <utility>

#include "blosc2.h"
#include "counted_memory.h"
#include "loum_native.h"
#include "loum_save.h"
#include "status.hpp"
#include "xxhash.h"   // zstd's: XXH_NAMESPACE, from CMakeLists.txt, names its symbols as zstd's own build does

namespace loum::save {

namespace {

static_assert(LOUM_SAVE_MAX_WIDTH == BLOSC_MAX_TYPESIZE, "the header's limit is Blosc2's");

// The most a block's own blocks may hold, the most Blosc2's tuner ever picks: it reserves four times
// that and more before it reads any data. compress() below gets 32 KB from it.
constexpr std::int32_t largest_inner_block = 4'194'304;
// The fewest: a small file with many tiny inner blocks would have Blosc2 loop over each, for a column
// of any size. Its tuner gives a column under 32 KB one inner block, and larger ones 32 KB, about.
constexpr std::int32_t smallest_inner_block = 4'096;

// Blosc2 adds an inner block to its int32 count of what it has written before comparing it with the
// room it was given: nearer its own limit that wraps, and it writes past the room.
static_assert(std::int64_t{LOUM_SAVE_MAX_BLOCK} + BLOSC2_MAX_OVERHEAD + (std::int64_t{2} * largest_inner_block) <=
                  INT_MAX,
              "the header's limit keeps Blosc2's count from wrapping");

using ConstBytes = std::span<const std::byte>;
using Bytes = std::span<std::byte>;

constexpr int zstd_level = 1;   // decision 385's

struct ContextFree {
    void operator()(blosc2_context* context) const noexcept { blosc2_free_ctx(context); }
};
using Context = std::unique_ptr<blosc2_context, ContextFree>;

[[nodiscard]] constexpr auto is_block_size(std::int64_t size) noexcept -> bool {
    return size >= 0 && size <= LOUM_SAVE_MAX_BLOCK;
}

// `pointer` and `size` as bytes, once checked: null only for nothing.
[[nodiscard]] constexpr auto is_memory(const void* pointer, std::int64_t size) noexcept -> bool {
    return size >= 0 && (pointer != nullptr || size == 0);
}

[[nodiscard]] auto bytes_of(const void* pointer, std::int64_t size) noexcept -> ConstBytes {
    return {static_cast<const std::byte*>(pointer), static_cast<std::size_t>(size)};
}

[[nodiscard]] auto bytes_of(void* pointer, std::int64_t size) noexcept -> Bytes {
    return {static_cast<std::byte*>(pointer), static_cast<std::size_t>(size)};
}

// A column is a whole number of values no wider than Blosc2's type size.
[[nodiscard]] constexpr auto is_column(std::int64_t size, std::int32_t width) noexcept -> bool {
    return is_block_size(size) && width >= 1 && width <= LOUM_SAVE_MAX_WIDTH && size % width == 0;
}

// Whether two ranges share a byte: memory can't be both a block and what it's made into.
[[nodiscard]] auto overlap(ConstBytes first, ConstBytes second) noexcept -> bool {
    if (first.empty() || second.empty()) { return false; }
    const std::less<> before;   // a total order, even between unrelated blocks
    return before(first.data(), std::to_address(second.end())) && before(second.data(), std::to_address(first.end()));
}

// A work buffer Blosc2 couldn't allocate comes back as "couldn't start a thread", though one thread
// starts none, and one bitshuffle couldn't as a failed filter, which has no other way to fail: for a
// save, all of them mean there's no memory. Not every failure comes back at all: see "Built in s2"
// under decision 385, for what we leave as it is rather than carry a fork of Blosc2.
[[nodiscard]] constexpr auto ran_out_of_memory(int result) noexcept -> bool {
    return result == BLOSC2_ERROR_MEMORY_ALLOC || result == BLOSC2_ERROR_THREAD_CREATE ||
           result == BLOSC2_ERROR_FILTER_PIPELINE;
}

// Blosc2 picks its SIMD path at the first shuffle, with no lock: two first calls at once would race, so
// the first of ours makes that choice alone. Its call does nothing else: it shuffles no byte.
auto choose_simd_path() noexcept -> void {
    static const bool chosen = []() noexcept -> bool {
        std::array<std::byte, 1> byte{};
        static_cast<void>(blosc2_unshuffle(1, 0, byte.data(), byte.data()));   // E3: only its first line matters
        return true;
    }();
    static_cast<void>(chosen);   // E3: only its one-time initialisation matters
}

// What a block's header says, as compress() below has Blosc2 write it. The flags are those of zstd and
// bitshuffle, with no split since Blosc2 splits only byte-shuffled blocks; or a plain copy, which is
// what a column under 32 bytes is, without a codec, or one that didn't compress, with it.
constexpr std::uint32_t codec_shift = 5;
constexpr std::uint8_t no_split = 0x10;
constexpr std::uint8_t extended = BLOSC_DOSHUFFLE | BLOSC_DOBITSHUFFLE;   // both bits: an extended header follows
constexpr std::uint8_t plain_copy = extended | BLOSC_MEMCPYED;
constexpr std::uint8_t zstd_block = extended | no_split | (BLOSC_ZSTD_FORMAT << codec_shift);
constexpr std::uint8_t zstd_copy = zstd_block | BLOSC_MEMCPYED;
constexpr std::uint8_t all_zero = BLOSC2_SPECIAL_ZERO << 4;
// From the filters on: no filter but bitshuffle, last; zstd's id; every codec and filter meta 0.
constexpr std::array<std::uint8_t, BLOSC2_CHUNK_BLOSC2_FLAGS2 - BLOSC2_CHUNK_FILTER_CODES> settings{
    0, 0, 0, 0, 0, BLOSC_BITSHUFFLE, BLOSC_ZSTD, 0, 0, 0, 0, 0, 0, 0};

using Header = std::span<const std::byte, BLOSC2_MAX_OVERHEAD>;

// I1: `place` is one of Blosc2's fixed places in a header of fixed size.
[[nodiscard]] constexpr auto byte_of(Header header, std::size_t place) noexcept -> std::uint8_t {
    return std::to_integer<std::uint8_t>(header[place]);
}

// Whether a block's header is one this library writes. All else is out of a file's reach, and with it
// what a save never uses of Blosc2: its other codecs, delta, dictionaries, variable blocks, lazy chunks
// and chunks of one value; and plugins, which it would look for by name. Settings changed here, or a
// Blosc2 that writes otherwise, bump the file format's version, so old saves load by their own rules.
[[nodiscard]] auto is_ours(Header header) noexcept -> bool {
    const std::uint8_t flags = byte_of(header, BLOSC2_CHUNK_FLAGS);
    const std::uint8_t special = byte_of(header, BLOSC2_CHUNK_BLOSC2_FLAGS);
    return byte_of(header, BLOSC2_CHUNK_VERSION) == BLOSC2_VERSION_FORMAT_STABLE &&
           (flags == plain_copy || flags == zstd_block || flags == zstd_copy) &&
           std::ranges::equal(settings, header.subspan(BLOSC2_CHUNK_FILTER_CODES, settings.size()), {}, {},
                              [](std::byte byte) -> std::uint8_t { return std::to_integer<std::uint8_t>(byte); }) &&
           byte_of(header, BLOSC2_CHUNK_BLOSC2_FLAGS2) == 0 && (special == 0 || special == all_zero);
}

// Whether a compressed block's streams lie as the writer lays them: a table of where each inner block
// starts, then each one's size and bytes in turn, ending where the block ends. Blosc2 checks each read,
// but not that one stream isn't read for every inner block: a small file of many empty zstd frames then
// holds a thread for hours. Laid out like this, each byte is read once. A size above 0 is that many
// bytes, no more than the inner block holds; 0, nothing (a run of zeros); below 0, one byte (another run).
[[nodiscard]] auto streams_follow_each_other(ConstBytes block, std::int32_t holds, std::int32_t inner_block) noexcept
    -> bool {
    constexpr std::size_t number_size = sizeof(std::int32_t);
    const auto number_at = [&](std::size_t place) -> std::int32_t {
        std::array<std::byte, number_size> bytes{};
        std::ranges::copy(block.subspan(place, number_size), bytes.begin());
        return std::bit_cast<std::int32_t>(bytes);
    };
    const auto column = static_cast<std::size_t>(holds);
    const auto whole = static_cast<std::size_t>(inner_block);
    const std::size_t count = (column / whole) + (column % whole == 0 ? 0 : 1);
    if (count > (block.size() - BLOSC2_MAX_OVERHEAD) / number_size) { return false; }

    std::size_t place = BLOSC2_MAX_OVERHEAD + (count * number_size);
    for (std::size_t i = 0; i < count; ++i) {
        // I1: both reads are checked against the block's size: the table's just above the loop, this one here.
        if (block.size() - place < number_size) { return false; }
        if (std::cmp_not_equal(number_at(BLOSC2_MAX_OVERHEAD + (i * number_size)), place)) { return false; }
        const std::int32_t stream = number_at(place);
        place += number_size;
        const std::size_t holds_here = i + 1 == count && column % whole != 0 ? column % whole : whole;
        if (std::cmp_greater(stream, holds_here)) { return false; }
        std::size_t takes_here = 0;
        if (stream > 0) {
            takes_here = static_cast<std::size_t>(stream);
        } else if (stream < 0) {
            takes_here = 1;
        }
        if (block.size() - place < takes_here) { return false; }
        place += takes_here;
    }
    return place == block.size();
}

// Whether what follows a header of ours is what the writer puts there: nothing for a chunk of zeros,
// the column itself for a plain copy, or its streams.
[[nodiscard]] auto rest_is_ours(ConstBytes block, Header header, std::int32_t holds, std::int32_t inner_block) noexcept
    -> bool {
    const std::uint8_t flags = byte_of(header, BLOSC2_CHUNK_FLAGS);
    if (byte_of(header, BLOSC2_CHUNK_BLOSC2_FLAGS) == all_zero) {
        return flags == zstd_block && block.size() == BLOSC2_MAX_OVERHEAD;
    }
    if (flags != zstd_block) { return std::cmp_equal(block.size(), std::int64_t{holds} + BLOSC2_MAX_OVERHEAD); }
    return streams_follow_each_other(block, holds, inner_block);
}

[[nodiscard]] auto compress(ConstBytes source, std::int32_t width, Bytes target, std::int64_t& written) noexcept
    -> Status {
    // Blosc2 falls back to a plain copy only when what it made doesn't fit the room it's given, and may
    // make more than the copy would take: so it sees no more room than the bound, which then always holds.
    const Bytes room = target.first(std::min<std::size_t>(target.size(), source.size() + BLOSC2_MAX_OVERHEAD));
    if (overlap(source, room)) { return Status::bad_argument; }
    if (room.size() < BLOSC2_MAX_OVERHEAD) { return Status::too_small; }   // it wants a whole header's room
    choose_simd_path();
    blosc2_cparams parameters = BLOSC2_CPARAMS_DEFAULTS;
    parameters.compcode = BLOSC_ZSTD;
    parameters.clevel = zstd_level;
    parameters.typesize = width;
    parameters.nthreads = 1;
    parameters.filters[BLOSC2_MAX_FILTERS - 1] = BLOSC_BITSHUFFLE;   // the last filter: where Blosc2 keeps the shuffle
    const Context context{blosc2_create_cctx(parameters)};
    if (!context) { return Status::out_of_memory; }

    // I2: a block is at most LOUM_SAVE_MAX_BLOCK, checked by the callers, so with the overhead both fit.
    const int result = blosc2_compress_ctx(context.get(), source.data(), static_cast<std::int32_t>(source.size()),
                                           room.data(), static_cast<std::int32_t>(room.size()));
    if (result == 0) { return Status::too_small; }   // Blosc2's way to say it didn't fit
    if (ran_out_of_memory(result)) { return Status::out_of_memory; }
    if (result < 0) { return Status::failed; }
    written = result;
    return Status::ok;
}

static_assert(LOUM_SAVE_MIN_BLOCK == BLOSC2_MAX_OVERHEAD, "the header every block starts with");

// The block's own header, read before anything is made for it, so its word can't ask for any memory:
// ours in form, holding what the save's header says, taking what the file gave it, with inner blocks
// a save could have, and never of 0, which the walk over its streams divides by, whatever Blosc2 checks
// today. Anything Blosc2 then reserves is bounded by those.
[[nodiscard]] auto is_block_of(ConstBytes source, std::size_t expected) noexcept -> bool {
    if (source.size() < BLOSC2_MAX_OVERHEAD) { return false; }
    const Header header = source.first<BLOSC2_MAX_OVERHEAD>();
    if (!is_ours(header)) { return false; }
    std::int32_t holds = 0;
    std::int32_t takes = 0;
    std::int32_t inner_block = 0;
    if (blosc2_cbuffer_sizes(source.data(), &holds, &takes, &inner_block) < 0) { return false; }
    return std::cmp_equal(holds, expected) && std::cmp_equal(takes, source.size()) &&
           inner_block <= largest_inner_block &&
           inner_block >= std::max(std::int32_t{1}, std::min(holds, smallest_inner_block)) &&
           rest_is_ours(source, header, holds, inner_block);
}

[[nodiscard]] auto decompress(ConstBytes source, Bytes target) noexcept -> Status {
    if (overlap(source, target)) { return Status::bad_argument; }
    if (!is_block_of(source, target.size())) { return Status::corrupt; }
    if (target.empty()) { return Status::ok; }   // an empty column is its header alone: nothing to ask Blosc2 for
    const auto holds = static_cast<std::int32_t>(target.size());   // I2: a block is at most LOUM_SAVE_MAX_BLOCK
    const auto takes = static_cast<std::int32_t>(source.size());   // what is_block_of found Blosc2's word to say

    choose_simd_path();
    const blosc2_dparams parameters = BLOSC2_DPARAMS_DEFAULTS;
    const Context context{blosc2_create_dctx(parameters)};
    if (!context) { return Status::out_of_memory; }
    const int result = blosc2_decompress_ctx(context.get(), source.data(), takes, target.data(), holds);
    if (ran_out_of_memory(result)) { return Status::out_of_memory; }
    return result == holds ? Status::ok : Status::corrupt;
}

// A buffer's memory: zeroed, so nothing unwritten ever reaches a file as what was there before, and
// counted. calloc, since the kernel gives untouched pages for a large block: no 108 MB of writes for
// a capture to wait for before its own.
struct MemoryFree {
    void operator()(std::byte* memory) const noexcept { counted_free(memory); }
};
using Memory = std::unique_ptr<std::byte, MemoryFree>;

struct Buffer {
    Memory memory;
    std::int64_t capacity = 0;
    std::shared_mutex lock;   // any number of calls read at once, and a call writing has it alone
};

// Holds `from` to read and `into` to write for the length of `body`: the one lock when they're one
// buffer, and otherwise both at once, so two calls taking the same two the other way round can't wait
// for each other. E2: a failed lock throws, and boundary reports it.
template <class Body>
[[nodiscard]] auto with_both(Buffer& from, Buffer& into, Body&& body) -> Status {
    if (&from == &into) {
        const std::unique_lock writing{into.lock};
        return std::forward<Body>(body)();
    }
    std::shared_lock reading{from.lock, std::defer_lock};
    std::unique_lock writing{into.lock, std::defer_lock};
    std::lock(reading, writing);
    return std::forward<Body>(body)();
}

// Every live buffer. A handle is never used twice, so a stale one can't reach another's memory.
// Each call holds its buffer's memory for its whole length, so a free on another thread can't take
// it away under the call. Only the look-up takes this table's lock, never the work.
class Buffers {
public:
    [[nodiscard]] auto add(std::shared_ptr<Buffer> buffer) -> loum_save_buffer {
        const std::scoped_lock lock{mutex_};
        const loum_save_buffer handle = next_;
        live_.emplace(handle, std::move(buffer));
        ++next_;
        return handle;
    }

    [[nodiscard]] auto remove(loum_save_buffer handle) -> Status {
        std::shared_ptr<Buffer> last;   // declared before the lock: the memory goes after it's released
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        if (found == live_.end()) { return Status::bad_buffer; }
        last = std::move(found->second);
        live_.erase(found);
        return Status::ok;
    }

    // The buffer, or null for a handle that isn't live.
    [[nodiscard]] auto find(loum_save_buffer handle) -> std::shared_ptr<Buffer> {
        const std::scoped_lock lock{mutex_};
        const auto found = live_.find(handle);
        return found == live_.end() ? nullptr : found->second;
    }

private:
    std::mutex mutex_;
    std::map<loum_save_buffer, std::shared_ptr<Buffer>> live_;
    loum_save_buffer next_ = 1;   // no handle is 0
};

// Never freed: another thread may still be in a call as the process exits. Throws std::bad_alloc the
// first time, so it's only called inside `boundary`.
auto buffers() -> Buffers& {
    // O1: owned by nothing on purpose
    static auto* const kept = new Buffers{};   // NOLINT(cppcoreguidelines-owning-memory)
    return *kept;
}

[[nodiscard]] constexpr auto is_range(std::int64_t offset, std::int64_t size, std::int64_t capacity) noexcept -> bool {
    return offset >= 0 && size >= 0 && offset <= capacity && size <= capacity - offset;
}

// `buffer`'s `size` bytes at `offset`, once checked, to read or to write. O2: lent to the call that
// asked, which holds the buffer for its length.
[[nodiscard]] auto to_read(const Buffer& buffer, std::int64_t offset, std::int64_t size) noexcept -> ConstBytes {
    return bytes_of(static_cast<const void*>(buffer.memory.get()), buffer.capacity)
        .subspan(static_cast<std::size_t>(offset), static_cast<std::size_t>(size));
}

[[nodiscard]] auto to_write(Buffer& buffer, std::int64_t offset, std::int64_t size) noexcept -> Bytes {
    return bytes_of(static_cast<void*>(buffer.memory.get()), buffer.capacity)
        .subspan(static_cast<std::size_t>(offset), static_cast<std::size_t>(size));
}

}   // namespace

}   // namespace loum::save

extern "C" {

auto loum_save_compress_bound(std::int64_t size, std::int64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr || !loum::save::is_block_size(size)) { return loum::Status::bad_argument; }
        *out = size + BLOSC2_MAX_OVERHEAD;
        return loum::Status::ok;
    });
}

auto loum_save_compress(const void* source, std::int64_t size, std::int32_t width, void* target, std::int64_t capacity,
                        std::int64_t* written) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (written == nullptr || !loum::save::is_memory(source, size) || !loum::save::is_memory(target, capacity) ||
            !loum::save::is_column(size, width)) {
            return loum::Status::bad_argument;
        }
        return loum::save::compress(loum::save::bytes_of(source, size), width, loum::save::bytes_of(target, capacity),
                                    *written);
    });
}

auto loum_save_decompress(const void* source, std::int64_t size, void* target, std::int64_t expected) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (!loum::save::is_memory(source, size) || !loum::save::is_memory(target, expected) ||
            !loum::save::is_block_size(expected) || size > INT_MAX) {
            return loum::Status::bad_argument;
        }
        return loum::save::decompress(loum::save::bytes_of(source, size), loum::save::bytes_of(target, expected));
    });
}

auto loum_save_block_check(const void* source, std::int64_t size, std::int64_t expected) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (!loum::save::is_memory(source, size) || !loum::save::is_block_size(expected) || size > INT_MAX) {
            return loum::Status::bad_argument;
        }
        const auto holds = static_cast<std::size_t>(expected);
        return loum::save::is_block_of(loum::save::bytes_of(source, size), holds) ? loum::Status::ok
                                                                                  : loum::Status::corrupt;
    });
}

auto loum_save_hash(const void* data, std::int64_t size, std::uint64_t seed, std::uint64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr || !loum::save::is_memory(data, size)) { return loum::Status::bad_argument; }
        *out = XXH64(data, static_cast<std::size_t>(size), seed);
        return loum::Status::ok;
    });
}

auto loum_save_is_regular_file(const char* path, std::int32_t path_length, bool* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr || path_length < 0 || (path == nullptr && path_length != 0)) {
            return loum::Status::bad_argument;
        }
        const std::string_view bytes{path == nullptr ? "" : path, static_cast<std::size_t>(path_length)};
        if (bytes.empty() || bytes.find('\0') != std::string_view::npos) {
            *out = false;
            return loum::Status::ok;
        }
        // char8_t: read as UTF-8 on every platform, where plain chars would be the Windows code page's.
        const std::filesystem::path name{std::u8string{bytes.begin(), bytes.end()}};
        std::error_code ignored;   // E3: a path nothing can be asked of is no regular file, as `status` says
        *out = std::filesystem::is_regular_file(std::filesystem::status(name, ignored));
        return loum::Status::ok;
    });
}

auto loum_save_buffer_new(std::int64_t capacity, loum_save_buffer* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        if (out == nullptr || capacity < 0) { return loum::Status::bad_argument; }
        auto memory =
            loum::save::Memory{static_cast<std::byte*>(counted_calloc(1, static_cast<std::size_t>(capacity)))};
        if (!memory) { return loum::Status::out_of_memory; }
        auto buffer = std::make_shared<loum::save::Buffer>();
        buffer->memory = std::move(memory);
        buffer->capacity = capacity;
        *out = loum::save::buffers().add(std::move(buffer));
        return loum::Status::ok;
    });
}

auto loum_save_buffer_free(loum_save_buffer buffer) -> loum_status {
    return loum::boundary([&]() -> loum::Status { return loum::save::buffers().remove(buffer); });
}

auto loum_save_buffer_write(loum_save_buffer buffer, std::int64_t offset, const void* source, std::int64_t size)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::save::buffers().find(buffer);
        if (!held) { return loum::Status::bad_buffer; }
        if (!loum::save::is_memory(source, size) || !loum::save::is_range(offset, size, held->capacity)) {
            return loum::Status::bad_argument;
        }
        const std::unique_lock writing{held->lock};
        std::ranges::copy(loum::save::bytes_of(source, size), loum::save::to_write(*held, offset, size).begin());
        return loum::Status::ok;
    });
}

auto loum_save_buffer_read(loum_save_buffer buffer, std::int64_t offset, void* target, std::int64_t size)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::save::buffers().find(buffer);
        if (!held) { return loum::Status::bad_buffer; }
        if (!loum::save::is_memory(target, size) || !loum::save::is_range(offset, size, held->capacity)) {
            return loum::Status::bad_argument;
        }
        const std::shared_lock reading{held->lock};
        std::ranges::copy(loum::save::to_read(*held, offset, size), loum::save::bytes_of(target, size).begin());
        return loum::Status::ok;
    });
}

auto loum_save_buffer_compress(loum_save_buffer source, std::int64_t offset, std::int64_t size, std::int32_t width,
                               loum_save_buffer target, std::int64_t target_offset, std::int64_t* written)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto from = loum::save::buffers().find(source);
        const auto into = loum::save::buffers().find(target);
        if (!from || !into) { return loum::Status::bad_buffer; }
        if (written == nullptr || !loum::save::is_range(offset, size, from->capacity) ||
            !loum::save::is_column(size, width) || !loum::save::is_range(target_offset, 0, into->capacity)) {
            return loum::Status::bad_argument;
        }
        return loum::save::with_both(*from, *into, [&]() noexcept -> loum::Status {
            return loum::save::compress(loum::save::to_read(*from, offset, size), width,
                                        loum::save::to_write(*into, target_offset, into->capacity - target_offset),
                                        *written);
        });
    });
}

auto loum_save_buffer_decompress(loum_save_buffer source, std::int64_t offset, std::int64_t size,
                                 loum_save_buffer target, std::int64_t target_offset, std::int64_t expected)
    -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto from = loum::save::buffers().find(source);
        const auto into = loum::save::buffers().find(target);
        if (!from || !into) { return loum::Status::bad_buffer; }
        if (!loum::save::is_range(offset, size, from->capacity) || size > INT_MAX ||
            !loum::save::is_range(target_offset, expected, into->capacity) || !loum::save::is_block_size(expected)) {
            return loum::Status::bad_argument;
        }
        return loum::save::with_both(*from, *into, [&]() noexcept -> loum::Status {
            return loum::save::decompress(loum::save::to_read(*from, offset, size),
                                          loum::save::to_write(*into, target_offset, expected));
        });
    });
}

auto loum_save_buffer_hash(loum_save_buffer buffer, std::int64_t offset, std::int64_t size, std::uint64_t seed,
                           std::uint64_t* out) -> loum_status {
    return loum::boundary([&]() -> loum::Status {
        const auto held = loum::save::buffers().find(buffer);
        if (!held) { return loum::Status::bad_buffer; }
        if (out == nullptr || !loum::save::is_range(offset, size, held->capacity)) {
            return loum::Status::bad_argument;
        }
        const std::shared_lock reading{held->lock};
        const auto range = loum::save::to_read(*held, offset, size);
        *out = XXH64(range.data(), range.size(), seed);
        return loum::Status::ok;
    });
}

}   // extern "C"
