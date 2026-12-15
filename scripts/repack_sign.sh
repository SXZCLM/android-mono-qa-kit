#!/usr/bin/env bash
# Selective ZIP Managed-DLL Repacker + 4-byte Zipalign + Android 11 Safe APK Signer.
# Replaces only assets/bin/Data/Managed/*.dll (preserving original ZIP entry metadata),
# strips stale META-INF signature entries, disables v4 (.idsig) signing to prevent
# Android 11 Incremental Install SELinux denials, and verifies signature integrity.
#
# Usage: repack_sign.sh <base_apk> <output_apk> <dll_dir>
# Required env vars: KEYSTORE, KEY_ALIAS, KEY_PASS
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck disable=SC1091
source "$SCRIPT_DIR/common.sh"

if [ $# -lt 3 ]; then
  echo "Usage: $(basename "$0") <base_apk> <output_apk> <dll_dir>" >&2
  exit 1
fi

BASE_APK="$1"
OUT_APK="$2"
DLL_DIR="$3"

: "${KEYSTORE:?KEYSTORE env var must be set (never hardcode keys in repo)}"
: "${KEY_ALIAS:?KEY_ALIAS env var must be set}"
: "${KEY_PASS:?KEY_PASS env var must be set}"

if [ ! -f "$BASE_APK" ]; then
  echo "[ERR] Base APK not found: $BASE_APK" >&2
  exit 2
fi
if [ ! -f "$KEYSTORE" ]; then
  echo "[ERR] Keystore not found: $KEYSTORE" >&2
  exit 3
fi

mkdir -p "$(dirname "$OUT_APK")"
TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

UNSIGNED_APK="$TMP_DIR/unsigned.apk"
ALIGNED_APK="$TMP_DIR/aligned.apk"

echo "[repack] Base APK : $BASE_APK"
echo "[repack] DLL Dir  : $DLL_DIR"

python3 - "$BASE_APK" "$UNSIGNED_APK" "$DLL_DIR" <<'PYEOF'
import glob
import os
import sys
import zipfile

base_apk, out_apk, dll_dir = sys.argv[1], sys.argv[2], sys.argv[3]

inject_map = {}
if os.path.isdir(dll_dir):
    for p in sorted(glob.glob(os.path.join(dll_dir, "*.dll"))):
        arcname = f"assets/bin/Data/Managed/{os.path.basename(p)}"
        inject_map[arcname] = p

if not inject_map:
    raise SystemExit(f"[ERR] No *.dll files found in {dll_dir}")

print(f"[repack] Replacing/injecting {len(inject_map)} Managed DLL(s):")
for k, v in inject_map.items():
    print(f"  + {k} ({os.path.getsize(v)} bytes)")

replaced = set()
with zipfile.ZipFile(base_apk, "r") as zin, zipfile.ZipFile(out_apk, "w") as zout:
    for info in zin.infolist():
        name = info.filename
        # Strip stale APK v1 signature entries before re-signing
        if name.startswith("META-INF/") and (
            name == "META-INF/MANIFEST.MF"
            or name.endswith((".SF", ".RSA", ".DSA", ".EC"))
        ):
            continue
        if name in inject_map:
            data = open(inject_map[name], "rb").read()
            replaced.add(name)
        else:
            data = zin.read(name)

        new_info = zipfile.ZipInfo(name, date_time=info.date_time)
        new_info.compress_type = info.compress_type
        new_info.external_attr = info.external_attr
        zout.writestr(new_info, data)

    for name, path in inject_map.items():
        if name not in replaced:
            data = open(path, "rb").read()
            new_info = zipfile.ZipInfo(name)
            new_info.compress_type = zipfile.ZIP_DEFLATED
            zout.writestr(new_info, data)
PYEOF

echo "[repack] Aligning APK (4-byte page-aligned)..."
zipalign -f -p 4 "$UNSIGNED_APK" "$ALIGNED_APK"

# Disable v4 (.idsig) whenever supported by installed apksigner to avoid Android 11 SELinux Incremental Install denials
SIGN_ARGS=(
  sign
  --ks "$KEYSTORE"
  --ks-key-alias "$KEY_ALIAS"
  --ks-pass "pass:$KEY_PASS"
  --key-pass "pass:$KEY_PASS"
  --v1-signing-enabled true
  --v2-signing-enabled true
)
VERIFY_ARGS=(verify --verbose)
if [ -n "${MIN_SDK_VERSION:-}" ]; then
  SIGN_ARGS+=(--min-sdk-version "$MIN_SDK_VERSION")
  VERIFY_ARGS+=(--min-sdk-version "$MIN_SDK_VERSION")
fi
if apksigner sign --help 2>&1 | grep -q -- "--v4-signing-enabled"; then
  SIGN_ARGS+=(--v4-signing-enabled false)
fi
SIGN_ARGS+=(--out "$OUT_APK" "$ALIGNED_APK")

echo "[repack] Signing APK (v1/v2 enabled, v4/.idsig disabled)..."
apksigner "${SIGN_ARGS[@]}"
rm -f "${OUT_APK}.idsig"

if [ -f "${OUT_APK}.idsig" ]; then
  echo "[ERR] Hazardous .idsig file still present after signing!" >&2
  exit 4
fi

echo "[repack] Verifying APK signature..."
apksigner "${VERIFY_ARGS[@]}" "$OUT_APK" | head -n 10
echo "[repack] Output ready: $(ls -lh "$OUT_APK")"
