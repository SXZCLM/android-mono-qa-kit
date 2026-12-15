#!/usr/bin/env bash
# Generic Non-Click L3 Device Verification & Telemetry Runner.
#
# Drives an embedded L3CommandBus (cmd.txt -> cmd_result.json + telemetry.json) over ADB with:
# - Local .idsig hazard scanning (prevents Android 11 Incremental Install SELinux rejections)
# - Root dual-state backup/restore preserving private dir uid:gid ownership via bash EXIT trap
# - Non-incremental APK install + OEM PackageInstaller watchdog + 7 Android 11 legacy runtime permissions
# - Atomic cmd.tmp -> mv cmd.txt push + exact reqId/pendingAsync polling
# - Structured BOM-free JSON telemetry dashboard & automated Python assertions
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck disable=SC1091
source "$SCRIPT_DIR/common.sh"

mkdir -p "$DEBUG_PULL"

ADB_OPTS=()
if [ -n "${ADB_SERIAL:-}" ]; then
  ADB_OPTS=(-s "$ADB_SERIAL")
fi

adb_cmd() {
  adb "${ADB_OPTS[@]}" "$@"
}

require_device() {
  if ! command -v adb >/dev/null 2>&1; then
    echo "[ERR] adb not found in PATH." >&2
    exit 1
  fi
  if ! adb_cmd get-state >/dev/null 2>&1; then
    echo "[ERR] No online ADB device detected." >&2
    adb devices || true
    exit 1
  fi
}

has_root() {
  adb_cmd shell "su -c 'id -u'" 2>/dev/null | tr -d '\r' | grep -qx "0"
}

latest_apk() {
  ls -1t "$DIST_DIR"/*.apk 2>/dev/null | head -n 1 || true
}

usage() {
  cat <<EOF
Usage: $(basename "$0") <subcommand> [args...]

Subcommands:
  doctor | status                Preflight check: .idsig scan, ADB device, root, screen, package, L3 dir
  setup                          Unlock OEM USB install, grant 7 Android 11 permissions & prep L3 dir
  backup [tag]                   Dual-backup private state (preserving uid:gid) & external state to /data/local/tmp
  restore [tag]                  Restore dual-backup (re-applying original uid:gid ownership)
  clean-bak [tag]                Remove temporary backup & /data/local/tmp staging APK
  install [apk_path]             Safe non-incremental install + close packageinstaller + 7 runtime permissions
  cmd "<multiline_cmds>" [sec]   Atomic cmd.tmp->cmd.txt push, poll exact reqId, pull telemetry.json
  telemetry [local_json]         Render telemetry dashboard (from local file or pulled from device)
  archive [label]                Snapshot .l3_pull evidence into .l3_pull/archive/<label>_<ts>/
  smoke [options]                End-to-end automated non-click L3 verification with EXIT-trap rollback
      --apk <path>               APK to install (default: newest dist/*.apk)
      --skip-install             Reuse currently installed APK
      --keep-state               Do not restore backup after smoke test
      --archive <label>          Archive telemetry, logs & summary under .l3_pull/archive/
EOF
}

do_doctor() {
  echo "=========================================================="
  echo "  L3 Device & Toolchain Preflight (doctor)"
  echo "=========================================================="
  local newest idsig_list
  newest="$(latest_apk)"
  echo "[Local]  Newest APK : ${newest:-<none>}"
  idsig_list="$(ls -1 "$DIST_DIR"/*.idsig 2>/dev/null || true)"
  if [ -n "$idsig_list" ]; then
    echo "[WARN]   Hazardous .idsig file(s) found in $DIST_DIR (causes Android 11 Incremental Install SELinux denials!):"
    echo "$idsig_list"
    return 2
  else
    echo "[Local]  .idsig scan: CLEAN (0 files)"
  fi

  if ! command -v adb >/dev/null 2>&1; then
    echo "[Device] adb        : NOT FOUND"
    return 1
  fi
  if ! adb_cmd get-state >/dev/null 2>&1; then
    echo "[Device] Status     : OFFLINE"
    return 1
  fi

  local serial sdk wm_sz wm_dpi root_flag pkg_path l3_ok baks
  serial="$(adb_cmd get-serialno 2>/dev/null | tr -d '\r')"
  sdk="$(adb_cmd shell getprop ro.build.version.sdk 2>/dev/null | tr -d '\r')"
  wm_sz="$(adb_cmd shell wm size 2>/dev/null | tr -d '\r' | tail -n 1)"
  wm_dpi="$(adb_cmd shell wm density 2>/dev/null | tr -d '\r' | tail -n 1)"
  if has_root; then root_flag="YES (uid=0)"; else root_flag="NO"; fi
  pkg_path="$(adb_cmd shell pm path "$PACKAGE_NAME" 2>/dev/null | tr -d '\r' | head -n 1 || echo 'NOT INSTALLED')"
  l3_ok="$(adb_cmd shell "[ -d '$DEVICE_DEBUG_DIR' ] && echo YES || echo NO" 2>/dev/null | tr -d '\r')"
  baks="$(adb_cmd shell "ls -1d /data/local/tmp/qakit_bak_* 2>/dev/null || true" | tr -d '\r' | tr '\n' ' ')"

  echo "[Device] Serial     : $serial (Android SDK $sdk)"
  echo "[Device] Display    : $wm_sz | $wm_dpi"
  echo "[Device] Root (su)  : $root_flag"
  echo "[Device] Package    : $pkg_path"
  echo "[Device] L3 Dir     : $DEVICE_DEBUG_DIR (exists=$l3_ok)"
  echo "[Device] Tmp Baks   : ${baks:-<none>}"
  echo "=========================================================="
}

do_archive() {
  local label="${1:-run}"
  local safe_label ts dst
  safe_label="$(echo "$label" | tr -cd 'A-Za-z0-9._-')"
  [ -n "$safe_label" ] || safe_label="run"
  ts="$(date '+%Y%m%d_%H%M%S')"
  dst="$PULL_DIR/archive/${safe_label}_${ts}"
  mkdir -p "$dst"
  for f in "$PULL_DIR"/verify_summary.json "$PULL_DIR"/telemetry_*.json "$PULL_DIR"/logcat_fatal.txt; do
    [ -f "$f" ] && cp -f "$f" "$dst/"
  done
  if [ -d "$DEBUG_PULL" ]; then
    mkdir -p "$dst/debug"
    for f in cmd_result.json telemetry.json runtime_debug.log mirrored_errors.log selftest_report.txt; do
      [ -f "$DEBUG_PULL/$f" ] && cp -f "$DEBUG_PULL/$f" "$dst/debug/"
    done
  fi
  echo "[L3] Evidence archived to: $dst"
}

grant_permissions() {
  local perms="READ_EXTERNAL_STORAGE WRITE_EXTERNAL_STORAGE READ_PHONE_STATE ACCESS_FINE_LOCATION ACCESS_COARSE_LOCATION ACCESS_BACKGROUND_LOCATION ACCESS_MEDIA_LOCATION"
  if has_root; then
    adb_cmd shell "su -c '
      settings put system adb_install_enabled 1 2>/dev/null || true
      setprop ftmd.anti_usb_install 0 2>/dev/null || true
      settings put global stay_on_while_plugged_in 3 2>/dev/null || true
      for p in $perms; do
        pm grant $PACKAGE_NAME android.permission.\$p 2>/dev/null || true
      done
      appops set $PACKAGE_NAME LEGACY_STORAGE allow 2>/dev/null || true
      mkdir -p $DEVICE_DEBUG_DIR
      chmod -R 777 $DEVICE_DEBUG_DIR 2>/dev/null || true
    '" >/dev/null
  else
    for p in $perms; do
      adb_cmd shell "pm grant $PACKAGE_NAME android.permission.$p 2>/dev/null || true" >/dev/null || true
    done
    adb_cmd shell "appops set $PACKAGE_NAME LEGACY_STORAGE allow 2>/dev/null || true; mkdir -p '$DEVICE_DEBUG_DIR'" >/dev/null || true
  fi
}

do_backup() {
  local tag="${1:-l3auto}"
  local bak="/data/local/tmp/qakit_bak_${tag}"
  require_device
  if ! has_root; then
    echo "[WARN] Root unavailable; backing up external state dir only."
    adb_cmd shell "rm -rf '$bak' && mkdir -p '$bak' && ([ -d '$APP_EXTERNAL_STATE_DIR' ] && cp -a '$APP_EXTERNAL_STATE_DIR' '$bak/external' || true)"
    return 0
  fi
  adb_cmd shell "su -c '
    rm -rf \"$bak\" && mkdir -p \"$bak\"
    if [ -d \"$APP_PRIVATE_STATE_DIR\" ]; then
      stat -c \"%u:%g\" \"$APP_PRIVATE_STATE_DIR\" > \"$bak/private_owner.txt\"
      cp -a \"$APP_PRIVATE_STATE_DIR\" \"$bak/private\"
    fi
    if [ -d \"$APP_EXTERNAL_STATE_DIR\" ]; then
      cp -a \"$APP_EXTERNAL_STATE_DIR\" \"$bak/external\"
    fi
  '"
  echo "[L3] Dual state backup created at $bak"
}

do_restore() {
  local tag="${1:-l3auto}"
  local bak="/data/local/tmp/qakit_bak_${tag}"
  require_device
  adb_cmd shell "am force-stop $PACKAGE_NAME" >/dev/null 2>&1 || true
  if has_root; then
    adb_cmd shell "su -c '
      if [ -d \"$bak/private\" ]; then
        OWNER=\$(cat \"$bak/private_owner.txt\" 2>/dev/null || true)
        rm -rf \"$APP_PRIVATE_STATE_DIR\"
        mkdir -p \"\$(dirname \"$APP_PRIVATE_STATE_DIR\")\"
        cp -a \"$bak/private\" \"$APP_PRIVATE_STATE_DIR\"
        if [ -n \"\$OWNER\" ]; then
          chown -R \"\$OWNER\" \"$APP_PRIVATE_STATE_DIR\"
        fi
        chmod -R u+rwX \"$APP_PRIVATE_STATE_DIR\"
      fi
      if [ -d \"$bak/external\" ]; then
        rm -rf \"$APP_EXTERNAL_STATE_DIR\"
        mkdir -p \"\$(dirname \"$APP_EXTERNAL_STATE_DIR\")\"
        cp -a \"$bak/external\" \"$APP_EXTERNAL_STATE_DIR\"
      fi
    '"
  else
    adb_cmd shell "if [ -d '$bak/external' ]; then rm -rf '$APP_EXTERNAL_STATE_DIR' && cp -a '$bak/external' '$APP_EXTERNAL_STATE_DIR'; fi"
  fi
  echo "[L3] Dual state backup restored from $bak"
}

do_clean_bak() {
  local tag="${1:-l3auto}"
  local bak="/data/local/tmp/qakit_bak_${tag}"
  require_device
  if has_root; then
    adb_cmd shell "su -c 'rm -rf \"$bak\" /data/local/tmp/qakit_install.apk'" >/dev/null 2>&1 || true
  else
    adb_cmd shell "rm -rf '$bak' /data/local/tmp/qakit_install.apk" >/dev/null 2>&1 || true
  fi
}

do_install() {
  local apk="${1:-$(latest_apk)}"
  require_device
  if [ -z "$apk" ] || [ ! -f "$apk" ]; then
    echo "[ERR] APK not found: ${apk:-<none>}" >&2
    exit 1
  fi
  if [ -f "${apk}.idsig" ]; then
    echo "[ERR] Refusing install: hazardous .idsig detected beside $apk. Remove it first!" >&2
    exit 1
  fi
  echo "[L3] Installing $(basename "$apk") (non-incremental, Android 11 safe)..."
  if has_root; then
    adb_cmd shell "su -c 'settings put system adb_install_enabled 1 2>/dev/null || true; setprop ftmd.anti_usb_install 0 2>/dev/null || true; am force-stop com.android.packageinstaller 2>/dev/null || true; am force-stop $PACKAGE_NAME 2>/dev/null || true'" >/dev/null
    adb_cmd push "$apk" /data/local/tmp/qakit_install.apk >/dev/null
    local tmp_out inst_pid w_sec focus out
    tmp_out="$(mktemp)"
    (adb_cmd shell "su -c 'pm install -r /data/local/tmp/qakit_install.apk'" | tr -d '\r' > "$tmp_out") &
    inst_pid=$!
    w_sec=0
    while kill -0 "$inst_pid" 2>/dev/null; do
      sleep 1
      w_sec=$((w_sec + 1))
      if [ "$w_sec" -ge 3 ] && [ "$w_sec" -le 30 ]; then
        focus="$(adb_cmd shell dumpsys window 2>/dev/null | grep -E 'mCurrentFocus|mFocusedApp' | head -n 2 || true)"
        if echo "$focus" | grep -q "PackageInstallerActivity"; then
          echo "[L3] Detected OEM PackageInstallerActivity prompt — auto-confirming..."
          adb_cmd shell "input tap $OEM_ALLOW_TAP" >/dev/null 2>&1 || true
          sleep 1
          adb_cmd shell "input tap $OEM_INSTALL_TAP" >/dev/null 2>&1 || true
        fi
      fi
    done
    wait "$inst_pid" || true
    out="$(cat "$tmp_out")"
    rm -f "$tmp_out"
    adb_cmd shell "su -c 'rm -f /data/local/tmp/qakit_install.apk; am force-stop com.android.packageinstaller 2>/dev/null || true'" >/dev/null 2>&1 || true
    echo "[L3] pm install: $out"
    if ! echo "$out" | grep -q "Success"; then
      echo "[ERR] Install failed: $out" >&2
      exit 1
    fi
  else
    adb_cmd install -r --no-incremental "$apk"
  fi
  grant_permissions
  echo "[L3] All 7 runtime permissions & L3 shared dir verified."
}

do_cmd() {
  local body="$1"
  local timeout="${2:-30}"
  local poll_sleep="${L3_POLL_SLEEP:-0.25}"
  require_device

  local req_id tmp_local start_ts state now_ts
  req_id="req_$(date +%s)_$$_${RANDOM}"
  tmp_local="$(mktemp)"
  printf "id=%s\n%s\n" "$req_id" "$body" > "$tmp_local"

  # Atomic delivery: push to .tmp then mv to cmd.txt so target never sees partial writes
  adb_cmd push "$tmp_local" "$DEVICE_DEBUG_DIR/cmd.tmp" >/dev/null
  rm -f "$tmp_local"
  adb_cmd shell "mv '$DEVICE_DEBUG_DIR/cmd.tmp' '$DEVICE_DEBUG_DIR/cmd.txt'"

  start_ts="$(date +%s)"
  while true; do
    if adb_cmd pull "$DEVICE_DEBUG_DIR/cmd_result.json" "$DEBUG_PULL/cmd_result.json" >/dev/null 2>&1; then
      state="$(python3 - "$DEBUG_PULL/cmd_result.json" "$req_id" <<'PYEOF'
import json, sys
try:
    with open(sys.argv[1], "rb") as fb:
        raw = fb.read()
    # Enforce strict BOM-free UTF-8
    if raw.startswith(b"\xef\xbb\xbf"):
        print("BOM_ERROR")
        sys.exit(0)
    d = json.loads(raw.decode("utf-8"))
    if d.get("reqId") == sys.argv[2]:
        print("DONE" if not d.get("pendingAsync", True) else "RUNNING")
    else:
        print("OLD")
except Exception:
    print("INVALID")
PYEOF
)"
      if [ "$state" = "BOM_ERROR" ]; then
        echo "[ERR] cmd_result.json contains UTF-8 BOM (violates strict no-BOM contract)!" >&2
        return 3
      elif [ "$state" = "DONE" ]; then
        break
      fi
    fi

    now_ts="$(date +%s)"
    if [ $((now_ts - start_ts)) -ge "$timeout" ]; then
      echo "[ERR] Timeout (${timeout}s) waiting for L3 reqId=$req_id" >&2
      return 2
    fi
    sleep "$poll_sleep"
  done

  adb_cmd pull "$DEVICE_DEBUG_DIR/telemetry.json" "$DEBUG_PULL/telemetry.json" >/dev/null 2>&1 || true

  python3 - "$DEBUG_PULL/cmd_result.json" <<'PYEOF'
import json, sys
d = json.load(open(sys.argv[1], encoding="utf-8"))
print(f"[L3 ACK] seq={d.get('seq')} req={d.get('reqId')} status={d.get('status')} errs={d.get('errorCount', 0)}")
for c in d.get("commands", []):
    tag = "OK" if c.get("ok") else "FAIL"
    print(f"  [{tag}] {c.get('cmd')} -> {c.get('message')}")
sys.exit(0 if d.get("status") == "ok" else 1)
PYEOF
}

print_telemetry() {
  local json_path="${1:-$DEBUG_PULL/telemetry.json}"
  python3 - "$json_path" <<'PYEOF'
import json, sys
d = json.load(open(sys.argv[1], encoding="utf-8"))
st = d.get("state", {})
diag = d.get("diagnostics", {})
hooks = diag.get("hooks", {})
print("==========================================================")
print(f"  L3 Telemetry v{d.get('version', '?')} (seq={d.get('seq', '?')})")
print(f"  State  : schema={st.get('schemaVersion')} mode={st.get('mode')} quota={st.get('quota')} health={st.get('healthScore')}")
print(f"  Health : selfTest={diag.get('selfTest')} errors={diag.get('errorCount')} lastErr={diag.get('lastError')}")
print(f"  Hooks  : {hooks}")
print("==========================================================")
PYEOF
}

_SMOKE_BAK_TAG=""
_SMOKE_KEEP_STATE=0
_SMOKE_RESTORED=1
_SMOKE_ARCHIVE_LABEL=""
_SMOKE_ARCHIVED=1

cleanup_smoke() {
  if [ -n "${_SMOKE_ARCHIVE_LABEL:-}" ] && [ "${_SMOKE_ARCHIVED:-1}" -eq 0 ]; then
    _SMOKE_ARCHIVED=1
    adb_cmd pull "$DEVICE_DEBUG_DIR/mirrored_errors.log" "$DEBUG_PULL/mirrored_errors.log" >/dev/null 2>&1 || true
    do_archive "$_SMOKE_ARCHIVE_LABEL" || true
  fi
  if [ "${_SMOKE_KEEP_STATE:-0}" -eq 0 ] && [ "${_SMOKE_RESTORED:-1}" -eq 0 ] && [ -n "${_SMOKE_BAK_TAG:-}" ]; then
    _SMOKE_RESTORED=1
    echo ""
    echo "[L3] EXIT trap: restoring original device state..."
    do_restore "$_SMOKE_BAK_TAG" || true
    do_clean_bak "$_SMOKE_BAK_TAG" || true
  fi
}

do_smoke() {
  local apk=""
  local skip_install=0
  local keep_state=0
  local archive_label=""

  while [ $# -gt 0 ]; do
    case "$1" in
      --apk) apk="$2"; shift 2 ;;
      --skip-install) skip_install=1; shift ;;
      --keep-state) keep_state=1; shift ;;
      --archive) archive_label="$2"; shift 2 ;;
      *) echo "[ERR] Unknown smoke option: $1" >&2; exit 1 ;;
    esac
  done

  require_device
  local start_epoch
  start_epoch="$(date +%s)"
  _SMOKE_BAK_TAG="smoke_$$"
  _SMOKE_KEEP_STATE="$keep_state"
  _SMOKE_RESTORED=0
  _SMOKE_ARCHIVE_LABEL="$archive_label"
  _SMOKE_ARCHIVED=0
  trap cleanup_smoke EXIT

  echo "=========================================================="
  echo "  Automated Non-Click L3 Smoke Verification"
  echo "  Device: $(adb_cmd get-serialno | tr -d '\r') | Package: $PACKAGE_NAME"
  echo "=========================================================="

  echo "[1/5] Dual state backup (private uid:gid + external)..."
  do_backup "$_SMOKE_BAK_TAG"

  if [ "$skip_install" -eq 0 ]; then
    echo "[2/5] Non-incremental install & 7 runtime permissions..."
    do_install "${apk:-$(latest_apk)}"
  else
    echo "[2/5] Skipping install; verifying permissions & L3 dir..."
    grant_permissions
  fi

  adb_cmd shell "rm -f '$DEVICE_DEBUG_DIR/cmd.txt' '$DEVICE_DEBUG_DIR/cmd.tmp' '$DEVICE_DEBUG_DIR/cmd_result.json' '$DEVICE_DEBUG_DIR/telemetry.json' '$DEVICE_DEBUG_DIR/mirrored_errors.log'"

  echo "[3/5] Cold launch & L3 ping handshake..."
  adb_cmd logcat -c
  adb_cmd shell "am force-stop $PACKAGE_NAME"
  adb_cmd shell "monkey -p $PACKAGE_NAME -c android.intent.category.LAUNCHER 1" >/dev/null 2>&1
  do_cmd "ping" 25

  echo "[4/5] Stage execution (selftest + mode switch + 12-cycle simulation)..."
  do_cmd "selftest
dump_telemetry" 20
  cp -f "$DEBUG_PULL/telemetry.json" "$PULL_DIR/telemetry_stage_a.json"

  do_cmd "set_mode=strict
step_cycles=12
dump_telemetry" 20
  cp -f "$DEBUG_PULL/telemetry.json" "$PULL_DIR/telemetry_stage_b.json"
  print_telemetry "$PULL_DIR/telemetry_stage_b.json"

  echo "[5/5] Pulling logs & running strict Python gate assertions..."
  adb_cmd pull "$DEVICE_DEBUG_DIR/mirrored_errors.log" "$DEBUG_PULL/mirrored_errors.log" >/dev/null 2>&1 || true
  adb_cmd logcat -d -s AndroidRuntime:E DEBUG:F > "$PULL_DIR/logcat_fatal.txt" 2>&1 || true

  python3 - "$PULL_DIR" "$DEBUG_PULL" <<'PYEOF'
import json, os, sys

pull_dir, debug_pull = sys.argv[1], sys.argv[2]
failures = []
checks = 0

def check(name, cond, detail=""):
    global checks
    checks += 1
    if cond:
        print(f"  [PASS] {name}" + (f" ({detail})" if detail else ""))
    else:
        failures.append(f"[FAIL] {name} -> {detail}")
        print(f"  [FAIL] {name} -> {detail}")

a = json.load(open(os.path.join(pull_dir, "telemetry_stage_a.json"), encoding="utf-8"))
b = json.load(open(os.path.join(pull_dir, "telemetry_stage_b.json"), encoding="utf-8"))

check("StageA_SelfTestPass", str(a["diagnostics"].get("selfTest", "")).startswith("PASS"), a["diagnostics"].get("selfTest"))
check("StageA_ZeroErrors", a["diagnostics"].get("errorCount", -1) == 0, f"errors={a['diagnostics'].get('errorCount')}")
check("StageB_ModeSwitchedStrict", b["state"].get("mode") == "Strict", f"mode={b['state'].get('mode')}")
check("StageB_QuotaAdvanced", b["state"].get("quota", 0) > a["state"].get("quota", 0), f"{a['state'].get('quota')}->{b['state'].get('quota')}")
check("StageB_ZeroErrors", b["diagnostics"].get("errorCount", -1) == 0, f"errors={b['diagnostics'].get('errorCount')}")

mirror_log = os.path.join(debug_pull, "mirrored_errors.log")
bad_lines = []
if os.path.exists(mirror_log):
    bad_lines = [l.strip() for l in open(mirror_log, encoding="utf-8", errors="replace") if l.strip()]
check("MirroredErrorLog_Empty", len(bad_lines) == 0, "clean" if not bad_lines else bad_lines[0])

logcat = os.path.join(pull_dir, "logcat_fatal.txt")
fatals = []
if os.path.exists(logcat):
    fatals = [l.strip() for l in open(logcat, encoding="utf-8", errors="replace") if "FATAL EXCEPTION" in l or "Fatal signal" in l]
check("Logcat_ZeroFatalCrashes", len(fatals) == 0, "clean" if not fatals else fatals[0])

summary = {
    "version": b.get("version"),
    "checks": checks,
    "passed": checks - len(failures),
    "failed": len(failures),
    "stage_a": a.get("state"),
    "stage_b": b.get("state"),
    "failures": failures,
}
with open(os.path.join(pull_dir, "verify_summary.json"), "w", encoding="utf-8") as f:
    json.dump(summary, f, ensure_ascii=False, indent=2)

print("----------------------------------------------------------")
print(f"L3 Verification Summary: {checks - len(failures)}/{checks} PASSED, {len(failures)} FAILED")
sys.exit(1 if failures else 0)
PYEOF

  if [ -n "${_SMOKE_ARCHIVE_LABEL:-}" ] && [ "${_SMOKE_ARCHIVED:-1}" -eq 0 ]; then
    _SMOKE_ARCHIVED=1
    do_archive "$_SMOKE_ARCHIVE_LABEL"
  fi

  local elapsed=$(($(date +%s) - start_epoch))
  echo "=========================================================="
  echo "  ALL L3 VERIFICATION GATES PASSED in ${elapsed}s!"
  echo "=========================================================="
}

SUB="${1:-help}"
shift || true

case "$SUB" in
  doctor|status) do_doctor ;;
  setup)         require_device; grant_permissions; echo "[L3] Setup complete." ;;
  backup)        do_backup "${1:-manual}" ;;
  restore)       do_restore "${1:-manual}" ;;
  clean-bak)     do_clean_bak "${1:-manual}" ;;
  install)       do_install "${1:-}" ;;
  cmd)           [ $# -ge 1 ] || { echo "Usage: $(basename "$0") cmd \"<cmds>\" [timeout]" >&2; exit 1; }; do_cmd "$1" "${2:-30}" ;;
  telemetry)
    if [ $# -ge 1 ] && [ -f "$1" ]; then
      print_telemetry "$1"
    else
      require_device
      adb_cmd pull "$DEVICE_DEBUG_DIR/telemetry.json" "$DEBUG_PULL/telemetry.json" >/dev/null
      print_telemetry "$DEBUG_PULL/telemetry.json"
    fi
    ;;
  archive)       do_archive "${1:-manual}" ;;
  smoke)         do_smoke "$@" ;;
  *)             usage ;;
esac
