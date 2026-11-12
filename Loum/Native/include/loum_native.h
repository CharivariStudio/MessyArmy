/* loum_native.h: what every header of loum_native shares: the export macro, the status codes and
 * the library's ABI version. Each header (loum_ecs.h, loum_path.h, one per kernel family) includes it.
 *
 * The boundary is a C ABI, the only thing C# can call: plain integers, `const` wherever it applies,
 * arrays and strings as pointer + length. Behind it the library is C++20. Every function checks its
 * arguments in every build and returns a loum_status; a bad call is an error, never undefined
 * behaviour. No callback ever goes from native code into C#. */

#ifndef LOUM_NATIVE_H
#define LOUM_NATIVE_H

#include <stdint.h>

#if defined(_WIN32)
#  if defined(LOUM_BUILDING)
#    define LOUM_API __declspec(dllexport)
#  else
#    define LOUM_API __declspec(dllimport)
#  endif
#else
#  define LOUM_API __attribute__((visibility("default")))
#endif

#if defined(__cplusplus)
#  define LOUM_NODISCARD [[nodiscard]]
#else
#  define LOUM_NODISCARD
#endif

#ifdef __cplusplus
extern "C" {
#endif

/* One version for the whole library, bumped on every change to any of its headers, and checked
 * by Loum.Interop when it first loads the library. */
#define LOUM_ABI_VERSION 30
LOUM_API int32_t loum_abi_version(void);

/* What every function returns. Loum.Interop turns anything but LOUM_OK into an exception. The
 * type is exactly 32 bits on every compiler (a C enum's size isn't fixed); the names are enum
 * constants, so they are real compiler constants rather than preprocessor text. Values never
 * change once released; new ones are added at the end. */
typedef int32_t loum_status;
enum {
    LOUM_OK = 0,
    LOUM_BAD_WORLD = 1,           /* not a live world: freed, or never created */
    LOUM_DEAD_ENTITY = 2,         /* the entity was deleted, or never existed */
    LOUM_UNKNOWN_COMPONENT = 3,   /* not a component (or pair) of this world */
    LOUM_WRONG_SIZE = 4,          /* the size passed isn't the component's size */
    LOUM_NOT_FOUND = 5,           /* the entity has no such component */
    LOUM_BAD_ARGUMENT = 6,        /* a null pointer, a negative length, a bad flag */
    LOUM_ALREADY_EXISTS = 7,      /* a component with this name is already registered */
    LOUM_TOO_MANY_WORLDS = 8,     /* every world slot is in use */
    LOUM_OUT_OF_MEMORY = 9,
    LOUM_FAILED = 10,             /* Flecs or Blosc2 refused the operation */
    LOUM_NOT_A_PREFAB = 11,       /* a spawn, a base or a shared component's holder that isn't a prefab */
    LOUM_NOT_A_QUERY = 12,        /* not a live query of this world */
    LOUM_QUERY_BUSY = 13,         /* the query is already being iterated (a loop inside its own loop) */
    LOUM_NOT_ITERATING = 14,      /* the query isn't being iterated: no iter_begin, or iter_end already */
    LOUM_ITERATING = 15,          /* not while a query of this world is iterated: after the loop */
    LOUM_TOO_MANY_LOOPS = 16,     /* the world's max_loops loops already run */
    LOUM_IN_USE = 17,             /* a live query uses the entity, or a component to make sparse is or was held */
    LOUM_ALREADY_SPAWNED = 18,    /* adding or removing a per-unit component on a prefab that has spawned */
    LOUM_UNAVAILABLE = 19,        /* not in this build: the Explorer is a dev build's, Tracy the Profile build's */
    LOUM_TOO_DEEP = 20,           /* zones nest deeper on this thread than LOUM_PROFILE_MAX_DEPTH */
    LOUM_TOO_SMALL = 21,          /* the target can't hold the compressed block */
    LOUM_CORRUPT = 22,            /* a compressed block that isn't what it should be: truncated, altered, another size */
    LOUM_BAD_BUFFER = 23,         /* not a live save buffer: freed, or never made */
    LOUM_BAD_GRID = 24,           /* not a live path grid: freed, or never made */
    LOUM_BAD_MOSAIC = 25          /* not a live mosaic: freed, or never made */
};

/* How many allocations loum_native's own C++ has made in this process: every operator new, the
 * standard library's included, and every one Blosc2, zstd and lz4 make (Flecs' are counted by
 * loum_ecs_allocations). For tests and benchmarks, like Flecs' count (decision 51). */
LOUM_API LOUM_NODISCARD loum_status loum_native_allocations(int64_t* out);

#ifdef __cplusplus
}
#endif

#endif
