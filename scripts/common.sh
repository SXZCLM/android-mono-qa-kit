#!/usr/bin/env bash
# Shared cross-platform environment bootstrap for android-mono-qa-kit (Ubuntu Linux / Termux).
# Source this file from scripts; never store real secrets here.

_COMMON_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export REPO_ROOT="$(cd "$_COMMON_DIR/.." && pwd)"

# Optional local overrides (gitignored)
if [ -f "$REPO_ROOT/env.local.sh" ]; then
  # shellcheck disable=SC1091
  source "$REPO_ROOT/env.local.sh"
fi

# Auto-detect DOTNET_ROOT across Ubuntu & Termux
if [ -z "${DOTNET_ROOT:-}" ]; then
  for _cand in \
    "/usr/share/dotnet" \
    "/usr/lib/dotnet" \
    "$HOME/.dotnet" \
    "/data/data/com.termux/files/usr/lib/dotnet"; do
    if [ -d "$_cand" ]; then
      export DOTNET_ROOT="$_cand"
      break
    fi
  done
fi

export DOTNET_ROLL_FORWARD="${DOTNET_ROLL_FORWARD:-Major}"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

# Preserve caller PATH precedence (so Mock ADB or custom SDKs in PATH take priority),
# while appending common user tool directories if missing.
for _extra in "$HOME/.local/bin" "${DOTNET_ROOT:-$HOME/.dotnet}" "$HOME/.dotnet/tools"; do
  if [ -d "$_extra" ] && [[ ":$PATH:" != *":$_extra:"* ]]; then
    export PATH="$PATH:$_extra"
  fi
done

for _sdk_root in "${ANDROID_HOME:-}" "${ANDROID_SDK_ROOT:-}" "$HOME/Android/Sdk" "/usr/lib/android-sdk"; do
  if [ -n "$_sdk_root" ] && [ -d "$_sdk_root/build-tools" ]; then
    _latest_bt="$(ls -1d "$_sdk_root/build-tools"/* 2>/dev/null | sort -V | tail -n 1 || true)"
    if [ -n "$_latest_bt" ] && [ -d "$_latest_bt" ] && [[ ":$PATH:" != *":$_latest_bt:"* ]]; then
      export PATH="$PATH:$_latest_bt"
      break
    fi
  fi
done

export PACKAGE_NAME="${PACKAGE_NAME:-com.example.legacyapp.qa}"
export DEVICE_DEBUG_DIR="${DEVICE_DEBUG_DIR:-/storage/emulated/0/Download/qa_bus/debug}"
export APP_PRIVATE_STATE_DIR="${APP_PRIVATE_STATE_DIR:-/data/data/${PACKAGE_NAME}/app_state}"
export APP_EXTERNAL_STATE_DIR="${APP_EXTERNAL_STATE_DIR:-/storage/emulated/0/Android/data/${PACKAGE_NAME}/files/QaState}"
export PULL_DIR="${PULL_DIR:-$REPO_ROOT/.l3_pull}"
export DEBUG_PULL="${DEBUG_PULL:-$PULL_DIR/debug}"
export DIST_DIR="${DIST_DIR:-$REPO_ROOT/dist}"
export BUILD_DIR="${BUILD_DIR:-$REPO_ROOT/build}"
export OEM_ALLOW_TAP="${OEM_ALLOW_TAP:-520 1425}"
export OEM_INSTALL_TAP="${OEM_INSTALL_TAP:-525 1460}"
