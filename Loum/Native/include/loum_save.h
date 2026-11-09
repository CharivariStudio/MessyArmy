/* loum_save.h: what a save's columns go through (decision 385), and what a reader asks of a path before
 * opening it. Each column is one block, compressed
 * with Blosc2: zstd level 1, bitshuffle, one thread, at the column's value width. XXH64 is the
 * checksum, zstd's. Every call makes its own Blosc2 context and shares nothing with another, so any
 * thread may call any of these at any time; none touches a world. Compressed bytes may differ between
 * versions of Blosc2 or zstd: compare a block's values, never its compressed form. */

#ifndef LOUM_SAVE_H
#define LOUM_SAVE_H

#include <stdbool.h>
#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* The most bytes one block holds, 16 MB under 2 GB: past it a call is LOUM_BAD_ARGUMENT, and the caller
 * splits the column. Blosc2's own limit is higher, but near it its count of what it has written wraps
 * and it writes past its target. */
#define LOUM_SAVE_MAX_BLOCK 2130706432
/* The widest value, in bytes: Blosc2's type size. */
#define LOUM_SAVE_MAX_WIDTH 255
/* The fewest bytes a block takes: its header, all an empty column or one of zeros needs, however long. */
#define LOUM_SAVE_MIN_BLOCK 32

/* How many bytes the compressed form of `size` bytes takes at most: a target this big always holds
 * it, and a bigger one holds no more. */
LOUM_API LOUM_NODISCARD loum_status loum_save_compress_bound(int64_t size, int64_t* out);

/* Compresses `size` bytes, a whole number of values `width` bytes wide (1 to LOUM_SAVE_MAX_WIDTH;
 * anything else is LOUM_BAD_ARGUMENT), into `target`, which may not overlap them (LOUM_BAD_ARGUMENT):
 * `written` is how many bytes it took. LOUM_TOO_SMALL when they don't fit in `capacity`;
 * loum_save_compress_bound's always fit. */
LOUM_API LOUM_NODISCARD loum_status loum_save_compress(const void* source, int64_t size, int32_t width, void* target,
                                                       int64_t capacity, int64_t* written);

/* Decompresses one whole block into `target`, which takes exactly `expected` bytes: the size the
 * save's own header gives, not the block, and so as much a file's word: whoever reads that header
 * bounds it. `size` is exactly what compression wrote. The block is checked first: of a form
 * loum_save_compress writes, saying the same sizes, its parts laid out as it lays them. So a block
 * can't ask for more memory than a constant's worth, for more time than its size and `expected` take,
 * or for any of Blosc2's other codecs, filters or formats. Anything else, or a block that doesn't
 * decompress, is LOUM_CORRUPT, which may leave `target` partly written; running out of memory is
 * LOUM_OUT_OF_MEMORY, mostly (decision 385 has what isn't). A block altered inside may still decompress,
 * to other values: the checksum of a file's end refuses a block altered by accident, and only checking
 * the values refuses one altered on purpose. `target` may not overlap the block (LOUM_BAD_ARGUMENT). */
LOUM_API LOUM_NODISCARD loum_status loum_save_decompress(const void* source, int64_t size, void* target,
                                                         int64_t expected);

/* What loum_save_decompress checks of a block first, on its own, so a reader makes the memory for `expected`
 * bytes only for a block of a form loum_save_compress writes, saying that size: LOUM_OK, or LOUM_CORRUPT; a null
 * pointer with a size, a `size` below 0 or past INT_MAX, or an `expected` outside 0 to LOUM_SAVE_MAX_BLOCK,
 * LOUM_BAD_ARGUMENT. A column of zeros says any size in LOUM_SAVE_MIN_BLOCK bytes, and passes: what's bounded is
 * `expected`. */
LOUM_API LOUM_NODISCARD loum_status loum_save_block_check(const void* source, int64_t size, int64_t expected);

/* XXH64 of `size` bytes with `seed`: the same on every platform, and each block's result as the next
 * one's seed gives a checksum of several. */
LOUM_API LOUM_NODISCARD loum_status loum_save_hash(const void* data, int64_t size, uint64_t seed, uint64_t* out);

/* Whether `path`, `path_length` bytes of UTF-8 with no terminator, names a regular file, through any symbolic link:
 * what a reader asks before opening one, since opening a pipe with no writer waits for one for good, and .NET can't
 * tell one apart without opening it. `out` is false for anything else: a folder, a device, nothing there, a path
 * holding a NUL, and on Windows a path past 260 characters, where .NET is to be asked instead, no opening waiting
 * there. A null `out`, a null `path` with a length, or a length below 0 is LOUM_BAD_ARGUMENT; bytes the platform can't
 * read as UTF-8 may be LOUM_FAILED; the path's copy failing is LOUM_OUT_OF_MEMORY. */
LOUM_API LOUM_NODISCARD loum_status loum_save_is_regular_file(const char* path, int32_t path_length, bool* out);

/* Native memory behind a handle, so a capture's columns are never an array for the GC. `capacity`
 * bytes, all zero, reached only by the calls below, whose offsets and sizes are checked against it
 * (LOUM_BAD_ARGUMENT); a handle freed, or never made, is LOUM_BAD_BUFFER and stays so for good. Any
 * thread may call these at any time, each buffer having its own lock: any number of calls read it at
 * once, and a call writing it has it alone, so a long compression holds back a write until it ends. A
 * free while another thread's call runs waits to take the memory until that call ends. */
typedef uint64_t loum_save_buffer;
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_new(int64_t capacity, loum_save_buffer* out);
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_free(loum_save_buffer buffer);

/* Copies `size` bytes into or out of the buffer, at `offset`. */
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_write(loum_save_buffer buffer, int64_t offset, const void* source,
                                                           int64_t size);
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_read(loum_save_buffer buffer, int64_t offset, void* target,
                                                          int64_t size);

/* loum_save_compress, loum_save_decompress and loum_save_hash on what buffers hold. `target` holds
 * the result from `target_offset`, up to its capacity; source and target may be one buffer, ranges
 * apart: the room compression needs is its bound's, or what's left if that's less. */
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_compress(loum_save_buffer source, int64_t offset, int64_t size,
                                                              int32_t width, loum_save_buffer target,
                                                              int64_t target_offset, int64_t* written);
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_decompress(loum_save_buffer source, int64_t offset, int64_t size,
                                                                loum_save_buffer target, int64_t target_offset,
                                                                int64_t expected);
LOUM_API LOUM_NODISCARD loum_status loum_save_buffer_hash(loum_save_buffer buffer, int64_t offset, int64_t size,
                                                          uint64_t seed, uint64_t* out);

#ifdef __cplusplus
}
#endif

#endif
