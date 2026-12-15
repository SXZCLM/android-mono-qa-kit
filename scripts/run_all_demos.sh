#!/usr/bin/env bash
# End-to-End 4-Pillar Self-Verification & Benchmark Runner (Zero Third-Party APK / Zero Hardware Needed).
# Usage:
#   ./scripts/run_all_demos.sh             # Run full 4-pillar suite once
#   ./scripts/run_all_demos.sh --bench 3   # Run 3 rounds and print median per-stage timings (ms)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
# shellcheck disable=SC1091
source "$SCRIPT_DIR/common.sh"

ROUNDS=1
if [ "${1:-}" = "--bench" ]; then
  ROUNDS="${2:-3}"
fi

now_ms() {
  python3 -c 'import time; print(int(time.perf_counter() * 1000))'
}

run_one_round() {
  local round_idx="$1"
  local t0 t1 t2 t3 t4 t5

  echo "=========================================================="
  echo "  android-mono-qa-kit Full 4-Pillar Verification (Round $round_idx/$ROUNDS)"
  echo "=========================================================="

  rm -rf "$BUILD_DIR"
  mkdir -p "$BUILD_DIR"

  # --- Stage 1: Compile synthetic target, UnityStub, plugin & run Mono.Cecil IL patcher (+ idempotency test) ---
  t0="$(now_ms)"
  if [ -n "${LEGACY_MANAGED_DIR:-}" ] && [ -f "$LEGACY_MANAGED_DIR/mscorlib.dll" ]; then
    echo "[Pillar 1] Legacy .NET 2.0 strict mode (-nostdlib) using $LEGACY_MANAGED_DIR"
    MCS_BASE=(mcs -nostdlib -noconfig -optimize+ -r:"$LEGACY_MANAGED_DIR/mscorlib.dll" -r:"$LEGACY_MANAGED_DIR/System.dll")
  else
    MCS_BASE=(mcs -optimize+)
  fi

  "${MCS_BASE[@]}" -target:library -out:"$BUILD_DIR/UnityEngine.dll" "$REPO_ROOT/l1-gate/UnityStub.cs"
  "${MCS_BASE[@]}" -target:library -out:"$BUILD_DIR/SyntheticTarget.dll" "$REPO_ROOT/demo/target/SyntheticTarget.cs"
  "${MCS_BASE[@]}" -target:library \
    -r:"$BUILD_DIR/UnityEngine.dll" \
    -r:"$BUILD_DIR/SyntheticTarget.dll" \
    -out:"$BUILD_DIR/SamplePlugin.dll" \
    "$REPO_ROOT/l3-bus/RuntimeKit.cs" \
    "$REPO_ROOT/demo/plugin/SamplePlugin.cs"

  dotnet run --project "$REPO_ROOT/patcher/IlPatcher.csproj" -- \
    "$BUILD_DIR/SyntheticTarget.dll" \
    "$BUILD_DIR/SamplePlugin.dll" \
    "$BUILD_DIR/SyntheticTarget.patched.dll" \
    "$REPO_ROOT/demo/hooks.json" \
    --search-dir "$BUILD_DIR"

  # Idempotency proof: patching the already-patched DLL must skip all 6 hooks cleanly (applied=0, skipped=6)
  local idem_out
  idem_out="$(dotnet run --no-build --project "$REPO_ROOT/patcher/IlPatcher.csproj" -- \
    "$BUILD_DIR/SyntheticTarget.patched.dll" \
    "$BUILD_DIR/SamplePlugin.dll" \
    "$BUILD_DIR/SyntheticTarget.idempotent.dll" \
    "$REPO_ROOT/demo/hooks.json" \
    --search-dir "$BUILD_DIR")"
  echo "$idem_out" | grep -q "applied=0, skipped=6" || {
    echo "[ERR] Idempotency check failed! Output:" >&2
    echo "$idem_out" >&2
    exit 1
  }
  echo "  [PASS] Patcher_IdempotencyVerified (second pass: applied=0, skipped=6)"
  t1="$(now_ms)"

  # --- Stage 2: L1 Headless Mono Tests (executing REAL patched DLL) + Static/Binary/IL Audit ---
  local RUN_DIR="$BUILD_DIR/l1_run"
  mkdir -p "$RUN_DIR"
  cp -f "$BUILD_DIR/UnityEngine.dll" "$RUN_DIR/UnityEngine.dll"
  cp -f "$BUILD_DIR/SamplePlugin.dll" "$RUN_DIR/SamplePlugin.dll"
  # Copy PATCHED target under its runtime assembly name so Mono executes the injected CIL hooks live!
  cp -f "$BUILD_DIR/SyntheticTarget.patched.dll" "$RUN_DIR/SyntheticTarget.dll"

  "${MCS_BASE[@]}" -target:exe \
    -r:"$RUN_DIR/UnityEngine.dll" \
    -r:"$RUN_DIR/SyntheticTarget.dll" \
    -r:"$RUN_DIR/SamplePlugin.dll" \
    -out:"$RUN_DIR/RunTests.exe" \
    "$REPO_ROOT/demo/tests/RunTests.cs"

  MONO_PATH="$RUN_DIR" mono "$RUN_DIR/RunTests.exe"
  t2="$(now_ms)"

  python3 "$REPO_ROOT/l1-gate/audit_static.py" --config "$REPO_ROOT/demo/audit_config.json"
  t3="$(now_ms)"

  # --- Stage 3: Selective ZIP Repack + Zipalign + No-.idsig Signing ---
  "$REPO_ROOT/demo/tests/test_repack_sign.sh"
  t4="$(now_ms)"

  # --- Stage 4: Mock ADB L3 Device Verification (doctor, .idsig guard, cmd, smoke, EXIT trap rollback) ---
  "$REPO_ROOT/demo/tests/test_device_verify_mock.sh"
  t5="$(now_ms)"

  local d_p1=$((t1 - t0))
  local d_l1_mono=$((t2 - t1))
  local d_l1_audit=$((t3 - t2))
  local d_repack=$((t4 - t3))
  local d_mock_l3=$((t5 - t4))
  local d_total=$((t5 - t0))
  echo "TIMING_ROW:${d_p1},${d_l1_mono},${d_l1_audit},${d_repack},${d_mock_l3},${d_total}"
}

TIMING_LOG="$(mktemp)"
trap 'rm -rf "$TIMING_LOG"' EXIT

for r in $(seq 1 "$ROUNDS"); do
  run_one_round "$r" | tee -a "$TIMING_LOG"
done

python3 - "$TIMING_LOG" <<'PYEOF'
import statistics, sys

rows = []
for line in open(sys.argv[1], encoding="utf-8"):
    if line.startswith("TIMING_ROW:"):
        rows.append([int(x) for x in line.strip().split(":", 1)[1].split(",")])

labels = [
    "Pillar 1 (Compile + Mono.Cecil IL Patch + Idempotency)",
    "Pillar 2a (L1 Headless Mono Tests on Patched DLL)",
    "Pillar 2b (L1 Static + monodis + ilspycmd Audit)",
    "Pillar 3 (Selective ZIP Repack + Zipalign + Sign)",
    "Pillar 4 (Mock ADB L3 Smoke + EXIT-Trap Rollback)",
    "Total End-to-End 4-Pillar Suite",
]
print("\n==========================================================")
print(f"  Timing Summary ({len(rows)} round(s), median in ms)")
print("==========================================================")
for i, label in enumerate(labels):
    vals = [r[i] for r in rows]
    med = int(statistics.median(vals))
    print(f"  {label:<54s} : {med:>5d} ms  (raw={vals})")
print("==========================================================")
PYEOF
