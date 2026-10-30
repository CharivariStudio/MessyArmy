#include "loum_native.h"

#include <cstdint>

extern "C" auto loum_abi_version(void) -> std::int32_t {
    return LOUM_ABI_VERSION;
}
