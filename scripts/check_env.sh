#!/usr/bin/env bash
# Toolchain dependency checker for android-mono-qa-kit.
set -euo pipefail
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck disable=SC1091
source "$SCRIPT_DIR/common.sh"

echo "=========================================================="
echo "  android-mono-qa-kit Toolchain Check ($(uname -s) $(uname -m))"
echo "  REPO_ROOT   = $REPO_ROOT"
echo "  DOTNET_ROOT = ${DOTNET_ROOT:-<auto>}"
echo "=========================================================="

MISSING=()
check_bin() {
  local bin="$1"
  local pkg="$2"
  if command -v "$bin" >/dev/null 2>&1; then
    printf "  [OK]   %-12s -> %s\n" "$bin" "$(command -v "$bin")"
  else
    printf "  [MISS] %-12s (install: %s)\n" "$bin" "$pkg"
    MISSING+=("$bin:$pkg")
  fi
}

check_bin mcs       "sudo apt install -y mono-devel"
check_bin mono      "sudo apt install -y mono-runtime"
check_bin monodis   "sudo apt install -y mono-utils"
check_bin dotnet    "sudo apt install -y dotnet-sdk-8.0"
check_bin ilspycmd  "dotnet tool install -g ilspycmd --version 8.2.0"
check_bin python3   "sudo apt install -y python3"
check_bin java      "sudo apt install -y openjdk-21-jdk"
check_bin keytool   "sudo apt install -y openjdk-21-jdk"
check_bin zipalign  "sudo apt install -y zipalign"
check_bin apksigner "sudo apt install -y apksigner"
check_bin adb       "sudo apt install -y adb"

echo "----------------------------------------------------------"
if [ "${#MISSING[@]}" -eq 0 ]; then
  echo "  ALL 11 TOOLS PRESENT! Run: ./scripts/run_all_demos.sh"
  exit 0
else
  echo "  Missing ${#MISSING[@]} tool(s). Ubuntu 22.04/24.04 quick install:"
  echo "    sudo apt update && sudo apt install -y mono-devel mono-utils dotnet-sdk-8.0 openjdk-21-jdk zipalign apksigner adb python3"
  echo "    dotnet tool install -g ilspycmd --version 8.2.0"
  exit 1
fi
