#include "EchoCore.h"

#include <algorithm>
#include <cstring>
#include <memory>

namespace {
constexpr int32_t kFrame = ECHO_AEC_FRAME;

int64_t Latency(EchoAecMode mode) {
    return mode == ECHO_AEC_FULL ? ECHO_AEC_FULL_LATENCY : ECHO_AEC_LINEAR_LATENCY;
}
}  // namespace

int echo_aec_process_buffer(EchoAecMode mode, const int16_t* render, const int16_t* mic, int32_t samples,
                            int16_t* clean) noexcept {
    if (mode != ECHO_AEC_LINEAR && mode != ECHO_AEC_FULL) return ECHO_AEC_INVALID_ARGUMENT;
    if (render == nullptr || mic == nullptr || clean == nullptr || samples <= 0) return ECHO_AEC_INVALID_ARGUMENT;

    std::unique_ptr<EchoAec3, decltype(&echo_aec3_destroy)> aec(echo_aec3_create(mode), &echo_aec3_destroy);
    if (!aec) return ECHO_AEC_INIT_FAILED;

    const int64_t latency = Latency(mode);
    const int64_t valid_end = static_cast<int64_t>(samples) + latency;
    int16_t frame_render[kFrame] = {};
    int16_t frame_mic[kFrame] = {};
    int16_t processed[kFrame] = {};
    int64_t written = 0;
    // Keep only raw AEC output indices [latency, latency + samples); use paired zeroes to drain the tail.
    for (int64_t fed = 0; fed < valid_end; fed += kFrame) {
        const int64_t available = fed < samples ? static_cast<int64_t>(samples) - fed : 0;
        const int32_t count = static_cast<int32_t>(std::min<int64_t>(kFrame, available));
        if (count > 0) {
            std::memcpy(frame_render, render + fed, static_cast<size_t>(count) * sizeof(int16_t));
            std::memcpy(frame_mic, mic + fed, static_cast<size_t>(count) * sizeof(int16_t));
        }
        if (count < kFrame) {
            const size_t padding = static_cast<size_t>(kFrame - count) * sizeof(int16_t);
            std::memset(frame_render + count, 0, padding);
            std::memset(frame_mic + count, 0, padding);
        }
        if (echo_aec3_process(aec.get(), frame_render, frame_mic, processed) != 0)
            return ECHO_AEC_PROCESSING_FAILED;
        const int64_t first = fed < latency ? latency - fed : 0;
        const int64_t end = std::min<int64_t>(kFrame, valid_end - fed);
        if (end > first) {
            const int64_t kept = end - first;
            std::memcpy(clean + written, processed + first, static_cast<size_t>(kept) * sizeof(int16_t));
            written += kept;
        }
    }
    return written == samples ? ECHO_AEC_OK : ECHO_AEC_PROCESSING_FAILED;
}
