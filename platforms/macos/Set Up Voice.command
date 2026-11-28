#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
if [[ "${PWD##*/}" == macOS ]]; then cd ..; fi
if [[ "${PWD%/*}" == */macOS ]]; then cd ../..; fi
tools="$PWD/tools"
mkdir -p "$tools/whisper" "$tools/sherpa/nemotron"
scratch="$(mktemp -d "$tools/voice-setup.XXXXXX")"
trap '[[ "$scratch" == "$tools"/voice-setup.* ]] && /bin/rm -rf "$scratch"' EXIT

download() {
  local url="$1" output="$2" hash="$3"
  /usr/bin/curl --fail --location --retry 2 "$url" --output "$output"
  printf '%s  %s\n' "$hash" "$output" | /usr/bin/shasum -a 256 -c -
}

model='ggml-large-v3-turbo-q5_0.bin'
if [[ ! -s "$tools/whisper/$model" ]]; then
  download "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/$model" "$scratch/$model" \
    '394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2'
  mv "$scratch/$model" "$tools/whisper/$model"
fi

nemotron='sherpa-onnx-nemotron-speech-streaming-en-0.6b-560ms-int8-2026-04-25'
dest="$tools/sherpa/nemotron"
if [[ ! -s "$dest/$nemotron/encoder.int8.onnx" || ! -s "$dest/$nemotron/decoder.int8.onnx" ||
      ! -s "$dest/$nemotron/joiner.int8.onnx" || ! -s "$dest/$nemotron/tokens.txt" ]]; then
  download "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/$nemotron.tar.bz2" "$scratch/nemotron.tar.bz2" \
    '78e2b79fcf7271553a74402a76b771b09ea40117a39566a79f52235b23db6358'
  /usr/bin/tar -xf "$scratch/nemotron.tar.bz2" -C "$scratch"
  if [[ -d "$dest/$nemotron" ]]; then
    for file in encoder.int8.onnx decoder.int8.onnx joiner.int8.onnx tokens.txt; do
      mv "$scratch/$nemotron/$file" "$dest/$nemotron/$file"
    done
  else
    mv "$scratch/$nemotron" "$dest/"
  fi
fi
printf '\nBoth transcription models are ready in %s.\n' "$tools"
