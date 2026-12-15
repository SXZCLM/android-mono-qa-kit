using System.Text.Json;
using System.Text.Json.Serialization;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace AndroidMonoQaKit.Patcher;

internal sealed class HookManifest
{
    [JsonPropertyName("hooks")]
    public List<HookSpec> Hooks { get; set; } = new();
}

internal sealed class HookSpec
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "";

    [JsonPropertyName("targetType")]
    public string TargetType { get; set; } = "";

    [JsonPropertyName("targetMethod")]
    public string TargetMethod { get; set; } = "";

    [JsonPropertyName("targetParamCount")]
    public int TargetParamCount { get; set; }

    [JsonPropertyName("hookType")]
    public string HookType { get; set; } = "";

    [JsonPropertyName("hookMethod")]
    public string HookMethod { get; set; } = "";

    /// <summary>
    /// IL argument indices to load (0 = this for instance methods, 1..N = parameters).
    /// </summary>
    [JsonPropertyName("argIndices")]
    public int[] ArgIndices { get; set; } = Array.Empty<int>();

    /// <summary>
    /// Used by prefix_modify_arg: 0-based index into MethodDefinition.Parameters to overwrite with Starg.
    /// </summary>
    [JsonPropertyName("modifyParamIndex")]
    public int ModifyParamIndex { get; set; } = -1;
}

/// <summary>
/// Declarative, minimal-invasive, idempotent Mono.Cecil IL injector for legacy .NET/Unity assemblies.
///
/// Key safety properties:
/// 1. Keeps all custom logic isolated in an external plugin assembly; target assembly gets only thin static calls.
/// 2. Postfix hooks rewrite every existing Ret instruction IN-PLACE (after SimplifyMacros), preserving:
///    - branch targets jumping to Ret,
///    - try/finally exception handler boundaries, and
///    - non-void return values already on the evaluation stack.
/// 3. Idempotent: detects already-injected calls to avoid duplicate hooks on re-runs.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length < 4)
        {
            Console.Error.WriteLine(
                "Usage: IlPatcher <target_dll> <plugin_dll> <out_dll> <hooks_manifest.json> [--search-dir <dir>]... [--noop]");
            return 1;
        }

        string targetDll = Path.GetFullPath(args[0]);
        string pluginDll = Path.GetFullPath(args[1]);
        string outDll = Path.GetFullPath(args[2]);
        string manifestPath = Path.GetFullPath(args[3]);
        bool noop = false;
        var searchDirs = new List<string>();

        for (int i = 4; i < args.Length; i++)
        {
            if (args[i] == "--noop")
            {
                noop = true;
            }
            else if (args[i] == "--search-dir" && i + 1 < args.Length)
            {
                searchDirs.Add(Path.GetFullPath(args[++i]));
            }
            else
            {
                Console.Error.WriteLine($"[Patcher] Unknown option: {args[i]}");
                return 1;
            }
        }

        if (!File.Exists(targetDll)) { Console.Error.WriteLine($"[Patcher] Missing target DLL: {targetDll}"); return 2; }
        if (!File.Exists(pluginDll)) { Console.Error.WriteLine($"[Patcher] Missing plugin DLL: {pluginDll}"); return 3; }
        if (!File.Exists(manifestPath)) { Console.Error.WriteLine($"[Patcher] Missing manifest: {manifestPath}"); return 4; }

        var manifest = JsonSerializer.Deserialize<HookManifest>(
            File.ReadAllText(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Failed to deserialize hook manifest.");

        var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(targetDll)!);
        resolver.AddSearchDirectory(Path.GetDirectoryName(pluginDll)!);
        foreach (string dir in searchDirs)
        {
            if (Directory.Exists(dir)) resolver.AddSearchDirectory(dir);
        }

        using var targetAsm = AssemblyDefinition.ReadAssembly(
            targetDll, new ReaderParameters { AssemblyResolver = resolver, ReadWrite = false });
        using var pluginAsm = AssemblyDefinition.ReadAssembly(
            pluginDll, new ReaderParameters { AssemblyResolver = resolver, ReadWrite = false });

        ModuleDefinition targetMod = targetAsm.MainModule;
        ModuleDefinition pluginMod = pluginAsm.MainModule;

        Console.WriteLine($"[Patcher] Target : {targetAsm.FullName} (types={targetMod.Types.Count}, runtime={targetMod.RuntimeVersion})");
        Console.WriteLine($"[Patcher] Plugin : {pluginAsm.FullName} (types={pluginMod.Types.Count}, runtime={pluginMod.RuntimeVersion})");

        int applied = 0;
        int skipped = 0;

        if (!noop)
        {
            foreach (HookSpec spec in manifest.Hooks)
            {
                TypeDefinition targetType = RequireType(targetMod, spec.TargetType);
                MethodDefinition targetMethod = RequireMethod(targetType, spec.TargetMethod, spec.TargetParamCount);

                TypeDefinition hookType = RequireType(pluginMod, spec.HookType);
                int expectedHookParams = spec.ArgIndices.Length;
                MethodDefinition hookMethodDef = RequireMethod(hookType, spec.HookMethod, expectedHookParams);
                MethodReference hookRef = targetMod.ImportReference(hookMethodDef);

                if (AlreadyInjected(targetMethod, hookRef))
                {
                    Console.WriteLine($"[Patcher] = Skip (already present) [{spec.Id}] {spec.TargetType}.{spec.TargetMethod}");
                    skipped++;
                    continue;
                }

                switch (spec.Kind.Trim().ToLowerInvariant())
                {
                    case "prefix_void":
                        InjectPrefixVoid(targetMethod, hookRef, spec.ArgIndices);
                        break;
                    case "prefix_bool_return":
                        InjectPrefixBoolReturn(targetMethod, hookRef, spec.ArgIndices);
                        break;
                    case "prefix_modify_arg":
                        if (spec.ModifyParamIndex < 0 || spec.ModifyParamIndex >= targetMethod.Parameters.Count)
                        {
                            throw new InvalidOperationException(
                                $"Hook [{spec.Id}] modifyParamIndex={spec.ModifyParamIndex} out of range for {targetMethod.FullName}");
                        }
                        InjectPrefixModifyArg(targetMethod, hookRef, spec.ArgIndices, spec.ModifyParamIndex);
                        break;
                    case "postfix_void":
                        InjectPostfixVoid(targetMethod, hookRef, spec.ArgIndices);
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported hook kind '{spec.Kind}' in hook [{spec.Id}]");
                }

                applied++;
                Console.WriteLine($"[Patcher] + [{spec.Id}] ({spec.Kind}) {spec.TargetType}.{spec.TargetMethod} -> {spec.HookType}.{spec.HookMethod}");
            }
        }
        else
        {
            Console.WriteLine("[Patcher] --noop mode: skipping IL injection.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outDll)!);
        targetAsm.Write(outDll);
        Console.WriteLine($"[Patcher] Done: applied={applied}, skipped={skipped}, out={outDll} ({new FileInfo(outDll).Length} bytes)");
        return 0;
    }

    private static TypeDefinition RequireType(ModuleDefinition mod, string fullName)
    {
        return mod.GetType(fullName)
            ?? throw new InvalidOperationException($"Type not found in {mod.Name}: {fullName}");
    }

    private static MethodDefinition RequireMethod(TypeDefinition type, string name, int paramCount)
    {
        return type.Methods.FirstOrDefault(m => m.Name == name && m.Parameters.Count == paramCount)
            ?? throw new InvalidOperationException($"Method not found: {type.FullName}.{name} (params={paramCount})");
    }

    private static bool AlreadyInjected(MethodDefinition method, MethodReference hookRef)
    {
        if (!method.HasBody) return false;
        return method.Body.Instructions.Any(i =>
            i.OpCode == OpCodes.Call
            && i.Operand is MethodReference mr
            && mr.DeclaringType.FullName == hookRef.DeclaringType.FullName
            && mr.Name == hookRef.Name
            && mr.Parameters.Count == hookRef.Parameters.Count);
    }

    private static Instruction CreateLoadArg(ILProcessor il, MethodDefinition method, int ilArgIndex)
    {
        if (method.HasThis)
        {
            if (ilArgIndex == 0) return il.Create(OpCodes.Ldarg_0);
            int pIdx = ilArgIndex - 1;
            if (pIdx < 0 || pIdx >= method.Parameters.Count)
                throw new InvalidOperationException($"Arg index {ilArgIndex} out of bounds for instance method {method.FullName}");
            return il.Create(OpCodes.Ldarg, method.Parameters[pIdx]);
        }
        else
        {
            if (ilArgIndex < 0 || ilArgIndex >= method.Parameters.Count)
                throw new InvalidOperationException($"Arg index {ilArgIndex} out of bounds for static method {method.FullName}");
            return il.Create(OpCodes.Ldarg, method.Parameters[ilArgIndex]);
        }
    }

    private static void InjectPrefixVoid(MethodDefinition method, MethodReference hookRef, int[] argIndices)
    {
        method.Body.SimplifyMacros();
        ILProcessor il = method.Body.GetILProcessor();
        Instruction first = method.Body.Instructions[0];

        foreach (int idx in argIndices)
        {
            il.InsertBefore(first, CreateLoadArg(il, method, idx));
        }
        il.InsertBefore(first, il.Create(OpCodes.Call, hookRef));
        method.Body.OptimizeMacros();
    }

    /// <summary>
    /// Injects: if (predicate(args...)) return; at the start of a void method.
    /// </summary>
    private static void InjectPrefixBoolReturn(MethodDefinition method, MethodReference boolPredicate, int[] argIndices)
    {
        if (method.ReturnType.FullName != "System.Void")
        {
            throw new InvalidOperationException($"prefix_bool_return requires a void target method: {method.FullName}");
        }

        method.Body.SimplifyMacros();
        ILProcessor il = method.Body.GetILProcessor();
        Instruction first = method.Body.Instructions[0];

        foreach (int idx in argIndices)
        {
            il.InsertBefore(first, CreateLoadArg(il, method, idx));
        }
        il.InsertBefore(first, il.Create(OpCodes.Call, boolPredicate));
        il.InsertBefore(first, il.Create(OpCodes.Brfalse, first));
        il.InsertBefore(first, il.Create(OpCodes.Ret));
        method.Body.OptimizeMacros();
    }

    /// <summary>
    /// Injects: param[modifyParamIndex] = modifier(args...); at method entry.
    /// </summary>
    private static void InjectPrefixModifyArg(
        MethodDefinition method,
        MethodReference modifierRef,
        int[] argIndices,
        int modifyParamIndex)
    {
        method.Body.SimplifyMacros();
        ILProcessor il = method.Body.GetILProcessor();
        Instruction first = method.Body.Instructions[0];
        ParameterDefinition targetParam = method.Parameters[modifyParamIndex];

        foreach (int idx in argIndices)
        {
            il.InsertBefore(first, CreateLoadArg(il, method, idx));
        }
        il.InsertBefore(first, il.Create(OpCodes.Call, modifierRef));
        il.InsertBefore(first, il.Create(OpCodes.Starg, targetParam));
        method.Body.OptimizeMacros();
    }

    /// <summary>
    /// Safely injects a void postfix call before EVERY Ret instruction by rewriting each Ret IN-PLACE.
    /// Preserves all branch targets, exception handler boundaries (try/finally), and non-void return stacks.
    /// </summary>
    private static void InjectPostfixVoid(MethodDefinition method, MethodReference hookRef, int[] argIndices)
    {
        method.Body.SimplifyMacros();
        ILProcessor il = method.Body.GetILProcessor();
        var retInstructions = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();

        foreach (Instruction retInstr in retInstructions)
        {
            Instruction cursor;
            if (argIndices.Length > 0)
            {
                Instruction firstLoad = CreateLoadArg(il, method, argIndices[0]);
                retInstr.OpCode = firstLoad.OpCode;
                retInstr.Operand = firstLoad.Operand;
                cursor = retInstr;

                for (int i = 1; i < argIndices.Length; i++)
                {
                    Instruction nextLoad = CreateLoadArg(il, method, argIndices[i]);
                    il.InsertAfter(cursor, nextLoad);
                    cursor = nextLoad;
                }

                Instruction callInstr = il.Create(OpCodes.Call, hookRef);
                il.InsertAfter(cursor, callInstr);
                cursor = callInstr;
            }
            else
            {
                retInstr.OpCode = OpCodes.Call;
                retInstr.Operand = hookRef;
                cursor = retInstr;
            }

            Instruction newRet = il.Create(OpCodes.Ret);
            il.InsertAfter(cursor, newRet);
        }

        method.Body.OptimizeMacros();
    }
}
