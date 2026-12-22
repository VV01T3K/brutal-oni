using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Verify the installed game assembly and its patch targets without rewriting it.
// The release label comes from the game log. The hash identifies the assembly.
const string GameBuild = "U60-766861-SCRPAN";
var expectedU60AssemblyCSharpSha256 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["d407104bd75d76a30a6a5d31c59a12f7c3b67acd89a706ab8325086ec0c23a09"] = "linux",
    ["cba727d58fbf6deb267bae45fa79f00f1138c24b594902308da1ee90794ef9e5"] = "windows",
};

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
bool shaMatches = expectedU60AssemblyCSharpSha256.TryGetValue(actualSha, out string? platform);
Console.WriteLine($"[TurboPatcher] Source: {srcDll}");
Console.WriteLine($"[TurboPatcher] SHA-256: {actualSha} ({(shaMatches ? $"MATCHES {GameBuild} ({platform})" : "MISMATCH!")})");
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
var pinnedTargets = new (string TypeName, string MethodName, int? ParamCount, string ExpectedHash, string OptId)[]
{
    ("Game", "SimEveryTick", 1, platform == "windows" ? "fe9556f0cf77247c" : "03cff73a2854c311", "OPT-0002"),
    ("SpeedControlScreen", "OnChanged", 0, "cf68443434899f26", "OPT-0002"),
    ("RoomProber", "Sim1000ms", 1, "5b50d3b1f9c576c2", "OPT-0007"),
    ("PropertyTextures", "UpdateProperty", 5, "f3818952536e32f1", "OPT-0011"),
    ("ColonyDiagnosticUtility", "Sim1000ms", 1, "71f96cbf4cf833ca", "OPT-0012"),
    ("RequireInputs", "Sim200ms", 1, "08fe4166b3ea247c", "OPT-0018"),
    ("KBatchedAnimUpdater", "UpdateRegisteredAnims", 2, "93ac3ae92f161a8e", "OPT-0019"),
    ("SafeCellQuery", "IsMatch", 3, "c69139ab9d037f09", "OPT-0020"),
    ("ColonyAchievementTracker", "RenderEveryTick", 1, "758ab6b1abbc3907", "OPT-0020"),
    ("IdleStates", "MoveToNewCell", 1, "325047799ebc50d0", "OPT-0020"),
    ("BuzzStates", "MoveToNewCell", 1, "4f74f547b1dc26bb", "OPT-0020"),
    ("KAnimSynchronizedController", "Dirty", 0, "f4d3728c81905f90", "OPT-0022"),
    ("KAnimControllerBase", "StartQueuedAnim", 0, "b5144d3509e851cf", "OPT-0022"),
    ("PickupableSensor", "Update", 0, "7186ebc6c4a7341d", "OPT-0025"),
    ("TextureLerper", "Update", 0, "3a1e7a3ce7e25c2e", "OPT-0034"),
    ("ClusterMapScreen", "OnShow", 1, "d485a4a71d91d46b", "FIX-STARMAP"),
    ("Storage", "ConsumeAllIgnoringDisease", 1, "910ff786c9863556", "FIX-STORAGE"),
    ("Storage", "ConsumeIgnoringDisease", 1, "e299bbcce8f1217b", "FIX-STORAGE"),
    ("SweepStates", "TryStore", 2, "a35730185e2537f4", "MOD-SWEEPY"),
};

using var asm = AssemblyDefinition.ReadAssembly(srcDll, new ReaderParameters { ReadSymbols = false });
var records = new List<object>();
int mismatches = 0;

foreach (var (typeName, methodName, paramCount, expectedHash, optId) in pinnedTargets)
{
    var t = asm.MainModule.GetType(typeName);
    var m = t?.Methods.SingleOrDefault(x => x.Name == methodName && (paramCount == null || x.Parameters.Count == paramCount));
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
