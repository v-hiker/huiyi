# EchoAec：降低 Windows 回听录音里的外放回声

会译在本机归档回听录音时用系统回环轨作为参考，先消减麦克风轨里的扬声器回声，再混音。处理不改动原始双轨、历史录音或实时字幕。缺少双轨、DLL 不可用、处理失败、超时或退出应用时，保存未经去回声的原混音。原生调用期间异常终止时，下次启动会关闭去回声，并把原始 WAV 保存在 `%LOCALAPPDATA%\HuiYi\recordings.recovered-<时间戳>` 供手动恢复。

## 构建与打包

使用 Windows x64、Python 3.12 或更新版本，以及 Visual Studio 2022 C++ x64 Build Tools（含 Windows SDK 和随附的 Ninja）。以下命令在仓库根目录运行：

```powershell
py -3.14 -B tools/EchoAec/build.py
py -3.14 -B tools/EchoAec/selftest.py
powershell -File scripts/package.ps1
```

`build.py` 将依赖与中间文件放在 `artifacts/EchoDeps/`，生成 `artifacts/EchoAec/huiyi_aec.dll` 和用于自测的 `EchoAec.exe`。构建使用 `/MT` 静态链接 MSVC 运行库，终端用户无需另装 Visual C++ 运行库。用 `artifacts/EchoDeps/pe-inspection.txt` 检查机器架构与依赖。

`package.ps1` 要求 DLL 已生成，将其放在 `HuiYi.exe` 旁边；不分发 `EchoAec.exe`。普通 .NET 构建及发布只在 DLL 存在时复制它。当前 GitHub Actions 的 Windows tag 发布流程没有原生库构建步骤；使用它现有的产物时，会译将保留原混音。要让该流程也发布去回声功能，需在测试与 `dotnet publish` 前生成同一路径下的 DLL，并在 Velopack 打包前确认 `publish/huiyi_aec.dll` 存在。

## 验证原生库

`selftest.py` 生成合成 WAV，用 CLI 和 DLL 分别处理并逐样本对照；覆盖已知延迟、仅远端、仅近端、双讲、尾样本位置、无效参数和并发调用。另验证 CLI 不覆盖现有输出。合成回声用固定滤波器生成，测得的抑制量与真实房间的听感不能直接比较。

也可在独立目录用同一时间线的 `render.wav` 和 `mic.wav` 测试，要求两轨等长、非空，且为 16 kHz 单声道 PCM16：

```powershell
& '.\artifacts\EchoAec\EchoAec.exe' '.\artifacts\echo-sample' --mode full
```

工具生成 `clean-mic.wav`，不覆盖同名文件，不联网或调用识别。CLI 默认使用 `linear`；归档使用 `full`，含 AEC3 的残余回声抑制，双讲时也可能压低近端声音。

## 原生接口

`huiyi_aec.dll` 只导出一个 C 入口，每次调用创建独立的 `EchoCanceller3`，不会跨 ABI 抛出 C++ 异常：

```c
// mode: 0 = linear, 1 = full. All three buffers hold samples of 16 kHz mono PCM16.
// The buffers must not overlap. Return: 0 success, 1 invalid input, 2 init error, 3 processing error.
int __cdecl huiyi_aec_process(int32_t mode, const int16_t* render, const int16_t* mic,
                             int32_t samples, int16_t* clean);
```

`EchoCore.cpp` 每 160 个样本处理一帧，补零冲出尾样本，再裁掉固定算法延迟（`linear` 64 个样本，`full` 128 个样本），保持和输入等长且时间轴一致。固定算法延迟与声学延迟是两回事；工具不校正设备时钟漂移或修复丢块。

## 依赖与许可

脚本校验固定归档的 SHA-256，再以 Meson `--wrap-mode=nodownload` 构建。固定版本、下载地址和校验值见 [`build.py`](build.py)。工具基于 [webrtc-audio-processing 2.1](https://www.freedesktop.org/software/pulseaudio/webrtc-audio-processing/) 和 Abseil 20240722.0。脚本为静态链接移除上游的 `WEBRTC_LIBRARY_IMPL` 和 `WEBRTC_ENABLE_SYMBOL_EXPORT`，用 `huiyi_aec.def` 限定导出表。再分发所需的 BSD 3-Clause、WebRTC 专利条款、Abseil 及 Ooura FFT 声明见仓库的 [`NOTICE`](../../NOTICE)。
