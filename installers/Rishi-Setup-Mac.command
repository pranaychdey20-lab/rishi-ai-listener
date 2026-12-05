#!/bin/bash
# Rishi setup for macOS: downloads the latest build, then installs the CLIs and voice models.
set -euo pipefail
repo="pranaychdey20-lab/rishi-ai-listener"
dest="${1:-$HOME/Applications/Rishi}"
tag="${2:-}"
wait_pid="${3:-}"
case "$(/usr/bin/uname -m)" in
  arm64) asset="Rishi-Apple-Silicon.zip" ;;
  x86_64) asset="Rishi-Intel.zip" ;;
  *) echo "Unsupported Mac architecture."; exit 1 ;;
esac
if [[ -n "$wait_pid" ]]; then
  [[ "$wait_pid" =~ ^[1-9][0-9]*$ ]]
  for ((second=0; second<30; second++)); do
    if ! /bin/kill -0 "$wait_pid" 2>/dev/null; then wait_pid=""; break; fi
    /bin/sleep 1
  done
  [[ -z "$wait_pid" ]] || { echo 'Quit Rishi before updating.'; exit 1; }
fi
mkdir -p "$dest"
dest="$(cd "$dest" && pwd -P)"
if /bin/ps -axo comm= | /usr/bin/grep -Fxq "$dest/Rishi.app/Contents/MacOS/Electron"; then
  echo 'Quit Rishi, then run this installer again.'
  exit 1
fi
mkdir -p "$dest/.work"
tmp="$(/usr/bin/mktemp -d "$dest/.work/release.XXXXXX")"
trap '[[ "$tmp" == "$dest"/.work/release.* ]] && /bin/rm -rf "$tmp"' EXIT
route=latest
if [[ -n "$tag" ]]; then
  [[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]
  route="tags/$tag"
fi
meta="$tmp/release.json"
/usr/bin/curl --fail --silent --show-error --location --max-time 30 "https://api.github.com/repos/$repo/releases/$route" -o "$meta"
tag="$(/usr/bin/plutil -extract tag_name raw "$meta")"
[[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]
digest=""
for ((i=0; ; i++)); do
  name="$(/usr/bin/plutil -extract "assets.$i.name" raw "$meta" 2>/dev/null)" || break
  if [[ "$name" == "$asset" ]]; then
    digest="$(/usr/bin/plutil -extract "assets.$i.digest" raw "$meta")"
    break
  fi
done
[[ "$digest" =~ ^sha256:[a-f0-9]{64}$ ]] || { echo 'The release has no verified Mac installer.'; exit 1; }
echo "Installing Rishi $tag in $dest"
/usr/bin/curl --fail --location --retry 2 "https://github.com/$repo/releases/download/$tag/$asset" -o "$tmp/$asset"
printf '%s  %s\n' "${digest#sha256:}" "$tmp/$asset" | /usr/bin/shasum -a 256 -c -
/usr/bin/ditto -x -k "$tmp/$asset" "$dest"
/usr/bin/xattr -dr com.apple.quarantine "$dest/Rishi.app" 2>/dev/null || true
"$dest/Install Rishi.command"
