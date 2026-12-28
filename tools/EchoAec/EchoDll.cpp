#include "EchoCore.h"

// Exported for the Windows platform layer (P/Invoke). Every call creates its own EchoCanceller3 and
// touches no global mutable state, so concurrent calls are independent. Errors are returned as codes;
// no exception crosses the ABI boundary.
extern "C" __declspec(dllexport) int __cdecl huiyi_aec_process(int32_t mode, const int16_t* render,
                                                              const int16_t* mic, int32_t samples,
                                                              int16_t* clean) {
    try {
        if (mode != ECHO_AEC_LINEAR && mode != ECHO_AEC_FULL) return ECHO_AEC_INVALID_ARGUMENT;
        return echo_aec_process_buffer(static_cast<EchoAecMode>(mode), render, mic, samples, clean);
    } catch (...) {
        return ECHO_AEC_PROCESSING_FAILED;
    }
}
