#!/bin/bash
# Rishi setup for macOS: downloads the latest build, then installs the CLIs and voice models.
set -euo pipefail
repo="pranaychdey20-lab/rishi-ai-listener"
dest="$HOME/Applications/Rishi"
case "$(/usr/bin/uname -m)" in
  arm64) asset="Rishi-Apple-Silicon.zip" ;;
  x86_64) asset="Rishi-Intel.zip" ;;
  *) echo "Unsupported Mac architecture."; exit 1 ;;
esac
echo "Finding the latest Rishi build..."
url="$(/usr/bin/curl --fail --silent --location "https://api.github.com/repos/$repo/releases/latest" \
  | /usr/bin/grep -o "https://[^\"]*/$asset" | /usr/bin/head -n 1)"
[[ -n "$url" ]] || { echo "The latest release has no $asset."; exit 1; }
mkdir -p "$dest"
tmp="$(/usr/bin/mktemp -d)"
trap '/bin/rm -rf "$tmp"' EXIT
echo "Downloading $asset..."
/usr/bin/curl --fail --location --retry 2 "$url" --output "$tmp/$asset"
/usr/bin/pkill -x Rishi 2>/dev/null || true
/usr/bin/ditto -x -k "$tmp/$asset" "$dest"
/usr/bin/xattr -dr com.apple.quarantine "$dest" 2>/dev/null || true
/bin/chmod +x "$dest"/*.command
exec "$dest/Install Rishi.command"