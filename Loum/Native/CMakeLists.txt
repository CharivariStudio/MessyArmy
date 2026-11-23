cmake_minimum_required(VERSION 3.25)
project(LoumNative LANGUAGES C CXX ASM)   # ASM: zstd's Huffman decoder on x86-64

# loum_native: Flecs (extern/flecs, pinned submodule, C), Blosc2, zstd and lz4 for a save's columns
# (extern/, pinned submodules, C, decision 385), our layer (include/ is the only entry point: a C
# ABI over C++20 sources) and the C++ kernels (src/kernels: JPSW, decision 420; src/mosaic: the Mosaic,
# decisions 426 to 434 and 452), with the Mosaic library beside it (extern/mosaic, a pinned submodule, decision
# 478), wrapped in loum_mosaic2.h (src/kernels/mosaic2.cpp, #228). See "The native library" in
# Docs/Architecture.md.

set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_CXX_SCAN_FOR_MODULES OFF)   # no C++ modules (see "The native library")
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

set(FLECS_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/flecs/distr)

# Our own sources, built apart from Flecs so they get the strict warnings and, in the coverage
# preset, the instrumentation. Flecs gets neither.
add_library(loum_sources OBJECT
  src/loum_native.cpp
  src/allocations.cpp
  src/ecs/world_registry.cpp
  src/ecs/iterations.cpp
  src/ecs/links.cpp
  src/ecs/world_state.cpp
  src/ecs/explorer.cpp
  src/ecs/loum_ecs.cpp
  src/profile.cpp
  src/save.cpp
  src/kernels/jpsw.cpp
  src/kernels/path.cpp
  src/kernels/mosaic2.cpp)

# Decision 452: the path-finding kernel, the Mosaic, in a folder of its own, kept ready to be extracted as a
# library: it reaches the standard library, its C ABI headers (include/) and status.hpp, and nothing else of
# Loum's. Its target is given those alone, status.hpp copied into a folder of the build where it's the only
# header, so an include of anything else of src/ fails to compile here rather than in a review.
configure_file(src/status.hpp ${CMAKE_CURRENT_BINARY_DIR}/mosaic_shared/status.hpp COPYONLY)
add_library(loum_mosaic OBJECT
  src/mosaic/layout.cpp
  src/mosaic/mosaic.cpp
  src/mosaic/mosaics.cpp)

# The native tests (CppRules T3, decision 128): what C# can't reach, such as the forms of operator
# new our code never calls. Their own sources get the same strictness as ours; the executable
# links our compiled sources and Flecs directly, since the library keeps its operator new to
# itself. Loum.Tests runs it beside the library under test (NativeTests.cs).
add_library(loum_test_sources OBJECT
  tests/main.cpp
  tests/check.cpp
  tests/allocations_tests.cpp
  tests/save_tests.cpp
  tests/ecs_tests.cpp
  tests/path_tests.cpp
  src/mosaic/tests/mosaic_tests.cpp
  src/mosaic/tests/leaves_tests.cpp
  tests/profile_tests.cpp)

# Every target of our own code, which gets our warnings, clang-tidy and each preset's instrumentation.
set(LOUM_OWN loum_sources loum_mosaic loum_test_sources)

set(BLOSC2_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/c-blosc2)
set(ZSTD_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/zstd)
set(LZ4_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/lz4)

# Decision 478: the Mosaic library, its own repository pinned as a submodule, third-party to Loum as Flecs is: built
# by its own CMake into a static library, C++23 inside, with its own warnings and none of ours, nor our clang-tidy,
# nor our coverage floor, which its own gate holds it to (mosaic#3's Q6); its tests and benchmarks aren't built here.
# Our wrapper (src/kernels/mosaic2.cpp, #228), C++20, reads its public headers alone, as a system's. Its CMake
# refuses any compiler but the clang its determinism is checked with, the one Toolchain.props pins.
block(SCOPE_FOR VARIABLES)   # its settings stay its own
  set(MOSAIC_TESTS OFF)
  set(MOSAIC_REQUIRED_CLANG 21.1.6)   # Toolchain.props' clang: they change together
  add_subdirectory(extern/mosaic ${CMAKE_CURRENT_BINARY_DIR}/mosaic EXCLUDE_FROM_ALL SYSTEM)
endblock()
target_link_libraries(loum_sources PRIVATE mosaic::mosaic)   # its headers: the objects are linked below

foreach(target loum_sources loum_test_sources)
  target_include_directories(${target} PRIVATE include src)   # src: headers shared inside the library (status.hpp)
  # No warnings from Flecs', Blosc2's or XXH64's headers.
  target_include_directories(${target} SYSTEM PRIVATE ${FLECS_DIR} ${BLOSC2_DIR}/include ${ZSTD_DIR}/lib/common)
  target_compile_definitions(${target} PRIVATE XXH_NAMESPACE=ZSTD_)   # zstd's XXH64, as it's built below
endforeach()
target_include_directories(loum_mosaic PRIVATE include ${CMAKE_CURRENT_BINARY_DIR}/mosaic_shared)
foreach(target ${LOUM_OWN})
  target_compile_definitions(${target} PRIVATE LOUM_BUILDING)   # the tests link our code in: nothing is imported
  if(MSVC)
    target_compile_options(${target} PRIVATE /W4 /WX /permissive-)
  else()
    target_compile_options(${target} PRIVATE -Wall -Wextra -Wpedantic -Wconversion -Wsign-conversion
                                             -Wshadow -Wnon-virtual-dtor -Wold-style-cast -Werror)
  endif()
endforeach()
# The Mosaic's tests sit beside it (decision 452) and share the tests' check.hpp.
target_include_directories(loum_test_sources PRIVATE tests)
# The tests also reach each library's own allocators, to see them counted.
target_include_directories(loum_test_sources SYSTEM PRIVATE ${ZSTD_DIR}/lib ${LZ4_DIR}/lib)

# clang-tidy (.clang-tidy, rules in CppRules.md) checks our sources as they compile; a finding
# fails the build like a warning does. Only the pinned toolchain's clang-tidy is used, never one
# found on PATH, so everyone gets the same findings. Linux only: on Windows it would read
# llvm-mingw's libc++ and MinGW headers, which raise findings in the library's own code and parse
# errors the reference toolchain doesn't; the Linux build and CI job enforce it for everyone.
option(LOUM_CLANG_TIDY "Check our sources with the pinned clang-tidy while compiling" ON)
if(LOUM_CLANG_TIDY AND LOUM_LLVM_DIR AND WIN32)
  message(STATUS "clang-tidy runs on Linux only (see CMakeLists.txt): not on this build.")
elseif(LOUM_CLANG_TIDY AND LOUM_LLVM_DIR)
  find_program(LOUM_CLANG_TIDY_EXE clang-tidy PATHS ${LOUM_LLVM_DIR}/bin NO_DEFAULT_PATH)
  if(LOUM_CLANG_TIDY_EXE)
    set_target_properties(${LOUM_OWN} PROPERTIES CXX_CLANG_TIDY "${LOUM_CLANG_TIDY_EXE}")
  else()
    message(WARNING "The pinned toolchain has no clang-tidy: our sources aren't checked here (CI checks them).")
  endif()
endif()

# Flecs, compiled once for the library and the tests.
add_library(flecs_objects OBJECT ${FLECS_DIR}/flecs.c)
target_include_directories(flecs_objects PRIVATE ${FLECS_DIR})   # flecs.h defines flecs_STATIC itself

# Decision 385: Blosc2 with zstd and lz4, third-party like Flecs (no warnings or tidy of ours), all
# from the pinned submodules. Blosc2 downloads the two codecs when configured unless they're already
# found, so they are compiled here, with the settings a save needs, and Blosc2 is told they're found:
# its FetchContent is never reached, and were a later version to reach it anyway, the disconnected
# setting makes that an error rather than a download. A static library each, so the linker takes only
# the objects a save reaches. zstd without its legacy formats, threads or trace hooks; lz4 without its
# frame format (Blosc2 calls neither); Blosc2 without zlib, tests, fuzzers, benchmarks, examples or
# plugins, and with its SIMD paths, chosen by CPU at run time. XXH64 is zstd's: its symbols carry
# XXH_NAMESPACE, which src/save.cpp names too.
file(GLOB ZSTD_SOURCES CONFIGURE_DEPENDS
  ${ZSTD_DIR}/lib/common/*.c ${ZSTD_DIR}/lib/compress/*.c ${ZSTD_DIR}/lib/decompress/*.c
  ${ZSTD_DIR}/lib/dictBuilder/*.c)
add_library(save_zstd STATIC ${ZSTD_SOURCES})
target_include_directories(save_zstd PUBLIC ${ZSTD_DIR}/lib)
target_compile_definitions(save_zstd PRIVATE XXH_NAMESPACE=ZSTD_ ZSTD_LEGACY_SUPPORT=0 ZSTD_NO_TRACE=1)
set(LOUM_X86_64 FALSE)
if(CMAKE_SYSTEM_PROCESSOR MATCHES "amd64.*|AMD64.*|x86_64.*|X86_64.*")
  set(LOUM_X86_64 TRUE)
endif()
if(LOUM_X86_64 AND NOT MSVC)
  target_sources(save_zstd PRIVATE ${ZSTD_DIR}/lib/decompress/huf_decompress_amd64.S)
else()
  target_compile_definitions(save_zstd PRIVATE ZSTD_DISABLE_ASM)   # the same check as zstd's own CMake
endif()
add_library(zstd::libzstd_static ALIAS save_zstd)

add_library(save_lz4 STATIC ${LZ4_DIR}/lib/lz4.c ${LZ4_DIR}/lib/lz4hc.c)
target_include_directories(save_lz4 PUBLIC ${LZ4_DIR}/lib)
add_library(LZ4::lz4 ALIAS save_lz4)

block(SCOPE_FOR VARIABLES)   # its settings stay its own
  set(BUILD_SHARED OFF)
  set(BUILD_STATIC ON)
  set(BUILD_TESTS OFF)
  set(BUILD_FUZZERS OFF)
  set(BUILD_BENCHMARKS OFF)
  set(BUILD_EXAMPLES OFF)
  set(BUILD_PLUGINS OFF)
  set(DEACTIVATE_ZLIB ON)
  set(LZ4_FOUND TRUE)
  set(ZSTD_FOUND TRUE)
  set(FETCHCONTENT_FULLY_DISCONNECTED ON)
  if(NOT MSVC)
    # Not empty: on Windows, its CMake otherwise forces -msse2 into the cache, for all that's built here.
    string(APPEND CMAKE_C_FLAGS " -fno-fast-math")
  endif()
  add_subdirectory(${BLOSC2_DIR} ${CMAKE_CURRENT_BINARY_DIR}/c-blosc2 EXCLUDE_FROM_ALL)
endblock()
if(MINGW AND LOUM_X86_64)
  # On Windows, Blosc2 asks the CPU what it has with _xgetbv, which clang's headers give only to code
  # compiled for that instruction, and MSVC's to all. No compiler generates it on its own, so this
  # adds that one call, which Blosc2 makes only once the CPU has said it has the instruction.
  set_property(SOURCE ${BLOSC2_DIR}/blosc/shuffle.c DIRECTORY ${BLOSC2_DIR}/blosc
               APPEND PROPERTY COMPILE_OPTIONS -mxsave)
endif()

# Decision 385: Blosc2 has no allocator hook and zstd inside it takes its default one, so a header
# forced into their C sources sends their allocations to ours (src/third_party_redirect.h), counted
# and shown in Tracy. It also closes the environment to them: Blosc2 reads settings from it, which a
# save must not take from the player's machine.
set(LOUM_THIRD_PARTY save_zstd save_lz4 blosc2_static)
foreach(target ${LOUM_THIRD_PARTY})
  if(MSVC)
    target_compile_options(${target} PRIVATE /w "/FI${CMAKE_CURRENT_SOURCE_DIR}/src/third_party_redirect.h")
  else()
    target_compile_options(${target} PRIVATE -w
      "$<$<COMPILE_LANGUAGE:C>:SHELL:-include \"${CMAKE_CURRENT_SOURCE_DIR}/src/third_party_redirect.h\">")
  endif()
endforeach()

# What a release build ships (its preset, clang-release, turns this on; dev builds keep all of
# Flecs for the Explorer). Decision 365: Flecs' core, its OS layer and reflection only, named
# rather than removed, since Flecs' addons depend on each other; no REST, HTTP or statistics, so
# every loum_ecs_explorer_* is LOUM_UNAVAILABLE there. flecs.h is read with the same switches
# everywhere. Decision 366: no build machine's path in the library (Flecs' asserts name their
# file), and, below, no symbol but the exports.
option(LOUM_SHIPPED "Build the library a release ships: Flecs' core, OS layer and reflection, stripped" OFF)
if(LOUM_SHIPPED)
  foreach(target ${LOUM_OWN} flecs_objects)
    target_compile_definitions(${target} PRIVATE FLECS_CUSTOM_BUILD FLECS_OS_API_IMPL FLECS_META)
    if(NOT MSVC)
      target_compile_options(${target} PRIVATE -ffile-prefix-map=${CMAKE_CURRENT_SOURCE_DIR}/=)
      if(LOUM_LLVM_DIR)   # the pinned toolchain's headers (libc++'s checks name theirs on Windows)
        target_compile_options(${target} PRIVATE -ffile-prefix-map=${LOUM_LLVM_DIR}/=llvm/)
      endif()
    endif()
  endforeach()
  if(NOT MSVC)
    foreach(target ${LOUM_THIRD_PARTY} mosaic)   # Flecs' switches aren't theirs, but no build machine's path goes in either
      target_compile_options(${target} PRIVATE -ffile-prefix-map=${CMAKE_CURRENT_SOURCE_DIR}/=)
    endforeach()
    if(LOUM_LLVM_DIR)   # the Mosaic library is C++: the toolchain's headers' paths too, as ours
      target_compile_options(mosaic PRIVATE -ffile-prefix-map=${LOUM_LLVM_DIR}/=llvm/)
    endif()
  endif()
endif()

# Decision 369: Tracy, in the Profile build only (its preset, clang-profile, turns this on). Its
# client is compiled once, apart from our strict warnings, like Flecs, and Flecs traces its own work
# into it (FLECS_PERF_TRACE). Decisions 358 and 373: on demand, on localhost only, broadcasting
# nothing; no crash handler, which would take .NET's own SIGSEGV (its null references); a free of a
# block made before the viewer connected isn't a fault. Tracy starts at the first loum_profile_*
# call and stops at exit (manual lifetime), never while the library loads.
option(LOUM_PROFILE "Build Tracy's client in, for the Profile build" OFF)
set(TRACY_DIR ${CMAKE_CURRENT_SOURCE_DIR}/extern/tracy)
if(LOUM_PROFILE)
  set(LOUM_TRACY_DEFINITIONS TRACY_ENABLE TRACY_ON_DEMAND TRACY_ONLY_LOCALHOST TRACY_NO_BROADCAST
      TRACY_NO_CRASH_HANDLER TRACY_NO_FRAME_IMAGE TRACY_IGNORE_MEMORY_FAULTS TRACY_MANUAL_LIFETIME
      TRACY_DELAYED_INIT)
  add_library(tracy_objects OBJECT ${TRACY_DIR}/public/TracyClient.cpp)
  target_compile_definitions(tracy_objects PRIVATE ${LOUM_TRACY_DEFINITIONS})
  if(WIN32)
    # What Tracy's own CMake asks of MinGW: Windows 10's API, which its system tracing reads (the
    # toolchain's default is Windows 7's). MinGW's types raise warnings in Tracy, not ours to fix.
    target_compile_definitions(tracy_objects PRIVATE WINVER=0x0A00 _WIN32_WINNT=0x0A00)
    target_compile_options(tracy_objects PRIVATE -w)
  endif()
  foreach(target ${LOUM_OWN})
    target_compile_definitions(${target} PRIVATE ${LOUM_TRACY_DEFINITIONS})
    target_include_directories(${target} SYSTEM PRIVATE ${TRACY_DIR}/public)   # no warnings from Tracy's header
  endforeach()
  foreach(target ${LOUM_OWN} flecs_objects)
    target_compile_definitions(${target} PRIVATE FLECS_PERF_TRACE)
  endforeach()
  # The library's own zones (mosaic#3, section 4): its parts are to be marked with MOSAIC_ZONE(name), nothing in its
  # own builds, which src/kernels/mosaic_zone.hpp, included first in each of its sources, makes Tracy's named zone,
  # inside the zone of the C# that called it (a header, as CMake drops a definition with parentheses). v2.0 marks none
  # yet: no zone shows inside it until a version that does. Tracy's header is read as a system's, as ours read it.
  target_compile_definitions(mosaic PRIVATE ${LOUM_TRACY_DEFINITIONS})
  target_include_directories(mosaic SYSTEM PRIVATE ${TRACY_DIR}/public)
  target_compile_options(mosaic PRIVATE "SHELL:-include \"${CMAKE_CURRENT_SOURCE_DIR}/src/kernels/mosaic_zone.hpp\"")
endif()

add_library(loum_native SHARED $<TARGET_OBJECTS:loum_sources> $<TARGET_OBJECTS:loum_mosaic> $<TARGET_OBJECTS:flecs_objects>)
set_target_properties(loum_native PROPERTIES PREFIX "")   # loum_native.dll with every compiler

# Built with the library on every build, on purpose: a test that no longer compiles fails the
# build at once, as the library's own code would.
add_executable(loum_native_tests
  $<TARGET_OBJECTS:loum_sources> $<TARGET_OBJECTS:loum_mosaic> $<TARGET_OBJECTS:loum_test_sources> $<TARGET_OBJECTS:flecs_objects>)
target_link_libraries(loum_native PRIVATE blosc2_static mosaic::mosaic)
target_link_libraries(loum_native_tests PRIVATE blosc2_static mosaic::mosaic)
if(LOUM_PROFILE)
  find_package(Threads REQUIRED)
  foreach(target loum_native loum_native_tests)
    target_sources(${target} PRIVATE $<TARGET_OBJECTS:tracy_objects>)
    target_link_libraries(${target} PRIVATE Threads::Threads ${CMAKE_DL_LIBS})
    if(WIN32)
      target_link_libraries(${target} PRIVATE secur32)   # Tracy names the user with GetUserNameEx
    endif()
  endforeach()
  # Decision 369's debug info, for Tracy to resolve call stacks and show source lines: on Windows it
  # asks DbgHelp, which reads a PDB and no DWARF.
  if(MINGW)
    foreach(target ${LOUM_OWN} flecs_objects tracy_objects ${LOUM_THIRD_PARTY} mosaic)
      target_compile_options(${target} PRIVATE -gcodeview)
    endforeach()
    target_link_options(loum_native PRIVATE -Wl,--pdb=)
  endif()
endif()

# Determinism: no contraction into FMA, no fast math (see "Determinism"), for what we link and for us (the Mosaic
# library sets the same itself).
foreach(target ${LOUM_OWN} flecs_objects ${LOUM_THIRD_PARTY} mosaic)
  if(MSVC)
    target_compile_options(${target} PRIVATE /fp:precise /utf-8)
  else()
    target_compile_options(${target} PRIVATE -ffp-contract=off -fno-fast-math)
  endif()
endforeach()
if(WIN32)
  target_link_libraries(loum_native PRIVATE ws2_32 dbghelp)
  target_link_libraries(loum_native_tests PRIVATE ws2_32 dbghelp)
endif()
if(MINGW)
  target_link_options(loum_native PRIVATE -static)   # no C++ runtime DLL to ship
  target_link_options(loum_native_tests PRIVATE -static)   # runs from any folder
elseif(UNIX AND NOT APPLE)
  target_link_options(loum_native PRIVATE -static-libstdc++ -static-libgcc)
  # Only loum_* is exported, and every other symbol binds inside the library: so our operator new
  # (src/allocations.cpp) serves our code and the static libstdc++, and nothing else in the
  # process, which keeps its own (a DLL gets this by itself: it exports only LOUM_API).
  target_link_options(loum_native PRIVATE -Wl,--version-script=${CMAKE_CURRENT_SOURCE_DIR}/src/exports.map)
  # A symbol missing from the link would otherwise still load, and fail only at its first call.
  target_link_options(loum_native PRIVATE -Wl,--no-undefined)
  set_target_properties(loum_native PROPERTIES LINK_DEPENDS ${CMAKE_CURRENT_SOURCE_DIR}/src/exports.map)
endif()

# Decision 366: a shipped library names none of our C++, every symbol but its exports stripped as
# it links. A sim bug is reproduced from the player's save or replay on a dev build, which has
# them all. An MSVC DLL keeps only its exports already, its .pdb not shipped.
if(LOUM_SHIPPED)
  if(APPLE)
    target_link_options(loum_native PRIVATE -Wl,-x)
  elseif(NOT MSVC)
    target_link_options(loum_native PRIVATE -Wl,--strip-all)
  endif()
endif()

# Decision 385: the library keeps only what its exports reach, at link time. Off, in every preset for
# now; what it saves and costs is measured there, and a line in CMakePresets.json turns it on.
option(LOUM_GC_SECTIONS "Keep only what the library's exports reach, at link time" OFF)
if(LOUM_GC_SECTIONS AND NOT MSVC)
  foreach(target loum_sources loum_mosaic flecs_objects ${LOUM_THIRD_PARTY} mosaic)
    target_compile_options(${target} PRIVATE -ffunction-sections -fdata-sections)
  endforeach()
  if(APPLE)
    target_link_options(loum_native PRIVATE -Wl,-dead_strip)
  else()
    target_link_options(loum_native PRIVATE -Wl,--gc-sections)
  endif()
endif()

# Coverage (the clang-coverage preset): Clang's source-based coverage on our sources only. Each
# process that loads the library writes a .profraw where LLVM_PROFILE_FILE says; the coverage
# tool (Loum/Tools/Coverage) merges them.
option(LOUM_COVERAGE "Instrument our sources for coverage (Clang only)" OFF)
if(LOUM_COVERAGE)
  if(NOT CMAKE_CXX_COMPILER_ID MATCHES "Clang")
    message(FATAL_ERROR "LOUM_COVERAGE needs Clang")
  endif()
  foreach(target loum_sources loum_mosaic)
    target_compile_options(${target} PRIVATE -fprofile-instr-generate -fcoverage-mapping)
  endforeach()
  target_link_options(loum_native PRIVATE -fprofile-instr-generate)
  target_link_options(loum_native_tests PRIVATE -fprofile-instr-generate)   # the tests' own code isn't measured
endif()

# Sanitizers (the clang-sanitize preset, Linux): AddressSanitizer and UBSan on Flecs and on our
# sources, decision 53. The tests load this library into .NET, so the ASan runtime is the shared
# one, preloaded into the test process by the Sanitize tool (Loum/Tools/Sanitize); any finding
# aborts the run. ThreadSanitizer can't run inside .NET: it waits for C++ tests of their own.
# What it can't see here, both from our operator new and libstdc++ being local to the library:
# - new/delete mismatches (new[] freed by delete, a wrong sized delete): our operator new
#   (allocations.cpp) calls malloc, so ASan sees every block as a malloc. Overflows and use after
#   free are caught; mismatches are what O1 (no raw new or delete) keeps out.
# - an exception thrown inside the static libstdc++ (std::string's length_error) skips ASan's
#   __cxa_throw hook, so its unwinding may leave stack poisoning behind: if a run ever aborts on a
#   stack overflow after such a throw, suspect this first.
# If a UBSan check fires inside Flecs, exclude flecs.c for that check (-fsanitize-ignorelist),
# never the check for our code too. Blosc2, zstd and lz4 are checked too: they read hostile files; and the Mosaic
# library, whose own gate runs it under them too, so that a fault our calls make in it stops the run here.
option(LOUM_SANITIZE "Build with AddressSanitizer and UBSan (Clang, Linux)" OFF)
if(LOUM_SANITIZE)
  if(NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang" OR NOT CMAKE_SYSTEM_NAME STREQUAL "Linux")
    message(FATAL_ERROR "LOUM_SANITIZE needs Clang on Linux")
  endif()
  foreach(target ${LOUM_OWN} flecs_objects ${LOUM_THIRD_PARTY} mosaic)
    target_compile_options(${target} PRIVATE -fsanitize=address,undefined -fno-sanitize-recover=all
                                             -fno-omit-frame-pointer)
  endforeach()
  # Blosc2's SIMD bitshuffles store whole words at any address, which those paths' CPUs allow.
  set_property(SOURCE ${BLOSC2_DIR}/blosc/bitshuffle-sse2.c ${BLOSC2_DIR}/blosc/bitshuffle-avx2.c
                      ${BLOSC2_DIR}/blosc/bitshuffle-avx512.c
               DIRECTORY ${BLOSC2_DIR}/blosc APPEND PROPERTY COMPILE_OPTIONS -fno-sanitize=alignment)
  # The shared runtime for the tests too: they run inside the test process's environment, where
  # the Sanitize tool preloads it, and a second, static copy would clash with it.
  target_link_options(loum_native PRIVATE -fsanitize=address,undefined -shared-libsan)
  target_link_options(loum_native_tests PRIVATE -fsanitize=address,undefined -shared-libsan)
endif()
