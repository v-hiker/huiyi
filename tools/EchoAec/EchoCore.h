#pragma once

#include <stdint.h>

#include "Aec3.h"

// Error codes shared by the DLL export and the command-line tool. No exception crosses this boundary.
typedef enum EchoAecStatus {
    ECHO_AEC_OK = 0,
    ECHO_AEC_INVALID_ARGUMENT = 1,
    ECHO_AEC_INIT_FAILED = 2,
    ECHO_AEC_PROCESSING_FAILED = 3
} EchoAecStatus;

// All three buffers hold `samples` (positive) 16 kHz mono PCM16 samples and must not overlap.
// Processes one track pair with the mode's fixed latency compensation (linear 64, full 128):
// crops the head, zero-pads both inputs to drain the tail, and writes exactly `samples` outputs.
int echo_aec_process_buffer(EchoAecMode mode, const int16_t* render, const int16_t* mic, int32_t samples,
                            int16_t* clean) noexcept;
