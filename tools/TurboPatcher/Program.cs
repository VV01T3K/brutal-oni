using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Verify the installed game assembly and its patch targets without rewriting it.
// The release label comes from the game log. The hash identifies the assembly.
const string GameBuild = "U60-766861-SCRPAN";
const string ExpectedU60AssemblyCSharpSha256 = "d407104bd75d76a30a6a5d31c59a12f7c3b67acd89a706ab8325086ec0c23a09";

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
Console.WriteLine($"[TurboPatcher] SHA-256: {actualSha} ({(shaMatches ? $"MATCHES {GameBuild}" : "MISMATCH!")})");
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

// Frozen U60-766861 optimization target fingerprints (must all match before any IL rewrite).
var pinnedTargets = new (string TypeName, string MethodName, string ExpectedHash, string OptId)[]
{
    ("Game", "SimEveryTick", "03cff73a2854c311", "OPT-0002"),
    ("SpeedControlScreen", "OnChanged", "cf68443434899f26", "OPT-0002"),
    ("RoomProber", "Sim1000ms", "5b50d3b1f9c576c2", "OPT-0007"),
    ("PropertyTextures", "UpdateProperty", "f3818952536e32f1", "OPT-0011"),
    ("RequireInputs", "Sim200ms", "08fe4166b3ea247c", "OPT-0018"),
    ("KBatchedAnimUpdater", "UpdateRegisteredAnims", "93ac3ae92f161a8e", "OPT-0019"),
    ("SafeCellQuery", "IsMatch", "c69139ab9d037f09", "OPT-0020"),
    ("ColonyAchievementTracker", "RenderEveryTick", "758ab6b1abbc3907", "OPT-0020"),
    ("IdleStates", "MoveToNewCell", "325047799ebc50d0", "OPT-0020"),
    ("BuzzStates", "MoveToNewCell", "4f74f547b1dc26bb", "OPT-0020"),
    ("KAnimSynchronizedController", "Dirty", "f4d3728c81905f90", "OPT-0022"),
    ("KAnimControllerBase", "StartQueuedAnim", "b5144d3509e851cf", "OPT-0022"),
    ("PickupableSensor", "Update", "7186ebc6c4a7341d", "OPT-0025"),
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
        oni_build = GameBuild,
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
