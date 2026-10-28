# The pinned clang from Toolchain.props. Native.targets fetches it and passes its folder as
# LOUM_LLVM_DIR on the first configure; CMake keeps it in the cache, so later hand-run builds
# (cmake --build --preset clang) find it too.

if(NOT LOUM_LLVM_DIR)
  message(FATAL_ERROR "LOUM_LLVM_DIR isn't set: run `dotnet build` once, which fetches the pinned "
                      "toolchain and configures this preset.")
endif()

# CMake re-reads this file in its compiler checks; pass the folder on to them.
list(APPEND CMAKE_TRY_COMPILE_PLATFORM_VARIABLES LOUM_LLVM_DIR)

if(CMAKE_HOST_WIN32)
  set(_exe ".exe")
endif()
set(CMAKE_C_COMPILER "${LOUM_LLVM_DIR}/bin/clang${_exe}")
set(CMAKE_CXX_COMPILER "${LOUM_LLVM_DIR}/bin/clang++${_exe}")
