// The JSON model of one xcompat report (public fields, serialized with IncludeFields).
// The JSON stays next to the game files, outside the repository: it holds the local input path.
// Names in it are framework API names (BCL, XNA, third-party libraries) and counts; types defined
// by the game are masked as "<program type>".
namespace XCompat;

public sealed class Report
{
    public string Tool = "tools/xcompat";
    public string Date = "";
    public string Layers = "";          // the replacement corlib + XNA layer the references were bound against
    public string LayersCommit = "";
    public string Label = "";
    public string Input = "";           // local path (JSON only)
    public string InputKind = "";       // assembly | folder | xex | stfs
    public string Family = "";          // xna-360 | xna-pc | native-360 | other | not-installed
    public string Classification = "";
    public List<string> Evidence = new();
    public List<string> Notes = new();
    public StfsInfo Stfs;
    public List<XexInfo> Xex = new();
    public List<AsmInfo> Assemblies = new();
    public CodeSize GameCode;
    public List<AreaCoverage> Coverage = new();
    public int IgnoredAttributeRefs;    // custom-attribute-only references (cil2c ignores custom attributes)
    public List<MissingRef> Missing = new();
    public List<FeatureRow> Features = new();
    public List<PInvokeRow> PInvoke = new();
    public MethodCheck Methods;
    public ContentStats Content;
    public Estimate Estimate;
}

public sealed class StfsInfo
{
    public string Magic = "", ContentType = "", TitleId = "", DisplayName = "", ExtractedTo = "";
}

public sealed class XexInfo
{
    public string File = "";
    public long Size;
    public string ModuleFlags = "", PeName = "", TitleId = "", MediaId = "", Version = "";
    public string Encryption = "", Compression = "";
    public bool IsXnaStub;
    public List<XexImport> Imports = new();
    public string Error;
}

public sealed class XexImport
{
    public string Library = "", Version = "", MinVersion = "";
    public int Records;                 // import records in the header: about 2 per function, 1 per variable
}

public sealed class AsmInfo
{
    public string File = "", Role = "", AssemblyName = "";
    public long Size;
    public bool Managed, ILOnly;
    public int Types, Methods, MethodsWithBody;
    public long ILBytes, Instructions, Calli, LdtokenMethod;
    public int ExplicitLayoutWithOffsets;
    public Dictionary<string, int> PInvokeDlls = new();
    public List<string> References = new();
    public string Sha256;
}

public sealed class CodeSize
{
    public int Assemblies, Types, Methods, MethodsWithBody;
    public long ILBytes, Instructions;
}

/// <summary>Binding coverage of one framework area. Area "(all)" is the total of the group.</summary>
public sealed class AreaCoverage
{
    public string Group = "", Area = "";
    public int Types, TypesBound;
    public int Members, MembersBound, MembersBlocked;
    public long Sites, SitesBound, SitesBlocked;
}

public sealed class MissingRef
{
    public string Group = "", Area = "", Kind = "", Owner = "", Name = "", Reason = "";
    public long Sites;
    public int Rows;
    public bool Blocked;                // exists in the layer, but its signature names a missing type of another group
}

public sealed class FeatureRow
{
    public string Area = "", Name = "", Status = "", Note = "", Detail = "";
    public long Count;
}

public sealed class PInvokeRow
{
    public string Module = "", Role = "", Dll = "";
    public int Methods;
}

public sealed class MethodCheck
{
    public int Compiled, Failed, Skipped;
    public long CompiledIL, FailedIL;
    public List<Bucket> Buckets = new();
}

public sealed class Bucket
{
    public string Reason = "";
    public int Methods;
    public long ILBytes;
}

public sealed class ContentStats
{
    public int Files;
    public long Bytes;
    public Dictionary<string, int> ByExtension = new();
}

public sealed class Estimate
{
    public string Label = "ESTIMATE (derived from the measured counts above; a size of the work, not a schedule)";
    public int MissingXnaTypes, MissingXnaMembers, MissingBclTypes, MissingBclMembers, MissingThirdPartyMembers;
    public long MissingXnaSites, MissingBclSites, MissingThirdPartySites;
    public Dictionary<string, int> MissingXnaByArea = new(), MissingBclByArea = new(), ThirdPartyByAssembly = new();
    public int ThreeDMembers, ThreeDMembersMissing;
    public long ThreeDSites, ThreeDSitesBound, EffectSites;
    public int PInvokeMethodsGame, PInvokeMethodsThirdParty;
    public List<string> NativeDlls = new();
    public long UnsupportedFeatureSites;
    public List<string> UnsupportedFeatures = new();
    public double MethodsCompilingPct;
    public List<string> Lines = new();
}
