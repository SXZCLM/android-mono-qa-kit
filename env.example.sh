#!/usr/bin/env bash
# Copy to env.local.sh (gitignored) or export via environment variables before running device/signing scripts.
# NEVER commit real signing passwords, keystore paths, or personal device serial numbers.

# Target Android package & device paths
export PACKAGE_NAME="com.example.legacyapp.qa"
export DEVICE_DEBUG_DIR="/storage/emulated/0/Download/qa_bus/debug"
export APP_PRIVATE_STATE_DIR="/data/data/${PACKAGE_NAME}/app_state"
export APP_EXTERNAL_STATE_DIR="/storage/emulated/0/Android/data/${PACKAGE_NAME}/files/QaState"

# Optional: pin a specific ADB device when multiple devices are attached
# export ADB_SERIAL="<DEVICE_SERIAL>"

# Signing configuration (use ephemeral keystore for CI, or private env vars locally)
export KEYSTORE="${KEYSTORE:-/tmp/qa_ephemeral_debug.jks}"
export KEY_ALIAS="${KEY_ALIAS:-qa_debug}"
export KEY_PASS="${KEY_PASS:-CHANGE_ME_LOCAL_ONLY}"

# Optional: point to a legacy .NET 2.0 Managed DLL directory for -nostdlib strict builds
# export LEGACY_MANAGED_DIR="/path/to/managed_dlls"

# Optional: Android 11+ OEM PackageInstaller watchdog tap coordinates (override per device screen)
# export OEM_ALLOW_TAP="520 1425"
# export OEM_INSTALL_TAP="525 1460"
