using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

namespace AndroidMonoQaKit.Runtime
{
    /// <summary>
    /// Live runtime health counters for minimal-invasive IL hooks and telemetry exports.
    /// Compatible with both legacy .NET v2.0.50727 (Unity 5.4 / Mono) and modern Mono profiles.
    /// </summary>
    public static class HookDiagnostics
    {
        public static string SharedDebugDir = "";
        public static readonly Dictionary<string, int> HookCounts = new Dictionary<string, int>();
        public static int ErrorCount;
        public static string LastError = "none";
        public static string LastSelfTestSummary = "not_run";
        public static readonly List<string> RecentLogs = new List<string>();
        private const int MAX_RECENT_LOGS = 80;

        public static void Reset()
        {
            HookCounts.Clear();
            ErrorCount = 0;
            LastError = "none";
            LastSelfTestSummary = "not_run";
            RecentLogs.Clear();
        }

        public static void IncrementHook(string hookId)
        {
            if (string.IsNullOrEmpty(hookId)) return;
            int cur;
            if (HookCounts.TryGetValue(hookId, out cur))
            {
                HookCounts[hookId] = cur + 1;
            }
            else
            {
                HookCounts[hookId] = 1;
            }
        }

        public static int GetHookCount(string hookId)
        {
            int cur;
            return HookCounts.TryGetValue(hookId, out cur) ? cur : 0;
        }

        public static void AppendRecentLog(string line)
        {
            RecentLogs.Add(line);
            if (RecentLogs.Count > MAX_RECENT_LOGS)
            {
                RecentLogs.RemoveAt(0);
            }
        }

        public static string ResolveOutputDir()
        {
            if (!string.IsNullOrEmpty(SharedDebugDir))
            {
                try
                {
                    if (!Directory.Exists(SharedDebugDir)) Directory.CreateDirectory(SharedDebugDir);
                    string probe = Path.Combine(SharedDebugDir, ".probe");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    return SharedDebugDir;
                }
                catch { }
            }

            try
            {
                string baseDir = Application.persistentDataPath;
                if (string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
                string fallback = Path.Combine(baseDir, "qa_bus_debug");
                if (!Directory.Exists(fallback)) Directory.CreateDirectory(fallback);
                return fallback;
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>
    /// Persistent rotating file logger (128 KB rotation) that mirrors WARN/ERR/EXC entries
    /// directly into the shared L3 debug directory for zero-touch host assertions.
    /// Always qualifies UnityEngine.Debug.* to avoid accidental binding to global ::Debug classes.
    /// </summary>
    public static class RotatingMirrorLogger
    {
        private const long MAX_LOG_BYTES = 131072;
        private static string _logFilePath;
        private static int _writeCount;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static void ResetPathForTests(string customPath)
        {
            _logFilePath = customPath;
            _writeCount = 0;
        }

        public static string GetLogFilePath()
        {
            if (!string.IsNullOrEmpty(_logFilePath)) return _logFilePath;
            try
            {
                string baseDir = Application.persistentDataPath;
                if (string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
                string logDir = Path.Combine(baseDir, "QaLogs");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                _logFilePath = Path.Combine(logDir, "runtime_debug.log");
            }
            catch
            {
                _logFilePath = "";
            }
            return _logFilePath;
        }

        private static void WriteLine(string level, string message)
        {
            try
            {
                string path = GetLogFilePath();
                if (string.IsNullOrEmpty(path)) return;

                _writeCount++;
                if ((_writeCount % 40) == 1 && File.Exists(path))
                {
                    FileInfo fi = new FileInfo(path);
                    if (fi.Length > MAX_LOG_BYTES)
                    {
                        string bak = path + ".old";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(path, bak);
                    }
                }

                string formatted = string.Format(CultureInfo.InvariantCulture,
                    "[{0}][{1}] {2}{3}",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    level, message, Environment.NewLine);

                File.AppendAllText(path, formatted, Utf8NoBom);

                if (level == "WARN" || level == "ERR" || level == "EXC")
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(HookDiagnostics.SharedDebugDir)
                            && Directory.Exists(HookDiagnostics.SharedDebugDir))
                        {
                            File.AppendAllText(
                                Path.Combine(HookDiagnostics.SharedDebugDir, "mirrored_errors.log"),
                                formatted, Utf8NoBom);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void Info(string msg)
        {
            UnityEngine.Debug.Log("[QaKit] " + msg);
            HookDiagnostics.AppendRecentLog("[INFO] " + msg);
            WriteLine("INFO", msg);
        }

        public static void Warn(string msg)
        {
            UnityEngine.Debug.LogWarning("[QaKit] " + msg);
            HookDiagnostics.AppendRecentLog("[WARN] " + msg);
            WriteLine("WARN", msg);
        }

        public static void Error(string msg)
        {
            HookDiagnostics.ErrorCount++;
            HookDiagnostics.LastError = msg;
            UnityEngine.Debug.LogError("[QaKit] " + msg);
            HookDiagnostics.AppendRecentLog("[ERR] " + msg);
            WriteLine("ERR", msg);
        }

        public static void Exception(string context, Exception ex)
        {
            string summary = context + ": " + ((ex != null) ? ex.Message : "null");
            HookDiagnostics.ErrorCount++;
            HookDiagnostics.LastError = summary;
            UnityEngine.Debug.LogError("[QaKit] " + summary);
            HookDiagnostics.AppendRecentLog("[EXC] " + summary);
            WriteLine("EXC", summary);
        }
    }

    public sealed class L3CommandOutcome
    {
        public string RawCommand = "";
        public bool Ok;
        public string Message = "";
    }

    public sealed class L3BatchReport
    {
        public int Seq;
        public string ReqId = "";
        public bool PendingAsync;
        public string Status = "ok";
        public readonly List<L3CommandOutcome> Outcomes = new List<L3CommandOutcome>();
    }

    public interface IL3CommandHandler
    {
        string Version { get; }
        L3CommandOutcome HandleSync(string key, string val, string rawLine, string outputDir);
        string BuildTelemetryJson(int seq);
    }

    /// <summary>
    /// Non-click L3 File IPC Command Bus & BOM-free Structured Telemetry Engine.
    /// - Single stat() poll throttled to 0.4s when idle.
    /// - Atomic consume of cmd.txt (pushed via cmd.tmp -> mv cmd.txt from host).
    /// - Sequential execution (coroutine in Unity runtime; synchronous in L1 headless tests).
    /// - Atomic UTF-8 (no BOM) output of cmd_result.json (reqId + pendingAsync) and telemetry.json.
    /// </summary>
    public static class L3CommandBus
    {
        public const string CMD_FILE_NAME = "cmd.txt";
        public const string RESULT_FILE_NAME = "cmd_result.json";
        public const string TELEMETRY_FILE_NAME = "telemetry.json";

        public static string CommandDirOverride;
        public static bool IsBusy { get; private set; }
        public static int CommandSequence { get; private set; }

        private const float POLL_INTERVAL_SEC = 0.4f;
        private static float _lastPollRealtime = -10f;
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static void ResetForTests()
        {
            IsBusy = false;
            CommandSequence = 0;
            _lastPollRealtime = -10f;
        }

        public static string ResolveCommandDir()
        {
            if (!string.IsNullOrEmpty(CommandDirOverride))
            {
                if (!Directory.Exists(CommandDirOverride)) Directory.CreateDirectory(CommandDirOverride);
                return CommandDirOverride;
            }
            return HookDiagnostics.ResolveOutputDir();
        }

        public static void Poll(MonoBehaviour host, IL3CommandHandler handler)
        {
            if (IsBusy || handler == null) return;

            float now = Time.realtimeSinceStartup;
            if (now - _lastPollRealtime < POLL_INTERVAL_SEC) return;
            _lastPollRealtime = now;

            try
            {
                string dir = !string.IsNullOrEmpty(CommandDirOverride)
                    ? CommandDirOverride
                    : HookDiagnostics.SharedDebugDir;
                if (string.IsNullOrEmpty(dir)) return;

                string cmdPath = Path.Combine(dir, CMD_FILE_NAME);
                if (!File.Exists(cmdPath)) return;

                string rawText = "";
                try
                {
                    rawText = File.ReadAllText(cmdPath, Encoding.UTF8);
                }
                finally
                {
                    try { if (File.Exists(cmdPath)) File.Delete(cmdPath); } catch { }
                }

                if (string.IsNullOrEmpty(rawText) || rawText.Trim().Length == 0) return;

                if (host != null)
                {
                    StartBatchOnHost(host, rawText, dir, handler);
                }
                else
                {
                    ExecuteBatchSync(rawText, dir, handler);
                }
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("L3CommandBus.Poll", ex);
            }
        }

        /// <summary>
        /// Kept NoInlining so headless Mono tests that pass host=null never trigger JIT
        /// resolution of Unity coroutine types unless actually running inside Unity.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void StartBatchOnHost(MonoBehaviour host, string rawText, string dir, IL3CommandHandler handler)
        {
            host.StartCoroutine(ExecuteBatchCoroutine(rawText, dir, handler));
        }

        public static void ParseBatchLines(string rawText, out string reqId, out List<string> commands)
        {
            reqId = "";
            commands = new List<string>();
            if (string.IsNullOrEmpty(rawText)) return;

            string[] lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;

                string key, val;
                SplitKeyValue(line, out key, out val);
                if (key == "id")
                {
                    reqId = val;
                    continue;
                }
                commands.Add(line);
            }
        }

        public static void SplitKeyValue(string line, out string key, out string val)
        {
            key = "";
            val = "";
            if (string.IsNullOrEmpty(line)) return;
            int eq = line.IndexOf('=');
            if (eq < 0)
            {
                key = line.Trim().ToLowerInvariant();
            }
            else
            {
                key = line.Substring(0, eq).Trim().ToLowerInvariant();
                val = line.Substring(eq + 1).Trim();
            }
        }

        public static string SanitizeFileStem(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            StringBuilder sb = new StringBuilder();
            string trimmed = raw.Trim();
            if (trimmed.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 4);
            }
            for (int i = 0; i < trimmed.Length && sb.Length < 48; i++)
            {
                char c = trimmed[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        public static L3BatchReport ExecuteBatchSync(string rawText, string outputDir, IL3CommandHandler handler)
        {
            CommandSequence++;
            string reqId;
            List<string> cmds;
            ParseBatchLines(rawText, out reqId, out cmds);

            L3BatchReport report = new L3BatchReport();
            report.Seq = CommandSequence;
            report.ReqId = string.IsNullOrEmpty(reqId) ? ("seq_" + CommandSequence) : reqId;
            report.PendingAsync = false;

            int failCount = 0;
            for (int i = 0; i < cmds.Count; i++)
            {
                L3CommandOutcome oc = DispatchSingle(cmds[i], outputDir, handler);
                report.Outcomes.Add(oc);
                if (!oc.Ok) failCount++;
            }

            report.Status = (failCount == 0) ? "ok" : ((failCount == cmds.Count && cmds.Count > 0) ? "error" : "partial");

            if (!string.IsNullOrEmpty(outputDir))
            {
                WriteTelemetry(outputDir, handler.BuildTelemetryJson(report.Seq));
                WriteBatchResult(report, outputDir);
            }
            return report;
        }

        private static IEnumerator ExecuteBatchCoroutine(string rawText, string outputDir, IL3CommandHandler handler)
        {
            IsBusy = true;
            CommandSequence++;
            string reqId;
            List<string> cmds;
            ParseBatchLines(rawText, out reqId, out cmds);

            L3BatchReport report = new L3BatchReport();
            report.Seq = CommandSequence;
            report.ReqId = string.IsNullOrEmpty(reqId) ? ("seq_" + CommandSequence) : reqId;
            report.PendingAsync = true;
            report.Status = "running";
            WriteBatchResult(report, outputDir);

            int failCount = 0;
            try
            {
                for (int i = 0; i < cmds.Count; i++)
                {
                    string key, val;
                    SplitKeyValue(cmds[i], out key, out val);
                    if (key == "wait")
                    {
                        float sec = 0.5f;
                        float parsed;
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                        {
                            sec = Mathf.Clamp(parsed, 0.05f, 30f);
                        }
                        float deadline = Time.realtimeSinceStartup + sec;
                        while (Time.realtimeSinceStartup < deadline) yield return null;

                        L3CommandOutcome waitOc = new L3CommandOutcome();
                        waitOc.RawCommand = cmds[i];
                        waitOc.Ok = true;
                        waitOc.Message = string.Format(CultureInfo.InvariantCulture, "waited {0:F2}s", sec);
                        report.Outcomes.Add(waitOc);
                    }
                    else
                    {
                        L3CommandOutcome oc = DispatchSingle(cmds[i], outputDir, handler);
                        report.Outcomes.Add(oc);
                        if (!oc.Ok) failCount++;
                        yield return null;
                    }
                }

                report.PendingAsync = false;
                report.Status = (failCount == 0) ? "ok" : ((failCount == cmds.Count && cmds.Count > 0) ? "error" : "partial");
                WriteTelemetry(outputDir, handler.BuildTelemetryJson(report.Seq));
                WriteBatchResult(report, outputDir);
            }
            finally
            {
                if (report.PendingAsync)
                {
                    report.PendingAsync = false;
                    report.Status = "error";
                    try
                    {
                        WriteTelemetry(outputDir, handler.BuildTelemetryJson(report.Seq));
                        WriteBatchResult(report, outputDir);
                    }
                    catch { }
                }
                IsBusy = false;
            }
        }

        private static L3CommandOutcome DispatchSingle(string rawLine, string outputDir, IL3CommandHandler handler)
        {
            string key, val;
            SplitKeyValue(rawLine, out key, out val);

            if (key == "ping")
            {
                L3CommandOutcome pingOc = new L3CommandOutcome();
                pingOc.RawCommand = rawLine;
                pingOc.Ok = true;
                pingOc.Message = "pong " + handler.Version;
                return pingOc;
            }

            try
            {
                return handler.HandleSync(key, val, rawLine, outputDir);
            }
            catch (Exception ex)
            {
                RotatingMirrorLogger.Exception("L3Command(" + rawLine + ")", ex);
                L3CommandOutcome errOc = new L3CommandOutcome();
                errOc.RawCommand = rawLine;
                errOc.Ok = false;
                errOc.Message = "exception: " + ex.Message;
                return errOc;
            }
        }

        public static void WriteTelemetry(string dir, string json)
        {
            if (string.IsNullOrEmpty(dir)) return;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            WriteFileAtomic(Path.Combine(dir, TELEMETRY_FILE_NAME), json);
        }

        private static void WriteBatchResult(L3BatchReport report, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"seq\": " + report.Seq + ",");
            sb.AppendLine("  \"reqId\": \"" + EscapeJson(report.ReqId) + "\",");
            sb.AppendLine("  \"timestamp\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "\",");
            sb.AppendLine("  \"pendingAsync\": " + (report.PendingAsync ? "true" : "false") + ",");
            sb.AppendLine("  \"status\": \"" + EscapeJson(report.Status) + "\",");
            sb.AppendLine("  \"errorCount\": " + HookDiagnostics.ErrorCount + ",");
            sb.AppendLine("  \"commands\": [");
            for (int i = 0; i < report.Outcomes.Count; i++)
            {
                L3CommandOutcome oc = report.Outcomes[i];
                sb.Append("    { \"cmd\": \"" + EscapeJson(oc.RawCommand) + "\", \"ok\": "
                    + (oc.Ok ? "true" : "false") + ", \"message\": \"" + EscapeJson(oc.Message) + "\" }");
                sb.AppendLine((i < report.Outcomes.Count - 1) ? "," : "");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");

            WriteFileAtomic(Path.Combine(dir, RESULT_FILE_NAME), sb.ToString());
        }

        public static void WriteFileAtomic(string targetPath, string content)
        {
            string tmpPath = targetPath + ".tmp";
            try
            {
                File.WriteAllText(tmpPath, content, Utf8NoBom);
                if (File.Exists(targetPath)) File.Delete(targetPath);
                File.Move(tmpPath, targetPath);
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                File.WriteAllText(targetPath, content, Utf8NoBom);
            }
        }

        public static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r' || c == '\n' || c == '\t') sb.Append(' ');
                else if (c < 0x20) sb.Append(' ');
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
