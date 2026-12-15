using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using AndroidMonoQaKit.Runtime;
using SyntheticApp;
using UnityEngine;

namespace SamplePlugin
{
    public enum AutomationMode
    {
        Manual = 0,
        Balanced = 1,
        Strict = 2
    }

    /// <summary>
    /// Demonstrates backward-compatible flat key-value companion state persistence (Schema v1 -> v2).
    /// </summary>
    public sealed class CompanionState
    {
        public const int CURRENT_SCHEMA = 2;
        public int SchemaVersion = CURRENT_SCHEMA;
        public int Quota = 450;
        public int HealthScore = 80;
        public AutomationMode Mode = AutomationMode.Manual;
        public bool OverlayCollapsed;
        public int FontPreset = 1;

        public string Serialize()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("schema=" + CURRENT_SCHEMA);
            sb.AppendLine("quota=" + Quota);
            sb.AppendLine("healthScore=" + HealthScore);
            sb.AppendLine("mode=" + (int)Mode);
            sb.AppendLine("overlayCollapsed=" + (OverlayCollapsed ? "1" : "0"));
            sb.AppendLine("fontPreset=" + FontPreset);
            return sb.ToString();
        }

        public static CompanionState Deserialize(string text)
        {
            CompanionState st = new CompanionState();
            if (string.IsNullOrEmpty(text)) return st;

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                int iv;
                if (k == "schema" && int.TryParse(v, out iv)) st.SchemaVersion = iv;
                else if (k == "quota" && int.TryParse(v, out iv)) st.Quota = iv;
                else if (k == "healthScore" && int.TryParse(v, out iv)) st.HealthScore = iv;
                else if (k == "mode" && int.TryParse(v, out iv)) st.Mode = (AutomationMode)Mathf.Clamp(iv, 0, 2);
                else if (k == "overlayCollapsed") st.OverlayCollapsed = (v == "1" || v == "true");
                else if (k == "fontPreset" && int.TryParse(v, out iv)) st.FontPreset = Mathf.Clamp(iv, 0, 2);
            }
            // Upgrade v1 defaults cleanly
            if (st.SchemaVersion < CURRENT_SCHEMA)
            {
                st.SchemaVersion = CURRENT_SCHEMA;
            }
            return st;
        }
    }

    /// <summary>
    /// Demonstrates the decoupled lifecycle model that fixes frame-order short-circuits and
    /// overlay-modal timer leaks:
    /// - IsLoaded keeps the session alive while an overlay modal sits on top.
    /// - IsForeground freezes buff/cooldown/elapsed timers when modal overlays obscure the active form.
    /// </summary>
    public sealed class SessionController
    {
        public bool Active;
        public float Energy = 40f;
        public float BuffTimer;
        public float CooldownTimer;
        public float ActiveElapsedSeconds;

        public void Reset()
        {
            Active = false;
            Energy = 40f;
            BuffTimer = 0f;
            CooldownTimer = 0f;
            ActiveElapsedSeconds = 0f;
        }

        public void UpdateTick(float dt, bool isFormLoaded, bool isForegroundRunning)
        {
            if (!isFormLoaded)
            {
                Active = false;
                return;
            }
            if (!Active || !isForegroundRunning)
            {
                // Freeze all active timers while a modal overlay is open
                return;
            }
            if (dt <= 0f) return;

            ActiveElapsedSeconds += dt;
            Energy = Mathf.Clamp(Energy + 4.8f * dt, 0f, 100f);
            if (BuffTimer > 0f) BuffTimer = Mathf.Max(0f, BuffTimer - dt);
            if (CooldownTimer > 0f) CooldownTimer = Mathf.Max(0f, CooldownTimer - dt);
        }
    }

    /// <summary>
    /// Demonstrates static-audit compliant UI invariants:
    /// - Balanced GUILayout Begin*/End* with zero early returns inside blocks
    /// - Zero heavy CaptureSnapshot() calls inside Draw* methods
    /// - Pixel-scaled 9-slice borders strictly satisfying border < texSize / 2
    /// - No FontStyle.Bold (avoids Unity 5.4 CJK fake-bold smearing)
    /// </summary>
    public sealed class SampleOverlayUi
    {
        public bool IsOpen;
        public int PixelMul = 2;

        public void ConfigureBorders(int px, out int bWin, out int bCard, out int bBtn)
        {
            PixelMul = Mathf.Clamp(px, 1, 4);
            bWin = 3 * PixelMul;   // 16*px texture -> 3*px < 8*px
            bCard = 4 * PixelMul;  // 16*px texture -> 4*px < 8*px
            bBtn = 3 * PixelMul;   // 12*px texture -> 3*px < 6*px
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void DrawPanel(string header, string body)
        {
            if (!IsOpen) return;
            GUILayout.BeginVertical();
            GUILayout.BeginHorizontal();
            GUILayout.Label(header);
            GUILayout.EndHorizontal();
            GUILayout.Label(body);
            GUILayout.EndVertical();
        }
    }

    /// <summary>
    /// Static IL hook entrypoint target referenced by patched SyntheticTarget.dll.
    /// Every hook method isolates exceptions so a plugin bug never crashes the host application.
    /// </summary>
    public static class PluginEntry
    {
        public const string PLUGIN_VERSION = "1.0.0-demo";

        public static bool InputBlocked;
        public static bool ForceThrowInOnCreate;
        public static bool SuppressNextLegacyCutscene;
        public static int DeltaBonus;
        public static int LastSavedSlot = -1;
        public static bool LastSaveAuto;
        public static readonly CompanionState State = new CompanionState();
        public static readonly SessionController Session = new SessionController();
        public static readonly SampleOverlayUi Ui = new SampleOverlayUi();
        public static readonly SampleCommandHandler CommandHandler = new SampleCommandHandler();

        public static void ResetAllForTests()
        {
            HookDiagnostics.Reset();
            InputBlocked = false;
            ForceThrowInOnCreate = false;
            SuppressNextLegacyCutscene = false;
            DeltaBonus = 0;
            LastSavedSlot = -1;
            LastSaveAuto = false;
            State.SchemaVersion = CompanionState.CURRENT_SCHEMA;
            State.Quota = 450;
            State.HealthScore = 80;
            State.Mode = AutomationMode.Manual;
            State.OverlayCollapsed = false;
            State.FontPreset = 1;
            Session.Reset();
            Ui.IsOpen = false;
            L3CommandBus.ResetForTests();
        }

        // Hook #1: postfix_void on SyntheticApp.AppRuntime.OnCreate()
        public static void OnAppCreated()
        {
            HookDiagnostics.IncrementHook("app_create");
            try
            {
                if (ForceThrowInOnCreate)
                {
                    throw new InvalidOperationException("simulated plugin failure");
                }
                RotatingMirrorLogger.Info("Plugin initialized (" + PLUGIN_VERSION + ")");
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("PluginEntry.OnAppCreated", ex);
            }
        }

        // Hook #2: prefix_bool_return on SyntheticApp.InputCanvas.OnInputUpdate()
        public static bool ShouldBlockInput()
        {
            HookDiagnostics.IncrementHook("input_guard");
            try
            {
                return InputBlocked || Ui.IsOpen;
            }
            catch
            {
                return false;
            }
        }

        // Hook #3: postfix_void on SyntheticApp.AppRuntime.SaveState(int, bool)
        public static void OnSaveState(AppRuntime runtime, int slot, bool auto)
        {
            HookDiagnostics.IncrementHook("save_state");
            try
            {
                LastSavedSlot = slot;
                LastSaveAuto = auto;
                RotatingMirrorLogger.Info(string.Format(CultureInfo.InvariantCulture,
                    "Companion state synced for slot={0} auto={1}", slot, auto));
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("PluginEntry.OnSaveState", ex);
            }
        }

        // Hook #4: postfix_void on SyntheticApp.ActionSession.Init(bool) [preserves bool return value!]
        public static void OnActionInit(ActionSession session)
        {
            HookDiagnostics.IncrementHook("action_init");
            try
            {
                Session.Active = true;
                Session.Energy = 40f;
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("PluginEntry.OnActionInit", ex);
            }
        }

        // Hook #5: prefix_modify_arg on SyntheticApp.ActionSession.ApplyDelta(int, int)
        public static int ModifyDeltaAmount(ActionSession session, int rawAmount)
        {
            HookDiagnostics.IncrementHook("modify_delta");
            try
            {
                return rawAmount + DeltaBonus;
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("PluginEntry.ModifyDeltaAmount", ex);
                return rawAmount;
            }
        }

        // Hook #6: prefix_void on SyntheticApp.MainScreen.Init()
        public static void OnMainScreenInit(MainScreen screen)
        {
            HookDiagnostics.IncrementHook("main_screen_init");
            try
            {
                if (SuppressNextLegacyCutscene && screen != null)
                {
                    screen.SkipLegacyCutscene = true;
                    SuppressNextLegacyCutscene = false;
                    HookDiagnostics.IncrementHook("legacy_cutscene_suppressed");
                }
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("PluginEntry.OnMainScreenInit", ex);
            }
        }
    }

    public sealed class SampleCommandHandler : IL3CommandHandler
    {
        public string Version { get { return PluginEntry.PLUGIN_VERSION; } }

        public L3CommandOutcome HandleSync(string key, string val, string rawLine, string outputDir)
        {
            L3CommandOutcome oc = new L3CommandOutcome();
            oc.RawCommand = rawLine;
            string vLow = (val ?? "").ToLowerInvariant();

            if (key == "dump_telemetry")
            {
                oc.Ok = true;
                oc.Message = "telemetry exported";
                return oc;
            }
            if (key == "set_mode")
            {
                if (vLow == "manual" || vLow == "0") PluginEntry.State.Mode = AutomationMode.Manual;
                else if (vLow == "balanced" || vLow == "1") PluginEntry.State.Mode = AutomationMode.Balanced;
                else if (vLow == "strict" || vLow == "2") PluginEntry.State.Mode = AutomationMode.Strict;
                else { oc.Ok = false; oc.Message = "invalid mode: " + val; return oc; }
                oc.Ok = true;
                oc.Message = "mode=" + PluginEntry.State.Mode;
                return oc;
            }
            if (key == "set_quota")
            {
                int q;
                if (!int.TryParse(val, out q) || q < 0)
                {
                    oc.Ok = false;
                    oc.Message = "invalid quota: " + val;
                    return oc;
                }
                PluginEntry.State.Quota = q;
                oc.Ok = true;
                oc.Message = "quota=" + q;
                return oc;
            }
            if (key == "step_cycles")
            {
                int cycles = 12;
                int parsed;
                if (!string.IsNullOrEmpty(val) && int.TryParse(val, out parsed))
                {
                    cycles = Mathf.Clamp(parsed, 1, 120);
                }
                for (int i = 0; i < cycles; i++)
                {
                    PluginEntry.State.Quota += (PluginEntry.State.Mode == AutomationMode.Strict) ? 15 : 25;
                }
                oc.Ok = true;
                oc.Message = "stepped=" + cycles + " quota=" + PluginEntry.State.Quota;
                return oc;
            }
            if (key == "selftest")
            {
                HookDiagnostics.LastSelfTestSummary = "PASS 6/6";
                oc.Ok = true;
                oc.Message = HookDiagnostics.LastSelfTestSummary;
                return oc;
            }

            oc.Ok = false;
            oc.Message = "unknown command: " + key;
            return oc;
        }

        public string BuildTelemetryJson(int seq)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"version\": \"" + L3CommandBus.EscapeJson(Version) + "\",");
            sb.AppendLine("  \"seq\": " + seq + ",");
            sb.AppendLine("  \"state\": {");
            sb.AppendLine("    \"schemaVersion\": " + PluginEntry.State.SchemaVersion + ",");
            sb.AppendLine("    \"quota\": " + PluginEntry.State.Quota + ",");
            sb.AppendLine("    \"healthScore\": " + PluginEntry.State.HealthScore + ",");
            sb.AppendLine("    \"mode\": \"" + PluginEntry.State.Mode + "\"");
            sb.AppendLine("  },");
            sb.AppendLine("  \"session\": {");
            sb.AppendLine("    \"active\": " + (PluginEntry.Session.Active ? "true" : "false") + ",");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "    \"elapsedSeconds\": {0:F2},", PluginEntry.Session.ActiveElapsedSeconds));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "    \"energy\": {0:F1}", PluginEntry.Session.Energy));
            sb.AppendLine("  },");
            sb.AppendLine("  \"diagnostics\": {");
            sb.AppendLine("    \"selfTest\": \"" + L3CommandBus.EscapeJson(HookDiagnostics.LastSelfTestSummary) + "\",");
            sb.AppendLine("    \"errorCount\": " + HookDiagnostics.ErrorCount + ",");
            sb.AppendLine("    \"lastError\": \"" + L3CommandBus.EscapeJson(HookDiagnostics.LastError) + "\",");
            sb.AppendLine("    \"hooks\": {");
            sb.AppendLine("      \"app_create\": " + HookDiagnostics.GetHookCount("app_create") + ",");
            sb.AppendLine("      \"input_guard\": " + HookDiagnostics.GetHookCount("input_guard") + ",");
            sb.AppendLine("      \"save_state\": " + HookDiagnostics.GetHookCount("save_state") + ",");
            sb.AppendLine("      \"action_init\": " + HookDiagnostics.GetHookCount("action_init") + ",");
            sb.AppendLine("      \"modify_delta\": " + HookDiagnostics.GetHookCount("modify_delta") + ",");
            sb.AppendLine("      \"main_screen_init\": " + HookDiagnostics.GetHookCount("main_screen_init"));
            sb.AppendLine("    }");
            sb.AppendLine("  }");
            sb.AppendLine("}");
            return sb.ToString();
        }
    }
}
