#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
bundle="$PWD/Rishi.app"
if [[ ! -d "$bundle" ]]; then printf 'Keep this launcher next to Rishi.app.\n'; exit 1; fi
if ! /usr/bin/codesign --verify --deep "$bundle" >/dev/null 2>&1; then
  while IFS= read -r -d '' file; do
    /usr/bin/codesign --force --sign - "$file"
  done < <(/usr/bin/find "$bundle/Contents/Resources/app" -type f \( -name '*.node' -o -name '*.dylib' -o -name 'whisper-cli' -o -name 'pdf-text' \) -print0)
  /usr/bin/codesign --force --deep --sign - "$bundle"
  /usr/bin/codesign --verify --deep "$bundle"
fi
/usr/bin/open "$bundle"
