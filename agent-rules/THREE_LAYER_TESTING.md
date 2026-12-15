# Three-Layer Automated Testing Architecture (L1 / L2 / L3)

## Paradigm Shift: Fragile Coordinate Tapping → Non-Click Telemetry Contracts

| Dimension | Legacy UI-Click Approach | Non-Click Telemetry Approach (This Kit) |
|---|---|---|
| **Driver** | `adb screencap` + manual pixel math + `input tap` | Atomic file IPC (`cmd.tmp -> mv cmd.txt` → `cmd_result.json` + `telemetry.json`) |
| **Fragility** | Breaks across 720p/1080p, status-bar touch offsets (`+66px`), and dynamic toast shifts (`+70px`) | Resolution-independent, zero coordinate offsets, zero dialog timing guesses |
| **Assertions** | Visual eyeball reading from screenshots | Strict BOM-free UTF-8 JSON assertions + logcat/error-mirror zero-error gates |
| **Device Safety** | Manual backup/restore (risk of dirty state on crash) | `device_verify.sh` bash `EXIT trap` dual-state rollback preserving `uid:gid` ownership |
| **Measured Throughput** | 15–25 min routine (81 min initial full round, 30–50 screenshots) | **135s** automated real-device 20-assertion smoke suite (only 4–5 targeted visual PNGs on UI edits) |

## Three-Layer Quality Pyramid

```mermaid
flowchart TD
    CODE["Code / Instrumentation Change"] --> L1

    subgraph L1["L1: Local Zero-Device Gate (~10s on Real Project / <5s Synthetic)"]
        L1A["Headless Mono Unit & Simulation Suite<br/>Loads real compiled plugin + patched target via UnityStub.cs"]
        L1B["Static + Binary + Decompiled IL Auditor (audit_static.py)<br/>GUILayout balance · Zero heavy OnGUI polls · Global ::Debug guard<br/>monodis AssemblyRef whitelist · ilspycmd IL hook verification"]
    end

    L1 --> PKG["Selective ZIP Repack + 4-byte Zipalign + v1/v2 Sign<br/>--v4-signing-enabled false (0 .idsig files)"]
    PKG --> L3

    subgraph L3["L3: Non-Click Device Smoke Gate (device_verify.sh smoke)"]
        L3A["1. doctor preflight (.idsig scan + root check) & dual backup (uid:gid)"]
        L3B["2. Non-incremental install + OEM installer watchdog + 7 Android 11 perms"]
        L3C["3. Atomic cmd.txt batches + reqId/pendingAsync polling"]
        L3D["4. Strict Python JSON + mirrored log + logcat fatal assertions"]
        L3E["5. EXIT trap unconditional dual-state restore & /data/local/tmp cleanup"]
        L3A --> L3B --> L3C --> L3D --> L3E
    end

    L3 --> VIS["Targeted Pixel QA (4–5 engine-exported PNGs, UI changes only)"]
    VIS --> L2["L2: Human Exploratory Sandbox (stage presets + fast-forward + in-app self-test)"]
```

## File IPC Protocol Contract (`L3CommandBus`)

1. **Host atomic push**: write batch with unique `id=<reqId>` to local temp file → `adb push` to `<debug_dir>/cmd.tmp` → `adb shell mv cmd.tmp cmd.txt`.
2. **Target single-`stat()` poll**: throttled at `0.4s` interval; upon detecting `cmd.txt`, read text and delete inside `finally` before dispatching.
3. **Sequential execution**: coroutine execution inside live Unity runtime (`pendingAsync: true` while running); synchronous execution when `host == null` in L1 headless tests.
4. **Atomic BOM-free completion**: write `telemetry.json` and `cmd_result.json` (`pendingAsync: false`, matching `reqId`) via `*.tmp -> File.Move` using `new UTF8Encoding(false)`.
5. **Host convergence**: poll `cmd_result.json`, reject UTF-8 BOM immediately if detected, and break only when `reqId == expected && pendingAsync == false`.
