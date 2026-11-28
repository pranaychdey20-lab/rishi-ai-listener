#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
here="$PWD"
if [[ "${PWD##*/}" == macOS ]]; then cd ..; fi
if [[ "${PWD%/*}" == */macOS ]]; then cd ../..; fi
bin="$PWD/tools/bin"
mkdir -p "$bin"
scratch="$(mktemp -d "$PWD/tools/rishi-install.XXXXXX")"
trap '[[ "$scratch" != "" && "$scratch" == */tools/rishi-install.* ]] && /bin/rm -rf "$scratch"' EXIT
case "$(/usr/bin/uname -m)" in
  arm64) codex=aarch64; claude=arm64; codex_hash=7f4c49c80bae1d0b4e347acfcdf11faa3475d87ae5e65a5eb1261d3c358145ee; claude_hash=5e4d919dbeb17b62cc9bb5d15a40d40099e1403a ;;
  x86_64) codex=x86_64; claude=x64; codex_hash=6a2be05a75ecb88f92baf3e6988ce6efbe1d68341b68dac3ae505c4b8bbce475; claude_hash=2cdf87ca6346b00205752cf3440d935e32daac82 ;;
  *) echo 'Unsupported Mac architecture.'; exit 1 ;;
esac

download() {
  local url="$1" output="$2" algorithm="$3" hash="$4"
  /usr/bin/curl --fail --location --retry 2 "$url" --output "$output"
  printf '%s  %s\n' "$hash" "$output" | /usr/bin/shasum -a "$algorithm" -c -
}
if [[ ! -x "$bin/codex" ]]; then
  archive="codex-$codex-apple-darwin.tar.gz"
  download "https://github.com/openai/codex/releases/download/rust-v0.169.0/$archive" "$scratch/$archive" 256 "$codex_hash"
  mkdir "$scratch/codex"
  /usr/bin/tar -xf "$scratch/$archive" -C "$scratch/codex"
  executable="$(/usr/bin/find "$scratch/codex" -type f \( -name codex -o -name "codex-$codex-apple-darwin" \) -print -quit)"
  [[ -n "$executable" ]]
  /usr/bin/install -m 755 "$executable" "$bin/codex"
fi
if [[ ! -x "$bin/claude" ]]; then
  package="claude-code-darwin-$claude"
  download "https://registry.npmjs.org/@anthropic-ai/$package/-/$package-2.1.332.tgz" "$scratch/claude.tgz" 1 "$claude_hash"
  mkdir "$scratch/claude"
  /usr/bin/tar -xf "$scratch/claude.tgz" -C "$scratch/claude"
  executable="$(/usr/bin/find "$scratch/claude" -type f \( -name claude -o -name claude.exe \) -print -quit)"
  [[ -n "$executable" ]]
  /usr/bin/install -m 755 "$executable" "$bin/claude"
fi
"$bin/codex" --version
"$bin/claude" --version
"$here/Set Up Voice.command"
"$here/Open Rishi.command"
