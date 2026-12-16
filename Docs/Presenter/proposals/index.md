# Proposals

What's planned but not built yet, shown as you would use it, so you can say what you think before it's built. The code
on these pages doesn't compile yet: it's the API as it's meant to be.

**Give your feedback** on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449), one comment per point,
naming the page: what reads oddly to a Godot developer, what you'd expect instead, what's missing. A point that changes
the design is taken into the plan before that part is built, and the page is updated.

## The Godot layer

The sim as a Godot service, `ISim`, and each unit and building a node, `SimNode2D`. Six short pages, one per task:

1. [Set up the scene](godot-layer/scene.md)
2. [Give each type its look](godot-layer/looks.md)
3. [Units](godot-layer/units.md)
4. [Building sites](godot-layer/buildings.md)
5. [Send orders](godot-layer/send-orders.md)
6. [Show what's selected](godot-layer/selection-panel.md)

Each page moves to the Guide once its part is built and its code compiles. Until then, what works today is the
[Manual](../manual/getting-started.md).
