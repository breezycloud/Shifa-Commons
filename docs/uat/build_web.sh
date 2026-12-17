#!/usr/bin/env bash
# Builds the six Shifa web apps against the UAT API (default http://localhost:5181) into app/build/uat/<name>.
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
OUT_MODE=uat API="${API:-http://localhost:5181}" "$SCRIPT_DIR/../../app/tool/build_web_all.sh"
