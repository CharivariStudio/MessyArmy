#include <cstdint>

#include "loum_native.h"

extern "C" std::int32_t loum_abi_version(void) { return LOUM_ABI_VERSION; }
