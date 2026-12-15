using System;

/// <summary>
/// Deliberately mimics a real legacy-app pitfall: a global-namespace `::Debug` class
/// that silently shadows `UnityEngine.Debug` whenever a plugin forgets the namespace prefix.
/// </summary>
public static class Debug
{
    public static int ShadowedCalls;
    public static void Log(object msg) { ShadowedCalls++; }
    public static void LogWarning(object msg) { ShadowedCalls++; }
    public static void LogError(object msg) { ShadowedCalls++; }
}

namespace SyntheticApp
{
    /// <summary>
    /// Pure self-authored synthetic target assembly used to verify IL injection,
    /// decompiled hook auditing, and headless runtime integration with zero third-party binaries.
    /// </summary>
    public class AppRuntime
    {
        public bool Created;
        public int FinallyExecutions;
        public int LastSavedSlot = -1;
        public bool LastSaveWasAuto;
        public int SaveCount;

        public void OnCreate()
        {
            Created = true;
        }

        /// <summary>
        /// Contains BOTH an early return branch AND a try/finally block to prove that
        /// postfix_void in-place Ret rewriting preserves exception handler boundaries and branch targets.
        /// </summary>
        public void SaveState(int slot, bool auto)
        {
            if (slot < 0)
            {
                return;
            }

            try
            {
                LastSavedSlot = slot;
                LastSaveWasAuto = auto;
                SaveCount++;
            }
            finally
            {
                FinallyExecutions++;
            }
        }
    }

    public class InputCanvas
    {
        public int ProcessedInputFrames;

        /// <summary>
        /// Guarded by prefix_bool_return: returns early when overlay UI owns touch focus.
        /// </summary>
        public void OnInputUpdate()
        {
            ProcessedInputFrames++;
        }
    }

    public class ActionSession
    {
        public int LastComputedValue;

        /// <summary>
        /// Non-void method with two distinct return paths to verify postfix_void preserves
        /// the boolean return value already sitting on the CIL evaluation stack.
        /// </summary>
        public bool Init(bool shouldSucceed)
        {
            if (!shouldSucceed)
            {
                return false;
            }
            return true;
        }

        /// <summary>
        /// Target for prefix_modify_arg: parameter 0 (amount) is rewritten before body executes.
        /// </summary>
        public int ApplyDelta(int amount, int multiplier)
        {
            LastComputedValue = amount * multiplier;
            return LastComputedValue;
        }
    }

    public class MainScreen
    {
        public int InitCalls;
        public bool SkipLegacyCutscene;
        public int LegacyCutsceneTriggered;

        /// <summary>
        /// Target for prefix_void: plugin can inspect/suppress legacy side effects before body runs.
        /// </summary>
        public void Init()
        {
            InitCalls++;
            if (!SkipLegacyCutscene)
            {
                LegacyCutsceneTriggered++;
            }
        }
    }
}
