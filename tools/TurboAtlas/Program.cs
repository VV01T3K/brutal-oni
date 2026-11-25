using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Deterministic bulk indexer for frozen ONI U60-764025 managed assemblies.
// Emits NDJSON records (types, methods with normalized IL hashes, call edges, P/Invokes)
// consumed by tools/TurboAtlas/build_atlas.py to build an FTS5-indexed SQLite database.
if (args.Length < 2)
{
    Console.Error.WriteLine("usage: TurboAtlas <assembly-path> <out-ndjson-path>");
    return 2;
}

string asmPath = args[0];
string outPath = args[1];

using var asm = AssemblyDefinition.ReadAssembly(asmPath, new ReaderParameters { ReadSymbols = false });
string asmName = asm.Name.Name;

using var writer = new StreamWriter(outPath, false, Encoding.UTF8, 1 << 16);
int typeCount = 0, methodCount = 0, edgeCount = 0, pinvokeCount = 0, fieldEdgeCount = 0, allocSiteCount = 0;

static string ComputeIlHash(MethodDefinition m)
{
    if (!m.HasBody) return "";
    var sb = new StringBuilder(m.Body.Instructions.Count * 16);
    foreach (var ins in m.Body.Instructions)
    {
        sb.Append(ins.OpCode.Code);
        if (ins.Operand is MemberReference mr)
        {
            sb.Append(':').Append(mr.FullName);
        }
        else if (ins.Operand is string s)
        {
            sb.Append(":\"").Append(s).Append('"');
        }
        else if (ins.Operand is int or long or float or double or sbyte or byte)
        {
            sb.Append(':').Append(ins.Operand);
        }
        sb.Append(';');
    }
    byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
    return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
}

void VisitType(TypeDefinition t)
{
    typeCount++;
    string baseType = t.BaseType?.FullName ?? "";
    string interfaces = string.Join(",", t.Interfaces.Select(i => i.InterfaceType.FullName));
    writer.WriteLine(JsonSerializer.Serialize(new
    {
        kind = "type",
        asm = asmName,
        full_name = t.FullName,
        ns = t.Namespace ?? "",
        name = t.Name,
        base_type = baseType,
        interfaces,
        is_public = t.IsPublic || t.IsNestedPublic,
        field_count = t.Fields.Count,
        method_count = t.Methods.Count
    }));

    foreach (var m in t.Methods)
    {
        methodCount++;
        string ilHash = ComputeIlHash(m);
        int ilBytes = m.HasBody ? m.Body.CodeSize : 0;
        int insCount = m.HasBody ? m.Body.Instructions.Count : 0;
        bool isPInvoke = m.IsPInvokeImpl && m.PInvokeInfo != null;
        string pinvokeModule = isPInvoke ? (m.PInvokeInfo.Module?.Name ?? "") : "";
        string pinvokeEntry = isPInvoke ? (m.PInvokeInfo.EntryPoint ?? m.Name) : "";
        if (isPInvoke) pinvokeCount++;

        writer.WriteLine(JsonSerializer.Serialize(new
        {
            kind = "method",
            asm = asmName,
            type_name = t.FullName,
            name = m.Name,
            full_name = m.FullName,
            il_hash = ilHash,
            il_bytes = ilBytes,
            ins_count = insCount,
            is_public = m.IsPublic,
            is_static = m.IsStatic,
            is_pinvoke = isPInvoke,
            pinvoke_module = pinvokeModule,
            pinvoke_entry = pinvokeEntry
        }));

        if (m.HasBody)
        {
            var seen = new HashSet<string>();
            var seenFields = new HashSet<string>();
            var allocCounts = new Dictionary<(string typeName, bool isArray), int>();
            foreach (var ins in m.Body.Instructions)
            {
                var code = ins.OpCode.Code;
                if (ins.Operand is MethodReference callee)
                {
                    if (code == Code.Newobj)
                    {
                        var key = (callee.DeclaringType?.FullName ?? "", false);
                        allocCounts.TryGetValue(key, out int c);
                        allocCounts[key] = c + 1;
                    }
                    string calleeFull = callee.FullName;
                    if (seen.Add(calleeFull))
                    {
                        edgeCount++;
                        writer.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "call",
                            caller = m.FullName,
                            callee = calleeFull,
                            callee_type = callee.DeclaringType?.FullName ?? "",
                            callee_name = callee.Name
                        }));
                    }
                }
                else if (code == Code.Newarr && ins.Operand is TypeReference arrElem)
                {
                    var key = (arrElem.FullName + "[]", true);
                    allocCounts.TryGetValue(key, out int c);
                    allocCounts[key] = c + 1;
                }
                else if (ins.Operand is FieldReference field &&
                         (code == Code.Ldfld || code == Code.Ldflda || code == Code.Ldsfld || code == Code.Ldsflda ||
                          code == Code.Stfld || code == Code.Stsfld))
                {
                    bool isWrite = code == Code.Stfld || code == Code.Stsfld;
                    string fKey = (isWrite ? "W:" : "R:") + field.FullName;
                    if (seenFields.Add(fKey))
                    {
                        fieldEdgeCount++;
                        writer.WriteLine(JsonSerializer.Serialize(new
                        {
                            kind = "field_access",
                            method = m.FullName,
                            field_type = field.DeclaringType?.FullName ?? "",
                            field_name = field.Name,
                            is_write = isWrite
                        }));
                    }
                }
            }
            foreach (var kv in allocCounts)
            {
                allocSiteCount++;
                writer.WriteLine(JsonSerializer.Serialize(new
                {
                    kind = "alloc",
                    method = m.FullName,
                    alloc_type = kv.Key.typeName,
                    is_array = kv.Key.isArray,
                    count = kv.Value
                }));
            }
        }
    }

    foreach (var nested in t.NestedTypes)
        VisitType(nested);
}

foreach (var t in asm.MainModule.Types)
    VisitType(t);

Console.WriteLine($"Indexed {asmName}: {typeCount} types, {methodCount} methods, {edgeCount} calls, {fieldEdgeCount} field accesses, {allocSiteCount} alloc sites, {pinvokeCount} P/Invokes -> {outPath}");
return 0;
