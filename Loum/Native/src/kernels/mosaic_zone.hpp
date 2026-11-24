// mosaic_zone.hpp: Loum's side of the Mosaic library's zones (decisions 478 and 481, mosaic#3's section 4), in the
// Profile build only: CMakeLists.txt has every source of the library include it first, so the library's
// MOSAIC_ZONE(name), which its own builds leave empty, is Loum's zone (profile.hpp's Zone), Tracy's named zone inside
// the zone of the C# that called it (decisions 369 and 371) while Loum's profiler runs, and nothing else. Not a bare
// ZoneScopedN: Tracy exists only between Loum's start and stop, so one before the start or open at the stop would read
// a profiler that isn't there. Not one of our sources: nothing of ours includes it.

#ifndef LOUM_MOSAIC_ZONE_HPP
#define LOUM_MOSAIC_ZONE_HPP

#include "../profile.hpp"   // IWYU pragma: export
#include "tracy/TracyC.h"   // IWYU pragma: export

// The zone's place, a static as Tracy keeps it: the library's name, a string literal, and the function, file and line,
// as Tracy's own zones give them. Fixed names, as Tracy's: the library opens one zone a function at the most.
// NOLINTNEXTLINE(cppcoreguidelines-macro-usage): the library's hook is a macro, a scope's zone by its name
#define MOSAIC_ZONE(zone_name)                                                                    \
    static constexpr ___tracy_source_location_data loum_mosaic_zone_source{                       \
        .name = zone_name, .function = __func__, .file = __FILE__, .line = __LINE__, .color = 0}; \
    const loum::profile::Zone loum_mosaic_zone {                                                  \
        loum_mosaic_zone_source                                                                   \
    }

#endif   // LOUM_MOSAIC_ZONE_HPP
