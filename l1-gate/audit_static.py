#!/usr/bin/env python3
"""
Manifest-driven L1 Static, Binary & Decompiled IL Integrity Auditor.

Checks:
1. GUILayout.Begin*/End* balance and zero early returns inside Begin* blocks.
2. Zero forbidden heavy calls inside Draw* methods (prevents OnGUI per-frame GC spikes).
3. Configurable UI invariants (9-slice border expressions, no FontStyle.Bold CJK smearing, missing glyphs).
4. Zero unqualified `Debug.Log*` calls across C# source trees (prevents global `::Debug` shadowing).
5. Plugin DLL AssemblyRef whitelist via `monodis --assemblyref` (prevents unintended runtime leakage).
6. Patched target DLL IL hook presence verification via `ilspycmd` decompilation against `hooks.json`.
"""
import argparse
import json
import os
import re
import subprocess
import sys


def resolve_path(base_dir: str, p: str) -> str:
    return p if os.path.isabs(p) else os.path.normpath(os.path.join(base_dir, p))


def main() -> int:
    parser = argparse.ArgumentParser(description="L1 Static & Binary Integrity Auditor")
    parser.add_argument("--config", required=True, help="Path to audit_config.json")
    args = parser.parse_args()

    cfg_path = os.path.abspath(args.config)
    base_dir = os.path.dirname(cfg_path)
    with open(cfg_path, encoding="utf-8") as f:
        cfg = json.load(f)

    passed = 0
    failures = []

    def check(name: str, ok: bool, detail: str = "") -> None:
        nonlocal passed
        if ok:
            passed += 1
            print(f"  [PASS] {name}" + (f" ({detail})" if detail else ""))
        else:
            msg = f"[FAIL] {name} -> {detail}"
            failures.append(msg)
            print(f"  {msg}")

    print("=== L1 Static, Binary & Decompiled IL Integrity Audit ===")

    # 1 & 2. UI layout balance, zero early returns, zero heavy Draw* calls, font/glyph invariants
    forbidden_draw_calls = cfg.get("forbiddenDrawCalls", [])
    forbidden_glyphs = cfg.get("forbiddenGlyphs", [])
    forbid_font_bold = cfg.get("forbidFontStyleBold", True)
    required_snippets = cfg.get("requiredUiSnippets", [])

    for rel_ui in cfg.get("uiFiles", []):
        ui_path = resolve_path(base_dir, rel_ui)
        tag = os.path.basename(ui_path)
        if not os.path.exists(ui_path):
            check(f"UIFileExists_{tag}", False, f"missing {ui_path}")
            continue
        ui_src = open(ui_path, encoding="utf-8").read()

        for b, e in [
            ("BeginVertical", "EndVertical"),
            ("BeginHorizontal", "EndHorizontal"),
            ("BeginArea", "EndArea"),
            ("BeginScrollView", "EndScrollView"),
        ]:
            bc = len(re.findall(r"GUILayout\." + b + r"\(", ui_src))
            ec = len(re.findall(r"GUILayout\." + e + r"\(", ui_src))
            check(f"GUILayout_{tag}_{b}_Balance", bc == ec, f"{b}={bc}, {e}={ec}")

        depth = 0
        early_returns = []
        for idx, line in enumerate(ui_src.splitlines(), 1):
            s = line.strip()
            if s.startswith("//"):
                continue
            if re.search(r"GUILayout\.Begin(Vertical|Horizontal|Area|ScrollView)\(", s):
                depth += 1
            if re.search(r"GUILayout\.End(Vertical|Horizontal|Area|ScrollView)\(", s):
                depth = max(0, depth - 1)
            if depth > 0 and re.search(r"\breturn\b", s):
                early_returns.append(f"L{idx}: {s}")
        check(
            f"GUILayout_{tag}_NoEarlyReturn",
            len(early_returns) == 0,
            "clean" if not early_returns else "; ".join(early_returns[:5]),
        )

        if forbidden_draw_calls:
            in_draw = False
            brace_lvl = 0
            heavy_hits = []
            for idx, line in enumerate(ui_src.splitlines(), 1):
                s = line.strip()
                if s.startswith("//"):
                    continue
                if re.match(r"(private|public|internal)\s+void\s+Draw\w*\(", s):
                    in_draw = True
                    brace_lvl = 0
                if in_draw:
                    brace_lvl += s.count("{") - s.count("}")
                    for bad in forbidden_draw_calls:
                        if bad in s:
                            heavy_hits.append(f"L{idx}: {bad}")
                    if brace_lvl <= 0 and "}" in s:
                        in_draw = False
            check(
                f"OnGUI_{tag}_ZeroHeavyPolls",
                len(heavy_hits) == 0,
                "clean" if not heavy_hits else "; ".join(heavy_hits[:5]),
            )

        if forbid_font_bold:
            non_comment = "\n".join(
                l for l in ui_src.splitlines() if not l.strip().startswith("//")
            )
            check(
                f"UI_{tag}_NoFakeBoldCJK",
                "FontStyle.Bold" not in non_comment,
                "FontStyle.Bold absent",
            )

        if forbidden_glyphs:
            bad_g = [g for g in forbidden_glyphs if g in ui_src]
            check(
                f"UI_{tag}_NoMissingGlyphs",
                len(bad_g) == 0,
                "clean" if not bad_g else f"forbidden glyphs found: {bad_g}",
            )

        for req in required_snippets:
            check(
                f"UI_{tag}_Invariant_{req['name']}",
                req["needle"] in ui_src,
                req.get("detail", req["needle"]),
            )

    # 3. No unqualified Debug.* calls (protects against host global ::Debug shadowing)
    bad_debug = []
    for rel_dir in cfg.get("sourceDirs", []):
        src_dir = resolve_path(base_dir, rel_dir)
        if not os.path.isdir(src_dir):
            check(f"SourceDirExists_{rel_dir}", False, f"missing {src_dir}")
            continue
        for root, _, files in os.walk(src_dir):
            for fn in sorted(files):
                if not fn.endswith(".cs"):
                    continue
                full = os.path.join(root, fn)
                for idx, line in enumerate(open(full, encoding="utf-8"), 1):
                    s = line.strip()
                    if s.startswith("//"):
                        continue
                    if re.search(r"(?<!UnityEngine\.)\bDebug\.(Log|LogWarning|LogError)\(", s):
                        bad_debug.append(f"{fn}:L{idx}")
    check(
        "NoUnqualifiedGlobalDebug",
        len(bad_debug) == 0,
        "all Debug.* qualified as UnityEngine.Debug" if not bad_debug else ", ".join(bad_debug[:5]),
    )

    # 4. Plugin DLL AssemblyRef whitelist via monodis
    plugin_dll = resolve_path(base_dir, cfg["pluginDll"])
    allowed_refs = set(cfg.get("allowedAssemblyRefs", []))
    if os.path.exists(plugin_dll):
        out = subprocess.check_output(
            ["monodis", "--assemblyref", plugin_dll], text=True, stderr=subprocess.STDOUT
        )
        refs = sorted(set(re.findall(r"Name=([^\s]+)", out)))
        illegal = [r for r in refs if r not in allowed_refs]
        check(
            "PluginDll_AssemblyRefWhitelist",
            len(illegal) == 0 and len(refs) >= 1,
            f"refs={refs}" if not illegal else f"illegal={illegal} (allowed={sorted(allowed_refs)})",
        )
    else:
        check("PluginDll_Exists", False, f"missing {plugin_dll}")

    # 5. Patched DLL IL hook presence check via ilspycmd + hooks.json
    patched_dll = resolve_path(base_dir, cfg["patchedDll"])
    hooks_manifest = resolve_path(base_dir, cfg["hooksManifest"])
    resolve_dirs = [resolve_path(base_dir, d) for d in cfg.get("resolveDirs", [])]

    if os.path.exists(patched_dll) and os.path.exists(hooks_manifest):
        with open(hooks_manifest, encoding="utf-8") as f:
            hooks = json.load(f).get("hooks", [])
        cache = {}
        for h in hooks:
            t_name = h["targetType"]
            needle = f"{h['hookType'].split('.')[-1]}.{h['hookMethod']}("
            if t_name not in cache:
                cmd = ["ilspycmd", "-t", t_name]
                for rd in resolve_dirs:
                    cmd.extend(["-r", rd])
                cmd.append(patched_dll)
                cache[t_name] = subprocess.check_output(cmd, text=True, stderr=subprocess.DEVNULL)
            check(f"ILHook_{h['id']}", needle in cache[t_name], f"{t_name} contains {needle}")
    else:
        check("PatchedDllAndManifest_Exist", False, f"patched={patched_dll} manifest={hooks_manifest}")

    print("----------------------------------------------------------")
    print(f"L1 Static Audit Summary: {passed} PASSED, {len(failures)} FAILED")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
