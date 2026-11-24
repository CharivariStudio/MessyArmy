/* loum_mosaic.h: the Mosaic (decisions 426 to 434), the route search over a map cut into pieces of one cost, answered
 * by the Mosaic library (decision 478, extern/mosaic, a pinned submodule; src/kernels/mosaic.cpp wraps it). One handle
 * holds a map's hierarchy for each route kind, a kind for short (decision 429): a body (decision 474), its kind of
 * movement and its radius. The tiles a kind crosses at one cost, joined step by step, are a region; a region is cut by
 * storage tiles LOUM_MOSAIC_TILE a side into pieces; where two pieces touch, portals, one for each LOUM_MOSAIC_PORTAL
 * tiles of their border; and inside each piece, what going from each portal's side to each other costs. A route is
 * searched over the piece a unit stands in and the portals (decision 427), then walked piece by piece, each leg found
 * inside its piece when the unit asks the way on (decision 431). A route whose start lies in the square of
 * LOUM_MOSAIC_BOX tiles each way round its goal, the box, is also searched leaf by leaf in the box, and that route is
 * the answer where it costs no more than the portals' one (decisions 436 and 447). It works on a copy of the costs,
 * never on a world: nothing here touches Flecs, and the library starts no thread. A map that changes is edited
 * (loum_mosaic_edit, decision 432): the tables are rebuilt where the edit reaches, to what a mosaic made anew from the
 * edited costs holds, to the bit (decision 430).
 *
 * Positions cross in milli-tiles, LOUM_MOSAIC_MILLI a tile, two int32: the point (x, y) is on the tile (x / 1000, y /
 * 1000), and the kernel floors it to its leaf. A leaf is the least thing a route steps between (m5b, decisions 445 and
 * 453 to 465): a whole tile where no footprint stands, and where one does, each of the tile's `sub_tiles` by
 * `sub_tiles` sub-tiles, those the footprint blocks holes no route crosses. A tile is cut so where its mask has a bit
 * or a shape covers its centre (decision 465); and a leaf, whole or not, whose centre, floored to the milli-tile, lies
 * within a kind's radius of a shape is closed to that kind (decision 462), so no open leaf's centre is inside a grown
 * shape. A tile a kind can't cross, and the map's edge, are grown by its radius too (decision 474): a leaf whose centre
 * is nearer than the radius to one is closed, touching allowed, so a kind of radius half a tile still crosses a
 * corridor one tile wide. Where a leaf is named, loum_mosaic_portals only, it's by
 *   leaf = tile * LOUM_MOSAIC_LEAVES_PER_TILE + sub
 * with tile the tile's place row by row, y * width + x, and sub 0 for a whole tile, or the sub-tile's place row by row
 * within its tile, sub_tiles * sy + sx (the bit of its tile's mask), 0 to 63. So a whole tile and its first sub-tile
 * never both exist, and a leaf's tile is leaf / LOUM_MOSAIC_LEAVES_PER_TILE.
 *
 * Steps and their costs are loum_path.h's, from leaf to leaf: a unit steps to any leaf sharing an edge with its own, or
 * a corner alone, never onto one nothing crosses nor diagonally past one (no corner is cut). Between two whole tiles a
 * straight step costs its two tiles' costs added, times LOUM_PATH_STRAIGHT, a diagonal its four tiles' costs added,
 * times LOUM_PATH_DIAGONAL; between leaves of other sides the segment from centre to centre is priced by its octile
 * length, each leaf's part at its own cost, a diagonal's with the two leaves beside the corner as between tiles,
 * rounded up (decision 458). A step whose segment touches a map object's shape, grown by the kind's radius, is none
 * (decision 454), and so is one that comes nearer than the radius to a tile the kind can't cross or the map's edge
 * (decision 474), the segment tested between the two centres floored to the milli-tile, as a walker stands on them
 * (decision 461): so each leg of a route, a run of steps one way between its turns, is as clear as its steps. The
 * kernel holds the objects' shapes, by kind, and where each stands. Whole numbers only, every tie broken by position
 * (decision 430): the same map gives the same tables, the same hash and the same routes on every build and machine,
 * whatever was searched before and on whichever of its search states. */

#ifndef LOUM_MOSAIC_H
#define LOUM_MOSAIC_H

#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* The most tiles a map has a side. */
#define LOUM_MOSAIC_MAX_SIDE 32768
/* The most kinds of movement a mosaic holds costs for. */
#define LOUM_MOSAIC_MAX_MOVEMENTS 16
/* The most route kinds a mosaic holds a hierarchy for. */
#define LOUM_MOSAIC_MAX_KINDS 16
/* The most searches of one mosaic that run at once. */
#define LOUM_MOSAIC_MAX_SEARCHES 64
/* Tiles a side of a storage tile: what cuts a region into pieces. */
#define LOUM_MOSAIC_TILE 64
/* Tiles of two pieces' border a portal stands for. */
#define LOUM_MOSAIC_PORTAL 8
/* Milli-tiles a tile: what positions are counted in. */
#define LOUM_MOSAIC_MILLI 1000
/* What a tile's place is multiplied by in a leaf's number: room for its 8 by 8 sub-tiles at the most. */
#define LOUM_MOSAIC_LEAVES_PER_TILE 64
/* The most a route kind grows the map objects' shapes by, its radius, in milli-tiles (decisions 429 and 454). */
#define LOUM_MOSAIC_MAX_RADIUS 1000
/* The farthest a shape's vertex lies from its object's point, in half milli-tiles either way: Loum.Values'
 * Footprints.MaxReach, doubled. */
#define LOUM_MOSAIC_MAX_REACH 2000000
/* What a map object kind's shapes span each way, in half milli-tiles, less than: 15 tiles (decision 446). */
#define LOUM_MOSAIC_MAX_SPAN 30000
/* No piece: what loum_mosaic_pieces gives for a tile a kind doesn't cross. */
#define LOUM_MOSAIC_NO_PIECE (-1)
/* Tiles each way round a goal of the box a route is also searched in, leaf by leaf, when its start lies in it: in tiles
 * whatever the leaves, a sub-tiled tile's leaves all in it (decision 456). */
#define LOUM_MOSAIC_BOX 64

/* A mosaic handle. A freed mosaic's handle never matches again (LOUM_BAD_MOSAIC). 0 is no mosaic. */
typedef uint64_t loum_mosaic;

/* A mosaic of a map `width` by `height` tiles (1 to LOUM_MOSAIC_MAX_SIDE each) for `movements` kinds of movement (1 to
 * LOUM_MOSAIC_MAX_MOVEMENTS), from `costs`, `length` of them, `width * height * movements`: a kind of movement's tiles
 * after another's, each row by row, what crossing the tile costs it, 1 to LOUM_PATH_MAX_COST, or 0 for a tile it
 * doesn't cross. Its `kinds` route kinds (1 to LOUM_MOSAIC_MAX_KINDS), a route kind named by its place, from 0: each
 * one's kind of movement's place in `kind_movements` and its radius in `radii`, `kinds` of each. The route kinds of one
 * kind of movement share its costs. A radius is what the kind grows the shapes by, 0 to LOUM_MOSAIC_MAX_RADIUS
 * milli-tiles (decision 429's hook, a unit's body's radius, decision 474), and with them the tiles the kind can't cross
 * and the map's edge, which a body may touch but never come nearer to.
 *
 * What stands on the map (m5b, decisions 445 and 457): `sub_tiles`, a tile's sub-tiles a side where a footprint stands,
 * 2, 4, 5 or 8; `masks`, `masks_length` of them, `width * height`, each tile's row by row, the bit `sub_tiles * sy +
 * sx` set where a footprint blocks that sub-tile, 0 where none stands; or none at all, a length of 0, for a map no
 * footprint touches. `shapes`, `shapes_length` of them, are the shapes of `object_kinds` kinds of map object, one kind
 * after another: a kind's count of shapes, then each shape's count of rings, then each ring's count of vertices, at
 * least 3, then its vertices, x then y, in half milli-tiles from the object's point, within LOUM_MOSAIC_MAX_REACH, a
 * kind's spanning less than LOUM_MOSAIC_MAX_SPAN each way; a shape covers a point inside an odd number of its rings or
 * on one of their edges, and a kind's shapes are joined, as Loum.Values' Shapes.Covering holds them (decision 439).
 * `objects`, `objects_length` of them, three a placed object: its point, x then y in milli-tiles, on the map, and its
 * kind's place among the `object_kinds`. A pointer may be null where its length is 0. The masks are the caller's to
 * make from the shapes (Loum.Values' Footprints.Of), and the kernel holds a sub-tile a hole by its mask. Two things a
 * mask can't say it works out from the shapes itself, at every edit too: a tile whose centre a shape covers, touching
 * counting, is cut, its mask 0 where no sub-tile's centre is covered, every sub-tile then open (decision 465, at 2, 4
 * and 8 a side); and a leaf whose centre, floored to the milli-tile, lies within a kind's radius of a shape, or nearer
 * than it to a tile the kind can't cross or the map's edge, is closed to that kind (decisions 462 and 474).
 *
 * Everything is copied, and every kind's tables are built here, once. `searches` (1 to LOUM_MOSAIC_MAX_SEARCHES) is how
 * many searches of it run at once (decision 415): each writes a state of its own, sized here to the most leaves a
 * storage tile or a box of this map holds and to the kind with the most portals, never to the map, so a search
 * allocates nothing (decision 456). A null pointer where a length isn't 0, or `kind_movements` or `radii` null; a side,
 * `movements`, `kinds`, `sub_tiles` or `searches` out of range; a length that isn't what's said; a `kind_movements`
 * that isn't one of the `movements`; a mask with a bit past `sub_tiles` squared; or shapes, objects or radii not as
 * said are LOUM_BAD_ARGUMENT. LOUM_OUT_OF_MEMORY when the memory can't be had. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_new(int32_t width, int32_t height, int32_t movements,
                                                    const uint8_t* costs, int64_t length, int32_t kinds,
                                                    const int32_t* kind_movements, const int32_t* radii,
                                                    int32_t sub_tiles, const uint64_t* masks, int64_t masks_length,
                                                    int32_t object_kinds, const int32_t* shapes, int64_t shapes_length,
                                                    const int32_t* objects, int64_t objects_length, int32_t searches,
                                                    loum_mosaic* out);
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_free(loum_mosaic mosaic);

/* Edits the map (decision 432): the tiles of the rectangle `width` by `height` whose first tile is (`left`, `top`), all
 * of them the map's, are given `costs`, `length` of them, `width * height * movements`: a kind of movement's rectangle
 * after another's, each row by row, as loum_mosaic_new takes a map's; and `masks`, `masks_length` of them, `width *
 * height`, the rectangle's row by row, or a length of 0 for none of its tiles masked; and the placed objects whose
 * point lies in the rectangle are `objects`, `objects_length` of them, three each as loum_mosaic_new takes them, each
 * of them in the rectangle, those there before gone (decision 457). The rectangle covers every tile whose mask changes:
 * the caller's to see to, the masks being its own. Every kind's tables are rebuilt inside the call: the storage tiles a
 * cost or a leaf changes in or a shape reaches, for a kind with a radius those a tile or two round a tile it now
 * crosses or no longer does (decision 474), those round them whose portals stood on theirs, and what's above the pieces
 * whole. They are then what loum_mosaic_new builds from the edited map, to the bit: the same hash, the same routes
 * (decision 430). Costs, masks and objects the map has already rebuild nothing.
 *
 * An edit waits for every search of the mosaic running to end, and none starts until it has: a search asked before it
 * is answered on the map as it was, one asked after on the map as it is. Which of two calls made at once on two threads
 * comes first is the caller's to say, by making them in turn (the sim's thread does, decision 432). What a search state
 * remembered is dropped, and each has room for the nodes the kinds now have.
 *
 * A null pointer where a length isn't 0, a rectangle that isn't whole on the map, a length that isn't what's said, a
 * mask or an object not as loum_mosaic_new takes them, or an object whose point is outside the rectangle is
 * LOUM_BAD_ARGUMENT, and changes nothing. LOUM_OUT_OF_MEMORY when the memory can't be had. Run out of before the
 * library put the edit's inputs in place, it changed nothing. After, it spoils the mosaic (mosaic#3's Q-B), since its
 * tables may be half rebuilt: from then on, whatever reads its tables, a search, a reach, a line, a hash, the pieces,
 * the portals or what an edit rebuilt, and a further edit, each once its handle and arguments are checked, is
 * LOUM_OUT_OF_MEMORY, while its costs, masks and objects still read back as that edit gave them, every one of them, so
 * a mosaic can be made anew from them. It can only be freed. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_edit(loum_mosaic mosaic, int32_t left, int32_t top, int32_t width,
                                                     int32_t height, const uint8_t* costs, int64_t length,
                                                     const uint64_t* masks, int64_t masks_length,
                                                     const int32_t* objects, int64_t objects_length);

/* What the last loum_mosaic_edit rebuilt of kind `kind`'s tables, for a benchmark and a dev build's eyes, read from the
 * library's own count (mosaic#3's Q-A): `tiles` is how many storage tiles' tables were worked out again, `tiles_ns`
 * what that took in nanoseconds, and `whole_ns` what's rebuilt whole took, the numbering, the regions' tree and the
 * reach. All 0 before the first edit, and after one that changed nothing of the kind's: no cost of its kind of
 * movement, no mask and no object. The times are a clock's: nothing of a route or a hash hangs on them, and the sim
 * never reads them. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_rebuilt(loum_mosaic mosaic, int32_t kind, int32_t* tiles,
                                                        int64_t* tiles_ns, int64_t* whole_ns);

/* The way on for a unit of kind `kind` (its place among the mosaic's, from 0) at (`from_x`, `from_y`) going to
 * (`goal_x`, `goal_y`), decision 415's answer: the route's next turns, each a point to walk straight to from the one
 * before, the first from the centre of the leaf the unit is on: between whole tiles along a row, a column or a
 * diagonal, and where leaves of two sides meet, from one's centre to the other's (m5b). Each is the centre of a leaf,
 * floored to the milli-tile (a sub-tile's of 125 milli-tiles is 62.5 into it), but the last of the whole route, which
 * is the goal's point itself. `turns` takes `capacity` of them at most, two int32 each, x then y, and `count` is how
 * many were written: 0 when no route leads there (a tile the kind doesn't cross at either end too), 1, the goal, when
 * both points are on one leaf. They are the leg inside the piece the unit stands in, found as it's asked, to the side
 * of the portal the route leaves it by, then that portal's far side; then each leg after it and its portal in turn,
 * while the whole of it still fits: so an answer ends on the goal, on a portal's far side, or, when the first leg alone
 * has more turns than fit, on one of them. A route found in the box (decision 447) is its turns from the first, as many
 * as fit, ending on the goal or a turn: each of them is in the same box, so a unit asking again from one is searched
 * the same box and answered no dearer. A pure function of the mosaic, the kind, the two points and `capacity`: a unit
 * that asks again from any turn it was given is answered the same whichever state the search ran on and whatever was
 * searched before. `turns` may be null when `capacity` is 0, and `count` is then 0 whether a route leads there or not:
 * loum_mosaic_reaches says. A point off the map, a `kind` the mosaic hasn't, a negative `capacity` or a null pointer is
 * LOUM_BAD_ARGUMENT.
 *
 * Any thread may call this and loum_mosaic_route at any time: as many searches of one mosaic run at once as it was made
 * for, each on a state of its own, and one more waits for one of them to end, as every one does for an edit under way.
 * A free while some run returns at once: the handle is dead from then, and the memory goes when the last of them
 * ends. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_way_on(loum_mosaic mosaic, int32_t kind, int32_t from_x,
                                                       int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                       int32_t* turns, int32_t capacity, int32_t* count);

/* The whole route loum_mosaic_way_on answers the start of, every leg found, or every turn of the box's route: `count`
 * is how many turns it has, 0 when there's none, the goal's point the last; `points` takes the first `capacity` of
 * them, two int32 each, and `count` may be more: a caller that wants them all asks again with that much room. `cost` is
 * what the route costs from the centre of the leaf it starts on to the centre of the one it ends on, in loum_path.h's
 * scale; 0 when there's none. For a debug view and the tests: a walker asks loum_mosaic_way_on. The same errors. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_route(loum_mosaic mosaic, int32_t kind, int32_t from_x,
                                                      int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                      int32_t* points, int32_t capacity, int32_t* count,
                                                      int64_t* cost);

/* The box the route loum_mosaic_route gives was found in (decision 447), for a debug view: its first column and row and
 * its last, in tiles, into `left`, `top`, `right` and `bottom`, when the route is the one found in the box round the
 * goal; 0, 0, -1, -1 when it's the portals' route, or there's none. A search, as loum_mosaic_route's. The same errors,
 * a null pointer among them. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_box(loum_mosaic mosaic, int32_t kind, int32_t from_x, int32_t from_y,
                                                    int32_t goal_x, int32_t goal_y, int32_t* left, int32_t* top,
                                                    int32_t* right, int32_t* bottom);

/* Whether a route leads from (`from_x`, `from_y`) to (`goal_x`, `goal_y`) for kind `kind`: `reaches` is 1 when one
 * does, else 0. No search: two labels compared, each piece's being the set of pieces portals join it to. The same
 * errors. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_reaches(loum_mosaic mosaic, int32_t kind, int32_t from_x,
                                                        int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                        int32_t* reaches);

/* Whether a unit of kind `kind` walks the straight line from (`from_x`, `from_y`) to (`to_x`, `to_y`) clear (decision
 * 459): `clear` is 1 when every leaf the line passes through, its ends' among them, is one the kind crosses, and the
 * line, its ends included, stays clear of every map object's shape grown by the kind's radius, touching counting as a
 * cut (decision 454), and comes no nearer than the radius to a tile the kind can't cross or the map's edge, touching
 * allowed (decision 474), else 0. A line through the corner where four leaves meet passes through all four. A line of
 * one point is clear where its leaf is crossed, no grown shape covers the point, and it's no nearer than the radius to
 * a tile the kind can't cross or the map's edge. A line of two points that starts nearer than the radius to such a
 * tile, or within it of a shape's edge, off them, and moves no nearer to it from there is clear of that one, tested
 * against every other, tile by tile and edge by edge, the map's edge as the tiles past it one by one, never their union
 * (decision 474's way out, PR #198's review: a walker's points are rounded off the lines it walks, a few milli-tiles
 * inside its radius at most, and from each a line moving away from what it stands too near is open; one along a wall of
 * several tiles meets the next at the radius as any line does); a kind's steps keep the same rule, though none starts
 * so near. What a walker pulling its route straight asks of each line: the effort along it is the caller's to add up,
 * an open sub-tile costing its tile's terrain. The same errors as loum_mosaic_reaches. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_clear(loum_mosaic mosaic, int32_t kind, int32_t from_x, int32_t from_y,
                                                      int32_t to_x, int32_t to_y, int32_t* clear);

/* A 64-bit hash of the tables a route of kind `kind` depends on (decision 428): the costs, each tile's piece, the
 * portals and what going between two sides of a piece costs. A fixed function of them, FNV-1a over their bytes in a
 * fixed order, worked out here and never the platform's (decision 430): the same on every build and machine, and after
 * an edit what a mosaic made anew from the edited costs gives. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_tables_hash(loum_mosaic mosaic, int32_t kind, uint64_t* out);

/* Each storage tile's own hash for kind `kind`, in tile order, row by row of storage tiles, the tile holding the map's
 * tile (x, y) at (y / LOUM_MOSAIC_TILE) * columns + x / LOUM_MOSAIC_TILE, `columns` how many hold a row of the map:
 * what loum_mosaic_tables_hash mixes, each worked out again here from the tile's tables as they stand, nothing read of
 * what a build or an edit kept. For a check (decision 430): two mosaics of one map differ at the first storage tile
 * whose tables do. `count` is how many storage tiles there are; `hashes` takes the first `capacity` of them, and may be
 * null when `capacity` is 0. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_storage_hashes(loum_mosaic mosaic, int32_t kind, uint64_t* hashes,
                                                               int32_t capacity, int32_t* count);

/* The costs of the kind of movement at place `movement`, row by row, as the mosaic was made from them and edited since:
 * what a check makes a mosaic anew from. `length` is how many `costs` holds, `width * height`. A `movement` the mosaic
 * hasn't, another length or a null pointer is LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_costs(loum_mosaic mosaic, int32_t movement, uint8_t* costs,
                                                      int64_t length);

/* What stands on the map as the mosaic holds it, made with it and edited since (m5b): what a check makes a mosaic anew
 * from, with loum_mosaic_costs (decision 430). `masks` takes each tile's mask, row by row, as loum_mosaic_new takes
 * them; `length` is how many it holds, `width * height`: anything else, or a null pointer, is LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_masks(loum_mosaic mosaic, uint64_t* masks, int64_t length);

/* The placed objects the mosaic holds, in the order it holds them, three numbers each as loum_mosaic_new takes them:
 * `count` is how many objects there are, and `objects` takes the first `capacity` of them, three numbers each; it may
 * be null when `capacity` is 0. A negative `capacity` or a null pointer is LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_objects(loum_mosaic mosaic, int32_t* objects, int32_t capacity,
                                                        int32_t* count);

/* Each tile's piece for kind `kind`, row by row, for a debug view: `pieces` takes the piece's number, pieces numbered
 * from 0 by storage tile, then by their first leaf, LOUM_MOSAIC_NO_PIECE for a tile the kind doesn't cross; `costs`
 * takes what the piece's region costs to cross, 0 for such a tile. A sub-tiled tile's are its first crossed sub-tile's;
 * loum_mosaic_leaf_pieces gives each sub-tile's. `length` is how many each holds, `width * height`: anything else, or a
 * null pointer, is LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_pieces(loum_mosaic mosaic, int32_t kind, int32_t* pieces,
                                                       uint8_t* costs, int64_t length);

/* The pieces of the leaves of tile (`x`, `y`) for kind `kind`, for a debug view (m5b): `count` is how many leaves the
 * tile is, 1 for a whole tile or `sub_tiles` squared; `pieces` and `costs` take, as loum_mosaic_pieces gives them, each
 * of its leaves' by the leaf's place in the tile, the first `capacity` of them. `pieces` and `costs` may be null when
 * `capacity` is 0. A tile off the map, a `kind` the mosaic hasn't, a negative `capacity` or a null pointer is
 * LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_leaf_pieces(loum_mosaic mosaic, int32_t kind, int32_t x, int32_t y,
                                                            int32_t* pieces, uint8_t* costs, int32_t capacity,
                                                            int32_t* count);

/* The portals of kind `kind`, for a debug view: `count` is how many there are; `leaves` takes the first `capacity` of
 * them, two leaves each, the step a route crosses between two pieces, by storage tile then by the lower leaf. `leaves`
 * may be null when `capacity` is 0. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_portals(loum_mosaic mosaic, int32_t kind, int64_t* leaves,
                                                        int32_t capacity, int32_t* count);

#ifdef __cplusplus
}
#endif

#endif
