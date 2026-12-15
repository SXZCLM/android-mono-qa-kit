using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AndroidMonoQaKit.Runtime;
using SamplePlugin;
using SyntheticApp;
using UnityEngine;

namespace AndroidMonoQaKit.Tests
{
    internal static class RunTests
    {
        private static int _passed;
        private static int _failed;
        private static readonly List<string> _failures = new List<string>();

        private static void Assert(string name, bool cond, string detail)
        {
            if (cond)
            {
                _passed++;
                Console.WriteLine("  [PASS] " + name + (string.IsNullOrEmpty(detail) ? "" : (" (" + detail + ")")));
            }
            else
            {
                _failed++;
                string msg = "[FAIL] " + name + " -> " + detail;
                _failures.Add(msg);
                Console.WriteLine("  " + msg);
            }
        }

        private static int Main(string[] args)
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "mono_qa_kit_l1_" + DateTime.Now.Ticks);
            Directory.CreateDirectory(tmpDir);
            Application.persistentDataPath = tmpDir;
            HookDiagnostics.SharedDebugDir = Path.Combine(tmpDir, "shared_debug");
            Directory.CreateDirectory(HookDiagnostics.SharedDebugDir);

            Console.WriteLine("=== L1 Headless Mono Test Suite (Patched Target + Production Plugin) ===");
            try
            {
                TestPatchedIlHooksExecution(tmpDir);
                TestExceptionIsolationAndLogMirroring(tmpDir);
                TestSchemaBackwardCompatibility();
                TestSessionPauseFreezeAndSimulation();
                TestLogRotation(tmpDir);
                TestL3CommandBusProtocolAndNoBom(tmpDir);
                TestZeroShadowedGlobalDebug();
            }
            catch (Exception ex)
            {
                _failed++;
                string msg = "[CRASH] Unhandled exception: " + ex;
                _failures.Add(msg);
                Console.WriteLine(msg);
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }

            Console.WriteLine("----------------------------------------------------------");
            Console.WriteLine(string.Format("L1 Mono Tests Summary: {0} PASSED, {1} FAILED", _passed, _failed));
            if (_failed > 0)
            {
                for (int i = 0; i < _failures.Count; i++) Console.WriteLine("  * " + _failures[i]);
                return 1;
            }
            return 0;
        }

        private static void TestPatchedIlHooksExecution(string tmpDir)
        {
            Console.WriteLine("[Suite 1] Live Execution of All 4 Mono.Cecil IL Hook Modes on Patched DLL");
            PluginEntry.ResetAllForTests();
            RotatingMirrorLogger.ResetPathForTests(Path.Combine(tmpDir, "suite1.log"));

            // 1. postfix_void on void method
            AppRuntime rt = new AppRuntime();
            rt.OnCreate();
            Assert("Hook1_PostfixVoid_OnCreate",
                rt.Created && HookDiagnostics.GetHookCount("app_create") == 1,
                "created=True hookCount=" + HookDiagnostics.GetHookCount("app_create"));

            // 2. prefix_bool_return (input guard)
            InputCanvas canvas = new InputCanvas();
            PluginEntry.InputBlocked = false;
            canvas.OnInputUpdate();
            PluginEntry.InputBlocked = true;
            canvas.OnInputUpdate();
            Assert("Hook2_PrefixBoolReturn_InputGuard",
                canvas.ProcessedInputFrames == 1 && HookDiagnostics.GetHookCount("input_guard") == 2,
                "processed=" + canvas.ProcessedInputFrames + " guardChecks=" + HookDiagnostics.GetHookCount("input_guard"));

            // 3. postfix_void with early return AND try/finally boundary preservation
            rt.SaveState(-1, false); // early return branch
            bool earlyBranchOk = (rt.FinallyExecutions == 0 && PluginEntry.LastSavedSlot == -1 && HookDiagnostics.GetHookCount("save_state") == 1);
            rt.SaveState(2, true);   // try/finally normal branch
            bool tryFinallyOk = (rt.FinallyExecutions == 1 && rt.SaveCount == 1
                && PluginEntry.LastSavedSlot == 2 && PluginEntry.LastSaveAuto
                && HookDiagnostics.GetHookCount("save_state") == 2);
            Assert("Hook3_PostfixVoid_EarlyReturnAndTryFinally",
                earlyBranchOk && tryFinallyOk,
                string.Format("finally={0} slot={1} hookCalls={2}", rt.FinallyExecutions, PluginEntry.LastSavedSlot, HookDiagnostics.GetHookCount("save_state")));

            // 4. postfix_void on non-void bool method (must preserve return value on evaluation stack!)
            ActionSession session = new ActionSession();
            bool rTrue = session.Init(true);
            bool rFalse = session.Init(false);
            Assert("Hook4_PostfixVoid_PreservesBoolReturnStack",
                rTrue && !rFalse && PluginEntry.Session.Active && HookDiagnostics.GetHookCount("action_init") == 2,
                string.Format("rTrue={0} rFalse={1} hooks={2}", rTrue, rFalse, HookDiagnostics.GetHookCount("action_init")));

            // 5. prefix_modify_arg (rewrites param 0 via Starg before body executes)
            PluginEntry.DeltaBonus = 5;
            int computed = session.ApplyDelta(10, 3);
            Assert("Hook5_PrefixModifyArg_RewritesParam0",
                computed == 45 && session.LastComputedValue == 45 && HookDiagnostics.GetHookCount("modify_delta") == 1,
                "expected=(10+5)*3=45 actual=" + computed);

            // 6. prefix_void (runs before target body to suppress legacy side effects)
            MainScreen screen = new MainScreen();
            PluginEntry.SuppressNextLegacyCutscene = true;
            screen.Init();
            bool suppressedFirst = (screen.InitCalls == 1 && screen.LegacyCutsceneTriggered == 0 && HookDiagnostics.GetHookCount("legacy_cutscene_suppressed") == 1);
            screen.SkipLegacyCutscene = false;
            screen.Init();
            bool normalSecond = (screen.InitCalls == 2 && screen.LegacyCutsceneTriggered == 1);
            Assert("Hook6_PrefixVoid_SuppressesLegacySideEffect",
                suppressedFirst && normalSecond,
                string.Format("initCalls={0} legacyTriggered={1}", screen.InitCalls, screen.LegacyCutsceneTriggered));
        }

        private static void TestExceptionIsolationAndLogMirroring(string tmpDir)
        {
            Console.WriteLine("[Suite 2] Hook Exception Isolation & Real-Time Error Mirroring");
            PluginEntry.ResetAllForTests();
            RotatingMirrorLogger.ResetPathForTests(Path.Combine(tmpDir, "suite2.log"));
            string mirrorPath = Path.Combine(HookDiagnostics.SharedDebugDir, "mirrored_errors.log");
            if (File.Exists(mirrorPath)) File.Delete(mirrorPath);

            PluginEntry.ForceThrowInOnCreate = true;
            AppRuntime rt = new AppRuntime();
            bool hostSurvived = true;
            try { rt.OnCreate(); }
            catch { hostSurvived = false; }

            bool mirrored = File.Exists(mirrorPath)
                && File.ReadAllText(mirrorPath, Encoding.UTF8).IndexOf("simulated plugin failure") >= 0;

            Assert("ExceptionIsolatedFromHost",
                hostSurvived && rt.Created && HookDiagnostics.ErrorCount == 1,
                string.Format("hostSurvived={0} errors={1}", hostSurvived, HookDiagnostics.ErrorCount));
            Assert("ErrorMirroredToSharedDir",
                mirrored,
                mirrorPath);
        }

        private static void TestSchemaBackwardCompatibility()
        {
            Console.WriteLine("[Suite 3] Companion State Schema v1 -> v2 Compatibility");
            CompanionState v2 = new CompanionState();
            v2.Quota = 1280;
            v2.HealthScore = 92;
            v2.Mode = AutomationMode.Strict;
            v2.OverlayCollapsed = true;
            v2.FontPreset = 2;

            CompanionState roundtrip = CompanionState.Deserialize(v2.Serialize());
            Assert("SchemaV2_Roundtrip",
                roundtrip.SchemaVersion == 2 && roundtrip.Quota == 1280 && roundtrip.HealthScore == 92
                && roundtrip.Mode == AutomationMode.Strict && roundtrip.OverlayCollapsed && roundtrip.FontPreset == 2,
                "all v2 fields preserved");

            // Legacy v1 omits mode, overlayCollapsed, fontPreset
            CompanionState upgraded = CompanionState.Deserialize("schema=1\nquota=777\nhealthScore=66\n");
            Assert("SchemaV1_SafeUpgradeDefaults",
                upgraded.SchemaVersion == 2 && upgraded.Quota == 777 && upgraded.HealthScore == 66
                && upgraded.Mode == AutomationMode.Manual && !upgraded.OverlayCollapsed && upgraded.FontPreset == 1,
                "v1 upgraded to v2 with safe defaults");
        }

        private static void TestSessionPauseFreezeAndSimulation()
        {
            Console.WriteLine("[Suite 4] Modal Overlay Pause-Freeze & 120-Cycle Invariants");
            PluginEntry.ResetAllForTests();
            SessionController s = PluginEntry.Session;
            s.Active = true;
            s.Energy = 45f;
            s.BuffTimer = 8.0f;
            s.CooldownTimer = 5.0f;

            // Modal overlay active: form still loaded (true), foreground running (false) -> timers MUST freeze
            s.UpdateTick(5.0f, true, false);
            Assert("ModalOverlay_KeepsSessionAliveAndFreezesTimers",
                s.Active
                && Mathf.Abs(s.Energy - 45f) < 0.01f
                && Mathf.Abs(s.BuffTimer - 8.0f) < 0.01f
                && Mathf.Abs(s.CooldownTimer - 5.0f) < 0.01f
                && Mathf.Abs(s.ActiveElapsedSeconds) < 0.001f,
                "5.0s modal pause -> zero timer drift");

            // Resume foreground running -> active elapsed tracks accurately
            s.UpdateTick(1.0f, true, true);
            bool activeTickOk = s.Active && s.Energy > 49.0f && s.BuffTimer < 7.1f && Mathf.Abs(s.ActiveElapsedSeconds - 1.0f) < 0.01f;
            // Unload form -> clean shutdown
            s.UpdateTick(0.1f, false, false);
            Assert("SessionResumeAndCleanUnload",
                activeTickOk && !s.Active,
                string.Format("elapsed={0:F2}s activeAfterExit={1}", s.ActiveElapsedSeconds, s.Active));

            // 9-slice border invariant check across all DPI scale multipliers
            int bWin, bCard, bBtn;
            bool borderOk = true;
            for (int px = 1; px <= 4; px++)
            {
                PluginEntry.Ui.ConfigureBorders(px, out bWin, out bCard, out bBtn);
                if (!(bWin < 8 * px && bCard < 8 * px && bBtn < 6 * px)) borderOk = false;
            }
            Assert("NineSliceBorderInvariants_1xTo4x", borderOk, "border < texSize / 2 holds for px=1..4");
        }

        private static void TestLogRotation(string tmpDir)
        {
            Console.WriteLine("[Suite 5] Persistent 128 KB Log Rotation");
            string rotPath = Path.Combine(tmpDir, "rotate_test.log");
            RotatingMirrorLogger.ResetPathForTests(rotPath);
            string payload = new string('X', 3600);
            for (int i = 0; i < 45; i++)
            {
                RotatingMirrorLogger.Info("rot_" + i + "_" + payload);
            }
            Assert("LogRotation_CreatesOldBackup",
                File.Exists(rotPath + ".old") && File.Exists(rotPath),
                "rolled over >128KB into .old");
        }

        private static void TestL3CommandBusProtocolAndNoBom(string tmpDir)
        {
            Console.WriteLine("[Suite 6] L3 Command Bus File IPC, Strict BOM-Free UTF-8 JSON & Sanitization");
            PluginEntry.ResetAllForTests();
            string busDir = Path.Combine(tmpDir, "l3_bus");
            Directory.CreateDirectory(busDir);
            L3CommandBus.CommandDirOverride = busDir;

            try
            {
                string reqId;
                List<string> cmds;
                L3CommandBus.ParseBatchLines("# header\n\nid=batch_01\n  PING \nset_mode=strict\n", out reqId, out cmds);
                Assert("L3_ParseBatchLines",
                    reqId == "batch_01" && cmds.Count == 2 && cmds[0] == "PING" && cmds[1] == "set_mode=strict",
                    string.Format("req={0} count={1}", reqId, cmds.Count));

                string safeStem = L3CommandBus.SanitizeFileStem("../../etc/shot_01.png");
                Assert("L3_SanitizeFileStem_BlocksTraversal",
                    safeStem == "etcshot_01",
                    "sanitized=" + safeStem);

                string cmdPath = Path.Combine(busDir, L3CommandBus.CMD_FILE_NAME);
                File.WriteAllText(cmdPath, "id=req_l1_01\nping\nselftest\nset_mode=strict\nstep_cycles=12\n", Encoding.UTF8);

                Time.realtimeSinceStartup += 5.0f;
                L3CommandBus.Poll(null, PluginEntry.CommandHandler);

                string resPath = Path.Combine(busDir, L3CommandBus.RESULT_FILE_NAME);
                string telePath = Path.Combine(busDir, L3CommandBus.TELEMETRY_FILE_NAME);
                bool consumed = !File.Exists(cmdPath);
                byte[] resBytes = File.Exists(resPath) ? File.ReadAllBytes(resPath) : new byte[0];
                byte[] teleBytes = File.Exists(telePath) ? File.ReadAllBytes(telePath) : new byte[0];
                bool resNoBom = resBytes.Length > 3 && !(resBytes[0] == 0xEF && resBytes[1] == 0xBB && resBytes[2] == 0xBF);
                bool teleNoBom = teleBytes.Length > 3 && !(teleBytes[0] == 0xEF && teleBytes[1] == 0xBB && teleBytes[2] == 0xBF);

                string resJson = Encoding.UTF8.GetString(resBytes);
                string teleJson = Encoding.UTF8.GetString(teleBytes);

                Assert("L3_PollConsumesAndAppliesBatch",
                    consumed && PluginEntry.State.Mode == AutomationMode.Strict && PluginEntry.State.Quota == 630,
                    string.Format("consumed={0} mode={1} quota={2}", consumed, PluginEntry.State.Mode, PluginEntry.State.Quota));
                Assert("L3_StrictUtf8NoBom",
                    resNoBom && teleNoBom,
                    string.Format("resBytes={0} teleBytes={1}", resBytes.Length, teleBytes.Length));
                Assert("L3_ResultAndTelemetryContract",
                    resJson.IndexOf("\"reqId\": \"req_l1_01\"") >= 0
                    && resJson.IndexOf("\"pendingAsync\": false") >= 0
                    && resJson.IndexOf("\"status\": \"ok\"") >= 0
                    && teleJson.IndexOf("\"selfTest\": \"PASS 6/6\"") >= 0
                    && teleJson.IndexOf("\"errorCount\": 0") >= 0,
                    "reqId/pendingAsync/status/telemetry ok");

                // Unknown command yields graceful partial status without runtime errors
                L3BatchReport partial = L3CommandBus.ExecuteBatchSync("id=req_partial\nping\nbogus_cmd=1\n", busDir, PluginEntry.CommandHandler);
                Assert("L3_UnknownCommandGracefulPartial",
                    partial.Status == "partial" && partial.Outcomes.Count == 2 && partial.Outcomes[0].Ok && !partial.Outcomes[1].Ok
                    && HookDiagnostics.ErrorCount == 0,
                    "status=" + partial.Status + " errors=" + HookDiagnostics.ErrorCount);
            }
            finally
            {
                L3CommandBus.CommandDirOverride = null;
            }
        }

        private static void TestZeroShadowedGlobalDebug()
        {
            Console.WriteLine("[Suite 7] Global ::Debug Namespace Shadowing Guard");
            Assert("GlobalDebug_ZeroShadowedCalls",
                global::Debug.ShadowedCalls == 0 && UnityEngine.Debug.LogCount > 0,
                string.Format("shadowed={0} unityLogs={1}", global::Debug.ShadowedCalls, UnityEngine.Debug.LogCount));
        }
    }
}
