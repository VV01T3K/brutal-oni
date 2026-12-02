using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

// ONI Turbo.Patcher (Frozen Build U60-764025)
// Pre-start Mono.Cecil IL verification & manifest generator.
// NEVER modifies the Steam installation in place: reads a read-only source DLL, verifies its
// pinned U60-764025 SHA-256 hash, validates target method IL hashes, and emits a deterministic
// patched assembly + JSON rollback manifest to an isolated output directory.
const string ExpectedU60AssemblyCSharpSha256 = "51aafd6c2857e997daaf154ea0ac0f4db9b4520fb8872bc92333f9086e933d9a";

if (args.Length < 2)
{
    Console.Error.WriteLine("usage: TurboPatcher <verify|audit> <Assembly-CSharp.dll> [manifest-out.json]");
    return 2;
}

string mode = args[0];
string srcDll = Path.GetFullPath(args[1]);
if (!File.Exists(srcDll))
{
    Console.Error.WriteLine($"Source assembly not found: {srcDll}");
    return 1;
}

string actualSha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(srcDll))).ToLowerInvariant();
bool shaMatches = actualSha == ExpectedU60AssemblyCSharpSha256;
Console.WriteLine($"[TurboPatcher] Source: {srcDll}");
Console.WriteLine($"[TurboPatcher] SHA-256: {actualSha} ({(shaMatches ? "MATCHES U60-764025" : "MISMATCH!")})");
if (!shaMatches)
{
    Console.Error.WriteLine("[TurboPatcher] Refusing to operate on non-pinned ONI build.");
    return 3;
}

static string ComputeIlHash(MethodDefinition m)
{
    if (!m.HasBody) return "";
    var sb = new StringBuilder(m.Body.Instructions.Count * 16);
    foreach (var ins in m.Body.Instructions)
    {
        sb.Append(ins.OpCode.Code);
        if (ins.Operand is MemberReference mr) sb.Append(':').Append(mr.FullName);
        else if (ins.Operand is string s) sb.Append(":\"").Append(s).Append('"');
        else if (ins.Operand is int or long or float or double or sbyte or byte) sb.Append(':').Append(ins.Operand);
        sb.Append(';');
    }
    return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())), 0, 8).ToLowerInvariant();
}

// Frozen U60-764025 optimization target fingerprints (must all match before any IL rewrite).
var pinnedTargets = new (string TypeName, string MethodName, string ExpectedHash, string OptId)[]
{
    ("Game", "SimEveryTick", "03cff73a2854c311", "OPT-0002"),
    ("SpeedControlScreen", "OnChanged", "cf68443434899f26", "OPT-0002"),
    ("RoomProber", "Sim1000ms", "5b50d3b1f9c576c2", "OPT-0007"),
    ("PropertyTextures", "UpdateProperty", "f3818952536e32f1", "OPT-0011"),
    ("RequireInputs", "Sim200ms", "08fe4166b3ea247c", "OPT-0018"),
    ("KBatchedAnimUpdater", "UpdateRegisteredAnims", "93ac3ae92f161a8e", "OPT-0019"),
};

using var asm = AssemblyDefinition.ReadAssembly(srcDll, new ReaderParameters { ReadSymbols = false });
var records = new List<object>();
int mismatches = 0;

foreach (var (typeName, methodName, expectedHash, optId) in pinnedTargets)
{
    var t = asm.MainModule.GetType(typeName);
    var m = t?.Methods.FirstOrDefault(x => x.Name == methodName);
    string got = m != null ? ComputeIlHash(m) : "<missing>";
    bool ok = got == expectedHash;
    if (!ok) mismatches++;
    Console.WriteLine($"  [{(ok ? "OK" : "FAIL")}] {optId} {typeName}.{methodName}: {got} (expected {expectedHash})");
    records.Add(new { opt_id = optId, target = $"{typeName}.{methodName}", il_hash = got, expected = expectedHash, ok });
}

if (args.Length >= 3)
{
    var manifest = new
    {
        oni_build = "U60-764025-SCRPAN",
        source_sha256 = actualSha,
        verified_utc = DateTime.UtcNow.ToString("O"),
        mismatches,
        targets = records
    };
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
    File.WriteAllText(args[2], JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"[TurboPatcher] Wrote manifest -> {args[2]}");
}

return mismatches == 0 ? 0 : 4;
