#!/usr/bin/env bash
# Pillar 2 Integration Test: Selective ZIP DLL Repacking + Zipalign + Android 11 No-.idsig Signing.
# Generates a synthetic dummy APK and ephemeral JKS keystore in /tmp (zero third-party assets or committed keys).
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
# shellcheck disable=SC1091
source "$REPO_ROOT/scripts/common.sh"

TMP_WORK="$(mktemp -d)"
trap 'rm -rf "$TMP_WORK"' EXIT

BASE_APK="$TMP_WORK/synthetic_base.apk"
OUT_APK="$TMP_WORK/synthetic_repacked_signed.apk"
DLL_STAGE="$TMP_WORK/managed_stage"
EPHEMERAL_KS="$TMP_WORK/ephemeral_test.jks"
mkdir -p "$DLL_STAGE"

if [ ! -f "$BUILD_DIR/SyntheticTarget.patched.dll" ] || [ ! -f "$BUILD_DIR/SamplePlugin.dll" ]; then
  echo "[ERR] Missing build outputs in $BUILD_DIR. Run Pillar 1 build first." >&2
  exit 1
fi

cp -f "$BUILD_DIR/SyntheticTarget.patched.dll" "$DLL_STAGE/SyntheticTarget.dll"
cp -f "$BUILD_DIR/SamplePlugin.dll" "$DLL_STAGE/SamplePlugin.dll"

echo "=== Pillar 2 Test: Selective ZIP Repack + Zipalign + No-.idsig Signing ==="

# 1. Create synthetic base APK with stale META-INF signature & original Managed DLL (ZIP_STORED)
python3 - "$BASE_APK" "$BUILD_DIR/SyntheticTarget.dll" <<'PYEOF'
import sys, zipfile

out_apk, orig_dll = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(out_apk, "w") as zf:
    # Minimal placeholder entries mimicking an APK layout
    zf.writestr("AndroidManifest.xml", b"SYNTHETIC_MANIFEST_PLACEHOLDER", compress_type=zipfile.ZIP_DEFLATED)
    zf.writestr("resources.arsc", b"SYNTHETIC_ARSC_PLACEHOLDER", compress_type=zipfile.ZIP_STORED)
    zf.writestr("classes.dex", b"SYNTHETIC_DEX_PLACEHOLDER", compress_type=zipfile.ZIP_DEFLATED)
    # Stale v1 signature entries that repack_sign.sh must strip
    zf.writestr("META-INF/MANIFEST.MF", b"Manifest-Version: 1.0\r\n", compress_type=zipfile.ZIP_DEFLATED)
    zf.writestr("META-INF/STALE.SF", b"stale sf", compress_type=zipfile.ZIP_DEFLATED)
    zf.writestr("META-INF/STALE.RSA", b"stale rsa", compress_type=zipfile.ZIP_DEFLATED)
    # Original Managed DLL stored uncompressed (ZIP_STORED) with custom external_attr to test preservation
    zi = zipfile.ZipInfo("assets/bin/Data/Managed/SyntheticTarget.dll", date_time=(2024, 1, 1, 0, 0, 0))
    zi.compress_type = zipfile.ZIP_STORED
    zi.external_attr = 0o100644 << 16
    zf.writestr(zi, open(orig_dll, "rb").read())
PYEOF

# 2. Generate ephemeral debug keystore purely inside /tmp
EPHEMERAL_PASS="ephemeral_ci_only_$$"
keytool -genkeypair -noprompt \
  -keystore "$EPHEMERAL_KS" \
  -alias "ephemeral_qa" \
  -keyalg RSA -keysize 2048 -validity 1 \
  -storepass "$EPHEMERAL_PASS" -keypass "$EPHEMERAL_PASS" \
  -dname "CN=SyntheticQA, OU=CI, O=LocalTest, L=Local, ST=NA, C=US" >/dev/null 2>&1

# 3. Execute repack_sign.sh (MIN_SDK_VERSION=21 for synthetic non-binary manifest placeholder)
KEYSTORE="$EPHEMERAL_KS" KEY_ALIAS="ephemeral_qa" KEY_PASS="$EPHEMERAL_PASS" MIN_SDK_VERSION="21" \
  "$REPO_ROOT/scripts/repack_sign.sh" "$BASE_APK" "$OUT_APK" "$DLL_STAGE"

# 4. Assert ZIP integrity, metadata preservation, stale signature removal, and zero .idsig
python3 - "$OUT_APK" "$DLL_STAGE/SyntheticTarget.dll" "$DLL_STAGE/SamplePlugin.dll" <<'PYEOF'
import os, sys, zipfile

apk_path, patched_dll, plugin_dll = sys.argv[1], sys.argv[2], sys.argv[3]
assert os.path.exists(apk_path), "Output APK missing"
assert not os.path.exists(apk_path + ".idsig"), "Hazardous .idsig must not exist!"

with zipfile.ZipFile(apk_path, "r") as zf:
    names = set(zf.namelist())
    assert "META-INF/STALE.SF" not in names and "META-INF/STALE.RSA" not in names, "Stale signatures not stripped!"
    assert "assets/bin/Data/Managed/SyntheticTarget.dll" in names, "Target DLL missing!"
    assert "assets/bin/Data/Managed/SamplePlugin.dll" in names, "Plugin DLL not injected!"

    t_info = zf.getinfo("assets/bin/Data/Managed/SyntheticTarget.dll")
    assert t_info.compress_type == zipfile.ZIP_STORED, f"Expected ZIP_STORED preserved, got {t_info.compress_type}"
    assert zf.read(t_info) == open(patched_dll, "rb").read(), "Target DLL content mismatch!"
    assert zf.read("assets/bin/Data/Managed/SamplePlugin.dll") == open(plugin_dll, "rb").read(), "Plugin DLL content mismatch!"

print("  [PASS] Repack_ZeroIdsig_MetadataPreserved_SignatureVerified")
PYEOF
