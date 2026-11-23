/* loum_mosaic2.h: the Mosaic library (decision 478, extern/mosaic, a pinned submodule), its routes behind Loum's C
 * ABI, beside today's kernel while both run (#228, `--search mosaic2`). The library is today's kernel ported and held
 * to it bit for bit (mosaic#3): the same tables, the same hashes, the same answers to every call, before and after
 * every edit. So every call here is loum_mosaic.h's, its arguments, its answers and its errors, under the prefix
 * loum_mosaic2_, and everything loum_mosaic.h says of the map, the leaves, the steps, the box, the searches running
 * at once and an edit's turn holds of it, with the constants it names (LOUM_MOSAIC_*), but for three things:
 *
 * - A map is made from each kind of movement's costs once, not from each route kind's: a route kind, what the map
 *   holds a set of tables for (decision 429), is a body (decision 474), its kind of movement's place and its radius,
 *   and the route kinds of one kind of movement share its costs. An edit gives each kind of movement's rectangle, and
 *   a mosaic's costs are read back by kind of movement.
 * - An edit that can't have its memory is LOUM_OUT_OF_MEMORY. Run out of before the library put its inputs in place,
 *   it changed nothing. After, it spoils the mosaic (mosaic#3's Q-B): from then on, whatever reads its tables, a
 *   search, a reach, a line, a hash, the pieces, the portals or what an edit rebuilt, and a further edit, is
 *   LOUM_OUT_OF_MEMORY, while its costs, masks and objects still read back as that edit gave them, every one of them,
 *   so a mosaic can be made anew from them. It can only be freed.
 * - What an edit rebuilt is read from the library's own count of each route kind's tables (mosaic#3's Q-A).
 *
 * Once its checksums are today's everywhere, the library takes loum_mosaic.h's names and the old kernel goes (the
 * switch, decision 478). */

#ifndef LOUM_MOSAIC2_H
#define LOUM_MOSAIC2_H

#include "loum_mosaic.h"
#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* The most kinds of movement a mosaic holds costs for. */
#define LOUM_MOSAIC2_MAX_MOVEMENTS 16

/* A mosaic handle: never 0, and a freed mosaic's never matches again (LOUM_BAD_MOSAIC). */
typedef uint64_t loum_mosaic2;

/* A mosaic of a map `width` by `height` tiles (1 to LOUM_MOSAIC_MAX_SIDE each) for `movements` kinds of movement (1 to
 * LOUM_MOSAIC2_MAX_MOVEMENTS), from `costs`, `length` of them, `width * height * movements`: a kind of movement's tiles
 * after another's, each row by row, what crossing the tile costs it, 1 to LOUM_PATH_MAX_COST, or 0 for a tile it
 * doesn't cross. Its `kinds` route kinds (1 to LOUM_MOSAIC_MAX_KINDS), a route kind named by its place, from 0: each
 * one's kind of movement's place in `kind_movements` and its radius, 0 to LOUM_MOSAIC_MAX_RADIUS milli-tiles, in
 * `radii`, `kinds` of each. `sub_tiles`, `masks`, `object_kinds`, `shapes` and `objects` are loum_mosaic_new's, and so
 * is `searches`. A `kind_movements` that isn't one of the `movements`, and all loum_mosaic_new refuses, is
 * LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_new(int32_t width, int32_t height, int32_t movements,
                                                     const uint8_t* costs, int64_t length, int32_t kinds,
                                                     const int32_t* kind_movements, const int32_t* radii,
                                                     int32_t sub_tiles, const uint64_t* masks, int64_t masks_length,
                                                     int32_t object_kinds, const int32_t* shapes,
                                                     int64_t shapes_length, const int32_t* objects,
                                                     int64_t objects_length, int32_t searches, loum_mosaic2* out);
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_free(loum_mosaic2 mosaic);

/* loum_mosaic_edit, with `costs`, `length` of them, `width * height * movements`: a kind of movement's rectangle after
 * another's, each row by row. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_edit(loum_mosaic2 mosaic, int32_t left, int32_t top, int32_t width,
                                                      int32_t height, const uint8_t* costs, int64_t length,
                                                      const uint64_t* masks, int64_t masks_length,
                                                      const int32_t* objects, int64_t objects_length);

/* loum_mosaic_rebuilt: what the last edit rebuilt of route kind `kind`'s tables. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_rebuilt(loum_mosaic2 mosaic, int32_t kind, int32_t* tiles,
                                                         int64_t* tiles_ns, int64_t* whole_ns);

/* loum_mosaic_way_on, for route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_way_on(loum_mosaic2 mosaic, int32_t kind, int32_t from_x,
                                                        int32_t from_y, int32_t goal_x, int32_t goal_y, int32_t* turns,
                                                        int32_t capacity, int32_t* count);

/* loum_mosaic_route, for route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_route(loum_mosaic2 mosaic, int32_t kind, int32_t from_x,
                                                       int32_t from_y, int32_t goal_x, int32_t goal_y, int32_t* points,
                                                       int32_t capacity, int32_t* count, int64_t* cost);

/* loum_mosaic_box, for route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_box(loum_mosaic2 mosaic, int32_t kind, int32_t from_x,
                                                     int32_t from_y, int32_t goal_x, int32_t goal_y, int32_t* left,
                                                     int32_t* top, int32_t* right, int32_t* bottom);

/* loum_mosaic_reaches, for route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_reaches(loum_mosaic2 mosaic, int32_t kind, int32_t from_x,
                                                         int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                         int32_t* reaches);

/* loum_mosaic_clear, for route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_clear(loum_mosaic2 mosaic, int32_t kind, int32_t from_x,
                                                       int32_t from_y, int32_t to_x, int32_t to_y, int32_t* clear);

/* loum_mosaic_tables_hash, of route kind `kind`'s tables. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_tables_hash(loum_mosaic2 mosaic, int32_t kind, uint64_t* out);

/* loum_mosaic_storage_hashes, of route kind `kind`'s tables. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_storage_hashes(loum_mosaic2 mosaic, int32_t kind, uint64_t* hashes,
                                                                int32_t capacity, int32_t* count);

/* The costs of the kind of movement at place `movement`, row by row, as the mosaic was made from them and edited
 * since: `length` is how many `costs` holds, `width * height`. A `movement` the mosaic hasn't, another length or a
 * null pointer is LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_costs(loum_mosaic2 mosaic, int32_t movement, uint8_t* costs,
                                                       int64_t length);

/* loum_mosaic_masks. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_masks(loum_mosaic2 mosaic, uint64_t* masks, int64_t length);

/* loum_mosaic_objects. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_objects(loum_mosaic2 mosaic, int32_t* objects, int32_t capacity,
                                                         int32_t* count);

/* loum_mosaic_pieces, of route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_pieces(loum_mosaic2 mosaic, int32_t kind, int32_t* pieces,
                                                        uint8_t* costs, int64_t length);

/* loum_mosaic_leaf_pieces, of route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_leaf_pieces(loum_mosaic2 mosaic, int32_t kind, int32_t x, int32_t y,
                                                             int32_t* pieces, uint8_t* costs, int32_t capacity,
                                                             int32_t* count);

/* loum_mosaic_portals, of route kind `kind`. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic2_portals(loum_mosaic2 mosaic, int32_t kind, int64_t* leaves,
                                                         int32_t capacity, int32_t* count);

#ifdef __cplusplus
}
#endif

#endif
