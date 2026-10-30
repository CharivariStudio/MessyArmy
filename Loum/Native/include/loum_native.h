/* loum_native.h: what every header of loum_native shares: the export macro, the status codes and
 * the library's ABI version. Each header (loum_ecs.h, later one per kernel family) includes it.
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
#define LOUM_ABI_VERSION 7
LOUM_API int32_t loum_abi_version(void);

/* What every function returns. Loum.Interop turns anything but LOUM_OK into an exception. */
typedef int32_t loum_status;
#define LOUM_OK 0
#define LOUM_BAD_WORLD 1          /* not a live world: freed, or never created */
#define LOUM_DEAD_ENTITY 2        /* the entity was deleted, or never existed */
#define LOUM_UNKNOWN_COMPONENT 3  /* not a component (or pair) of this world */
#define LOUM_WRONG_SIZE 4         /* the size passed isn't the component's size */
#define LOUM_NOT_FOUND 5          /* the entity has no such component */
#define LOUM_BAD_ARGUMENT 6       /* a null pointer, a negative length, a bad flag */
#define LOUM_ALREADY_EXISTS 7     /* a component with this name is already registered */
#define LOUM_TOO_MANY_WORLDS 8    /* every world slot is in use */
#define LOUM_OUT_OF_MEMORY 9
#define LOUM_FAILED 10            /* Flecs refused the operation */
#define LOUM_NOT_A_PREFAB 11      /* a spawn or a base that isn't a prefab */
#define LOUM_NOT_A_QUERY 12       /* not a live query of this world */
#define LOUM_QUERY_BUSY 13        /* the query is already being iterated (a loop inside its own loop) */
#define LOUM_NOT_ITERATING 14     /* the query isn't being iterated: no iter_begin, or iter_end already */
#define LOUM_ITERATING 15         /* not while a query of this world is iterated: after the loop */

#ifdef __cplusplus
}
#endif

#endif
