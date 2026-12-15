using System;
using System.Collections;
using System.IO;

namespace UnityEngine
{
    /// <summary>
    /// Minimal headless UnityEngine stub allowing production plugin DLLs and patched
    /// target assemblies to run directly inside Linux Mono CLI without Unity Editor.
    /// </summary>
    public static class Application
    {
        private static string _persistentDataPath = Path.Combine(Path.GetTempPath(), "mono_qa_kit_l1");
        public static string persistentDataPath
        {
            get { return _persistentDataPath; }
            set { _persistentDataPath = value; }
        }
    }

    public static class Time
    {
        private static float _realtimeSinceStartup = 100f;
        private static float _unscaledDeltaTime = 0.016f;
        public static float realtimeSinceStartup
        {
            get { return _realtimeSinceStartup; }
            set { _realtimeSinceStartup = value; }
        }
        public static float unscaledDeltaTime
        {
            get { return _unscaledDeltaTime; }
            set { _unscaledDeltaTime = value; }
        }
    }

    public static class Debug
    {
        public static bool Quiet = true;
        public static int LogCount;
        public static int WarnCount;
        public static int ErrorCount;

        public static void ResetCounters()
        {
            LogCount = 0;
            WarnCount = 0;
            ErrorCount = 0;
        }

        public static void Log(object msg) { LogCount++; if (!Quiet) Console.WriteLine("[LOG] " + msg); }
        public static void LogWarning(object msg) { WarnCount++; if (!Quiet) Console.WriteLine("[WARN] " + msg); }
        public static void LogError(object msg) { ErrorCount++; if (!Quiet) Console.WriteLine("[ERR] " + msg); }
    }

    public static class Mathf
    {
        public static int Clamp(int v, int min, int max) { return (v < min) ? min : ((v > max) ? max : v); }
        public static float Clamp(float v, float min, float max) { return (v < min) ? min : ((v > max) ? max : v); }
        public static float Clamp01(float v) { return Clamp(v, 0f, 1f); }
        public static int Min(int a, int b) { return (a < b) ? a : b; }
        public static int Max(int a, int b) { return (a > b) ? a : b; }
        public static float Min(float a, float b) { return (a < b) ? a : b; }
        public static float Max(float a, float b) { return (a > b) ? a : b; }
        public static float Abs(float v) { return (v < 0f) ? -v : v; }
        public static int RoundToInt(float v) { return (int)Math.Round((double)v); }
        public static float Sqrt(float v) { return (float)Math.Sqrt((double)v); }
    }

    public struct Vector2
    {
        public float x, y;
        public static readonly Vector2 zero = new Vector2(0f, 0f);
        public Vector2(float x, float y) { this.x = x; this.y = y; }
    }

    public struct Rect
    {
        public float x, y, width, height;
        public Rect(float x, float y, float w, float h) { this.x = x; this.y = y; width = w; height = h; }
        public bool Contains(Vector2 p) { return p.x >= x && p.x < x + width && p.y >= y && p.y < y + height; }
    }

    public struct Color
    {
        public float r, g, b, a;
        public static readonly Color white = new Color(1f, 1f, 1f, 1f);
        public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
    }

    public enum FontStyle { Normal = 0, Bold = 1, Italic = 2, BoldAndItalic = 3 }

    public class Object
    {
        public static void DontDestroyOnLoad(Object target) { }
        public static void Destroy(Object obj) { }
        public static bool operator ==(Object x, Object y) { return ReferenceEquals(x, y); }
        public static bool operator !=(Object x, Object y) { return !ReferenceEquals(x, y); }
        public override bool Equals(object o) { return ReferenceEquals(this, o); }
        public override int GetHashCode() { return base.GetHashCode(); }
    }

    public class Component : Object { }
    public class Behaviour : Component { }
    public class Coroutine { }
    public class YieldInstruction { }
    public class WaitForEndOfFrame : YieldInstruction { }

    public class MonoBehaviour : Behaviour
    {
        public Coroutine StartCoroutine(IEnumerator routine) { return new Coroutine(); }
    }

    public class GameObject : Object
    {
        public GameObject(string name) { }
        public T AddComponent<T>() where T : new() { return new T(); }
    }

    public static class GUILayout
    {
        public static void BeginVertical() { }
        public static void EndVertical() { }
        public static void BeginHorizontal() { }
        public static void EndHorizontal() { }
        public static void BeginArea(Rect r) { }
        public static void EndArea() { }
        public static Vector2 BeginScrollView(Vector2 pos) { return pos; }
        public static void EndScrollView() { }
        public static void Label(string text) { }
    }

    public static class Screen
    {
        public static int width { get { return 720; } }
        public static int height { get { return 1600; } }
        public static float dpi { get { return 320f; } }
    }
}
