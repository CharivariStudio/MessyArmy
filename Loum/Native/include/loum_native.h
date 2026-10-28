/* loum_native.h: what every header of loum_native shares, the export macro and the library's ABI
 * version. Each header (loum_ecs.h, later one per kernel family) includes it. Flat C functions,
 * opaque handles and plain types only; no callback ever goes from native code into C#. */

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

#ifdef __cplusplus
extern "C" {
#endif

/* One version for the whole library, bumped on every change to any of its headers, and checked
 * by Loum.Interop when it first loads the library. */
#define LOUM_ABI_VERSION 1
LOUM_API int32_t loum_abi_version(void);

#ifdef __cplusplus
}
#endif

#endif
