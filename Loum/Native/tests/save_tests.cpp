// A save's blocks (loum_save.h, decision 385), what C# can't reach or can't see: Blosc2's, zstd's and
// lz4's allocations reaching our counts, a block altered byte by byte under the sanitizers, each SIMD
// path against the others, threads, and the environment. The arguments and statuses are also C#'s
// (SaveBlockTests.cs); here they run in every build's own executable.

#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <functional>
#include <span>
#include <string_view>
#include <thread>
#include <vector>

#include "allocations.hpp"
#include "blosc2.h"
#include "check.hpp"
#include "counted_memory.h"
#include "loum_native.h"
#include "loum_save.h"
#include "lz4.h"
#include "zstd.h"

#if defined(__x86_64__) || defined(_M_X64)
#define LOUM_TESTS_X86
// Each SIMD path's own functions, hidden from the library but linked here, this executable taking
// Blosc2's objects directly: Blosc2 picks one by CPU and has no way to ask for another.
// NOLINTBEGIN(readability-identifier-naming): Blosc2's names
extern "C" {
auto bshuf_trans_bit_elem_scal(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_untrans_bit_elem_scal(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_trans_bit_elem_SSE(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_untrans_bit_elem_SSE(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_trans_bit_elem_AVX(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_untrans_bit_elem_AVX(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_trans_bit_elem_AVX512(const void* source, void* target, std::size_t size, std::size_t width) -> std::int64_t;
auto bshuf_untrans_bit_elem_AVX512(const void* source, void* target, std::size_t size, std::size_t width)
    -> std::int64_t;
}
// NOLINTEND(readability-identifier-naming)
#endif

namespace {

using Block = std::vector<std::byte>;
using Bytes = std::span<const std::byte>;

// Where the chunk format puts what these tests alter (Blosc2's README_CHUNK_FORMAT.rst).
constexpr std::size_t flags_at = 2;
constexpr std::size_t width_at = 3;
constexpr std::size_t holds_at = 4;
constexpr std::size_t takes_at = 12;
constexpr std::size_t filter_at = 16;
constexpr std::size_t last_filter_at = filter_at + BLOSC2_MAX_FILTERS - 1;
constexpr std::size_t header_size = BLOSC2_MAX_OVERHEAD;

constexpr std::size_t guard_size = 64;
constexpr std::byte guard_value{0xA5};

constexpr std::int32_t wide = 8;
constexpr std::size_t small_column = 4'096;
constexpr std::size_t large_column = 262'144;

[[nodiscard]] auto ssize_of(Bytes bytes) noexcept -> std::int64_t {
    return static_cast<std::int64_t>(bytes.size());
}

// Every value different: nothing for a codec to find, as the worst column would be.
[[nodiscard]] auto varied(std::size_t size) -> Block {
    constexpr std::uint64_t multiplier = 11400714785074694797ULL;
    constexpr std::uint32_t top_byte = 56;
    Block bytes(size);
    std::uint64_t state = multiplier;
    for (std::byte& byte : bytes) {
        byte = static_cast<std::byte>(state >> top_byte);
        state *= multiplier;
    }
    return bytes;
}

// Close values, as a column of stats mostly holds: little information in many bytes.
[[nodiscard]] auto close_values(std::size_t size, std::int32_t width) -> Block {
    constexpr std::size_t range = 17;
    Block bytes(size);
    const auto stride = static_cast<std::size_t>(width);
    for (std::size_t i = 0; i < size / stride; ++i) { bytes.at(i * stride) = static_cast<std::byte>(i % range); }
    return bytes;
}

// A column to alter: over two of Blosc2's blocks at this width (32 KB at level 1), with enough in it
// that each holds a real zstd frame rather than a run of one value or a plain copy.
[[nodiscard]] auto column_to_alter() -> Block {
    constexpr std::size_t size = 40'000;
    constexpr std::size_t stride = sizeof(std::uint32_t);
    constexpr std::size_t modulus = 1'021;
    Block bytes(size);
    for (std::size_t i = 0; i < size / stride; ++i) {
        const auto value = static_cast<std::uint32_t>(i * i % modulus);
        const auto parts = std::bit_cast<std::array<std::byte, stride>>(value);
        std::ranges::copy(parts, std::span{bytes}.subspan(i * stride).begin());
    }
    return bytes;
}

[[nodiscard]] auto compressed(Bytes source, std::int32_t width) -> Block {
    std::int64_t bound = 0;
    loum::tests::check(loum_save_compress_bound(ssize_of(source), &bound) == LOUM_OK, "the bound answers");
    Block target(static_cast<std::size_t>(bound));
    std::int64_t written = 0;
    const loum_status status =
        loum_save_compress(source.data(), ssize_of(source), width, target.data(), bound, &written);
    loum::tests::check(status == LOUM_OK, "the bound's target holds it");
    target.resize(static_cast<std::size_t>(written));
    return target;
}

// Decompresses into room with guards around it, which no result may touch, whatever the block says.
struct Read {
    loum_status status = LOUM_FAILED;
    Block values;
};

[[nodiscard]] auto read_guarded(Bytes block, std::size_t expected) -> Read {
    Block room(guard_size + expected + guard_size, guard_value);
    const auto values = std::span{room}.subspan(guard_size, expected);
    const loum_status status =
        loum_save_decompress(block.data(), ssize_of(block), values.data(), static_cast<std::int64_t>(expected));
    const auto untouched = [](std::span<const std::byte> guard) -> bool {
        return std::ranges::all_of(guard, [](std::byte byte) -> bool { return byte == guard_value; });
    };
    loum::tests::check(untouched(std::span{room}.first(guard_size)), "nothing written before the target");
    loum::tests::check(untouched(std::span{room}.last(guard_size)), "nothing written after the target");
    return {.status = status, .values = Block(values.begin(), values.end())};
}

auto round_trips(Bytes source, std::int32_t width) -> void {
    const Read read = read_guarded(compressed(source, width), source.size());
    loum::tests::check(read.status == LOUM_OK, "the block decompresses");
    loum::tests::check(std::ranges::equal(read.values, source), "to the same bytes");
}

auto every_width_round_trips_at_every_size() -> void {
    constexpr std::array<std::int32_t, 6> widths{1, 2, 4, wide, 16, LOUM_SAVE_MAX_WIDTH};
    for (const std::int32_t width : widths) {
        const auto stride = static_cast<std::size_t>(width);
        // Empty; under a value's bits (bitshuffle's leftovers); under one Blosc2 block; across several.
        const std::array<std::size_t, 4> sizes{0, stride, small_column * stride, large_column / stride * stride};
        for (const std::size_t size : sizes) {
            round_trips(Block(size), width);
            round_trips(Block(size, guard_value), width);   // one value throughout, not zero
            round_trips(varied(size), width);
            round_trips(close_values(size, width), width);
        }
    }
}

// Every size up to well past the point where Blosc2 stops copying and starts compressing: each form of
// block its writer has (a plain copy, a chunk of zeros, compressed, a copy after all) has to read back.
auto every_small_column_round_trips() -> void {
    constexpr std::size_t largest = 80;
    for (std::size_t size = 0; size <= largest; ++size) {
        round_trips(Block(size), 1);
        round_trips(Block(size, guard_value), 1);
        round_trips(varied(size), 1);
        round_trips(close_values(size, 1), 1);
    }
}

// The settings decision 385 measured, as the block itself records them.
auto a_block_is_zstd_and_bitshuffle_at_its_width() -> void {
    const Block source = close_values(large_column, wide);
    const Block block = compressed(source, wide);
    loum::tests::check(block.size() < source.size() / 2, "close values take less room");
    constexpr std::uint8_t zstd_format = BLOSC_ZSTD_FORMAT;
    constexpr std::uint32_t codec_shift = 5;
    loum::tests::check(std::to_integer<std::uint8_t>(block.at(flags_at)) >> codec_shift == zstd_format, "zstd");
    loum::tests::check(std::to_integer<std::uint8_t>(block.at(last_filter_at)) == BLOSC_BITSHUFFLE, "bitshuffle");
    loum::tests::check(std::to_integer<std::int32_t>(block.at(width_at)) == wide, "the column's width");
}

// A save's settings aren't the player's machine's: Blosc2 would read all of these when it makes a
// context, were it not for third_party_redirect.h.
auto the_environment_changes_nothing() -> void {
    const Block source = close_values(large_column, wide);
    const Block before = compressed(source, wide);
    constexpr std::array<std::array<const char*, 2>, 6> settings{{{"BLOSC_COMPRESSOR", "lz4"},
                                                                  {"BLOSC_CLEVEL", "9"},
                                                                  {"BLOSC_SHUFFLE", "NOSHUFFLE"},
                                                                  {"BLOSC_TYPESIZE", "1"},
                                                                  {"BLOSC_BLOCKSIZE", "1024"},
                                                                  {"BLOSC_NTHREADS", "4"}}};
    const auto set = [](const char* name, const char* value) -> void {
#ifdef _WIN32
        static_cast<void>(_putenv_s(name, value));   // E3: a failure leaves the check below without its point, no more
#else
        // NOLINTNEXTLINE(concurrency-mt-unsafe,misc-include-cleaner): one thread here; POSIX's, not in <cstdlib>
        static_cast<void>(setenv(name, value, 1));   // E3: as above
#endif
    };
    for (const auto& setting : settings) { set(setting.at(0), setting.at(1)); }
    const Block after = compressed(source, wide);
    for (const auto& setting : settings) { set(setting.at(0), ""); }
    loum::tests::check(before == after, "the same bytes whatever the environment says");
}

auto a_target_too_small_is_refused() -> void {
    const Block source = varied(small_column);
    const Block block = compressed(source, wide);
    const std::array<std::int64_t, 3> capacities{0, BLOSC_MIN_HEADER_LENGTH, ssize_of(block) - 1};
    Block target(block.size());
    for (const std::int64_t capacity : capacities) {
        std::int64_t written = 0;
        const loum_status status =
            loum_save_compress(source.data(), ssize_of(source), wide, target.data(), capacity, &written);
        loum::tests::check(status == LOUM_TOO_SMALL, "under what it takes");
    }
}

// Blosc2 takes its plain copy only when what it made doesn't fit, and what it makes of bytes it can't
// compress is bigger than the copy: so a target with more room than the bound must still get no more.
auto no_block_takes_more_than_its_bound() -> void {
    constexpr std::array<std::int32_t, 3> widths{1, 4, wide};
    for (const std::int32_t width : widths) {
        const Block source = varied(large_column);
        std::int64_t bound = 0;
        loum::tests::check(loum_save_compress_bound(ssize_of(source), &bound) == LOUM_OK, "the bound answers");
        Block target(source.size() * 2);
        std::int64_t written = 0;
        const loum_status status = loum_save_compress(source.data(), ssize_of(source), width, target.data(),
                                                      static_cast<std::int64_t>(target.size()), &written);
        loum::tests::check(status == LOUM_OK, "it compresses");
        loum::tests::check(written <= bound, "within its bound, with room to spare");
    }
}

auto overlapping_memory_is_refused() -> void {
    const Block column = close_values(small_column, wide);
    const Block block = compressed(column, wide);
    Block room(column.size() * 2);
    const auto further_on = std::span{room}.subspan(1);
    const auto capacity = static_cast<std::int64_t>(further_on.size());
    std::int64_t written = 0;
    loum::tests::check(loum_save_compress(room.data(), ssize_of(column), wide, further_on.data(), capacity, &written) ==
                           LOUM_BAD_ARGUMENT,
                       "compress: a target over its values");
    std::ranges::copy(block, room.begin());
    loum::tests::check(
        loum_save_decompress(room.data(), ssize_of(block), further_on.data(), ssize_of(column)) == LOUM_BAD_ARGUMENT,
        "decompress: a target over its block");
}

auto a_bad_argument_is_refused() -> void {
    const Block source = varied(small_column);
    Block target(small_column * 2);
    const auto capacity = static_cast<std::int64_t>(target.size());
    std::int64_t written = 0;
    std::int64_t bound = 0;
    std::uint64_t hash = 0;
    const auto size = ssize_of(source);
    const auto refused = [](loum_status status) -> bool {
        return status == LOUM_BAD_ARGUMENT;
    };

    loum::tests::check(refused(loum_save_compress_bound(-1, &bound)), "bound: negative");
    loum::tests::check(refused(loum_save_compress_bound(LOUM_SAVE_MAX_BLOCK + 1LL, &bound)), "bound: past the limit");
    loum::tests::check(refused(loum_save_compress_bound(size, nullptr)), "bound: no out");

    constexpr std::array<std::int32_t, 3> bad_widths{0, -1, LOUM_SAVE_MAX_WIDTH + 1};
    for (const std::int32_t width : bad_widths) {
        const loum_status status = loum_save_compress(source.data(), size, width, target.data(), capacity, &written);
        loum::tests::check(refused(status), "compress: a width out of range");
    }
    constexpr std::int32_t not_a_divisor = 3;
    constexpr std::int64_t uneven = 4;
    loum::tests::check(
        refused(loum_save_compress(source.data(), uneven, not_a_divisor, target.data(), capacity, &written)),
        "compress: not a whole number of values");
    loum::tests::check(refused(loum_save_compress(nullptr, size, wide, target.data(), capacity, &written)),
                       "compress: no source");
    loum::tests::check(refused(loum_save_compress(source.data(), -1, wide, target.data(), capacity, &written)),
                       "compress: a negative size");
    loum::tests::check(
        refused(loum_save_compress(source.data(), LOUM_SAVE_MAX_BLOCK + 1LL, 1, target.data(), capacity, &written)),
        "compress: past the limit");
    loum::tests::check(refused(loum_save_compress(source.data(), size, wide, nullptr, capacity, &written)),
                       "compress: no target");
    loum::tests::check(refused(loum_save_compress(source.data(), size, wide, target.data(), -1, &written)),
                       "compress: a negative capacity");
    loum::tests::check(refused(loum_save_compress(source.data(), size, wide, target.data(), capacity, nullptr)),
                       "compress: no out");

    loum::tests::check(refused(loum_save_decompress(nullptr, size, target.data(), size)), "decompress: no source");
    loum::tests::check(refused(loum_save_decompress(source.data(), -1, target.data(), size)),
                       "decompress: a negative size");
    loum::tests::check(refused(loum_save_decompress(source.data(), size, nullptr, size)), "decompress: no target");
    loum::tests::check(refused(loum_save_decompress(source.data(), size, target.data(), -1)),
                       "decompress: a negative expected");
    loum::tests::check(refused(loum_save_decompress(source.data(), size, target.data(), LOUM_SAVE_MAX_BLOCK + 1LL)),
                       "decompress: past the limit");

    loum::tests::check(refused(loum_save_hash(nullptr, size, 0, &hash)), "hash: no data");
    loum::tests::check(refused(loum_save_hash(source.data(), -1, 0, &hash)), "hash: a negative size");
    loum::tests::check(refused(loum_save_hash(source.data(), size, 0, nullptr)), "hash: no out");
}

auto a_truncated_block_is_refused() -> void {
    const Block source = close_values(small_column, wide);
    const Block block = compressed(source, wide);
    for (std::size_t kept = 0; kept < block.size(); ++kept) {
        const Read read = read_guarded(Bytes{block}.first(kept), source.size());
        loum::tests::check(read.status == LOUM_CORRUPT, "shorter than it says");
    }
    Block longer = block;
    longer.push_back(std::byte{0});
    loum::tests::check(read_guarded(longer, source.size()).status == LOUM_CORRUPT, "longer than it says");
}

auto the_wrong_expected_size_is_refused() -> void {
    const Block source = close_values(small_column, wide);
    const Block block = compressed(source, wide);
    loum::tests::check(read_guarded(block, source.size() - 1).status == LOUM_CORRUPT, "one less than it holds");
    loum::tests::check(read_guarded(block, source.size() + 1).status == LOUM_CORRUPT, "one more than it holds");
    loum::tests::check(read_guarded(block, 0).status == LOUM_CORRUPT, "nothing at all");
}

auto put_number(Block& block, std::size_t place, std::int32_t value) -> void {
    const auto bytes = std::bit_cast<std::array<std::byte, sizeof value>>(value);
    std::ranges::copy(bytes, std::span{block}.subspan(place).begin());
}

[[nodiscard]] auto number_at(Bytes block, std::size_t place) -> std::int32_t {
    std::array<std::byte, sizeof(std::int32_t)> bytes{};
    std::ranges::copy(block.subspan(place, bytes.size()), bytes.begin());
    return std::bit_cast<std::int32_t>(bytes);
}

// The whole point of reading the block's header first: a file can't make the library allocate for a
// size it invents, so nothing at all is made for it.
auto a_block_claiming_a_huge_size_asks_for_no_memory() -> void {
    const Block source = close_values(small_column, wide);
    Block block = compressed(source, wide);
    put_number(block, holds_at, LOUM_SAVE_MAX_BLOCK);
    Block target(source.size());
    std::int64_t before = 0;
    std::int64_t after = 0;
    loum::tests::check(loum_native_allocations(&before) == LOUM_OK, "the count answers");
    const loum_status status =
        loum_save_decompress(block.data(), ssize_of(block), target.data(), static_cast<std::int64_t>(target.size()));
    loum::tests::check(loum_native_allocations(&after) == LOUM_OK, "the count answers");
    loum::tests::check(status == LOUM_CORRUPT, "refused");
    loum::tests::check(after == before, "before anything is allocated");

    Block another = compressed(source, wide);
    put_number(another, takes_at, LOUM_SAVE_MAX_BLOCK);
    loum::tests::check(read_guarded(another, source.size()).status == LOUM_CORRUPT, "the same for its compressed size");
}

// An empty column's block is its header alone: Blosc2 returns before it makes its table of blocks,
// which a header saying "variable blocks" then has it read, a null read for a 32-byte file.
auto an_empty_block_saying_it_has_variable_blocks_is_refused() -> void {
    constexpr std::uint8_t zstd_block = BLOSC_DOSHUFFLE | BLOSC_DOBITSHUFFLE | 0x10U | (BLOSC_ZSTD_FORMAT << 5U);
    Block block = compressed({}, wide);
    block.at(BLOSC2_CHUNK_FLAGS) = static_cast<std::byte>(zstd_block);   // not a plain copy, whose form Blosc2 refuses
    block.at(BLOSC2_CHUNK_BLOSC2_FLAGS2) = static_cast<std::byte>(BLOSC2_VL_BLOCKS);
    loum::tests::check(read_guarded(block, 0).status == LOUM_CORRUPT, "refused, not read");
}

// A small file could have every inner block read one long stream of empty zstd frames, holding a thread
// for hours: so the table of where they start has to say what the writer would. Here two inner blocks
// hold the same values, so the second could read the first's stream: only that table refuses it.
auto a_block_reading_one_stream_twice_is_refused() -> void {
    constexpr std::int32_t inner_block = 32'768;
    const Block half = close_values(static_cast<std::size_t>(inner_block), 1);
    Block source = half;
    source.insert(source.end(), half.begin(), half.end());
    Block block = compressed(source, 1);
    loum::tests::check(number_at(block, BLOSC2_CHUNK_BLOCKSIZE) == inner_block, "two inner blocks");
    const std::int32_t first_stream = number_at(block, header_size);
    put_number(block, header_size + sizeof first_stream, first_stream);
    loum::tests::check(read_guarded(block, source.size()).status == LOUM_CORRUPT,
                       "the second block pointing at the first");
}

auto a_block_with_bytes_after_its_last_stream_is_refused() -> void {
    const Block source = column_to_alter();
    Block block = compressed(source, sizeof(std::uint32_t));
    block.push_back(std::byte{0});
    put_number(block, takes_at, static_cast<std::int32_t>(block.size()));
    loum::tests::check(read_guarded(block, source.size()).status == LOUM_CORRUPT, "whatever its header says");

    Block empty = compressed({}, wide);
    empty.push_back(std::byte{0});
    put_number(empty, takes_at, static_cast<std::int32_t>(empty.size()));
    loum::tests::check(read_guarded(empty, 0).status == LOUM_CORRUPT, "an empty column's, after its header");
}

// Each block shorter than the whole, saying it's that short: only the walk over its streams can tell,
// and it must read nothing past the end, which the sanitized build watches. Each is its own allocation,
// so that end is the allocation's.
auto a_block_cut_short_and_saying_so_is_refused() -> void {
    const Block source = column_to_alter();
    const Block block = compressed(source, sizeof(std::uint32_t));
    Block target(source.size());
    for (std::size_t kept = header_size; kept < block.size(); ++kept) {
        const Bytes part = Bytes{block}.first(kept);
        Block cut(part.begin(), part.end());
        put_number(cut, takes_at, static_cast<std::int32_t>(kept));
        loum::tests::check(
            loum_save_decompress(cut.data(), ssize_of(cut), target.data(), ssize_of(target)) == LOUM_CORRUPT,
            "shorter, and saying so");
    }
}

// The writer's stream is never longer than what its inner block holds. This one is, with empty zstd
// frames ahead of a real one, and reads back at the right size: only its length refuses it.
auto a_stream_longer_than_its_inner_block_is_refused() -> void {
    constexpr std::size_t holds = 4'096;
    constexpr std::size_t number_size = sizeof(std::int32_t);
    constexpr std::size_t empty_frame_size = 2 * number_size;   // its magic number, then 0 bytes to skip
    constexpr std::size_t empty_frames = (holds / empty_frame_size) + 1;
    const auto number = [](std::size_t value) -> std::int32_t {
        return static_cast<std::int32_t>(value);
    };
    const Block values = close_values(holds, 1);
    Block frame(ZSTD_compressBound(holds));
    const std::size_t frame_size = ZSTD_compress(frame.data(), frame.size(), values.data(), holds, 1);
    loum::tests::check(ZSTD_isError(frame_size) == 0, "a real frame");
    const std::size_t stream = (empty_frames * empty_frame_size) + frame_size;

    Block block = compressed(column_to_alter(), sizeof(std::uint32_t));   // for its header, as the writer writes it
    block.resize(header_size + (2 * number_size) + stream);
    put_number(block, holds_at, number(holds));
    put_number(block, BLOSC2_CHUNK_BLOCKSIZE, number(holds));
    put_number(block, takes_at, number(block.size()));
    std::size_t place = header_size;
    put_number(block, place, number(place + number_size));   // the table's one entry: the stream, just after it
    place += number_size;
    put_number(block, place, number(stream));
    place += number_size;
    for (std::size_t i = 0; i < empty_frames; ++i) {
        put_number(block, place, ZSTD_MAGIC_SKIPPABLE_START);
        put_number(block, place + number_size, 0);
        place += empty_frame_size;
    }
    std::ranges::copy(Bytes{frame}.first(frame_size), std::span{block}.subspan(place).begin());
    loum::tests::check(read_guarded(block, holds).status == LOUM_CORRUPT, "more than its inner block holds");
}

// Tiny inner blocks would have Blosc2 loop over each, for any column: 12 s for a 32-byte file.
auto a_block_claiming_tiny_inner_blocks_is_refused() -> void {
    const Block source(large_column);
    Block block = compressed(source, wide);
    put_number(block, BLOSC2_CHUNK_BLOCKSIZE, 1);
    loum::tests::check(read_guarded(block, source.size()).status == LOUM_CORRUPT, "one byte each");
}

// A chunk of zeros is only ever a header, in zstd's form: the zero bit on anything else would read any
// block as zeros.
auto the_zero_bit_is_refused_on_all_but_a_chunk_of_zeros() -> void {
    constexpr std::uint8_t zeros = BLOSC2_SPECIAL_ZERO << 4;
    const Block source = column_to_alter();
    Block streams = compressed(source, sizeof(std::uint32_t));
    streams.at(BLOSC2_CHUNK_BLOSC2_FLAGS) = static_cast<std::byte>(zeros);
    loum::tests::check(read_guarded(streams, source.size()).status == LOUM_CORRUPT, "on a compressed block");
    const Block few(wide);
    Block copy = compressed(few, wide);
    copy.at(BLOSC2_CHUNK_BLOSC2_FLAGS) = static_cast<std::byte>(zeros);
    loum::tests::check(read_guarded(copy, few.size()).status == LOUM_CORRUPT, "on a plain copy");
    Block nothing = compressed({}, wide);
    nothing.at(BLOSC2_CHUNK_BLOSC2_FLAGS) = static_cast<std::byte>(zeros);
    loum::tests::check(read_guarded(nothing, 0).status == LOUM_CORRUPT, "on a plain copy of nothing");
}

// Blosc2 sizes its work memory by the block size in the header, four times over, before reading any data.
// It takes that size down to what the column holds, so a column has to be large for this to be seen;
// all but an empty one, whose claim Blosc2 takes as it stands.
auto a_block_claiming_huge_blocks_asks_for_no_memory() -> void {
    constexpr std::size_t over_the_most_a_save_uses = 5'242'880;
    const Block source(over_the_most_a_save_uses);
    const std::array<Block, 2> originals{compressed(source, wide), compressed({}, wide)};
    const std::array<std::size_t, 2> holding{source.size(), 0};
    for (std::size_t i = 0; i < originals.size(); ++i) {
        Block block = originals.at(i);
        put_number(block, BLOSC2_CHUNK_BLOCKSIZE, BLOSC2_MAXBLOCKSIZE);
        Block target(holding.at(i));
        std::int64_t before = 0;
        std::int64_t after = 0;
        loum::tests::check(loum_native_allocations(&before) == LOUM_OK, "the count answers");
        const loum_status status = loum_save_decompress(block.data(), ssize_of(block), target.data(),
                                                        static_cast<std::int64_t>(target.size()));
        loum::tests::check(loum_native_allocations(&after) == LOUM_OK, "the count answers");
        loum::tests::check(status == LOUM_CORRUPT, "refused");
        loum::tests::check(after == before, "before anything is allocated");
    }
}

// What a save never writes, whatever a file says: another codec, another filter or its meta, a
// dictionary, a lazy chunk, variable blocks, a chunk of one value, a user's codec or filter, another
// format's version. Each is refused from its header alone, so no file reaches that code in Blosc2.
auto what_a_save_never_writes_is_refused_before_anything_is_allocated() -> void {
    constexpr std::size_t udcodec_at = 22;
    struct Alteration {
        std::size_t place;
        std::uint8_t value;
        const char* what;
    };
    constexpr std::uint8_t lz4_flags = BLOSC_DOSHUFFLE | BLOSC_DOBITSHUFFLE | (BLOSC_LZ4_FORMAT << 5);
    constexpr std::uint8_t blosclz_flags = BLOSC_DOSHUFFLE | BLOSC_DOBITSHUFFLE;
    constexpr std::uint8_t user_codec_flags = BLOSC_DOSHUFFLE | BLOSC_DOBITSHUFFLE | (BLOSC_UDCODEC_FORMAT << 5);
    constexpr std::uint8_t user_id = 200;
    constexpr std::uint8_t lazy = 0x08;
    constexpr std::uint8_t a_value = BLOSC2_SPECIAL_VALUE << 4;
    constexpr std::array<Alteration, 13> alterations{{
        {.place = BLOSC2_CHUNK_BLOSC2_FLAGS2, .value = BLOSC2_VL_BLOCKS, .what = "variable blocks"},
        {.place = BLOSC2_CHUNK_VERSION, .value = BLOSC1_VERSION_FORMAT, .what = "Blosc1's format"},
        {.place = BLOSC2_CHUNK_VERSION, .value = BLOSC2_VERSION_FORMAT_VL_BLOCKS, .what = "the next version"},
        {.place = BLOSC2_CHUNK_FLAGS, .value = lz4_flags, .what = "lz4"},
        {.place = BLOSC2_CHUNK_FLAGS, .value = blosclz_flags, .what = "BloscLZ"},
        {.place = BLOSC2_CHUNK_FLAGS, .value = user_codec_flags, .what = "a user's codec"},
        {.place = udcodec_at, .value = user_id, .what = "another codec's id"},
        {.place = BLOSC2_CHUNK_FILTER_CODES, .value = BLOSC_DELTA, .what = "another filter"},
        {.place = last_filter_at, .value = user_id, .what = "a user's filter"},
        {.place = BLOSC2_CHUNK_FILTER_META, .value = 1, .what = "a filter's meta"},
        {.place = BLOSC2_CHUNK_BLOSC2_FLAGS, .value = BLOSC2_USEDICT, .what = "a dictionary"},
        {.place = BLOSC2_CHUNK_BLOSC2_FLAGS, .value = lazy, .what = "a lazy chunk"},
        {.place = BLOSC2_CHUNK_BLOSC2_FLAGS, .value = a_value, .what = "a chunk of one value"},
    }};
    const Block source = column_to_alter();
    const Block original = compressed(source, sizeof(std::uint32_t));
    Block target(source.size());
    for (const Alteration& alteration : alterations) {
        Block block = original;
        block.at(alteration.place) = static_cast<std::byte>(alteration.value);
        std::int64_t before = 0;
        std::int64_t after = 0;
        loum::tests::check(loum_native_allocations(&before) == LOUM_OK, "the count answers");
        const loum_status status = loum_save_decompress(block.data(), ssize_of(block), target.data(),
                                                        static_cast<std::int64_t>(target.size()));
        loum::tests::check(loum_native_allocations(&after) == LOUM_OK, "the count answers");
        loum::tests::check(status == LOUM_CORRUPT && after == before, alteration.what);
    }
}

// What an altered block did: refused, or read inside the target, whichever it was counted; the
// sanitized build watches the rest.
struct Outcomes {
    std::int32_t read = 0;
    std::int32_t refused = 0;
};

auto count_outcome(Outcomes& outcomes, const Read& read) -> void {
    loum::tests::check(read.status == LOUM_OK || read.status == LOUM_CORRUPT, "refused or read");
    read.status == LOUM_OK ? ++outcomes.read : ++outcomes.refused;
}

// Each value of each byte of a header, for a real column and for an empty one, whose block is the
// header alone. Blosc2 fetches plugins with dlopen only for what was registered, and nothing is.
auto every_value_of_every_header_byte_stays_inside_the_target() -> void {
    constexpr std::int32_t byte_values = 256;
    const Block source = column_to_alter();
    const std::array<Block, 2> originals{compressed(source, sizeof(std::uint32_t)), compressed({}, wide)};
    const std::array<std::size_t, 2> holding{source.size(), 0};
    const std::int64_t alive = loum::counted_blocks_alive();
    Outcomes outcomes;
    for (std::size_t i = 0; i < originals.size(); ++i) {
        for (std::size_t place = 0; place < header_size; ++place) {
            for (std::int32_t value = 0; value < byte_values; ++value) {
                Block block = originals.at(i);
                block.at(place) = static_cast<std::byte>(value);
                count_outcome(outcomes, read_guarded(block, holding.at(i)));
            }
        }
    }
    loum::tests::check(outcomes.read > 0 && outcomes.refused > 0, "some bytes matter and some don't");
    loum::tests::check(loum::counted_blocks_alive() == alive, "and nothing kept by a refusal");
}

// A flip inside the compressed data needn't be seen by Blosc2, which keeps no checksum: decision 383's
// at the file's end is what refuses it, so a flip must either be refused here or change that checksum.
// Each bit of the first block's start, then a bit further on every few bytes, to stay quick under
// the sanitizers.
auto a_flipped_bit_is_refused_or_seen_by_the_checksum() -> void {
    constexpr std::uint32_t bits = 8;
    constexpr std::size_t every_bit_up_to = 128;
    constexpr std::size_t stride = 13;
    const Block source = column_to_alter();
    const Block original = compressed(source, sizeof(std::uint32_t));
    std::uint64_t checksum = 0;
    loum::tests::check(loum_save_hash(source.data(), ssize_of(source), 0, &checksum) == LOUM_OK, "the hash answers");
    Outcomes outcomes;
    const auto flip = [&](std::size_t place, std::uint32_t bit) -> void {
        Block block = original;
        block.at(place) ^= static_cast<std::byte>(1U << bit);
        const Read read = read_guarded(block, source.size());
        count_outcome(outcomes, read);
        if (read.status != LOUM_OK || read.values == source) { return; }
        std::uint64_t seen = 0;
        loum::tests::check(loum_save_hash(read.values.data(), ssize_of(read.values), 0, &seen) == LOUM_OK,
                           "the hash answers");
        loum::tests::check(seen != checksum, "other values, another checksum");
    };
    for (std::size_t place = 0; place < std::min(every_bit_up_to, original.size()); ++place) {
        for (std::uint32_t bit = 0; bit < bits; ++bit) { flip(place, bit); }
    }
    for (std::size_t place = every_bit_up_to; place < original.size(); place += stride) {
        flip(place, static_cast<std::uint32_t>(place % bits));
    }
    loum::tests::check(outcomes.refused > 0, "some flips are refused outright");
}

// XXH64's vectors, published with xxHash (cli/xsum_sanity_check.c, XSUM_XXH64_testdata), over its
// published buffer: what a checksum must be on every platform.
auto xxh64_gives_its_published_values() -> void {
    constexpr std::uint64_t prime32 = 2654435761U;
    constexpr std::uint64_t prime64 = 11400714785074694797ULL;
    constexpr std::uint32_t top_byte = 56;
    struct Vector {
        std::size_t size;
        std::uint64_t seed;
        std::uint64_t hash;
    };
    constexpr std::array<Vector, 9> vectors{{{.size = 0, .seed = 0, .hash = 0xEF46DB3751D8E999ULL},
                                             {.size = 0, .seed = prime32, .hash = 0xAC75FDA2929B17EFULL},
                                             {.size = 1, .seed = 0, .hash = 0xE934A84ADB052768ULL},
                                             {.size = 1, .seed = prime32, .hash = 0x5014607643A9B4C3ULL},
                                             {.size = 4, .seed = 0, .hash = 0x9136A0DCA57457EEULL},
                                             {.size = 14, .seed = 0, .hash = 0x8282DCC4994E35C8ULL},
                                             {.size = 14, .seed = prime32, .hash = 0xC3BD6BF63DEB6DF0ULL},
                                             {.size = 222, .seed = 0, .hash = 0xB641AE8CB691C174ULL},
                                             {.size = 222, .seed = prime32, .hash = 0x20CB8AB7AE10C14AULL}}};
    constexpr std::size_t buffer_size = 222;
    Block buffer(buffer_size);
    std::uint64_t generator = prime32;
    for (std::byte& byte : buffer) {
        byte = static_cast<std::byte>(generator >> top_byte);
        generator *= prime64;
    }
    for (const Vector& vector : vectors) {
        std::uint64_t hash = 0;
        const loum_status status =
            loum_save_hash(buffer.data(), static_cast<std::int64_t>(vector.size), vector.seed, &hash);
        loum::tests::check(status == LOUM_OK && hash == vector.hash, "XXH64's published value");
    }
}

// Each library's allocations reach our counts through the forced header, its blocks given back.
auto each_library_allocates_through_our_counts() -> void {
    const auto counted = [](const char* what, const std::function<void*()>& make,
                            const std::function<void(void*)>& release) -> void {
        std::int64_t before = 0;
        std::int64_t after = 0;
        const std::int64_t alive = loum::counted_blocks_alive();
        loum::tests::check(loum_native_allocations(&before) == LOUM_OK, "the count answers");
        void* const made = make();
        loum::tests::check(loum_native_allocations(&after) == LOUM_OK, "the count answers");
        loum::tests::check(made != nullptr, what);
        loum::tests::check(after > before, what);
        loum::tests::check(loum::counted_blocks_alive() > alive, what);
        release(made);
        loum::tests::check(loum::counted_blocks_alive() == alive, what);
    };
    counted(
        "zstd", []() -> void* { return ZSTD_createCCtx(); },
        [](void* context) -> void { static_cast<void>(ZSTD_freeCCtx(static_cast<ZSTD_CCtx*>(context))); });
    counted(
        "lz4", []() -> void* { return LZ4_createStream(); },
        [](void* stream) -> void { static_cast<void>(LZ4_freeStream(static_cast<LZ4_stream_t*>(stream))); });
    counted(
        "Blosc2", []() -> void* { return blosc2_create_dctx(BLOSC2_DPARAMS_DEFAULTS); },
        [](void* context) -> void { blosc2_free_ctx(static_cast<blosc2_context*>(context)); });
}

auto a_round_trip_is_counted_and_gives_everything_back() -> void {
    const Block source = varied(large_column);
    std::int64_t before = 0;
    std::int64_t after = 0;
    const std::int64_t alive = loum::counted_blocks_alive();
    loum::tests::check(loum_native_allocations(&before) == LOUM_OK, "the count answers");
    round_trips(source, wide);
    loum::tests::check(loum_native_allocations(&after) == LOUM_OK, "the count answers");
    loum::tests::check(after > before, "its allocations counted");
    loum::tests::check(loum::counted_blocks_alive() == alive, "and balanced");
}

auto what_stands_in_for_the_c_library_counts_and_balances() -> void {
    constexpr std::size_t block_size = 32;
    constexpr std::size_t alignment = 64;
    const std::int64_t alive = loum::counted_blocks_alive();
    const auto one_more = [&]() -> bool {
        return loum::counted_blocks_alive() == alive + 1;
    };
    const auto balanced = [&]() -> bool {
        return loum::counted_blocks_alive() == alive;
    };

    void* const plain = counted_malloc(block_size);
    loum::tests::check(plain != nullptr && one_more(), "malloc");
    counted_free(plain);
    loum::tests::check(balanced(), "free");
    counted_free(nullptr);
    loum::tests::check(balanced(), "a free of nothing frees nothing");

    void* const zero = counted_malloc(0);
    loum::tests::check(zero != nullptr, "malloc of nothing gives a block");
    counted_free(zero);

    void* const zeroed = counted_calloc(block_size, 2);
    loum::tests::check(zeroed != nullptr && one_more(), "calloc");
    loum::tests::check(std::ranges::all_of(std::span{static_cast<const std::byte*>(zeroed), block_size * 2},
                                           [](std::byte byte) -> bool { return byte == std::byte{0}; }),
                       "calloc's block is zero");
    counted_free(zeroed);

    void* const empty = counted_calloc(0, block_size);
    loum::tests::check(empty != nullptr, "calloc of nothing gives a block");
    counted_free(empty);

    void* const grown = counted_realloc(nullptr, block_size);
    loum::tests::check(grown != nullptr && one_more(), "realloc of nothing makes a block");
    void* const moved = counted_realloc(grown, block_size * 2);
    loum::tests::check(moved != nullptr && one_more(), "realloc keeps it one block");
    loum::tests::check(counted_realloc(moved, 0) == nullptr && balanced(), "realloc to nothing frees it");

    char* const copy = counted_strdup("copied");
    loum::tests::check(copy != nullptr && one_more() && std::string_view{copy} == "copied", "strdup");
    counted_free(copy);

    void* const aligned = counted_aligned_malloc(block_size, alignment);
    loum::tests::check(aligned != nullptr && one_more(), "_aligned_malloc");
    loum::tests::check(std::bit_cast<std::uintptr_t>(aligned) % alignment == 0, "aligned");   // I3: its address, read
    counted_aligned_free(aligned);
    loum::tests::check(balanced(), "_aligned_free");

    void* posix = nullptr;
    loum::tests::check(counted_posix_memalign(&posix, alignment, block_size) == 0 && one_more(), "posix_memalign");
#ifdef _WIN32
    counted_aligned_free(posix);   // Windows' aligned blocks have their own free; Blosc2 only asks for this elsewhere
#else
    counted_free(posix);
#endif
    loum::tests::check(balanced(), "posix_memalign's free");

    void* refused = nullptr;   // NOLINT(misc-const-correctness): written through its address, which tidy can't see
    loum::tests::check(counted_posix_memalign(&refused, alignment, SIZE_MAX) != 0 && refused == nullptr,
                       "posix_memalign refuses what can't be");
    loum::tests::check(balanced(), "and counts nothing alive for it");
}

auto threads_compress_and_read_at_once() -> void {
    constexpr std::size_t thread_count = 4;
    constexpr std::size_t rounds = 8;
    std::array<std::thread, thread_count> threads;
    const Block source = close_values(large_column, wide);
    for (std::thread& thread : threads) {
        thread = std::thread{[&source]() -> void {
            for (std::size_t round = 0; round < rounds; ++round) { round_trips(source, wide); }
        }};
    }
    for (std::thread& thread : threads) { thread.join(); }
}

#ifdef LOUM_TESTS_X86

using Transform = std::int64_t (*)(const void*, void*, std::size_t, std::size_t);

struct Path {
    const char* name;
    bool available;
    Transform shuffle;
    Transform unshuffle;
};

// Blosc2 takes one path per CPU and offers no way to choose another, so a file written with one and
// read on another can't be made here: this checks what that needs instead. Each path this CPU can run
// writes the same bytes as the plain one (so the file doesn't say which wrote it) and reads the plain
// one's back. A path this CPU can't run isn't checked here: CI's machines have AVX2.
auto every_simd_path_writes_and_reads_the_plain_paths_bytes() -> void {
    __builtin_cpu_init();
    const std::array<Path, 3> paths{{
        {.name = "SSE2",
         .available = __builtin_cpu_supports("sse2"),
         .shuffle = bshuf_trans_bit_elem_SSE,
         .unshuffle = bshuf_untrans_bit_elem_SSE},
        {.name = "AVX2",
         .available = __builtin_cpu_supports("avx2"),
         .shuffle = bshuf_trans_bit_elem_AVX,
         .unshuffle = bshuf_untrans_bit_elem_AVX},
        {.name = "AVX-512",
         .available = __builtin_cpu_supports("avx512f") && __builtin_cpu_supports("avx512bw"),
         .shuffle = bshuf_trans_bit_elem_AVX512,
         .unshuffle = bshuf_untrans_bit_elem_AVX512},
    }};
    constexpr std::array<std::size_t, 6> widths{1, 2, 4, wide, 16, LOUM_SAVE_MAX_WIDTH};
    constexpr std::array<std::size_t, 3> element_counts{8, 64, 4'096};   // bitshuffle takes multiples of 8
    for (const std::size_t width : widths) {
        for (const std::size_t count : element_counts) {
            const Block source = varied(width * count);
            Block plain(source.size());
            loum::tests::check(bshuf_trans_bit_elem_scal(source.data(), plain.data(), count, width) >= 0,
                               "plain writes");
            Block back(source.size());
            loum::tests::check(bshuf_untrans_bit_elem_scal(plain.data(), back.data(), count, width) >= 0,
                               "plain reads");
            loum::tests::check(back == source, "the plain path round trips");
            for (const Path& path : paths) {
                if (!path.available) { continue; }
                Block written(source.size());
                loum::tests::check(path.shuffle(source.data(), written.data(), count, width) >= 0, path.name);
                loum::tests::check(written == plain, path.name);
                Block read(source.size());
                loum::tests::check(path.unshuffle(plain.data(), read.data(), count, width) >= 0, path.name);
                loum::tests::check(read == source, path.name);
            }
        }
    }
}

#endif

// Native buffers: the same blocks, in memory C# holds only by a handle.
auto a_buffer_round_trips_and_starts_zeroed() -> void {
    const Block source = varied(small_column);
    const auto column = ssize_of(source);
    std::int64_t bound = 0;
    loum::tests::check(loum_save_compress_bound(column, &bound) == LOUM_OK, "the bound answers");
    const std::int64_t alive = loum::counted_blocks_alive();
    loum_save_buffer values = 0;
    loum_save_buffer blocks = 0;
    loum::tests::check(loum_save_buffer_new(column * 2, &values) == LOUM_OK && values != 0, "a buffer");
    loum::tests::check(loum_save_buffer_new(bound, &blocks) == LOUM_OK && blocks != values, "another");

    Block seen(source.size(), guard_value);
    loum::tests::check(loum_save_buffer_read(values, column, seen.data(), column) == LOUM_OK, "reads");
    loum::tests::check(std::ranges::all_of(seen, [](std::byte byte) -> bool { return byte == std::byte{0}; }),
                       "all zero until written");

    loum::tests::check(loum_save_buffer_write(values, 0, source.data(), column) == LOUM_OK, "writes");
    std::int64_t taken = 0;
    loum::tests::check(loum_save_buffer_compress(values, 0, column, wide, blocks, 0, &taken) == LOUM_OK, "compresses");
    loum::tests::check(loum_save_buffer_decompress(blocks, 0, taken, values, column, column) == LOUM_OK,
                       "decompresses");
    loum::tests::check(loum_save_buffer_read(values, column, seen.data(), column) == LOUM_OK, "reads");
    loum::tests::check(seen == source, "the same bytes");

    std::uint64_t in_buffer = 0;
    std::uint64_t in_span = 0;
    constexpr std::uint64_t seed = 7;
    loum::tests::check(loum_save_buffer_hash(values, 0, column, seed, &in_buffer) == LOUM_OK, "hashes");
    loum::tests::check(loum_save_hash(source.data(), column, seed, &in_span) == LOUM_OK, "hashes");
    loum::tests::check(in_buffer == in_span, "as it hashes the same bytes anywhere");

    loum::tests::check(loum_save_buffer_free(values) == LOUM_OK, "frees");
    loum::tests::check(loum_save_buffer_free(blocks) == LOUM_OK, "frees");
    loum::tests::check(loum::counted_blocks_alive() == alive, "gives its memory back");
}

auto a_buffer_refuses_what_is_out_of_its_range() -> void {
    constexpr std::int64_t capacity = 64;
    constexpr std::int64_t half = capacity / 2;
    constexpr std::int64_t wrap = INT64_MAX;
    std::array<std::byte, capacity> bytes{};
    std::int64_t written = 0;
    std::uint64_t hash = 0;
    loum_save_buffer buffer = 0;
    loum_save_buffer other = 0;
    const auto refused = [](loum_status status) -> bool {
        return status == LOUM_BAD_ARGUMENT;
    };
    loum::tests::check(refused(loum_save_buffer_new(-1, &buffer)), "a negative capacity");
    loum::tests::check(refused(loum_save_buffer_new(capacity, nullptr)), "no out");
    loum::tests::check(loum_save_buffer_new(capacity, &buffer) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_new(capacity, &other) == LOUM_OK, "another");

    loum::tests::check(refused(loum_save_buffer_write(buffer, -1, bytes.data(), 1)), "write: before it");
    loum::tests::check(refused(loum_save_buffer_write(buffer, capacity, bytes.data(), 1)), "write: after it");
    loum::tests::check(refused(loum_save_buffer_write(buffer, 1, bytes.data(), wrap)), "write: a sum that wraps");
    loum::tests::check(refused(loum_save_buffer_write(buffer, 0, nullptr, 1)), "write: no source");
    loum::tests::check(refused(loum_save_buffer_read(buffer, -1, bytes.data(), 1)), "read: before it");
    loum::tests::check(refused(loum_save_buffer_read(buffer, capacity, bytes.data(), 1)), "read: after it");
    loum::tests::check(refused(loum_save_buffer_read(buffer, 0, nullptr, 1)), "read: no target");
    loum::tests::check(refused(loum_save_buffer_hash(buffer, 1, capacity, 0, &hash)), "hash: past it");
    loum::tests::check(refused(loum_save_buffer_hash(buffer, 0, 1, 0, nullptr)), "hash: no out");

    loum::tests::check(refused(loum_save_buffer_compress(buffer, 1, capacity, 1, other, 0, &written)),
                       "compress: past the source");
    loum::tests::check(refused(loum_save_buffer_compress(buffer, 0, half, 0, other, 0, &written)),
                       "compress: a bad width");
    loum::tests::check(refused(loum_save_buffer_compress(buffer, 0, half, 1, other, capacity + 1, &written)),
                       "compress: past the target");
    loum::tests::check(refused(loum_save_buffer_compress(buffer, 0, half, 1, other, 0, nullptr)), "compress: no out");
    loum::tests::check(refused(loum_save_buffer_compress(buffer, 0, half, 1, buffer, half - 1, &written)),
                       "compress: overlapping itself");
    loum::tests::check(refused(loum_save_buffer_decompress(buffer, 1, capacity, other, 0, 1)),
                       "decompress: past the source");
    loum::tests::check(refused(loum_save_buffer_decompress(buffer, 0, half, other, 1, capacity)),
                       "decompress: past the target");
    loum::tests::check(refused(loum_save_buffer_decompress(buffer, 0, half, buffer, half - 1, 2)),
                       "decompress: overlapping itself");
    loum::tests::check(loum_save_buffer_decompress(buffer, 0, half, other, 0, 1) == LOUM_CORRUPT,
                       "zeros aren't a block");

    loum::tests::check(loum_save_buffer_free(buffer) == LOUM_OK, "frees");
    loum::tests::check(loum_save_buffer_free(other) == LOUM_OK, "frees");
}

auto a_stale_handle_is_refused() -> void {
    std::array<std::byte, 1> byte{};
    std::int64_t written = 0;
    std::uint64_t hash = 0;
    loum_save_buffer live = 0;
    loum_save_buffer freed = 0;
    loum::tests::check(loum_save_buffer_new(1, &live) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_new(1, &freed) == LOUM_OK, "another");
    loum::tests::check(loum_save_buffer_free(freed) == LOUM_OK, "freed");
    const auto stale = [](loum_status status) -> bool {
        return status == LOUM_BAD_BUFFER;
    };
    loum::tests::check(stale(loum_save_buffer_free(freed)), "free twice");
    loum::tests::check(stale(loum_save_buffer_free(0)), "free of a handle never made");
    loum::tests::check(stale(loum_save_buffer_write(freed, 0, byte.data(), 1)), "write");
    loum::tests::check(stale(loum_save_buffer_read(freed, 0, byte.data(), 1)), "read");
    loum::tests::check(stale(loum_save_buffer_hash(freed, 0, 1, 0, &hash)), "hash");
    loum::tests::check(stale(loum_save_buffer_compress(freed, 0, 1, 1, live, 0, &written)), "compress: from");
    loum::tests::check(stale(loum_save_buffer_compress(live, 0, 1, 1, freed, 0, &written)), "compress: into");
    loum::tests::check(stale(loum_save_buffer_decompress(freed, 0, 1, live, 0, 1)), "decompress: from");
    loum::tests::check(stale(loum_save_buffer_decompress(live, 0, 1, freed, 0, 1)), "decompress: into");
    loum::tests::check(loum_save_buffer_free(live) == LOUM_OK, "frees");
}

auto a_buffer_too_big_for_memory_says_so() -> void {
    loum_save_buffer buffer = 0;
    loum::tests::check(loum_save_buffer_new(INT64_MAX, &buffer) == LOUM_OUT_OF_MEMORY, "no memory for it");
}

// `look`s here a few times, while another thread does `work`, one way then the other, until those are
// done or for so many times at most: a lock needn't let a look in between two works, and the look then
// waits for the last. Both need more than one core to meet, so on one a test using this finds nothing,
// but never fails falsely.
template <class Work, class Look>
auto look_during(const Work& work, const Look& look) -> void {
    constexpr std::int32_t looks = 64;
    constexpr std::int32_t most_work = 1'024;
    std::atomic<bool> done{false};
    std::thread other{[&]() -> void {
        bool second = false;
        for (std::int32_t count = 0; count < most_work && !done.load(); ++count) {
            work(second);
            second = !second;
        }
    }};
    for (std::int32_t count = 0; count < looks; ++count) { look(); }
    done = true;
    other.join();
}

// A buffer's lock: a read or a hash sees all of a write or none of it, however they meet.
auto a_read_never_sees_a_write_half_done() -> void {
    constexpr std::size_t size = 262'144;
    const Block zeros(size);
    const Block others(size, guard_value);
    const auto capacity = ssize_of(zeros);
    std::uint64_t zeros_hash = 0;
    std::uint64_t others_hash = 0;
    loum::tests::check(loum_save_hash(zeros.data(), capacity, 0, &zeros_hash) == LOUM_OK, "the hash answers");
    loum::tests::check(loum_save_hash(others.data(), capacity, 0, &others_hash) == LOUM_OK, "the hash answers");
    loum_save_buffer buffer = 0;
    loum::tests::check(loum_save_buffer_new(capacity, &buffer) == LOUM_OK, "a buffer");
    Block seen(size);
    look_during(
        [&](bool second) -> void {
            const Block& whole = second ? zeros : others;
            loum::tests::check(loum_save_buffer_write(buffer, 0, whole.data(), capacity) == LOUM_OK, "writes");
        },
        [&]() -> void {
            loum::tests::check(loum_save_buffer_read(buffer, 0, seen.data(), capacity) == LOUM_OK, "reads");
            loum::tests::check(seen == zeros || seen == others, "a read sees it whole or not at all");
            std::uint64_t hash = 0;
            loum::tests::check(loum_save_buffer_hash(buffer, 0, capacity, 0, &hash) == LOUM_OK, "hashes");
            loum::tests::check(hash == zeros_hash || hash == others_hash, "and so does a hash");
        });
    loum::tests::check(loum_save_buffer_free(buffer) == LOUM_OK, "frees");
}

// The same for what a compression or a decompression writes, and a compression's source can't change
// under it. Neither of these columns compresses, so a compression writes for as long as it runs.
auto a_call_never_sees_another_half_done() -> void {
    constexpr std::size_t size = 65'536;
    const Block first = varied(size);
    Block second = first;
    std::ranges::reverse(second);
    const Block first_block = compressed(first, wide);
    const Block second_block = compressed(second, wide);
    loum::tests::check(first_block.size() == second_block.size(), "two blocks of one size");
    const auto column = ssize_of(first);
    const auto taken = ssize_of(first_block);
    loum_save_buffer columns = 0;
    loum_save_buffer blocks = 0;
    loum_save_buffer values = 0;
    loum_save_buffer results = 0;
    loum::tests::check(loum_save_buffer_new(column * 2, &columns) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_new(taken * 2, &blocks) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_new(column, &values) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_new(taken, &results) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_write(columns, 0, first.data(), column) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(columns, column, second.data(), column) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(blocks, 0, first_block.data(), taken) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(blocks, taken, second_block.data(), taken) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(values, 0, first.data(), column) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(results, 0, first_block.data(), taken) == LOUM_OK, "writes");
    Block seen_block(first_block.size());
    Block seen(first.size());

    look_during(
        [&](bool other) -> void {
            std::int64_t written = 0;
            const std::int64_t from = other ? column : 0;
            loum::tests::check(loum_save_buffer_compress(columns, from, column, wide, results, 0, &written) == LOUM_OK,
                               "compresses");
        },
        [&]() -> void {
            loum::tests::check(loum_save_buffer_read(results, 0, seen_block.data(), taken) == LOUM_OK, "reads");
            loum::tests::check(seen_block == first_block || seen_block == second_block,
                               "a compression's result, whole");
        });

    look_during(
        [&](bool other) -> void {
            const std::int64_t from = other ? taken : 0;
            loum::tests::check(loum_save_buffer_decompress(blocks, from, taken, values, 0, column) == LOUM_OK,
                               "decompresses");
        },
        [&]() -> void {
            loum::tests::check(loum_save_buffer_read(values, 0, seen.data(), column) == LOUM_OK, "reads");
            loum::tests::check(seen == first || seen == second, "a decompression's result, whole");
        });

    look_during(
        [&](bool other) -> void {
            const Block& whole = other ? second : first;
            loum::tests::check(loum_save_buffer_write(values, 0, whole.data(), column) == LOUM_OK, "writes");
        },
        [&]() -> void {
            std::int64_t written = 0;
            loum::tests::check(loum_save_buffer_compress(values, 0, column, wide, results, 0, &written) == LOUM_OK,
                               "compresses");
            loum::tests::check(loum_save_buffer_read(results, 0, seen_block.data(), written) == LOUM_OK, "reads");
            loum::tests::check(loum_save_decompress(seen_block.data(), written, seen.data(), column) == LOUM_OK,
                               "decompresses");
            loum::tests::check(seen == first || seen == second, "a compression's source, whole");
        });

    // One buffer as both ends: it's written as well as read.
    loum_save_buffer both_ends = 0;
    const std::int64_t result_at = column * 2;
    loum::tests::check(loum_save_buffer_new(result_at + taken, &both_ends) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_write(both_ends, 0, first.data(), column) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(both_ends, column, second.data(), column) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(both_ends, result_at, first_block.data(), taken) == LOUM_OK, "writes");
    look_during(
        [&](bool other) -> void {
            std::int64_t written = 0;
            const std::int64_t from = other ? column : 0;
            loum::tests::check(
                loum_save_buffer_compress(both_ends, from, column, wide, both_ends, result_at, &written) == LOUM_OK,
                "compresses");
        },
        [&]() -> void {
            loum::tests::check(loum_save_buffer_read(both_ends, result_at, seen_block.data(), taken) == LOUM_OK,
                               "reads");
            loum::tests::check(seen_block == first_block || seen_block == second_block, "its own result, whole");
        });

    for (const loum_save_buffer buffer : {columns, blocks, values, results, both_ends}) {
        loum::tests::check(loum_save_buffer_free(buffer) == LOUM_OK, "frees");
    }
}

// A free on another thread leaves a call under way its memory: a use after it is the sanitized build's
// to see. The call either found its buffers in time or is told they've gone.
auto a_free_leaves_a_call_under_way_its_memory() -> void {
    constexpr std::int32_t rounds = 16;
    const Block column = varied(large_column);
    const auto size = ssize_of(column);
    std::int64_t bound = 0;
    loum::tests::check(loum_save_compress_bound(size, &bound) == LOUM_OK, "the bound answers");
    const std::int64_t alive = loum::counted_blocks_alive();
    for (std::int32_t round = 0; round < rounds; ++round) {
        loum_save_buffer values = 0;
        loum_save_buffer blocks = 0;
        loum::tests::check(loum_save_buffer_new(size, &values) == LOUM_OK, "a buffer");
        loum::tests::check(loum_save_buffer_new(bound, &blocks) == LOUM_OK, "another");
        loum::tests::check(loum_save_buffer_write(values, 0, column.data(), size) == LOUM_OK, "writes");
        std::atomic<bool> started{false};
        std::thread freeing{[&]() -> void {
            while (!started.load()) { std::this_thread::yield(); }
            loum::tests::check(loum_save_buffer_free(values) == LOUM_OK, "frees");
            loum::tests::check(loum_save_buffer_free(blocks) == LOUM_OK, "frees");
        }};
        started = true;
        std::int64_t written = 0;
        const loum_status status = loum_save_buffer_compress(values, 0, size, wide, blocks, 0, &written);
        freeing.join();
        loum::tests::check(status == LOUM_OK || status == LOUM_BAD_BUFFER, "done, or told they've gone");
    }
    loum::tests::check(loum::counted_blocks_alive() == alive, "and all of it given back");
}

// One buffer can be both ends of a call, its ranges apart.
auto a_buffer_compresses_into_itself() -> void {
    const Block source = close_values(small_column, wide);
    const auto column = ssize_of(source);
    std::int64_t bound = 0;
    loum::tests::check(loum_save_compress_bound(column, &bound) == LOUM_OK, "the bound answers");
    loum_save_buffer buffer = 0;
    loum::tests::check(loum_save_buffer_new((column * 2) + bound, &buffer) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_write(buffer, 0, source.data(), column) == LOUM_OK, "writes");
    std::int64_t taken = 0;
    loum::tests::check(loum_save_buffer_compress(buffer, 0, column, wide, buffer, column, &taken) == LOUM_OK,
                       "compresses");
    const std::int64_t back_at = column + bound;
    loum::tests::check(loum_save_buffer_decompress(buffer, column, taken, buffer, back_at, column) == LOUM_OK,
                       "decompresses");
    Block seen(source.size());
    loum::tests::check(loum_save_buffer_read(buffer, back_at, seen.data(), column) == LOUM_OK, "reads");
    loum::tests::check(seen == source, "the same bytes");
    loum::tests::check(loum_save_buffer_free(buffer) == LOUM_OK, "frees");
}

// Each call holds one buffer to read and another to write: the other way round on another thread at
// the same moment mustn't leave them waiting for each other. A deadlock here is NativeTests' timeout.
auto compressions_the_opposite_way_round_finish() -> void {
    const Block column = column_to_alter();
    const auto size = ssize_of(column);
    std::int64_t bound = 0;
    loum::tests::check(loum_save_compress_bound(size, &bound) == LOUM_OK, "the bound answers");
    const std::int64_t capacity = size + bound;
    constexpr std::int32_t rounds = 200;
    loum_save_buffer first = 0;
    loum_save_buffer second = 0;
    loum::tests::check(loum_save_buffer_new(capacity, &first) == LOUM_OK, "a buffer");
    loum::tests::check(loum_save_buffer_new(capacity, &second) == LOUM_OK, "another");
    loum::tests::check(loum_save_buffer_write(first, 0, column.data(), size) == LOUM_OK, "writes");
    loum::tests::check(loum_save_buffer_write(second, 0, column.data(), size) == LOUM_OK, "writes");
    std::atomic<std::int32_t> failed{0};
    const auto compress_into = [&](loum_save_buffer from, loum_save_buffer into) -> void {
        for (std::int32_t round = 0; round < rounds; ++round) {
            std::int64_t written = 0;
            if (loum_save_buffer_compress(from, 0, size, sizeof(std::uint32_t), into, size, &written) != LOUM_OK) {
                ++failed;
            }
        }
    };
    std::thread other{[&]() -> void { compress_into(second, first); }};
    compress_into(first, second);
    other.join();
    loum::tests::check(failed.load() == 0, "every call done");
    loum::tests::check(loum_save_buffer_free(first) == LOUM_OK, "frees");
    loum::tests::check(loum_save_buffer_free(second) == LOUM_OK, "frees");
}

auto a_buffer_of_nothing_is_a_buffer() -> void {
    loum_save_buffer buffer = 0;
    loum::tests::check(loum_save_buffer_new(0, &buffer) == LOUM_OK, "made");
    loum::tests::check(loum_save_buffer_write(buffer, 0, nullptr, 0) == LOUM_OK, "takes nothing");
    loum::tests::check(loum_save_buffer_read(buffer, 0, nullptr, 0) == LOUM_OK, "gives nothing");
    loum::tests::check(loum_save_buffer_free(buffer) == LOUM_OK, "frees");
}

}   // namespace

auto loum::tests::save_tests() -> void {
    every_width_round_trips_at_every_size();
    every_small_column_round_trips();
    a_block_is_zstd_and_bitshuffle_at_its_width();
    the_environment_changes_nothing();
    a_target_too_small_is_refused();
    no_block_takes_more_than_its_bound();
    overlapping_memory_is_refused();
    a_bad_argument_is_refused();
    a_truncated_block_is_refused();
    the_wrong_expected_size_is_refused();
    a_block_claiming_a_huge_size_asks_for_no_memory();
    a_block_claiming_huge_blocks_asks_for_no_memory();
    what_a_save_never_writes_is_refused_before_anything_is_allocated();
    an_empty_block_saying_it_has_variable_blocks_is_refused();
    a_block_reading_one_stream_twice_is_refused();
    a_block_with_bytes_after_its_last_stream_is_refused();
    a_block_cut_short_and_saying_so_is_refused();
    a_stream_longer_than_its_inner_block_is_refused();
    a_block_claiming_tiny_inner_blocks_is_refused();
    the_zero_bit_is_refused_on_all_but_a_chunk_of_zeros();
    every_value_of_every_header_byte_stays_inside_the_target();
    a_flipped_bit_is_refused_or_seen_by_the_checksum();
    xxh64_gives_its_published_values();
    each_library_allocates_through_our_counts();
    a_round_trip_is_counted_and_gives_everything_back();
    what_stands_in_for_the_c_library_counts_and_balances();
    threads_compress_and_read_at_once();
#ifdef LOUM_TESTS_X86
    every_simd_path_writes_and_reads_the_plain_paths_bytes();
#endif
    a_buffer_round_trips_and_starts_zeroed();
    a_buffer_refuses_what_is_out_of_its_range();
    a_stale_handle_is_refused();
    a_buffer_too_big_for_memory_says_so();
    a_read_never_sees_a_write_half_done();
    a_call_never_sees_another_half_done();
    a_free_leaves_a_call_under_way_its_memory();
    a_buffer_compresses_into_itself();
    compressions_the_opposite_way_round_finish();
    a_buffer_of_nothing_is_a_buffer();
}
