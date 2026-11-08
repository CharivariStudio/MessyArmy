/* counted_memory.h: the C library's allocators, counted and told to Tracy (allocations.cpp): what
 * Blosc2, zstd and lz4 call in their place (third_party_redirect.h, decision 385), and what a save's
 * native buffer is made with. Each block is freed by the function its allocator names, as with the C
 * library's: _aligned_malloc's by _aligned_free on Windows, posix_memalign's by free elsewhere. C,
 * since C sources include it; named without loum_, so exports.map keeps it inside the library. */

#ifndef LOUM_COUNTED_MEMORY_H
#define LOUM_COUNTED_MEMORY_H

#include <stddef.h>

#ifdef __cplusplus
#  define COUNTED_NOEXCEPT noexcept
extern "C" {
#else
#  define COUNTED_NOEXCEPT
#endif

/* NOLINTBEGIN(modernize-use-trailing-return-type): C reads these too */
void* counted_malloc(size_t size) COUNTED_NOEXCEPT;
void* counted_calloc(size_t count, size_t size) COUNTED_NOEXCEPT;
void* counted_realloc(void* block, size_t size) COUNTED_NOEXCEPT;
void counted_free(void* block) COUNTED_NOEXCEPT;
char* counted_strdup(const char* text) COUNTED_NOEXCEPT;
void* counted_aligned_malloc(size_t size, size_t alignment) COUNTED_NOEXCEPT;
void counted_aligned_free(void* block) COUNTED_NOEXCEPT;
int counted_posix_memalign(void** out, size_t alignment, size_t size) COUNTED_NOEXCEPT;
/* NOLINTEND(modernize-use-trailing-return-type) */

#ifdef __cplusplus
}
#endif

#endif
