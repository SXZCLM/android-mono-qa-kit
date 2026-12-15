# android-mono-qa-kit

[![4-Pillar QA Kit CI](https://github.com/SXZCLM/android-mono-qa-kit/actions/workflows/ci.yml/badge.svg)](https://github.com/SXZCLM/android-mono-qa-kit/actions/workflows/ci.yml)
![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)
**Minimal-Invasive IL Patching, Selective APK Repacking, Headless Mono L1 Gate, and Non-Click L3 Telemetry QA Toolkit for Legacy Android/Unity (Mono) Applications.**

> **English Summary** — Born from maintaining and testing a legacy Unity 5.4 / Mono (`.NET v2.0.50727`) Android application on Android 11 (SELinux `Enforcing`), this standalone, sanitized toolkit extracts four reusable engineering pillars with **zero third-party binaries or proprietary assets**:
> 1. **Declarative `Mono.Cecil` IL Injector (`patcher/`)**: 4 hook modes (`prefix_void`, `prefix_bool_return`, `prefix_modify_arg`, and in-place `Ret`-rewriting `postfix_void` that preserves branch targets, `try/finally` boundaries, and non-void return stacks) with built-in idempotency.
> 2. **Selective ZIP Repack & Android 11-Safe Signer (`scripts/repack_sign.sh`)**: Replaces only `assets/bin/Data/Managed/*.dll` while preserving ZIP metadata, runs 4-byte `zipalign`, and disables v4 `.idsig` signing to eliminate Android 11 Incremental Install SELinux data-wipe hazards.
> 3. **Zero-Editor L1 Gate (`l1-gate/`)**: Runs real compiled plugin DLLs and patched target DLLs directly on Linux Mono via a minimal `UnityStub.cs`, paired with a manifest-driven static/binary auditor (`GUILayout` balance, `NoUnqualifiedGlobalDebug`, `monodis --assemblyref` whitelist, and `ilspycmd` decompiled IL verification).
> 4. **Non-Click L3 Command Bus & Agent Governance (`l3-bus/`, `scripts/device_verify.sh`, `agent-rules/`)**: Replaces brittle screenshot-OCR coordinate tapping with an atomic file IPC bus (`cmd.tmp -> mv cmd.txt` → BOM-free `cmd_result.json` + `telemetry.json`), bash `EXIT trap` dual-state rollback preserving `uid:gid` ownership, Mock ADB CI tests, and an `always_on` AI Agent observability-first rule.
>
> **Quickstart (zero hardware, zero third-party APK required):**
> ```bash
> ./scripts/check_env.sh
> ./scripts/run_all_demos.sh
> ```

---

## 一、为什么做这套工具链？（背景与工程定位）

在维护无原生编辑器源码的遗留 Android / Unity（Mono）应用，并结合 **AI Coding Agent** 进行高频迭代时，通常会同时撞上四堵墙：
1. **反编译魔改难以维护**：全量改写数百个反编译类且每次走全量 `apktool d/b` 打包既慢又脆弱；
2. **Linux CLI 无 Unity Editor 可测**：每次逻辑改动都必须装机验证，且全局命名空间遮蔽（`::Debug`）、布局栈泄漏、`.NET 2.0` 依赖污染等缺陷在编译期完全静默；
3. **Android 11 + OEM 真机系统坑频发**：`apksigner` 默认伴生 v4 `.idsig` 触发增量安装撞 SELinux 拒绝、遗留 Unity `PermissionFragment` 缺 7 项危险权限冷启黑屏、覆盖回归易破坏测试机原有数据；
4. **“截屏 → 视觉读图 → 算像素坐标 → 点屏”范式极慢极脆**：在真实设备测试中，不同分辨率/DPI、状态栏触摸偏移、通知条位移与弹窗延迟会把一轮回归拖长至数十分钟，同时消耗大量 Agent 视觉 Token。

本仓库将上述实战沉淀彻底**去游戏化、去敏化并抽离为独立可运行的四支柱工程套件**，内置纯自研合成靶标与 Mock ADB 沙盒，可在任意 Linux 机器或 GitHub Actions CI 上一键跑通全链路。

---

## 二、总体架构（四支柱 + 三层质量门禁）

```mermaid
flowchart LR
    subgraph P1["支柱 1 · 声明式 IL 注入 (patcher/)"]
        T["Target DLL"] --> MC["Mono.Cecil 0.11.6<br/>4 类钩子 + 原地 Ret 改写 + 幂等保护"]
        P["External Plugin DLL"] --> MC
        M["hooks.json"] --> MC
        MC --> PT["Patched Target DLL"]
    end

    subgraph P2["支柱 2 · L1 秒级门禁 (l1-gate/)"]
        PT --> MONO["无头 Mono 单测<br/>UnityStub.cs 实跑补丁后字节码"]
        PT --> AUD["audit_static.py<br/>源码不变量 + monodis 白名单 + ilspycmd 反编译核验"]
    end

    subgraph P3["支柱 3 · 选择性重打包签名 (scripts/repack_sign.sh)"]
        PT --> ZIP["Python 流式替换 Managed DLL<br/>保留压缩/权限元数据 · 剥旧签名"]
        ZIP --> SIGN["zipalign -p 4 + apksigner<br/>强制 --v4-signing-enabled false (0 .idsig)"]
    end

    subgraph P4["支柱 4 · L3 非点击真机回归 & Agent 治理 (l3-bus/ & device_verify.sh)"]
        SIGN --> DEV["doctor 扫 .idsig → Root 双备份 (uid:gid)<br/>非增量安装 + 7 项权限 + OEM Watchdog"]
        DEV --> BUS["原子 cmd.tmp→cmd.txt 批处理<br/>reqId/pendingAsync + 无 BOM JSON 遥测断言"]
        BUS --> TRAP["bash EXIT trap 必达回滚<br/>即使中途失败也 100% 还原双目录与属主"]
    end
```

---

## 三、仓库目录索引

| 路径 | 职责说明 |
|---|---|
| [`patcher/Program.cs`](patcher/Program.cs) | 声明式 `Mono.Cecil 0.11.6` IL 注入器（支持 `prefix_void`、`prefix_bool_return`、`prefix_modify_arg`、原地改写 `Ret` 的 `postfix_void` 及重复运行幂等跳过） |
| [`l1-gate/UnityStub.cs`](l1-gate/UnityStub.cs) | 极简无头 `UnityEngine` 替身桩，支持 Linux CLI 直接加载真实生产插件与补丁后目标程序集 |
| [`l1-gate/audit_static.py`](l1-gate/audit_static.py) | 配置驱动静态/二进制/反编译审计器（`GUILayout` 平衡与禁早退、`OnGUI` 禁重查询、CJK 字体/字形校验、全局 `::Debug` 防护、`monodis` 依赖白名单、`ilspycmd` 逐条校验注入钩子） |
| [`l3-bus/RuntimeKit.cs`](l3-bus/RuntimeKit.cs) | 可复用运行时底座：钩子健康计数、128 KB 轮转与错误双写镜像日志、`L3CommandBus` 原子文件 IPC（`0.4s` 单 `stat()` 轮询、无 BOM UTF-8、`NoInlining` JIT 边界隔离） |
| [`scripts/repack_sign.sh`](scripts/repack_sign.sh) | 选择性 ZIP 替换 `Managed/*.dll` + 4 字节对齐 + 禁用 v4 `.idsig` 签名与自验 |
| [`scripts/device_verify.sh`](scripts/device_verify.sh) | 通用非点击真机验证编排器（`doctor` / `setup` / `backup` / `restore` / `install` / `cmd` / `telemetry` / `archive` / `smoke` + `EXIT trap` 回滚） |
| [`scripts/run_all_demos.sh`](scripts/run_all_demos.sh) | 一键全四支柱自检与分段基准测试入口（支持 `--bench N`） |
| [`demo/`](demo/) | 零第三方依赖的合成靶标（`SyntheticTarget.cs`）、外部插件（`SamplePlugin.cs`）、21 项 L1 单测、选择性重打包自测与 5 项 **Mock ADB 回归单测** |
| [`agent-rules/`](agent-rules/) | AI Agent `always_on` 工程治理护栏（[`observability-over-screenshot.md`](agent-rules/observability-over-screenshot.md)）与三层测试金字塔手册（[`THREE_LAYER_TESTING.md`](agent-rules/THREE_LAYER_TESTING.md)） |
| [`docs/ARCHITECTURE_AND_POSTMORTEMS.md`](docs/ARCHITECTURE_AND_POSTMORTEMS.md) | 7 项生产级排错复盘（原地 `Ret` 改写、`.idsig` SELinux 清档、7 权限黑屏、`NoInlining`、UTF-8 BOM、`::Debug` 遮蔽、模态冻结） |
| [`.github/workflows/ci.yml`](.github/workflows/ci.yml) | Ubuntu 24.04 GitHub Actions 全四支柱 CI |

---

## 四、可复现基准与实测数据（严格区分合成自测 vs 真实真机历史实证）

### 4.1 本仓库零依赖全四支柱实测基准（Ubuntu Linux x86_64，`./scripts/run_all_demos.sh --bench 3` 实跑 3 轮中位数）

每轮完整执行 **45 项自动化断言**（1 项补丁幂等 + 21 项实跑补丁后字节码的无头 Mono 单测 + 17 项静态/`monodis`/`ilspycmd` 审计 + 1 项选择性重打包与无 `.idsig` 验签 + 5 项 Mock ADB 与失败回滚单测），3 轮全绿：

| 阶段 | 断言数 | 3 轮实测中位数 | 3 轮原始耗时 (ms) |
|---|---:|---:|---|
| Pillar 1：编译靶标/插件 + `Mono.Cecil` 6 钩子注入 + 二次幂等校验 | 1 | **2,154 ms** | `[2154, 2113, 2167]` |
| Pillar 2a：L1 无头 Mono 单测（实跑已补丁 `SyntheticTarget.dll`） | 21 | **381 ms** | `[379, 391, 381]` |
| Pillar 2b：L1 静态 + `monodis` 白名单 + `ilspycmd` 反编译核验 | 17 | **1,779 ms** | `[1835, 1779, 1750]` |
| Pillar 3：选择性 ZIP 替换 + `zipalign` + 临时证书 v1/v2/v3 签名（0 `.idsig`） | 1 | **759 ms** | `[759, 778, 758]` |
| Pillar 4：Mock ADB（`doctor`、`.idsig` 拦截、`cmd` 握手、`smoke`、**中途失败触发 `EXIT trap` 还原属主**） | 5 | **3,289 ms** | `[3247, 3433, 3289]` |
| **端到端全四支柱总计** | **45** | **8,374 ms (~8.4s)** | `[8374, 8494, 8345]` |

### 4.2 真实生产规模与 Android 11 真机历史实证（基于原遗留 Unity 5.4 项目 `v1.2.0` 归档实测）

> 以下数据来自本工具链原型在真实 51 MB 遗留 Unity 5.4（`.NET v2.0.50727`）APK + 14 个 C# 模块（10,814 行代码）+ Android 11（SDK 30 / `720×1600 @ 320 DPI` / MagiskSU Root / SELinux `Enforcing`）实机上的历史验收记录，与上表合成基准明确区分：

| 验证维度 | 改前基线（传统方式） | 改后实测（本工具链） | 核验级别 |
|---|---|---|---|
| **本地 L1 编译 + 10 处 IL 注入 + 74 项门禁** | 无本地门禁，改完即装机排错 | **10 秒**全绿收敛（53 无头单测 + 21 静态/IL 审计），首跑即拦截全局 `::Debug` 遮蔽缺陷 | 本地无头实测 |
| **全链路出包（含 74 项门禁 + 51 MB APK 重打包签名）** | 全量 `apktool` 重建（同机未做对照计时，不估算倍数） | **13 秒**产出 v1/v2/v3 签名包（0 `.idsig`），覆盖升级存档 MD5 100% 一致 | 真机实测通过 |
| **真机全流程验收耗时** | 坐标点屏 + 截屏识图：首轮全测 **81 分钟**（日常回归 15–25 分钟，30–50 张图） | `device_verify.sh smoke --skip-install` 全自动跑通四阶段 + **20/20** Python 硬断言仅 **`135s`**（仅 UI 改动时抽检 4–5 张 PNG） | Android 11 真机实测通过 |
| **运行期零异常与双目录沙盒回滚** | 人工备份易漏属主，异常中断留脏数据 | 引擎内 `15/15` 自检全绿、233 行日志 `0 [WARN]/[ERR]/[EXC]`、`logcat` 0 Fatal Crash、`EXIT trap` 自动还原私有目录 `uid:gid` 与外部数据 | Android 11 真机实测通过 |

---

## 五、快速上手（Ubuntu 22.04 / 24.04）

```bash
# 1. 检查 11 项依赖（mcs, mono, monodis, dotnet, ilspycmd, python3, java, keytool, zipalign, apksigner, adb）
./scripts/check_env.sh

# 2. 一键跑通全四支柱 + Mock ADB 回归（零硬件、零外部依赖，~8.4 秒）
./scripts/run_all_demos.sh

# 3. 跑 3 轮分段基准测试
./scripts/run_all_demos.sh --bench 3

# 4. 接入真实目标项目时：复制配置模板并在 gitignored 的 env.local.sh 中填入包名与本地证书变量
cp env.example.sh env.local.sh
./scripts/device_verify.sh doctor
```

> **遗留 `.NET v2.0.50727` 严格编译模式**：若目标应用为旧版 Unity/Mono 2.0，设置 `export LEGACY_MANAGED_DIR=/path/to/orig/managed` 即可切换 `mcs -nostdlib -noconfig` 严格锁定 `.NET 2.0` 编译，并由 `audit_static.py` 强制校验 `AssemblyRef` 白名单。

---

## 六、合规与安全约定

- 本仓库**不包含**任何第三方 APK、原版 DLL、反编译源码、游戏美术截图、签名私钥（`.jks`/`.keystore`）或个人测试设备序列号；
- 所有签名参数仅支持通过环境变量或 gitignored 的 `env.local.sh` 注入；Pillar 3 测试仅在 `/tmp` 动态生成一次性测试证书并在 `EXIT trap` 自动销毁；
- 所有技术能力严格限定于合法的软件自动化测试、遗留二进制构建工程、性能/稳定性排错与 AI Agent 工程治理范畴。
