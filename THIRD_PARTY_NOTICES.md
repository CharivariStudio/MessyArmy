# Third-party notices

What Loum and Messy take from others, each with the notice its licence asks for. This file starts
with the code copied or ported into our own sources, which no submodule or package carries a
licence file for. The libraries a build links or ships (Flecs, Blosc2, zstd, lz4, YamlDotNet, the
.NET runtime, Godot and the rest) are still to be listed here, each from a release build's real
contents: that work is issue #57, to be done before any public build.

## Warthog

The path search of `loum_native`, `Loum/Native/src/kernels/jpsw.cpp` and `jpsw.hpp`, is a port of
the JPSW of the Warthog Pathfinding Library (its `src/jpsw`, by Mark Carlson) and of what it runs
on there. Warthog is by Daniel Harabor and contributors. The top of `jpsw.cpp` says what was taken
and what changed, and carries this notice too.

```
Copyright (c) 2012 Daniel Harabor

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
