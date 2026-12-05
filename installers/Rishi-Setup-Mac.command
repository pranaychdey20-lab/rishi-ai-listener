#!/bin/bash
# Rishi setup for macOS: downloads the latest build, then installs the CLIs and voice models.
set -euo pipefail
repo="pranaychdey20-lab/rishi-ai-listener"
dest="${1:-$HOME/Applications/Rishi}"
tag="${2:-}"
wait_pid="${3:-}"
in_app="$wait_pid"
case "$(/usr/bin/uname -m)" in
  arm64) label="Apple-Silicon" ;;
  x86_64) label="Intel" ;;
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
download_verified() {
  local asset="$1" digest="" name i
  for ((i=0; ; i++)); do
    name="$(/usr/bin/plutil -extract "assets.$i.name" raw "$meta" 2>/dev/null)" || break
    if [[ "$name" == "$asset" ]]; then
      digest="$(/usr/bin/plutil -extract "assets.$i.digest" raw "$meta")" || return 1
      break
    fi
  done
  [[ "$digest" =~ ^sha256:[a-f0-9]{64}$ ]] || return 1
  /usr/bin/curl --fail --location --retry 2 "https://github.com/$repo/releases/download/$tag/$asset" -o "$tmp/$asset" || return 1
  printf '%s  %s\n' "${digest#sha256:}" "$tmp/$asset" | /usr/bin/shasum -a 256 -c -
}

apply_patch() {
  local base="$1" asset="Rishi-Patch-$label-$1.zip" app="$dest/Rishi.app" next="$tmp/Rishi.app" file
  [[ ! -L "$app" ]] || return 1
  download_verified "$asset" || return 1
  /usr/bin/unzip -Z1 "$tmp/$asset" > "$tmp/paths" || return 1
  /usr/bin/awk '
    $0 !~ /^Rishi[.]app\/Contents\/Resources\/app\/[a-zA-Z0-9_ .@+(),\/-]+$/ ||
    $0 ~ /(^|\/)\.\.?($|\/)/ || paths[tolower($0)]++ { bad=1 }
    $0 == "Rishi.app/Contents/Resources/app/version.txt" { version=1 }
    END { exit (bad || !version) }
  ' "$tmp/paths" || return 1
  /usr/bin/ditto "$app" "$next" || return 1
  /usr/bin/ditto -x -k "$tmp/$asset" "$tmp" || return 1
  [[ "$(/bin/cat "$next/Contents/Resources/app/version.txt")" == "$tag" ]] || return 1
  while IFS= read -r -d '' file; do
    /usr/bin/codesign --force --sign - "$file" || return 1
  done < <(/usr/bin/find "$next/Contents/Resources/app" -type f \( -name '*.node' -o -name '*.dylib' -o -name whisper-cli -o -name pdf-text \) -print0)
  /usr/bin/codesign --force --deep --sign - "$next" || return 1
  /usr/bin/codesign --verify --deep "$next" || return 1
  /bin/mv "$app" "$tmp/previous.app" || return 1
  if ! /bin/mv "$next" "$app"; then
    /bin/mv "$tmp/previous.app" "$app" || return 2
    return 1
  fi
  /usr/bin/open "$app"
}

version_file="$dest/Rishi.app/Contents/Resources/app/version.txt"
if [[ -n "$in_app" && -f "$version_file" ]]; then
  base="$(/bin/cat "$version_file")"
  if [[ "$base" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
    if apply_patch "$base"; then exit 0; fi
    if [[ ! -d "$dest/Rishi.app" && -d "$tmp/previous.app" ]]; then
      trap - EXIT
      echo "Could not restore the previous app. It is saved in $tmp/previous.app."
      exit 1
    fi
    echo 'Using the full update.'
  fi
fi
asset="Rishi-$label.zip"
echo "Installing Rishi $tag in $dest"
download_verified "$asset" || { echo 'The release has no verified Mac installer.'; exit 1; }
/usr/bin/ditto -x -k "$tmp/$asset" "$dest"
/usr/bin/xattr -dr com.apple.quarantine "$dest/Rishi.app" 2>/dev/null || true
"$dest/Install Rishi.command"
