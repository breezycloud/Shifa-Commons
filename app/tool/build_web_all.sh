#!/usr/bin/env bash
# Builds all six Shifa Commons Flutter Web apps with per-flavour titles and manifests.
# Usage:
#   ./app/tool/build_web_all.sh                      # default API=http://localhost:5180, outputs to app/build/web*
#   API=https://api.example.org ./app/tool/build_web_all.sh
#   OUT_MODE=uat API=http://localhost:5181 ./app/tool/build_web_all.sh
set -euo pipefail

APP_DIR="$(cd "$(dirname "$0")/.." && pwd)"
cd "$APP_DIR"

API="${API:-http://localhost:5180}"
BRAND="${BRAND_NAME:-Shifa Commons}"
OUT_MODE="${OUT_MODE:-standard}"

SPECS=(
  "main|web|patient|$BRAND"
  "main_partner|web_partner|partner|$BRAND Pharmacy"
  "main_doctor|web_doctor|doctor|$BRAND Doctor"
  "main_lab|web_lab|lab|$BRAND Lab"
  "main_rider|web_rider|rider|$BRAND Rider"
  "main_admin|web_admin|admin|$BRAND Operations"
)

patch_flavour_meta() {
  local dir="$1" title="$2"
  python3 - "$dir" "$title" <<'PY'
import json, sys
from pathlib import Path

d = Path(sys.argv[1])
title = sys.argv[2]

idx = d / "index.html"
if idx.exists():
    html = idx.read_text()
    html = html.replace("<title>Shifa Commons</title>", f"<title>{title}</title>")
    html = html.replace('content="Shifa Commons"', f'content="{title}"')
    html = html.replace('aria-label="Loading Shifa Commons"', f'aria-label="Loading {title}"')
    html = html.replace("<span>Shifa Commons</span>", f"<span>{title}</span>")
    idx.write_text(html)

mf = d / "manifest.json"
if mf.exists():
    data = json.loads(mf.read_text())
    data["name"] = title
    data["short_name"] = title
    mf.write_text(json.dumps(data, indent=4) + "\n")
PY
}

for spec in "${SPECS[@]}"; do
  IFS='|' read -r entry std_dir uat_name title <<< "$spec"
  if [[ "$OUT_MODE" == "uat" ]]; then
    out="build/uat/$uat_name"
  else
    out="build/$std_dir"
  fi
  echo "== Building $title (lib/$entry.dart -> $out, API=$API)"
  rm -rf "$out"
  flutter build web --no-pub -t "lib/$entry.dart" \
    --dart-define="API_BASE_URL=$API" \
    --dart-define="BRAND_NAME=$BRAND" \
    -o "$out"
  cp -f web/manifest.json "$out/manifest.json"
  cp -f web/favicon.png "$out/favicon.png"
  mkdir -p "$out/icons" && cp -f web/icons/* "$out/icons/"
  patch_flavour_meta "$out" "$title"
done

echo "All 6 $BRAND web apps built cleanly ($OUT_MODE)."
