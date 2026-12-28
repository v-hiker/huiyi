#include "EchoCore.h"

#include <windows.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <iterator>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

namespace {
namespace fs = std::filesystem;
using Frame = std::array<int16_t, ECHO_AEC_FRAME>;

uint16_t Le16(const uint8_t* p) {
    return p[0] | (uint16_t{p[1]} << 8);
}

uint32_t Le32(const uint8_t* p) {
    return Le16(p) | (uint32_t{Le16(p + 2)} << 16);
}

void Put32(uint8_t* p, uint32_t value) {
    for (int i = 0; i < 4; ++i) p[i] = static_cast<uint8_t>(value >> (8 * i));
}

bool Redirected(DWORD attributes) {
    constexpr DWORD mask = FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_OFFLINE |
                           FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & mask) != 0;
}

fs::path LocalDirectory(const fs::path& argument) {
    const auto directory = fs::absolute(argument).lexically_normal();
    const auto root = directory.root_name().native();
    if (root.size() != 2 || root[1] != L':')
        throw std::runtime_error("use a local disk directory, not a network or device path");
    const auto drive = GetDriveTypeW(directory.root_path().c_str());
    if (drive != DRIVE_FIXED && drive != DRIVE_REMOVABLE)
        throw std::runtime_error("use a local disk directory, not a network or device path");
    auto current = directory.root_path();
    for (const auto& component : directory.relative_path()) {
        current /= component;
        const auto attributes = GetFileAttributesW(current.c_str());
        if (attributes == INVALID_FILE_ATTRIBUTES || !(attributes & FILE_ATTRIBUTE_DIRECTORY))
            throw std::runtime_error("sample directory does not exist or cannot be accessed");
        if (Redirected(attributes))
            throw std::runtime_error("sample directory cannot traverse links or offline placeholders");
    }
    return directory;
}

class WavInput {
public:
    WavInput(const fs::path& path, const char* label) : label_(label) {
        if (Redirected(GetFileAttributesW(path.c_str()))) Fail("links and offline placeholders are not supported");
        file_.open(path, std::ios::binary);
        if (!file_) Fail("cannot open WAV");
        file_.seekg(0, std::ios::end);
        const auto size = file_.tellg();
        file_.seekg(0);
        char riff[4], wave[4];
        Read(riff, 4);
        const uint64_t end = 8ULL + Read32();
        Read(wave, 4);
        if (std::string_view(riff, 4) != "RIFF" || std::string_view(wave, 4) != "WAVE" ||
            size < 12 || end != static_cast<uint64_t>(size)) Fail("invalid RIFF/WAVE length or marker");

        bool got_format = false;
        uint64_t data_at = 0;
        for (uint64_t at = 12; at < end;) {
            if (end - at < 8) Fail("incomplete chunk header");
            file_.seekg(at);
            char id[4];
            Read(id, 4);
            const uint32_t bytes = Read32();
            const uint64_t payload = at + 8;
            at = payload + bytes + (bytes & 1);
            if (at > end) Fail("truncated or unpadded WAV chunk");
            const std::string_view chunk(id, 4);
            if (chunk == "fmt ") {
                if (got_format || bytes < 16) Fail("invalid or duplicate format chunk");
                CheckFormat(bytes);
                got_format = true;
            } else if (chunk == "data") {
                if (data_at || bytes == 0 || (bytes & 1)) Fail("invalid, duplicate or empty data chunk");
                data_at = payload;
                samples_ = bytes / 2;
            }
        }
        if (!got_format || data_at == 0) Fail("missing format or data chunk");
        file_.seekg(data_at);
    }

    uint32_t samples() const { return samples_; }

    Frame ReadFrame(size_t valid) {
        Frame frame{};
        if (valid) Read(frame.data(), valid * sizeof(int16_t));
        return frame;
    }

private:
    [[noreturn]] void Fail(const char* detail) const {
        throw std::runtime_error(std::string(label_) + ": " + detail);
    }

    void Read(void* buffer, size_t bytes) {
        if (!file_.read(static_cast<char*>(buffer), bytes)) Fail("unexpected end of WAV or read error");
    }

    uint32_t Read32() {
        uint8_t b[4];
        Read(b, sizeof(b));
        return Le32(b);
    }

    void CheckFormat(uint32_t bytes) {
        uint8_t fmt[40];
        Read(fmt, 16);
        const uint16_t tag = Le16(fmt);
        bool pcm = tag == 1;
        if (tag == 0xfffe && bytes >= 40) {
            const uint8_t pcm_guid[] = {1, 0, 0, 0, 0, 0, 16, 0, 128, 0, 0, 170, 0, 56, 155, 113};
            Read(fmt + 16, 24);
            const uint16_t extension_bytes = Le16(fmt + 16);
            pcm = extension_bytes >= 22 && extension_bytes <= bytes - 18 && Le16(fmt + 18) == 16 &&
                  Le32(fmt + 20) <= 0x3ffff && std::equal(std::begin(pcm_guid), std::end(pcm_guid), fmt + 24);
        }
        if (!pcm || Le16(fmt + 2) != 1 || Le32(fmt + 4) != ECHO_AEC_RATE ||
            Le32(fmt + 8) != 2 * ECHO_AEC_RATE || Le16(fmt + 12) != 2 || Le16(fmt + 14) != 16)
            Fail("expected 16 kHz mono PCM16 WAV");
    }

    const char* label_;
    std::ifstream file_;
    uint32_t samples_ = 0;
};

[[noreturn]] void WinFail(const char* detail) {
    const DWORD code = GetLastError();
    throw std::runtime_error(std::string(detail) + " (Win32 " + std::to_string(code) + ")");
}

class WavOutput {
public:
    explicit WavOutput(const fs::path& destination)
        : destination_(destination), temporary_(destination.native() + L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp") {
        handle_ = CreateFileW(temporary_.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (handle_ == INVALID_HANDLE_VALUE) WinFail("cannot create temporary WAV");
    }

    WavOutput(const WavOutput&) = delete;
    WavOutput& operator=(const WavOutput&) = delete;

    ~WavOutput() {
        if (handle_ != INVALID_HANDLE_VALUE) CloseHandle(handle_);
        if (!published_ && !DeleteFileW(temporary_.c_str()))
            std::cerr << "EchoAec: could not remove temporary WAV (Win32 " << GetLastError() << ")\n";
    }

    void WriteHeader(uint32_t samples) {
        // PCM16 little-endian, mono, 16 kHz. No ancillary chunks in the output.
        uint8_t bytes[] = {
            'R','I','F','F', 0,0,0,0, 'W','A','V','E', 'f','m','t',' ', 16,0,0,0,
            1,0, 1,0, 0,0,0,0, 0,0,0,0, 2,0, 16,0, 'd','a','t','a', 0,0,0,0
        };
        Put32(bytes + 4, 36 + samples * 2);
        Put32(bytes + 24, ECHO_AEC_RATE);
        Put32(bytes + 28, ECHO_AEC_RATE * 2);
        Put32(bytes + 40, samples * 2);
        Write(bytes, sizeof(bytes));
    }

    void Write(const void* bytes, DWORD size) {
        DWORD written = 0;
        if (!WriteFile(handle_, bytes, size, &written, nullptr)) WinFail("cannot write output WAV");
        if (written != size) throw std::runtime_error("short WAV write");
    }

    void Publish() {
        if (!FlushFileBuffers(handle_)) WinFail("cannot flush output WAV");
        if (!CloseHandle(handle_)) WinFail("cannot close output WAV");
        handle_ = INVALID_HANDLE_VALUE;
        // A competing writer may create clean-mic.wav after the initial existence check.
        if (!MoveFileExW(temporary_.c_str(), destination_.c_str(), 0))
            WinFail("cannot publish clean-mic.wav (will not replace an existing path)");
        published_ = true;
    }

private:
    fs::path destination_, temporary_;
    HANDLE handle_ = INVALID_HANDLE_VALUE;
    bool published_ = false;
};

void Run(const fs::path& directory, EchoAecMode mode) {
    const bool full = mode == ECHO_AEC_FULL;
    const uint64_t latency = full ? ECHO_AEC_FULL_LATENCY : ECHO_AEC_LINEAR_LATENCY;
    const fs::path destination = directory / L"clean-mic.wav";
    if (GetFileAttributesW(destination.c_str()) != INVALID_FILE_ATTRIBUTES)
        throw std::runtime_error("clean-mic.wav already exists; refusing to replace it");

    WavInput render(directory / L"render.wav", "render.wav");
    WavInput mic(directory / L"mic.wav", "mic.wav");
    const uint32_t samples = mic.samples();
    if (render.samples() != samples) throw std::runtime_error("render.wav and mic.wav must contain the same sample count");
    if (samples > (UINT32_MAX - 36) / 2) throw std::runtime_error("output exceeds PCM WAV (RIFF) size limit");

    const auto start = std::chrono::steady_clock::now();
    // Open the temporary output before the long processing step, as before, so a competing
    // producer sees it and the final no-replace publish still detects the conflict.
    WavOutput output(destination);
    output.WriteHeader(samples);

    std::vector<int16_t> render_samples(samples);
    std::vector<int16_t> mic_samples(samples);
    std::vector<int16_t> clean_samples(samples);
    for (uint64_t at = 0; at < samples; at += ECHO_AEC_FRAME) {
        const auto count = static_cast<size_t>(std::min<uint64_t>(ECHO_AEC_FRAME, samples - at));
        const auto render_frame = render.ReadFrame(count);
        const auto mic_frame = mic.ReadFrame(count);
        std::memcpy(render_samples.data() + at, render_frame.data(), count * sizeof(int16_t));
        std::memcpy(mic_samples.data() + at, mic_frame.data(), count * sizeof(int16_t));
    }
    // Same core as huiyi_aec.dll: crop the head, pad to drain, return exactly the input count.
    const int status = echo_aec_process_buffer(mode, render_samples.data(), mic_samples.data(),
                                               static_cast<int32_t>(samples), clean_samples.data());
    if (status == ECHO_AEC_INIT_FAILED) throw std::runtime_error("cannot initialize WebRTC EchoCanceller3");
    if (status != ECHO_AEC_OK) throw std::runtime_error("WebRTC EchoCanceller3 processing failed");

    output.Write(clean_samples.data(), static_cast<DWORD>(clean_samples.size() * sizeof(int16_t)));
    output.Publish();

    const uint64_t valid_end = uint64_t{samples} + latency;
    const uint64_t fed = (valid_end + ECHO_AEC_FRAME - 1) / ECHO_AEC_FRAME * ECHO_AEC_FRAME;
    const auto ms = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start);
    std::cout << "WebRTC EchoCanceller3 (AEC3), webrtc-audio-processing 2.1, "
              << (full ? "full" : "linear") << " output: wrote clean-mic.wav\n"
              << "samples=" << samples << " frame_samples=" << ECHO_AEC_FRAME
              << " compensated_delay_samples=" << latency << (full ? " (8 ms)\n" : " (4 ms)\n")
              << "zero_pad_input_samples=" << fed - samples << " discard_output_tail_samples=" << fed - valid_end
              << " elapsed_ms=" << std::fixed << std::setprecision(1) << ms.count() << '\n';
}
}  // namespace

int wmain(int argc, wchar_t** argv) {
    EchoAecMode mode = ECHO_AEC_LINEAR;
    const bool valid_mode = argc == 4 && std::wstring_view(argv[2]) == L"--mode" &&
                            (std::wstring_view(argv[3]) == L"linear" || std::wstring_view(argv[3]) == L"full");
    if ((argc != 2 && !valid_mode) || argv[1][0] == L'\0') {
        std::cerr << "Usage: EchoAec.exe <directory containing render.wav and mic.wav> [--mode linear|full]\n";
        return 2;
    }
    if (valid_mode && std::wstring_view(argv[3]) == L"full") mode = ECHO_AEC_FULL;
    try {
        Run(LocalDirectory(argv[1]), mode);
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "EchoAec: " << error.what() << '\n';
        return 1;
    }
}
