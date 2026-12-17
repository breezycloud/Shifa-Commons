#!/usr/bin/env bash
set -euo pipefail

# Generate a ready-to-run .env from .env.example with cryptographically random secrets.
# Safe to re-run with --force to rotate credentials cleanly on a fresh installation.

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TEMPLATE="$ROOT_DIR/.env.example"
TARGET="$ROOT_DIR/.env"

if [[ -f "$TARGET" && "${1:-}" != "--force" ]]; then
  echo "Refusing to overwrite existing $TARGET (pass --force to replace)." >&2
  exit 1
fi

rand_b64() {
  openssl rand -base64 "$1" | tr -d '\n'
}

rand_hex() {
  openssl rand -hex "$1" | tr -d '\n'
}

PG_PASS="$(rand_hex 24)"
JWT_KEY="$(rand_b64 48)"
OTP_PEPPER="$(rand_b64 32)"
FIELD_KEY="$(rand_b64 32)"
FILE_KEY="$(rand_b64 32)"
TURN_SECRET="$(rand_hex 24)"
MINIO_PASS="$(rand_hex 20)"

cp "$TEMPLATE" "$TARGET"

python3 - "$TARGET" "$PG_PASS" "$JWT_KEY" "$OTP_PEPPER" "$FIELD_KEY" "$FILE_KEY" "$TURN_SECRET" "$MINIO_PASS" <<'PY'
import pathlib, sys

path, pg, jwt_k, otp, field_k, file_k, turn_s, minio_p = sys.argv[1:]
text = pathlib.Path(path).read_text()
replacements = {
    "POSTGRES_PASSWORD=replace_with_strong_postgres_password": f"POSTGRES_PASSWORD={pg}",
    "JWT_SIGNING_KEY=": f"JWT_SIGNING_KEY={jwt_k}",
    "IDENTITY_OTP_PEPPER=": f"IDENTITY_OTP_PEPPER={otp}",
    "ENCRYPTION_FIELD_KEY=": f"ENCRYPTION_FIELD_KEY={field_k}",
    "FILESTORE_ENCRYPTION_KEY=": f"FILESTORE_ENCRYPTION_KEY={file_k}",
    "CONSULTATIONS_TURN_SECRET=": f"CONSULTATIONS_TURN_SECRET={turn_s}",
}
for old, new in replacements.items():
    assert old in text, f"Missing placeholder {old} in {path}"
    text = text.replace(old, new, 1)

if "MINIO_ROOT_PASSWORD=" not in text:
    text += f"\n# Optional MinIO storage profile credentials\nMINIO_ROOT_USER=shifa\nMINIO_ROOT_PASSWORD={minio_p}\n"

pathlib.Path(path).write_text(text)
PY

chmod 600 "$TARGET"
echo "Generated $TARGET with fresh random keys (mode 0600)."
echo "Review DEPLOYMENT_*, ASSISTANT_PROVIDER, and CORS_ORIGIN_0 before running docker compose."
