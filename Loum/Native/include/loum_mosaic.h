/* loum_mosaic.h: the Mosaic (decisions 426 to 434), the route search over a map cut into pieces of one cost. One
 * handle holds a map's hierarchy for each kind of movement (decision 429): the tiles a kind crosses at one cost,
 * joined step by step, are a region; a region is cut by storage tiles LOUM_MOSAIC_TILE a side into pieces; where two
 * pieces touch, portals, one for each LOUM_MOSAIC_PORTAL tiles of their border; and inside each piece, what going
 * from each portal's side to each other costs. A route is searched over the piece a unit stands in and the portals
 * (decision 427), then walked piece by piece, each leg found inside its piece when the unit asks the way on
 * (decision 431). A route whose start lies in the square of LOUM_MOSAIC_BOX tiles each way round its goal, the box,
 * is also searched leaf by leaf in the box, and that route is the answer where it costs no more than the portals'
 * one (decisions 436 and 447). It works on a copy of the costs, never on a world: nothing here touches Flecs, and a
 * kernel starts no thread. A map that changes is edited (loum_mosaic_edit, decision 432): the tables are rebuilt where the edit
 * reaches, to what a mosaic made anew from the edited costs holds, to the bit (decision 430).
 *
 * Positions cross in milli-tiles, LOUM_MOSAIC_MILLI a tile, two int32: the point (x, y) is on the tile
 * (x / 1000, y / 1000), and the kernel floors it to its leaf. A leaf is the least thing a route steps between: a
 * tile today; in a later step (m5b) each of the 4 by 4 sub-tiles of a tile a footprint touches. Where a leaf is
 * named, loum_mosaic_portals only, it's by a number that already has room for them:
 *   leaf = tile * LOUM_MOSAIC_LEAVES_PER_TILE + sub
 * with tile the tile's place row by row, y * width + x, and sub 0 for a whole tile, or the sub-tile's place row by
 * row within its tile, 0 to 15, once tiles have them. So a whole tile and its first sub-tile never both exist, a
 * leaf's tile is leaf / LOUM_MOSAIC_LEAVES_PER_TILE, and no call changes when the sub-tiles come.
 *
 * Steps and their costs are loum_path.h's: a unit steps to any of a leaf's eight neighbours, never across one
 * nothing crosses nor diagonally past one; a straight step costs its two tiles' costs added, times
 * LOUM_PATH_STRAIGHT, a diagonal its four tiles' costs added, times LOUM_PATH_DIAGONAL. Whole numbers only, every
 * tie broken by position (decision 430): the same map gives the same tables, the same hash and the same routes on
 * every build and machine, whatever was searched before and on whichever of its search states. */

#ifndef LOUM_MOSAIC_H
#define LOUM_MOSAIC_H

#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* The most tiles a map has a side. */
#define LOUM_MOSAIC_MAX_SIDE 32768
/* The most kinds of movement a mosaic holds a hierarchy for. */
#define LOUM_MOSAIC_MAX_KINDS 16
/* The most searches of one mosaic that run at once. */
#define LOUM_MOSAIC_MAX_SEARCHES 64
/* Tiles a side of a storage tile: what cuts a region into pieces. */
#define LOUM_MOSAIC_TILE 64
/* Tiles of two pieces' border a portal stands for. */
#define LOUM_MOSAIC_PORTAL 8
/* Milli-tiles a tile: what positions are counted in. */
#define LOUM_MOSAIC_MILLI 1000
/* What a tile's place is multiplied by in a leaf's number: room for its 4 by 4 sub-tiles. */
#define LOUM_MOSAIC_LEAVES_PER_TILE 16
/* No piece: what loum_mosaic_pieces gives for a tile a kind doesn't cross. */
#define LOUM_MOSAIC_NO_PIECE (-1)
/* Tiles each way round a goal of the box a route is also searched in, leaf by leaf, when its start lies in it: today
 * as many leaves, every leaf a tile. What it is once m5b cuts tiles into sub-tiles is m5b's to say. */
#define LOUM_MOSAIC_BOX 64

/* A mosaic handle. A freed mosaic's handle never matches again (LOUM_BAD_MOSAIC). 0 is no mosaic. */
typedef uint64_t loum_mosaic;

/* A mosaic of a map `width` by `height` tiles (1 to LOUM_MOSAIC_MAX_SIDE each) for `kinds` kinds of movement (1 to
 * LOUM_MOSAIC_MAX_KINDS), from `costs`, `length` of them, `width * height * kinds`: a kind's tiles after another's,
 * each kind's row by row, what crossing the tile costs that kind, 1 to LOUM_PATH_MAX_COST, or 0 for a tile it
 * doesn't cross. `footprints` is what stands on the tiles, a 4 by 4 mask of sub-tiles a tile (decision 429): no step
 * reads them yet, so it must be null, and anything else is LOUM_BAD_ARGUMENT until the sub-tile leaves come (m5b).
 * The costs are copied, and every kind's tables are built here, once. `searches` (1 to LOUM_MOSAIC_MAX_SEARCHES) is
 * how many searches of it run at once (decision 415): each writes a state of its own, sized here to a storage tile
 * and the kind with the most portals, never to the map, so a search allocates nothing. A null pointer, a side,
 * `kinds` or `searches` out of range, or a `length` that isn't `width * height * kinds` is LOUM_BAD_ARGUMENT;
 * LOUM_OUT_OF_MEMORY when the memory can't be had. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_new(int32_t width, int32_t height, int32_t kinds,
                                                    const uint8_t* costs, int64_t length,
                                                    const uint16_t* footprints, int32_t searches, loum_mosaic* out);
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_free(loum_mosaic mosaic);

/* Edits the map (decision 432): the tiles of the rectangle `width` by `height` whose first tile is (`left`, `top`),
 * all of them the map's, are given `costs`, `length` of them, `width * height * kinds`: a kind's rectangle after
 * another's, each row by row, as loum_mosaic_new takes a map's. Every kind's tables are rebuilt inside the call:
 * the storage tiles a cost changes in, those round them whose portals stood on theirs, and what's above the pieces
 * whole. They are then what loum_mosaic_new builds from the edited costs, to the bit: the same hash, the same
 * routes (decision 430). Costs the tiles have already rebuild nothing. `footprints` is the rectangle's, as
 * loum_mosaic_new's: null until the sub-tile leaves come (m5b), anything else LOUM_BAD_ARGUMENT.
 *
 * An edit waits for every search of the mosaic running to end, and none starts until it has: a search asked before
 * it is answered on the map as it was, one asked after on the map as it is. Which of two calls made at once on
 * two threads comes first is the caller's to say, by making them in turn (the sim's thread does, decision 432).
 * What a search state remembered is dropped, and each has room for the nodes the kinds now have.
 *
 * A null pointer, a rectangle that isn't whole on the map, or a `length` that isn't `width * height * kinds` is
 * LOUM_BAD_ARGUMENT, and changes nothing. LOUM_OUT_OF_MEMORY when the memory can't be had: the mosaic is then
 * spoiled, since its tables may be half rebuilt. No route leads anywhere on it, no tile has a piece, it has no
 * portal, its hash and its storage tiles' are 0 and a further edit does nothing; its costs read back as they
 * stand, some kinds' perhaps the edit's and others' not. It can only be freed. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_edit(loum_mosaic mosaic, int32_t left, int32_t top, int32_t width,
                                                     int32_t height, const uint8_t* costs, int64_t length,
                                                     const uint16_t* footprints);

/* What the last loum_mosaic_edit rebuilt of kind `kind`'s tables, for a benchmark and a dev build's eyes: `tiles`
 * is how many storage tiles' tables were worked out again, `tiles_ns` what that took in nanoseconds, and
 * `whole_ns` what's rebuilt whole took, the numbering, the regions' tree and the reach. All 0 before the first
 * edit, and after one that changed no cost. The times are a clock's: nothing of a route or a hash hangs on them,
 * and the sim never reads them. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_rebuilt(loum_mosaic mosaic, int32_t kind, int32_t* tiles,
                                                        int64_t* tiles_ns, int64_t* whole_ns);

/* The way on for a unit of kind `kind` (its place among the mosaic's, from 0) at (`from_x`, `from_y`) going to
 * (`goal_x`, `goal_y`), decision 415's answer: the route's next turns, each a point to walk straight to from the one
 * before, along a row, a column or a diagonal, the first from the centre of the leaf the unit is on. Each is the
 * centre of a leaf, but the last of the whole route, which is the goal's point itself. `turns` takes `capacity` of
 * them at most, two int32 each, x then y, and `count` is how many were written: 0 when no route leads there (a tile
 * the kind doesn't cross at either end too), 1, the goal, when both points are on one leaf. They are the leg inside
 * the piece the unit stands in, found as it's asked, to the side of the portal the route leaves it by, then that
 * portal's far side; then each leg after it and its portal in turn, while the whole of it still fits: so an answer
 * ends on the goal, on a portal's far side, or, when the first leg alone has more turns than fit, on one of them. A
 * route found in the box (decision 447) is its turns from the first, as many as fit, ending on the goal or a turn:
 * each of them is in the same box, so a unit asking again from one is searched the same box and answered no dearer.
 * A pure function of the mosaic, the kind, the two points and `capacity`: a unit that asks again from any turn it
 * was given is answered the same whichever state the search ran on and whatever was searched before. `turns` may be
 * null when `capacity` is 0, and `count` is then 0 whether a route leads there or not: loum_mosaic_reaches says. A point off the map, a `kind` the mosaic hasn't, a negative `capacity` or a null
 * pointer is LOUM_BAD_ARGUMENT.
 *
 * Any thread may call this and loum_mosaic_route at any time: as many searches of one mosaic run at once as it was
 * made for, each on a state of its own, and one more waits for one of them to end, as every one does for an edit
 * under way. A free while some run returns at once: the handle is dead from then, and the memory goes when the
 * last of them ends. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_way_on(loum_mosaic mosaic, int32_t kind, int32_t from_x,
                                                       int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                       int32_t* turns, int32_t capacity, int32_t* count);

/* The whole route loum_mosaic_way_on answers the start of, every leg found, or every turn of the box's route:
 * `count` is how many turns it has, 0
 * when there's none, the goal's point the last; `points` takes the first `capacity` of them, two int32 each, and
 * `count` may be more: a caller that wants them all asks again with that much room. `cost` is what the route costs
 * from the centre of the leaf it starts on to the centre of the one it ends on, in loum_path.h's scale; 0 when
 * there's none. For a debug view and the tests: a walker asks loum_mosaic_way_on. The same errors. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_route(loum_mosaic mosaic, int32_t kind, int32_t from_x,
                                                      int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                      int32_t* points, int32_t capacity, int32_t* count,
                                                      int64_t* cost);

/* The box the route loum_mosaic_route gives was found in (decision 447), for a debug view: its first column and row
 * and its last, in tiles, into `left`, `top`, `right` and `bottom`, when the route is the one found in the box round
 * the goal; 0, 0, -1, -1 when it's the portals' route, or there's none. A search, as loum_mosaic_route's. The same
 * errors, a null pointer among them. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_box(loum_mosaic mosaic, int32_t kind, int32_t from_x, int32_t from_y,
                                                    int32_t goal_x, int32_t goal_y, int32_t* left, int32_t* top,
                                                    int32_t* right, int32_t* bottom);

/* Whether a route leads from (`from_x`, `from_y`) to (`goal_x`, `goal_y`) for kind `kind`: `reaches` is 1 when one
 * does, else 0. No search: two labels compared, each piece's being the set of pieces portals join it to. The same
 * errors. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_reaches(loum_mosaic mosaic, int32_t kind, int32_t from_x,
                                                        int32_t from_y, int32_t goal_x, int32_t goal_y,
                                                        int32_t* reaches);

/* A 64-bit hash of the tables a route of kind `kind` depends on (decision 428): the costs, each tile's piece, the
 * portals and what going between two sides of a piece costs. A fixed function of them, FNV-1a over their bytes in
 * a fixed order, worked out here and never the platform's (decision 430): the same on every build and machine,
 * and after an edit what a mosaic made anew from the edited costs gives. 0 for a spoiled mosaic. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_tables_hash(loum_mosaic mosaic, int32_t kind, uint64_t* out);

/* Each storage tile's own hash for kind `kind`, in tile order, row by row of storage tiles, the tile holding the
 * map's tile (x, y) at (y / LOUM_MOSAIC_TILE) * columns + x / LOUM_MOSAIC_TILE, `columns` how many hold a row of
 * the map: what loum_mosaic_tables_hash mixes, each worked out again here from the tile's tables as they stand,
 * nothing read of what a build or an edit kept. For a check (decision 430): two mosaics of one map differ at the
 * first storage tile whose tables do. `count` is how many storage tiles there are; `hashes` takes the first
 * `capacity` of them, and may be null when `capacity` is 0. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_storage_hashes(loum_mosaic mosaic, int32_t kind, uint64_t* hashes,
                                                               int32_t capacity, int32_t* count);

/* The costs of kind `kind`, row by row, as the mosaic was made from them and edited since: what a check makes a
 * mosaic anew from. `length` is how many `costs` holds, `width * height`: anything else, or a null pointer, is
 * LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_costs(loum_mosaic mosaic, int32_t kind, uint8_t* costs,
                                                      int64_t length);

/* Each tile's piece for kind `kind`, row by row, for a debug view: `pieces` takes the piece's number, pieces
 * numbered from 0 by storage tile, then by their first tile row by row, LOUM_MOSAIC_NO_PIECE for a tile the kind
 * doesn't cross; `costs` takes what the piece's region costs to cross, 0 for such a tile. `length` is how many
 * each holds, `width * height`: anything else, or a null pointer, is LOUM_BAD_ARGUMENT. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_pieces(loum_mosaic mosaic, int32_t kind, int32_t* pieces,
                                                       uint8_t* costs, int64_t length);

/* The portals of kind `kind`, for a debug view: `count` is how many there are; `leaves` takes the first `capacity`
 * of them, two leaves each, the step a route crosses between two pieces, by storage tile then by the lower leaf.
 * `leaves` may be null when `capacity` is 0. */
LOUM_API LOUM_NODISCARD loum_status loum_mosaic_portals(loum_mosaic mosaic, int32_t kind, int64_t* leaves,
                                                        int32_t capacity, int32_t* count);

#ifdef __cplusplus
}
#endif

#endif
