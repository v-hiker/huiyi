#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

// WebRTC 2.1's BlockFramer adds 64 samples; full output adds a 64-sample synthesis block.
enum { ECHO_AEC_RATE = 16000, ECHO_AEC_FRAME = 160, ECHO_AEC_LINEAR_LATENCY = 64, ECHO_AEC_FULL_LATENCY = 128 };
typedef enum EchoAecMode { ECHO_AEC_LINEAR, ECHO_AEC_FULL } EchoAecMode;
typedef struct EchoAec3 EchoAec3;

EchoAec3* echo_aec3_create(EchoAecMode mode);
void echo_aec3_destroy(EchoAec3* aec);
// All buffers contain 160 PCM16 samples. Returns zero on success.
int echo_aec3_process(EchoAec3* aec, const int16_t* render, const int16_t* mic, int16_t* clean);

#ifdef __cplusplus
}
#endif
