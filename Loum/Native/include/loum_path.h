/* loum_path.h: the cheapest route on a grid of movement costs (decision 420), the first of the kernels.
 * The search is JPSW, jump point search for weighted grids, ported from Warthog (src/kernels/jpsw.cpp
 * says what was taken and what changed). It works on a grid of its own, a copy of the costs it was made
 * from, never on a world: nothing here touches Flecs, and a kernel starts no thread.
 *
 * A tile is named by its place in the grid, row by row: tile (x, y) is y * width + x, as in the costs
 * a grid is made from. A unit moves to any of a tile's eight neighbours, never across a tile nothing
 * crosses, and never diagonally past one: a diagonal step needs the two tiles beside it crossed too.
 * Costs are whole numbers, so the same grid gives the same route on every build and machine:
 *   - a straight step costs its two tiles' costs added, times LOUM_PATH_STRAIGHT: their average, a
 *     step between two tiles costing 1 being 2 * LOUM_PATH_STRAIGHT;
 *   - a diagonal step costs its four tiles' costs added, the two it joins and the two beside it,
 *     times LOUM_PATH_DIAGONAL: their average times 1.414, for the square root of 2.
 * Among routes costing the same, a search always picks the same one, whatever was searched before. */

#ifndef LOUM_PATH_H
#define LOUM_PATH_H

#include "loum_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* The most tiles a grid has a side. */
#define LOUM_PATH_MAX_SIDE 32768
/* The most a tile costs to cross; 0 is a tile nothing crosses. */
#define LOUM_PATH_MAX_COST 255
/* What a straight step's two costs, added, are multiplied by. */
#define LOUM_PATH_STRAIGHT 1000
/* What a diagonal step's four costs, added, are multiplied by. */
#define LOUM_PATH_DIAGONAL 707
/* No tile: what loum_path_next_waypoint gives when there's no route. */
#define LOUM_PATH_NO_TILE (-1)
/* The most searches of one grid that run at once. */
#define LOUM_PATH_MAX_SEARCHES 64

/* A grid handle. A freed grid's handle never matches again (LOUM_BAD_GRID). 0 is no grid. */
typedef uint64_t loum_path_grid;

/* A grid `width` by `height` tiles (1 to LOUM_PATH_MAX_SIDE each), from `costs`, `length` of them, one a
 * tile, row by row: what crossing the tile costs, 1 to LOUM_PATH_MAX_COST, or 0 for a tile nothing
 * crosses. The costs are copied, and everything a search reads of the grid is worked out here, once: how
 * far a jump goes from each tile, and where a route can go on from each. So the grid never changes: a map
 * that changes makes another. `searches` (1 to LOUM_PATH_MAX_SEARCHES) is how many searches of it run at
 * once (decision 415): each writes a state of its own, sized here. Its memory is all reserved here, about
 * 30 bytes a tile and 60 more a tile for each of its searches: a search allocates nothing. Making it takes
 * more for a moment, up to about 60 bytes a tile where the costs change at every tile: each different
 * neighbourhood of nine costs is kept until the grid is made. A null pointer, a side or `searches` out of
 * range or a `length` that isn't `width * height` is LOUM_BAD_ARGUMENT; LOUM_OUT_OF_MEMORY when the memory
 * can't be had. */
LOUM_API LOUM_NODISCARD loum_status loum_path_grid_new(int32_t width, int32_t height, const uint8_t* costs,
                                                       int64_t length, int32_t searches, loum_path_grid* out);
LOUM_API LOUM_NODISCARD loum_status loum_path_grid_free(loum_path_grid grid);

/* The cheapest route from tile `from` to tile `goal`: `count` is how many tiles it's given as, both ends
 * among them, 0 when there's no route (a tile nothing crosses at either end too), 1 when `from` is `goal`;
 * `cost` is what the route costs, 0 when there's none. The route is given by its jump points, the tiles
 * the search stopped at, and where it turns between two of them: each tile is a straight walk from the
 * one before, along a row, a column or a diagonal, and two legs may run on in one line. `tiles` takes the
 * first `capacity` of them, in order, and `count` may be more: a caller that wants them all asks again
 * with that much room. `tiles` may be null when `capacity` is 0. A tile off the grid, a negative
 * `capacity` or a null pointer is LOUM_BAD_ARGUMENT.
 *
 * Any thread may call this, and loum_path_next_waypoint, at any time: as many searches of one grid run
 * at once as it was made for, each on a state of its own, and one more waits for one of them to end. What
 * a search gives never depends on the state it ran on, nor on what else was searching. A free while some
 * run returns at once: the handle is dead from then, and the memory goes when the last of them ends. */
LOUM_API LOUM_NODISCARD loum_status loum_path_route(loum_path_grid grid, int32_t from, int32_t goal,
                                                    int32_t* tiles, int32_t capacity, int32_t* count,
                                                    int64_t* cost);

/* Where a unit on tile `from` walks straight to next on the cheapest route to tile `goal` (decision
 * 416): the second tile loum_path_route gives, `goal` itself on the last leg or when it's already there,
 * LOUM_PATH_NO_TILE when there's no route. A pure function of the grid and the two tiles: a unit that
 * asks again where it arrives walks a route that costs what the first one did. */
LOUM_API LOUM_NODISCARD loum_status loum_path_next_waypoint(loum_path_grid grid, int32_t from, int32_t goal,
                                                            int32_t* next);

#ifdef __cplusplus
}
#endif

#endif
