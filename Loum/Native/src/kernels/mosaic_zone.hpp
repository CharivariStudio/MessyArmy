// mosaic_zone.hpp: Loum's side of the Mosaic library's zones (decision 478, mosaic#3's section 4), in the Profile build
// only: CMakeLists.txt has every source of the library include it first, so the library's MOSAIC_ZONE(name), which its
// own builds leave empty, is Tracy's named zone, inside the zone of the C# that called it (decisions 369 and 371). Not
// one of our sources: nothing of ours includes it.

#ifndef LOUM_MOSAIC_ZONE_HPP
#define LOUM_MOSAIC_ZONE_HPP

#include "tracy/Tracy.hpp"   // IWYU pragma: export

// NOLINTNEXTLINE(cppcoreguidelines-macro-usage): the library's hook is a macro, a scope's zone by its name
#define MOSAIC_ZONE(name) ZoneScopedN(name)

#endif   // LOUM_MOSAIC_ZONE_HPP
