/* loum_profile.h: Tracy, in the Profile build only (decisions 358 and 369 to 373). Zones, frame
 * marks and plots for C#, Flecs' own work traced inside them, and every native allocation and free
 * told to Tracy. Tracy starts at the first of these calls but _stop, listens on localhost only,
 * broadcasts nothing, and collects only while its viewer is connected. In any other build every
 * loum_profile_* is LOUM_UNAVAILABLE. Nothing here touches a world: these are process-wide and any
 * thread may call them; a zone belongs to the thread that began it. */

#ifndef LOUM_PROFILE_H
#define LOUM_PROFILE_H

#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* A zone's or a plot's name, `name_length` bytes of UTF-8 (1 to LOUM_PROFILE_MAX_NAME, no NUL),
 * registered once for the process: `out` is its location, the same for the same name. Tracy keeps
 * a name until the process ends, so at most LOUM_PROFILE_MAX_LOCATIONS are made
 * (LOUM_OUT_OF_MEMORY past them). */
#define LOUM_PROFILE_MAX_NAME 256
#define LOUM_PROFILE_MAX_LOCATIONS 65536
LOUM_API LOUM_NODISCARD loum_status loum_profile_location(const char* name, int32_t name_length, uint64_t* out);

/* Begins a zone at `location` on this thread (LOUM_BAD_ARGUMENT for one never made), nested in
 * the thread's open ones, at most LOUM_PROFILE_MAX_DEPTH deep (LOUM_TOO_DEEP). _end ends the
 * innermost; none open is LOUM_NOT_FOUND. */
#define LOUM_PROFILE_MAX_DEPTH 64
LOUM_API LOUM_NODISCARD loum_status loum_profile_zone_begin(uint64_t location);
LOUM_API LOUM_NODISCARD loum_status loum_profile_zone_end(void);

/* A tick's end: Tracy's frame mark. */
LOUM_API LOUM_NODISCARD loum_status loum_profile_frame(void);

/* `value` on the plot named by `location` (LOUM_BAD_ARGUMENT for one never made). */
LOUM_API LOUM_NODISCARD loum_status loum_profile_plot(uint64_t location, int64_t value);

/* This thread's name in Tracy, `name_length` bytes as for a location. */
LOUM_API LOUM_NODISCARD loum_status loum_profile_thread_name(const char* name, int32_t name_length);

/* Stops Tracy for the rest of the process, while its threads still run: it sends what it holds and
 * answers its viewer's last questions, so with a viewer connected this returns once the viewer has
 * finished. Locations are still made after it; every other loum_profile_* checks its arguments,
 * does nothing and returns LOUM_OK, with no zone looked for. For a process's exit (decision 369),
 * since Windows kills Tracy's threads before a DLL's statics are destroyed. A second call has
 * nothing to stop, and Tracy doesn't start after one that came first. */
LOUM_API LOUM_NODISCARD loum_status loum_profile_stop(void);

#ifdef __cplusplus
}
#endif

#endif
