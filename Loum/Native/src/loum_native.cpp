// loum_native.h's one function of its own: the ABI version Loum.Interop checks on load.

#include "loum_native.h"

#include <cstdint>

// B1, B4: not a loum_status and not through `boundary`. The version query keeps its shape across
// every ABI, so any library can be asked, and it can't fail.
extern "C" auto loum_abi_version(void) -> std::int32_t {
    return LOUM_ABI_VERSION;
}
