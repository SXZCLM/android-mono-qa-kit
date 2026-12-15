#!/usr/bin/env bash
# Pillar 4 Integration Test: Mock ADB Verification for scripts/device_verify.sh.
#
# Verifies without physical hardware:
# 1. `doctor` passes cleanly on a healthy mock device & rejects hazardous .idsig files.
# 2. `cmd` executes atomic cmd.tmp -> mv cmd.txt handshake and enforces strict BOM-free reqId/pendingAsync polling.
# 3. `smoke` runs full backup -> non-incremental install + 7 runtime permissions -> stages -> 7/7 Python assertions
#    -> evidence archival -> EXIT trap state restoration (preserving uid:gid ownership) & temp cleanup.
# 4. `smoke` MID-RUN FAILURE STILL triggers EXIT trap and cleanly restores mutated private/external state + chown!
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"

SANDBOX="$(mktemp -d)"
trap 'rm -rf "$SANDBOX"' EXIT

MOCK_BIN="$SANDBOX/bin"
MOCK_DEV="$SANDBOX/device_fs"
MOCK_DIST="$SANDBOX/dist"
MOCK_PULL="$SANDBOX/pull"
MOCK_LOG="$SANDBOX/mock_audit.log"
mkdir -p "$MOCK_BIN" "$MOCK_DIST" "$MOCK_PULL"

export PACKAGE_NAME="com.example.synthetic.qa"
export DEVICE_DEBUG_DIR="/storage/emulated/0/Download/qa_bus/debug"
export APP_PRIVATE_STATE_DIR="/data/data/${PACKAGE_NAME}/app_state"
export APP_EXTERNAL_STATE_DIR="/storage/emulated/0/Android/data/${PACKAGE_NAME}/files/QaState"
export DIST_DIR="$MOCK_DIST"
export PULL_DIR="$MOCK_PULL"
export DEBUG_PULL="$MOCK_PULL/debug"
export L3_POLL_SLEEP="0.05"
export MOCK_DEV MOCK_LOG

# Seed simulated Android device filesystem
mkdir -p \
  "$MOCK_DEV$DEVICE_DEBUG_DIR" \
  "$MOCK_DEV$APP_PRIVATE_STATE_DIR" \
  "$MOCK_DEV$APP_EXTERNAL_STATE_DIR" \
  "$MOCK_DEV/data/local/tmp"

echo "ORIG_PRIVATE_STATE_V1" > "$MOCK_DEV$APP_PRIVATE_STATE_DIR/save_0000.dat"
echo "ORIG_EXTERNAL_STATE_V1" > "$MOCK_DEV$APP_EXTERNAL_STATE_DIR/slot0_manual.dat"
echo "DUMMY_APK_BYTES" > "$MOCK_DIST/synthetic_v1.0.0.apk"

# Install Python-backed mock `adb` binary ahead of PATH
cat > "$MOCK_BIN/adb" <<'PYEOF'
#!/usr/bin/env python3
import json
import os
import re
import shutil
import subprocess
import sys

MOCK_DEV = os.environ["MOCK_DEV"]
MOCK_LOG = os.environ["MOCK_LOG"]
PKG = os.environ["PACKAGE_NAME"]
DEBUG_DIR = os.environ["DEVICE_DEBUG_DIR"]
PRIV_DIR = os.environ["APP_PRIVATE_STATE_DIR"]
EXT_DIR = os.environ["APP_EXTERNAL_STATE_DIR"]
FAIL_MODE = os.environ.get("MOCK_INJECT_FAIL", "0") == "1"
STATE_FILE = os.path.join(MOCK_DEV, ".mock_runtime_state.json")

def log_event(msg):
    with open(MOCK_LOG, "a", encoding="utf-8") as f:
        f.write(msg + "\n")

def map_dev_path(p):
    if p.startswith("/"):
        return os.path.join(MOCK_DEV, p.lstrip("/"))
    return os.path.join(MOCK_DEV, p)

def load_rt():
    if os.path.exists(STATE_FILE):
        return json.load(open(STATE_FILE, encoding="utf-8"))
    return {"seq": 0, "mode": "Manual", "quota": 450, "selfTest": "not_run", "errors": 0}

def save_rt(st):
    with open(STATE_FILE, "w", encoding="utf-8") as f:
        json.dump(st, f)

def process_cmd_file():
    cmd_host = map_dev_path(os.path.join(DEBUG_DIR, "cmd.txt"))
    if not os.path.exists(cmd_host):
        return
    raw = open(cmd_host, encoding="utf-8").read()
    os.remove(cmd_host)

    req_id = ""
    cmds = []
    for line in raw.splitlines():
        s = line.strip()
        if not s or s.startswith("#"):
            continue
        if s.lower().startswith("id="):
            req_id = s.split("=", 1)[1].strip()
        else:
            cmds.append(s)

    st = load_rt()
    st["seq"] += 1
    outcomes = []
    fails = 0

    for c in cmds:
        k, v = (c.split("=", 1) + [""])[:2]
        k = k.strip().lower()
        v = v.strip()
        if k == "ping":
            outcomes.append({"cmd": c, "ok": True, "message": "pong 1.0.0-mock"})
        elif k == "selftest":
            st["selfTest"] = "PASS 6/6"
            outcomes.append({"cmd": c, "ok": True, "message": "PASS 6/6"})
        elif k == "dump_telemetry":
            outcomes.append({"cmd": c, "ok": True, "message": "telemetry exported"})
        elif k == "set_mode":
            # Simulate active app mutating both private & external state files on device!
            with open(map_dev_path(os.path.join(PRIV_DIR, "save_0000.dat")), "w", encoding="utf-8") as f:
                f.write("MUTATED_DURING_SMOKE_PRIVATE\n")
            with open(map_dev_path(os.path.join(EXT_DIR, "slot0_manual.dat")), "w", encoding="utf-8") as f:
                f.write("MUTATED_DURING_SMOKE_EXTERNAL\n")
            if FAIL_MODE:
                st["errors"] += 1
                outcomes.append({"cmd": c, "ok": False, "message": "injected failure for EXIT-trap rollback test"})
                fails += 1
            else:
                st["mode"] = v.capitalize()
                outcomes.append({"cmd": c, "ok": True, "message": f"mode={st['mode']}"})
        elif k == "step_cycles":
            n = int(v) if v.isdigit() else 12
            st["quota"] += n * 15
            outcomes.append({"cmd": c, "ok": True, "message": f"stepped={n} quota={st['quota']}"})
        else:
            outcomes.append({"cmd": c, "ok": False, "message": f"unknown: {k}"})
            fails += 1

    save_rt(st)
    status = "ok" if fails == 0 else ("error" if fails == len(cmds) else "partial")

    telemetry = {
        "version": "1.0.0-mock",
        "seq": st["seq"],
        "state": {
            "schemaVersion": 2,
            "quota": st["quota"],
            "healthScore": 80,
            "mode": st["mode"],
        },
        "diagnostics": {
            "selfTest": st["selfTest"],
            "errorCount": st["errors"],
            "lastError": "none" if st["errors"] == 0 else "injected",
            "hooks": {"app_create": 1, "save_state": 1},
        },
    }
    res = {
        "seq": st["seq"],
        "reqId": req_id,
        "timestamp": "2026-12-15 00:00:00",
        "pendingAsync": False,
        "status": status,
        "errorCount": st["errors"],
        "commands": outcomes,
    }
    # Write strictly BOM-free UTF-8
    with open(map_dev_path(os.path.join(DEBUG_DIR, "telemetry.json")), "w", encoding="utf-8") as f:
        json.dump(telemetry, f, indent=2)
    with open(map_dev_path(os.path.join(DEBUG_DIR, "cmd_result.json")), "w", encoding="utf-8") as f:
        json.dump(res, f, indent=2)

def run_mock_shell(cmd_str):
    log_event(f"SHELL: {cmd_str}")
    # Unwrap su -c '...'
    s = cmd_str.strip()
    m = re.match(r"^su\s+-c\s+'(.*)'$", s, re.S)
    if m:
        s = m.group(1).strip()

    if s == "id -u":
        print("0")
        return 0
    if s == "getprop ro.build.version.sdk":
        print("30")
        return 0
    if s == "wm size":
        print("Physical size: 720x1600")
        return 0
    if s == "wm density":
        print("Physical density: 320")
        return 0
    if s.startswith("pm path "):
        print(f"package:/data/app/{PKG}/base.apk")
        return 0
    if "pm install -r " in s:
        log_event("INSTALL_NON_INCREMENTAL_PM")
        print("Success")
        return 0
    if "dumpsys window" in s:
        print("mCurrentFocus=Window{mock MainActivity}")
        return 0
    if s.startswith("am force-stop ") or s.startswith("monkey -p "):
        return 0

    # Record permission grants & chown calls, then translate device paths into sandbox and execute real bash ops
    for perm in re.findall(r"pm grant \S+ (android\.permission\.\w+|\$p)", s):
        log_event(f"PERM_CMD: {perm}")
    for line in s.splitlines():
        if "pm grant" in line:
            log_event(f"GRANT_LOOP: {line.strip()}")

    # Create mock helper shims in sandbox PATH for Android commands
    shim_dir = os.path.join(MOCK_DEV, ".shims")
    os.makedirs(shim_dir, exist_ok=True)
    for tool in ("settings", "setprop", "appops", "am", "monkey"):
        tp = os.path.join(shim_dir, tool)
        if not os.path.exists(tp):
            with open(tp, "w", encoding="utf-8") as f:
                f.write("#!/usr/bin/env bash\nexit 0\n")
            os.chmod(tp, 0o755)
    pm_shim = os.path.join(shim_dir, "pm")
    with open(pm_shim, "w", encoding="utf-8") as f:
        f.write(f'#!/usr/bin/env bash\necho "PM: $*" >> "{MOCK_LOG}"\nexit 0\n')
    os.chmod(pm_shim, 0o755)
    chown_shim = os.path.join(shim_dir, "chown")
    with open(chown_shim, "w", encoding="utf-8") as f:
        f.write(f'#!/usr/bin/env bash\necho "CHOWN: $*" >> "{MOCK_LOG}"\nexit 0\n')
    os.chmod(chown_shim, 0o755)

    # Rewrite Android device prefixes into MOCK_DEV sandbox paths
    rewritten = s
    for prefix in ("/storage/emulated/0", "/data/data", "/data/local/tmp"):
        rewritten = rewritten.replace(prefix, os.path.join(MOCK_DEV, prefix.lstrip("/")))

    env = os.environ.copy()
    env["PATH"] = shim_dir + ":" + env["PATH"]
    rc = subprocess.call(["bash", "-c", rewritten], env=env)
    process_cmd_file()
    return rc

def main():
    args = sys.argv[1:]
    if len(args) >= 2 and args[0] == "-s":
        args = args[2:]
    if not args:
        return 1
    sub = args[0]
    if sub == "get-state":
        print("device")
        return 0
    if sub == "get-serialno":
        print("MOCK-ANDROID11-0001")
        return 0
    if sub == "devices":
        print("List of devices attached\nMOCK-ANDROID11-0001\tdevice")
        return 0
    if sub == "logcat":
        if "-c" in args:
            return 0
        print("--------- beginning of main")
        return 0
    if sub == "push":
        src, dst = args[1], map_dev_path(args[2])
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.copy2(src, dst)
        log_event(f"PUSH: {args[2]}")
        return 0
    if sub == "pull":
        src, dst = map_dev_path(args[1]), args[2]
        if not os.path.exists(src):
            return 1
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        shutil.copy2(src, dst)
        return 0
    if sub == "shell":
        return run_mock_shell(" ".join(args[1:]))
    return 0

if __name__ == "__main__":
    sys.exit(main())
PYEOF
chmod +x "$MOCK_BIN/adb"

export PATH="$MOCK_BIN:$PATH"

echo "=== Pillar 4 Test: Mock ADB Verification for scripts/device_verify.sh ==="

# Test 1: doctor passes on clean dist dir
"$REPO_ROOT/scripts/device_verify.sh" doctor >/dev/null
echo "  [PASS] MockADB_1_DoctorPassesClean"

# Test 2: doctor fails when hazardous .idsig is present
touch "$MOCK_DIST/synthetic_v1.0.0.apk.idsig"
if "$REPO_ROOT/scripts/device_verify.sh" doctor >/dev/null 2>&1; then
  echo "  [FAIL] MockADB_2_DoctorShouldFailOnIdsig" >&2
  exit 1
fi
rm -f "$MOCK_DIST/synthetic_v1.0.0.apk.idsig"
echo "  [PASS] MockADB_2_DoctorBlocksHazardousIdsig"

# Test 3: cmd atomic handshake (cmd.tmp -> mv cmd.txt) + exact reqId
"$REPO_ROOT/scripts/device_verify.sh" cmd "ping" 10 >/dev/null
grep -q "PUSH: $DEVICE_DEBUG_DIR/cmd.tmp" "$MOCK_LOG"
echo "  [PASS] MockADB_3_AtomicCmdTmpMoveHandshake"

# Test 4: full smoke pass + 7 permissions + archive + EXIT trap restore + chown uid:gid
: > "$MOCK_LOG"
"$REPO_ROOT/scripts/device_verify.sh" smoke --apk "$MOCK_DIST/synthetic_v1.0.0.apk" --archive mock_rc1 >/dev/null

python3 - "$MOCK_PULL" "$MOCK_DEV" "$MOCK_LOG" "$APP_PRIVATE_STATE_DIR" "$APP_EXTERNAL_STATE_DIR" <<'PYEOF'
import glob, json, os, sys

pull_dir, dev_dir, log_path, priv_dir, ext_dir = sys.argv[1:6]
summary = json.load(open(os.path.join(pull_dir, "verify_summary.json"), encoding="utf-8"))
assert summary["passed"] == 7 and summary["failed"] == 0, f"Unexpected summary: {summary}"

archives = glob.glob(os.path.join(pull_dir, "archive", "mock_rc1_*", "verify_summary.json"))
assert len(archives) == 1, f"Expected 1 archive, found {archives}"

# Verify original state restored (NOT the mutated smoke content!)
priv_val = open(os.path.join(dev_dir, priv_dir.lstrip("/"), "save_0000.dat"), encoding="utf-8").read().strip()
ext_val = open(os.path.join(dev_dir, ext_dir.lstrip("/"), "slot0_manual.dat"), encoding="utf-8").read().strip()
assert priv_val == "ORIG_PRIVATE_STATE_V1", f"Private state not restored: {priv_val}"
assert ext_val == "ORIG_EXTERNAL_STATE_V1", f"External state not restored: {ext_val}"

# Verify 7 permissions granted, non-incremental install used, and chown -R preserved uid:gid
log_txt = open(log_path, encoding="utf-8").read()
assert "INSTALL_NON_INCREMENTAL_PM" in log_txt, "Did not use non-incremental pm install!"
assert "CHOWN: -R " in log_txt, "Did not restore uid:gid ownership via chown -R!"
for p in [
    "READ_EXTERNAL_STORAGE", "WRITE_EXTERNAL_STORAGE", "READ_PHONE_STATE",
    "ACCESS_FINE_LOCATION", "ACCESS_COARSE_LOCATION", "ACCESS_BACKGROUND_LOCATION", "ACCESS_MEDIA_LOCATION",
]:
    assert f"android.permission.{p}" in log_txt, f"Missing runtime permission grant: {p}"

# Verify temp backups cleaned up
leftover_baks = glob.glob(os.path.join(dev_dir, "data/local/tmp/qakit_bak_*"))
assert len(leftover_baks) == 0, f"Leftover temp backups: {leftover_baks}"
print("  [PASS] MockADB_4_SmokeFullPass_7Perms_Archive_RestoreUidGid")
PYEOF

# Test 5: MID-RUN FAILURE ROLLBACK PROOF (mutates both dirs then fails -> EXIT trap MUST still restore!)
: > "$MOCK_LOG"
if MOCK_INJECT_FAIL=1 "$REPO_ROOT/scripts/device_verify.sh" smoke --skip-install >/dev/null 2>&1; then
  echo "  [FAIL] MockADB_5_ExpectedSmokeToFailUnderInjectedError" >&2
  exit 1
fi

python3 - "$MOCK_DEV" "$MOCK_LOG" "$APP_PRIVATE_STATE_DIR" "$APP_EXTERNAL_STATE_DIR" <<'PYEOF'
import glob, os, sys
dev_dir, log_path, priv_dir, ext_dir = sys.argv[1:5]
priv_val = open(os.path.join(dev_dir, priv_dir.lstrip("/"), "save_0000.dat"), encoding="utf-8").read().strip()
ext_val = open(os.path.join(dev_dir, ext_dir.lstrip("/"), "slot0_manual.dat"), encoding="utf-8").read().strip()
assert priv_val == "ORIG_PRIVATE_STATE_V1", f"EXIT trap failed to restore private dir on error: {priv_val}"
assert ext_val == "ORIG_EXTERNAL_STATE_V1", f"EXIT trap failed to restore external dir on error: {ext_val}"
assert "CHOWN: -R " in open(log_path, encoding="utf-8").read(), "EXIT trap did not restore uid:gid via chown!"
assert len(glob.glob(os.path.join(dev_dir, "data/local/tmp/qakit_bak_*"))) == 0, "EXIT trap left temp backups!"
print("  [PASS] MockADB_5_MidRunFailure_ExitTrapRollbackAndOwnershipRestored")
PYEOF

echo "----------------------------------------------------------"
echo "Pillar 4 Mock ADB Summary: 5 PASSED, 0 FAILED"
