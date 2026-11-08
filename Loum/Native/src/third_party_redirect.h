/* third_party_redirect.h: forced before anything else into every C source of Blosc2, zstd and lz4
 * (CMakeLists.txt, decision 385), never included by hand. Blosc2 has no allocator hook and calls
 * zstd with its default one, so here the C library's allocators' names become counted_memory.h's,
 * in the sources alone: counted in loum_native_allocations and shown in Tracy under our pool.
 *
 * The names are plain macros, not `malloc(size)`: Blosc2 has structs with a member called `free`,
 * called like a function, which a macro with parameters would rewrite on its own; a plain one
 * renames the member everywhere alike, and takes in a function's address too. */

#ifndef LOUM_THIRD_PARTY_REDIRECT_H
#define LOUM_THIRD_PARTY_REDIRECT_H

/* What their sources define before including a system header (zstd's qsort_r, Blosc2's flock), since
 * this header now includes the first ones. */
#if defined(__linux__) && !defined(_GNU_SOURCE)
#  define _GNU_SOURCE
#endif

/* Each system header declaring an allocator, while the names still mean the C library's: their
 * guards keep a later include from declaring ours. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#if defined(_WIN32) || defined(__linux__)
#  include <malloc.h>
#endif
#if defined(_WIN32)
#  include <wchar.h>
#endif

#include "counted_memory.h"

#define malloc counted_malloc
#define calloc counted_calloc
#define realloc counted_realloc
#define free counted_free
#define strdup counted_strdup
#define _strdup counted_strdup
#define posix_memalign counted_posix_memalign
#define _aligned_malloc counted_aligned_malloc
#define _aligned_free counted_aligned_free

/* Allocators none of the three calls today: a version that starts to fails to compile, here, rather
 * than allocating uncounted. */
#if defined(__GNUC__)
#  pragma GCC poison aligned_alloc memalign valloc pvalloc reallocarray strndup asprintf vasprintf
#  if defined(_WIN32)
#    pragma GCC poison _aligned_realloc _aligned_recalloc _recalloc _wcsdup
#  endif
#endif

/* The plan's settings are the plan's (zstd level 1, bitshuffle, one thread), but Blosc2 reads
 * overrides from the environment when it makes a context: BLOSC_NTHREADS, BLOSC_COMPRESSOR and more.
 * A save never takes those from the player's machine. Its traces are gone with them. */
#define getenv(name) ((char*)0)

#endif
