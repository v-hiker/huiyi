#include "Aec3.h"

#include "api/audio/audio_processing.h"
#include "api/audio/echo_canceller3_config.h"
#include "modules/audio_processing/aec3/echo_canceller3.h"
#include "modules/audio_processing/audio_buffer.h"

namespace {
webrtc::EchoCanceller3Config Config(EchoAecMode mode) {
    webrtc::EchoCanceller3Config config;
    config.filter.export_linear_aec_output = mode == ECHO_AEC_LINEAR;
    return config;
}
}

struct EchoAec3 {
    const webrtc::StreamConfig stream{ECHO_AEC_RATE, 1};
    webrtc::AudioBuffer render{ECHO_AEC_RATE, 1, ECHO_AEC_RATE, 1, ECHO_AEC_RATE, 1};
    webrtc::AudioBuffer capture{ECHO_AEC_RATE, 1, ECHO_AEC_RATE, 1, ECHO_AEC_RATE, 1};
    webrtc::AudioBuffer linear{ECHO_AEC_RATE, 1, ECHO_AEC_RATE, 1, ECHO_AEC_RATE, 1};
    const EchoAecMode mode;
    webrtc::EchoCanceller3 canceller{Config(mode), std::nullopt, ECHO_AEC_RATE, 1, 1};

    explicit EchoAec3(EchoAecMode selected) : mode(selected) {}
};

EchoAec3* echo_aec3_create(EchoAecMode mode) {
    try {
        return new EchoAec3(mode);
    } catch (...) {
        return nullptr;
    }
}

void echo_aec3_destroy(EchoAec3* aec) {
    delete aec;
}

int echo_aec3_process(EchoAec3* aec, const int16_t* render, const int16_t* mic, int16_t* clean) {
    try {
        aec->render.CopyFrom(render, aec->stream);
        aec->canceller.AnalyzeRender(&aec->render);
        aec->capture.CopyFrom(mic, aec->stream);
        aec->canceller.AnalyzeCapture(&aec->capture);
        // Mono 16 kHz uses one band with no resampler and the internal delay estimator.
        if (aec->mode == ECHO_AEC_LINEAR) {
            aec->canceller.ProcessCapture(&aec->capture, &aec->linear, false);
            aec->linear.CopyTo(aec->stream, clean);
        } else {
            aec->canceller.ProcessCapture(&aec->capture, false);
            aec->capture.CopyTo(aec->stream, clean);
        }
        return 0;
    } catch (...) {
        return 1;
    }
}
