# Architecture & Production Troubleshooting Postmortems

本文档记录 `android-mono-qa-kit` 背后沉淀自真实 Android 11（SDK 30 / SELinux `Enforcing`）与遗留 Unity 5.4 / Mono `.NET v2.0.50727` 项目的 **7 项核心工程决策与根因排错案例**。每一项均已固化为本仓库的自动化代码防线或回归用例。

---

## 1. `Mono.Cecil` 原地改写 `Ret` 指令：保护 `try/finally` 与非 `void` 返回栈

- **问题现象**：对遗留托管程序集做后置（Postfix）钩子注入时，如果简单在方法末尾追加 `call Hook`，会直接破坏三类真实方法：
  1. 含多处提前 `return` 的方法（仅尾端注入会漏拦截早退分支）；
  2. 含 `try/finally` 保护块的方法（如 `SaveState`），在 `Ret` 后插入新指令会破坏 `ExceptionHandler.HandlerEnd` 边界导致 `InvalidProgramException`；
  3. 非 `void` 返回方法（如 `bool Init()`），返回前求值栈顶已压入返回值，若错误操纵栈或跳转目标会导致栈不平衡崩溃。
- **工程解法**（见 [`patcher/Program.cs`](../patcher/Program.cs) `InjectPostfixVoid`）：
  1. 先调用 `method.Body.SimplifyMacros()` 将短跳转/短参数指令规范化；
  2. 遍历方法体中的**每一条 `OpCodes.Ret`**，**原地覆盖该指令本身**为第一个参数加载（或 `Call`），在其后依次插入其余参数加载、`Call hookRef` 与新的 `Ret`；
  3. 结束后调用 `method.Body.OptimizeMacros()`。
  - 由于所有跳转目标与异常处理器 `HandlerEnd` 指向的都是原 `retInstr` 对象引用，原地改写可 100% 保留控制流、异常块边界与栈顶返回值（`void` 钩子调用消耗自身参数后保持栈顶原返回值不动）。
- **自动化验证**：`demo/target/SyntheticTarget.cs` 专门构造了含早退 + `try/finally` 的 `SaveState()` 与双返回路径的 `bool Init()`，由 `RunTests.cs` Suite 1 在真实 Mono 运行时执行验证。

---

## 2. Android 11 `apksigner` v4 `.idsig` 触发增量安装撞 SELinux 拒绝与误清数据

- **问题现象**：使用新版 `apksigner` 签名会在 APK 同目录默认伴生 `.idsig`（APK Signature Scheme v4）。在部分 Android 11 OEM 机型（SELinux `Enforcing`）上，直接执行 `adb install -r` 会自动触发 **Incremental Install**，撞上 `installd -> vold` SELinux 拒绝策略，甚至回退或误触旧包卸载导致用户测试数据清空。
- **工程解法**：
  1. **源头禁绝**：`scripts/repack_sign.sh` 显式追加 `--v4-signing-enabled false` 并在签后执行 `rm -f "${OUT_APK}.idsig"` 与存在性断言；
  2. **装前拦截**：`scripts/device_verify.sh doctor` 与 `install` 均强制扫描 `.idsig`，发现即阻断；
  3. **非增量安装**：Root 环境下推送至 `/data/local/tmp/` 后执行 `pm install -r`（非 Root 使用 `adb install -r --no-incremental`），并先 `am force-stop com.android.packageinstaller` 防止 `singleTop` 安装器残留阻塞连续安装。
- **自动化验证**：`test_repack_sign.sh` 验证输出 0 `.idsig`；`test_device_verify_mock.sh` Test 2 专门种植 `.idsig` 断言 `doctor` 必须非零退出。

---

## 3. Android 11 冷启动 Unity 5.4 `PermissionFragment` 全黑屏死锁

- **问题现象**：首次安装仅授予 `WRITE_EXTERNAL_STORAGE` 时，遗留 Unity 5.4 运行时内置的 `PermissionFragment` 在 Android 11 冷启动阶段遍历检查 Manifest 声明的全部危险权限，遇到缺失即抛出 `Fragment null must be a public static class` 并让 `UnityMain` 死等黑屏。
- **工程解法**：`scripts/device_verify.sh` 的 `grant_permissions` 在每次安装后一次性补齐全部 7 项危险权限（`READ/WRITE_EXTERNAL_STORAGE`、`READ_PHONE_STATE`、`ACCESS_FINE/COARSE/BACKGROUND_LOCATION`、`ACCESS_MEDIA_LOCATION`）并设置 `appops set <pkg> LEGACY_STORAGE allow`。
- **自动化验证**：`test_device_verify_mock.sh` Test 4 断言 7 项权限全部经 `pm grant` 下发。

---

## 4. `[MethodImpl(MethodImplOptions.NoInlining)]` 隔离无头 Mono JIT 类型解析

- **问题现象**：在 Linux 无头 Mono 运行 L1 单测时，测试路径并未执行 UI 渲染或 Unity 协程分支（传入 `host = null`），但 Mono JIT 编译调用方方法时如果将触碰未桩化 Unity 类型的辅助方法内联，会提前触发 `TypeLoadException` 导致无头单测启动失败。
- **工程解法**：在 [`l3-bus/RuntimeKit.cs`](../l3-bus/RuntimeKit.cs) 的 `StartBatchOnHost` 及 UI 边界方法上显式标注 `[MethodImpl(MethodImplOptions.NoInlining)]`，延迟 JIT 解析至真正进入对应分支的运行时，使同一个**生产编译产物 DLL** 既能在真机 Unity 运行、又能在 Linux 极简桩下秒级无头单测。

---

## 5. C# `Encoding.UTF8` 默认 UTF-8 BOM 击穿主机严格 JSON 解析器

- **问题现象**：`.NET` / Mono 中 `Encoding.UTF8` 默认输出 3 字节 UTF-8 BOM（`0xEF 0xBB 0xBF`），导致主机侧 `jq` 及严格模式的 `json.load(..., encoding="utf-8")` 报 `Unexpected UTF-8 BOM` 错误。
- **工程解法**：`L3CommandBus` 与 `RotatingMirrorLogger` 全量显式使用 `new UTF8Encoding(false)`，并采用 `*.tmp -> File.Move` 原子写盘；同时在 `device_verify.sh` 和 `RunTests.cs` Suite 6 强制校验原始文件前 3 字节不得为 BOM。

---

## 6. 宿主全局命名空间 `::Debug` 遮蔽 `UnityEngine.Debug`

- **问题现象**：部分遗留 `Assembly-CSharp.dll` 在全局命名空间定义了同名 `Debug` 类。当扩展插件源码写了 `using UnityEngine;` 却调用未限定的 `Debug.Log(...)` 时，C# 编译器优先绑定到全局 `::Debug` 而无任何编译告警，导致日志全部静默丢失。
- **工程解法**：
  1. 运行时所有日志调用强制写全限定 `UnityEngine.Debug.*`；
  2. `l1-gate/audit_static.py` 加入 `NoUnqualifiedGlobalDebug` 正则门禁，CI 永久防回归；
  3. `SyntheticTarget.cs` 故意内置了一个带计数器的全局 `::Debug` 陷阱类，由 `RunTests.cs` Suite 7 校验 `global::Debug.ShadowedCalls == 0`。

---

## 7. 帧序快照倒置短路 & 模态弹窗覆盖期间的计时器冻结

- **问题现象**：在主循环 `Update()` 中，如果状态机 Tick 排在快照采样之前，进入新场景的首帧会拿到上一帧过期的 `inActive = false` 直接杀死刚初始化的会话；此外，当宿主弹出模态子窗口遮挡主界面时，若仅凭“是否顶层窗口”判断存活，会中途销毁会话或导致计时器在暂停期间偷跑。
- **工程解法**（见 [`demo/plugin/SamplePlugin.cs`](../demo/plugin/SamplePlugin.cs) `SessionController`）：
  1. 主循环严格保证「先刷新窗体栈状态（每帧零分配查询），再推进状态机 Tick」；
  2. 拆分两个正交状态：`isFormLoaded`（窗口仍在栈中 → 保活会话）与 `isForegroundRunning`（位于顶层且未暂停 → 推进计时/能量/冷却），确保模态窗口覆盖期间自动冻结计时、关闭后无损续跑。
- **自动化验证**：`RunTests.cs` Suite 4 模拟 `5.0s` 模态暂停并断言计时零漂移、恢复后精确累计、卸载后干净退出。
