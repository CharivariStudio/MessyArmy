# Third-party notices

What Loum and Messy ship that others wrote, each with the notice its licence asks for: one entry a
dependency, its copyright lines and its whole licence text, copied from the dependency's own file at
the version shipped (each entry names that file). This is an engineering inventory, not legal
advice. If there's ever a doubt about a licence, it goes to someone qualified.

**How it's kept.** Each entry of a package, a native submodule or the .NET runtime has a line
`Checked: <kind> <name> <version>`. Every Release build of the game (`Messy.csproj`, its export
included) and of the designers' tool (`Messy/Cli`) compares what it really ships with those lines
(`Loum/Tools/Notices`): the packages whose files it copies to its output, the submodules under
`Loum/Native/extern` the release preset compiles into `loum_native` (at the commit checked out) and
the .NET runtime a self-contained publish bundles. A dependency with no entry, or an entry at
another version, fails the build. A new or bumped one gets its entry here, its text read from its
own files at that version, never from memory. Entries with no `Checked:` line (code ported into our
sources, the C and C++ runtimes) are kept by hand.

**Where a player sees this** (beside the game, or on a screen) isn't decided yet (#57).

**Every licence text is given in full in its entry**, even where two entries' texts are the same
words, so each entry stands alone. zstd, which may be taken under BSD or GPLv2, is taken under BSD.

Contents:

- Compiled into `loum_native`: [Flecs](#flecs), [Blosc2](#blosc2) (with FastLZ and Bitshuffle),
  [Zstandard](#zstandard) (with divsufsort), [LZ4](#lz4), [Mosaic](#mosaic), [Warthog](#warthog) (ported), and
  the [C and C++ runtimes](#the-c-and-c-runtimes) linked in.
- Managed: [YamlDotNet](#yamldotnet), [RandN](#randn), [ZLinq](#zlinq), [Pure.DI](#puredi) (generated code).
- The engine and runtime: [Godot Engine](#godot-engine), [.NET](#net).
- Audio: [FmodGodot](#fmodgodot), [FMOD Engine](#fmod-engine) (decision 479).
- [What isn't shipped](#what-isnt-shipped), for the record.

## Flecs

Checked: submodule flecs fb55f3c25660425cfe1bc4cf5e6bff8b3f18a9b8

Flecs 4.1.6 (`FLECS_VERSION_*` in `distr/flecs.h`), MIT, compiled into `loum_native` from
`Loum/Native/extern/flecs/distr/flecs.c`. Text: `Loum/Native/extern/flecs/LICENSE`.

`flecs.c` carries two pieces of others' code: wyhash, by Wang Yi and contributors, "released into
the public domain under The Unlicense" (its comment in `flecs.c`, which asks for no notice), and
number formatting from stm32tpl, whose comment there gives this copyright line and no licence:
`Copyright (c) 2011-2020 Anton B. Gusev aka AHTOXA`.

```
MIT License

Copyright (c) 2025 Sander Mertens

Portions Copyright (c) Meta Platforms, Inc. and affiliates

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

## Blosc2

Checked: submodule c-blosc2 4d35a0dbeee037c0c724a96a8e5ed9b07c31b67f

c-blosc2 3.5.0 (`BLOSC2_VERSION_STRING` in `include/blosc2.h`), BSD-3-Clause, its library (`blosc/`)
compiled into `loum_native` without zlib, plugins, tests or tools. Text:
`Loum/Native/extern/c-blosc2/LICENSE.txt`. Two parts of it come from others, whose notices Blosc2
keeps in `LICENSES/`: `blosc/blosclz.c` is "heavily based on FastLZ" (MIT, `LICENSES/FASTLZ.txt`)
and `blosc/bitshuffle-*.c` are Bitshuffle's (MIT, `LICENSES/BITSHUFFLE.txt`). Its
`LICENSES/LZ4.txt`, `ZSTD.txt` and `ZLIB.txt` are for copies of those libraries this build doesn't
compile: LZ4 and Zstandard are their own entries below, from their own submodules, and zlib is off.

```
BSD License

For Blosc - A blocking, shuffling and lossless compression library

Copyright (c) 2009-2018 Francesc Alted <francesc@blosc.org>
Copyright (c) 2019-present Blosc Development Team <blosc@blosc.org>

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

 * Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

 * Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

 * Neither the name Francesc Alted nor the names of its contributors may be used
   to endorse or promote products derived from this software without specific
   prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

FastLZ, in `blosc/blosclz.c`:

```
FastLZ - Byte-aligned LZ77 compression library
Copyright (C) 2005-2020 Ariya Hidayat <ariya.hidayat@gmail.com>

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

Bitshuffle, in `blosc/bitshuffle-*.c`:

```
Bitshuffle - Filter for improving compression of typed binary data.

Copyright (c) 2014 Kiyoshi Masui (kiyo@physics.ubc.ca)

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## Zstandard

Checked: submodule zstd f8745da6ff1ad1e7bab384bd1f9d742439278e99

zstd 1.5.7 (`ZSTD_VERSION_*` in `lib/zstd.h`), its library (`lib/common`, `compress`, `decompress`,
`dictBuilder`) compiled into `loum_native` through Blosc2. Each source says it is "licensed under
both the BSD-style license ... and the GPLv2", at our option: **we take the BSD licence**
(BSD-3-Clause), `Loum/Native/extern/zstd/LICENSE`, below. Its sources' copyright lines beyond the
licence's own: `Copyright (c) Yann Collet - Meta Platforms, Inc` (xxHash, `lib/common/xxhash.h`) and
`Copyright (c) 2016 Tino Reichardt` (`lib/common/threading.c`), both under the same choice.
`lib/dictBuilder/divsufsort.c` is libdivsufsort-lite, MIT, its notice from that file's header after
zstd's.

```
BSD License

For Zstandard software

Copyright (c) Meta Platforms, Inc. and affiliates. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

 * Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

 * Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

 * Neither the name Facebook, nor Meta, nor the names of its contributors may
   be used to endorse or promote products derived from this software without
   specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

divsufsort, in `lib/dictBuilder/divsufsort.c`:

```
Copyright (c) 2003-2008 Yuta Mori All Rights Reserved.

Permission is hereby granted, free of charge, to any person
obtaining a copy of this software and associated documentation
files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use,
copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following
conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES
OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT
HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR
OTHER DEALINGS IN THE SOFTWARE.
```

## LZ4

Checked: submodule lz4 ebb370ca83af193212df4dcbadcc5d87bc0de2f0

LZ4 1.10.0 (`LZ4_VERSION_*` in `lib/lz4.h`), BSD-2-Clause, `lib/lz4.c` and `lib/lz4hc.c` compiled
into `loum_native` through Blosc2 (its frame format isn't). Text:
`Loum/Native/extern/lz4/lib/LICENSE` (the repository's other files are GPL-2.0-or-later, `lib/`
alone BSD: nothing outside `lib/` is compiled). `lib/lz4.c`'s own copyright line: `Copyright (C)
2011-2023, Yann Collet.`

```
LZ4 Library
Copyright (c) 2011-2020, Yann Collet
All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice, this
  list of conditions and the following disclaimer in the documentation and/or
  other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Mosaic

Checked: submodule mosaic cc1f557099f157209bad85e59f9e2378f17b9e55

Mosaic v2.0.1 (its tag `v2.0.1`), MIT, the path-finding library Messy's route kernel moved into (decision 478), our own
repository (`ncadmin/mosaic`): `src/` compiled into `loum_native` as a static library (its tests and benchmarks
aren't). Text: `Loum/Native/extern/mosaic/LICENSE`.

```
MIT License

Copyright (c) 2026 Nicolas Constanty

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

## Warthog

The path search of `loum_native`, `Loum/Native/src/kernels/jpsw.cpp` and `jpsw.hpp`, is a port of
the JPSW of the Warthog Pathfinding Library (its `src/jpsw`, by Mark Carlson) and of what it runs on
there. Warthog is by Daniel Harabor and contributors, MIT. Code ported into our sources, not a
submodule: kept by hand. The top of `jpsw.cpp` says what was taken and what changed, and carries
this notice too, from which it is copied.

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

## YamlDotNet

Checked: package YamlDotNet 18.1.0

YamlDotNet 18.1.0, MIT, `YamlDotNet.dll` beside Loum (it reads the game data, and mods' later,
decision 82). Copyright: `Copyright (c) Antoine Aubry and contributors` (its `.nuspec`), `Copyright
(c) Antoine Aubry and contributors 2008 - 2019` (its assembly's copyright attribute). The package
carries no licence file, only the expression `MIT` in
`~/.nuget/packages/yamldotnet/18.1.0/yamldotnet.nuspec`: the text below is MIT's, its body as Flecs'
`LICENSE` words it, under those copyright lines.

```
Copyright (c) Antoine Aubry and contributors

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

## RandN

Checked: package RandN 0.5.0  
Checked: package RandN.ChaCha 0.5.0  
Checked: package RandN.Core 0.5.0  
Checked: package RandN.Pcg32 0.5.0

RandN 0.5.0, by ociaw, MIT: `RandN.dll`, `RandN.Core.dll`, `RandN.ChaCha.dll` and `RandN.Pcg32.dll`
beside Loum (the sim's random numbers, decision 63). Its four packages carry no licence file and no
copyright line, only the expression `MIT` and the author `ociaw` in each `.nuspec`
(`~/.nuget/packages/randn*/0.5.0/`); their assemblies have no copyright attribute. The text below is
MIT's, its body as Flecs' `LICENSE` words it, under the author's name as the packages give it (no
copyright line of theirs exists to copy).

```
RandN, by ociaw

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

## ZLinq

Checked: package ZLinq 1.6.1

ZLinq 1.6.1, by Cysharp, MIT, `ZLinq.dll` beside every assembly of ours. The package has no licence
file, but its assembly (`~/.nuget/packages/zlinq/1.6.1/lib/net10.0/ZLinq.dll`) carries its licence
text, copied below from it (its paragraph breaks put back); its `.nuspec` says `© Cysharp, Inc.` and
`MIT`.

```
MIT License

Copyright (c) Yoshifumi Kawai
Copyright (c) Cysharp, Inc.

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

## Pure.DI

Pure.DI, by Nikolay Pianikov, MIT: a source generator, so no assembly of it ships, but the code it writes (the
presenter's composition, decision 477) is compiled into the game assembly, and carries its parts. Messy builds a fork
(`Packages/Pure.DI.2.5.8-messy.1.nupkg`: Pure.DI 2.5.8 with `Builders<T, TAttribute>`, commit 08b7401 of the
`builders-attribute-filter` branch, proposed upstream), same licence. Generated code, not a package the check sees
(`PrivateAssets="all"`): kept by hand. Text: the repository's `LICENSE` at 2.5.8.

```
The MIT License

Copyright (c) 2024 Nikolay Pianikov

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## Godot Engine

Checked: package GodotSharp 4.7.2

Godot Engine 4.7.2 (.NET), MIT: the engine an export ships (its export template) and
`GodotSharp.dll`, its C# API (the package `GodotSharp`, whose `.nuspec` says MIT and `Copyright (c)
Godot Engine contributors`). Text: `/usr/share/licenses/godot-mono/LICENSE.txt` of Arch's
`godot-mono-bin` 4.7.2-1, the Godot 4.7.2 this machine runs.

**Not here yet: the notices of what Godot's engine itself is built with**, which its `COPYRIGHT.txt`
for 4.7.2 lists and which an export carries inside the engine. No copy of that file is on this
machine (no Godot source or export template is), so it isn't pasted here, and which of them a Linux
or Windows export template really contains wasn't read either. GodotSharp 4.7.2 has
`Engine.GetCopyrightInfo()`, `Engine.GetLicenseInfo()` and `Engine.GetLicenseText()` (its
`GodotSharp.xml`), which give them at run time. Which of the two a public build uses goes with where
a player sees these notices (#57).

```
Copyright (c) 2014-present Godot Engine contributors (see AUTHORS.md).
Copyright (c) 2007-2014 Juan Linietsky, Ariel Manzur.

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

## .NET

Checked: runtime Microsoft.NETCore.App 11.0.0

.NET's runtime 11.0.0 (the SDK's `BundledNETCoreAppPackageVersion`, for `global.json`'s SDK
11.0.100), MIT, shipped whole by a self-contained publish: the language server's
(`artifacts/server/<platform>/`, which holds `libcoreclr.so` and the rest) and Godot's export (not
checked here: no export template on this machine). Text: `LICENSE.TXT` of the runtime pack,
`~/.nuget/packages/microsoft.netcore.app.runtime.linux-x64/11.0.0/`.

**Not here: the runtime's own third-party notices**, its `THIRD-PARTY-NOTICES.TXT` beside that
licence (1,699 lines, from zlib-ng, Brotli, musl, mimalloc, the LLVM project's libunwind and some
forty others the runtime carries). They aren't copied here; they reach a player with these notices,
verbatim from the runtime pack of the version shipped, however those are shown (#57).

```
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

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

## The C and C++ runtimes

`loum_native` links its C++ runtime statically, so no runtime library has to ship beside it.

- **Linux:** `-static-libstdc++ -static-libgcc`: GCC's libstdc++ and libgcc, GPL-3.0-or-later WITH
  GCC-exception-3.1, from the build machine's GCC (16.2.1 on this machine, CI's Linux runner too: the
  library's `.comment` section says `GCC: (GNU) 16.2.1 20260810`). The GCC Runtime Library
  Exception 3.1 (`/usr/share/licenses/gcc/RUNTIME.LIBRARY.EXCEPTION`), its section 1, lets such a
  combination be conveyed "under terms of your choice" when all of it was compiled by an "Eligible
  Compilation Process", and names no notice to carry; that clang's compilation is one, and that
  nothing need be shown, is our reading, for someone qualified to confirm. This one is the build
  machine's GCC, not pinned, and no `Checked:` line follows it.
- **Windows:** `-static` with llvm-mingw 20251118 (`Loum/Native/Toolchain.props`): its libc++,
  libunwind, compiler-rt and the mingw-w64 runtime. Not yet read from that toolchain's own licence
  files (it isn't on the Linux machine this list was made on): to do before a Windows build is
  public.

## FmodGodot

The Godot addon that runs FMOD in Godot, by Marco Zepeda, MIT: its C# in `addons/FmodGodot/*.cs` (compiled into the
game, kept as its authors wrote it: `.editorconfig` treats it as generated code) and its GDExtension libraries in
`addons/FmodGodot/bin/` (shipped beside the game). Vendored, not a package the check sees: kept by hand. Text:
`addons/FmodGodot/LICENSE.txt`.

```
MIT License

Copyright (c) 2025 Marco Zepeda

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

## FMOD Engine

FMOD Engine 2.03.13 (`VERSION.number = 0x00020313` in `addons/FmodGodot/fmod.cs`), by Firelight Technologies Pty Ltd,
under its own licence, not an open one: its libraries (`libfmod`, `libfmodstudio` and their logging builds, in
`addons/FmodGodot/bin/<platform>/`) ship beside the game. Free under the budget its licence sets, once the game is
registered with FMOD; the game credits it ("Made with FMOD Studio by Firelight Technologies Pty Ltd.", with FMOD's
logo, where its licence asks). The libraries came without their licence file: its text is to be copied here from the
FMOD Engine package of that version (fmod.com, Download > FMOD Engine, its `LICENSE.TXT`) before a release, and the
registration recorded. Kept by hand.

## What isn't shipped

For the record, with why, so a later reader needn't check again:

- **Tracy** (`Loum/Native/extern/tracy`): compiled only by the `clang-profile` preset
  (`LOUM_PROFILE`, `-c Profile`); the release preset's `build.ninja` compiles none of its sources.
- **FMOD Studio**, the sound designer's tool that builds `banks/Desktop/*.bank` (2.03.x): a build tool. The banks
  ship, the game's own content.
- **The native toolchain** (`Loum/Native/Toolchain.props`: LLVM 21.1.6, llvm-mingw 20251118, CMake
  4.4.5, Ninja 1.13.2): build tools. What of them ends up in the library is the runtimes above.
- **Analyzers and generators**: `Microsoft.CodeAnalysis.BannedApiAnalyzers` (`PrivateAssets="all"`),
  `Microsoft.CodeAnalysis.CSharp` and `Microsoft.CodeAnalysis.Analyzers` (Loum.Generators and
  Loum.Analyzers, referenced as analyzers only), `Godot.SourceGenerators` (`PrivateAssets="all"`,
  no output assembly). None puts a file in an output.
- **`GodotSharpEditor`**: referenced by Godot's SDK in Debug only; neither Release nor an export has it.
- **Tests and benchmarks**: xUnit, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`,
  `coverlet.collector`, `Verify.Xunit`, `Verify.SourceGenerators`, BenchmarkDotNet: only the test
  and benchmark projects reference them.
- **.NET tools** (`dotnet-tools.json`): CSharpier, ReportGenerator.
- **The Godot editor**, and every tool run by hand (Tracy's viewer, heaptrack, perf).
- **The art under `Messy/Presenter/Art`**: the team's own, not third-party.
