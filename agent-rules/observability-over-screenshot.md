---
trigger: always_on
description: AI Agent testing governance rule — enforce code, structured telemetry, logs, and root filesystem inspection over blind screenshot polling.
---

# AI Agent Device Testing Rule: Observability Over Screenshot Polling

When an AI Coding Agent controls an Android test device (especially with Root / ADB access and full control over the test harness or instrumented build), adhere strictly to the following engineering guardrails:

## 1. State, Flow & Assertions Must Go Through Code / Telemetry / Logs
- **Never** fall into a slow, brittle loop of `screencap -> visual OCR guess -> blind sleep -> coordinate tap -> screencap`.
- All **state checks** (active form/activity, dialog overlays, lifecycle phase, completion signals), **flow control** (loading test fixtures, switching modes, fast-forwarding ticks, invoking actions), and **regression assertions** (metrics, hook counts, zero errors/crashes, saved file integrity) must execute via:
  1. Embedded non-click command bus (`cmd.tmp -> mv cmd.txt` -> `cmd_result.json` + BOM-free `telemetry.json`),
  2. Persistent + mirrored runtime logs and `adb logcat`, and
  3. Direct filesystem / checksum inspection on the device.

## 2. Strict Screenshot Whitelist (Only 2 Legitimate Uses)
Screenshots are permitted **only** for:
1. **Pixel-level visual layout QA**: verifying text clipping, DPI scaling, contrast, overlap, or transparency — always reached deterministically via command bus first, then captured in a single batch (`sweep` / `screenshot`).
2. **One-shot unknown external dialog triage**: when blocked by an unmodeled OS/OEM system dialog (e.g., OEM package installer risk prompt), take **at most 1 screenshot** to identify the root cause, then convert handling to code/state detection (`dumpsys window`).

## 3. Close Observability Gaps in Code Instead of Hacking Around Them
- Whenever an unmodeled native dialog or internal state cannot yet be observed or triggered via `telemetry.json` / `cmd.txt`, **do not brute-force it with repeated screenshot polling**.
- Log the exact observability gap and extend the command bus / telemetry schema so future regressions remain deterministic and fast.

## 4. Android 11+ / OEM Device Safety Guardrails
- **Never use Incremental Install (`.idsig`)** on Android 11 OEM ROMs with SELinux `Enforcing`: disable v4 signing (`--v4-signing-enabled false`), scan for stray `.idsig` files in preflight (`doctor`), and install via `pm install -r` or `adb install -r --no-incremental`.
- **Pre-grant all declared dangerous permissions** (including location/phone/media permissions for legacy Unity 5.4 `PermissionFragment`) before cold launch to prevent silent black-screen deadlocks.
- **Protect user/test data via `EXIT trap` dual-state rollback**: back up both private app data (recording `uid:gid` via `stat -c "%u:%g"` and restoring via `chown -R`) and external storage before destructive runs, guaranteeing clean restoration even on mid-run failure.
