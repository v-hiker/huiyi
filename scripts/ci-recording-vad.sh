#!/usr/bin/env bash
# Run in GitHub Actions. Only fetch the pinned VAD model; the tests do not need ASR weights or audio files.
set -euo pipefail

model_dir="$RUNNER_TEMP/huiyi-recording-models"
mkdir -p "$model_dir"
cd "$model_dir"
curl --fail --silent --show-error --location --retry 3 --max-time 120 \
  https://huggingface.co/csukuangfj/vad/resolve/main/silero_vad.onnx -o silero_vad.onnx
# Match ModelStore's pinned model on every runner.
checksum='a35ebf52fd3ce5f1469b2a36158dba761bc47b973ea3382b3186ca15b1f5af28  silero_vad.onnx'
if command -v sha256sum >/dev/null; then
  sha256sum -c - <<< "$checksum"
else
  shasum -a 256 -c - <<< "$checksum"
fi
printf 'HUIYI_RECORDING_TEST_MODELS=%s\n' "$model_dir" >> "$GITHUB_ENV"
