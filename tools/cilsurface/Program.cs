using System.Text.Encodings.Web;
using System.Text.Json;
using CilSurface;

// cilsurface <assembly> [--json <out.json>] [--md <out.md>]
//
// Measures what a managed assembly uses: referenced assemblies, TypeRefs, MemberRefs (with call
// counts and the game methods that use them), generic instantiations, an opcode histogram and the
// CIL features that are hard to compile to C. The JSON keeps full names (and the game methods that
// use each API); the Markdown masks game-defined type names and contains only framework API names
// and counts, so it is safe to commit.

string? input = null, jsonOut = null, mdOut = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--json": jsonOut = args[++i]; break;
        case "--md": mdOut = args[++i]; break;
        case "-h" or "--help": input = null; i = args.Length; break;
        default: input = args[i]; break;
    }
}
if (input == null)
{
    Console.Error.WriteLine("usage: cilsurface <assembly.exe|dll> [--json <surface.json>] [--md <API-SURFACE.md>]");
    return 2;
}

var surface = new Analyzer(input).Run();

if (jsonOut != null)
{
    var opts = new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(surface, opts));
    Console.WriteLine($"wrote {jsonOut}");
}
if (mdOut != null)
{
    File.WriteAllText(mdOut, MarkdownReport.Render(surface));
    Console.WriteLine($"wrote {mdOut}");
}

var g = surface.Game;
Console.WriteLine($"{surface.Input.AssemblyName}  sha256 {surface.Input.Sha256}");
Console.WriteLine($"types {g.Types}, methods {g.Methods} ({g.MethodsWithBody} with IL), IL bytes {g.TotalILBytes}, instructions {g.Instructions}");
Console.WriteLine($"assembly refs {surface.AssemblyRefs.Count}, TypeRefs {g.TypeRefRows}, MemberRefs {g.MemberRefRows} ({surface.Members.Count} distinct APIs), TypeSpecs {g.TypeSpecRows}, MethodSpecs {g.MethodSpecRows}");
foreach (var a in surface.AssemblyRefs)
    Console.WriteLine($"  {a.Name,-40} typerefs {a.TypeRefs,4}  members {a.DistinctMembers,4}  IL sites {a.ILSites,6}");
return 0;
