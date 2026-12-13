namespace CilSurface;

// Everything here is serialized to surface.json. Field names are the JSON keys.

public sealed class Surface
{
    public InputInfo Input { get; set; } = new();
    public GameStats Game { get; set; } = new();
    public List<AsmRefOut> AssemblyRefs { get; set; } = new();
    public List<string> ModuleRefs { get; set; } = new();
    public List<TypeRefOut> TypeRefs { get; set; } = new();
    public List<ApiOut> Members { get; set; } = new();
    public List<TypeSpecOut> TypeSpecs { get; set; } = new();
    public List<MethodSpecOut> MethodSpecs { get; set; } = new();
    public List<InstOut> GenericInstantiations { get; set; } = new();
    public List<string> MultiDimArrayTypes { get; set; } = new();
    public Dictionary<string, long> Opcodes { get; set; } = new();
    public List<FeatureOut> Features { get; set; } = new();
    public List<BaseOut> FrameworkBaseTypes { get; set; } = new();
    public List<IfaceOut> FrameworkInterfaces { get; set; } = new();
    public List<OverrideOut> FrameworkOverrides { get; set; } = new();
    public List<CountOut> CustomAttributes { get; set; } = new();
    public List<CountOut> CatchTypes { get; set; } = new();
    public List<GameMethodSize> LargestMethods { get; set; } = new();
}

public sealed class InputInfo
{
    public string File { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string AssemblyName { get; set; } = "";
    public string MetadataVersion { get; set; } = "";
    public string EntryPoint { get; set; } = "";
    public string Machine { get; set; } = "";
    public string CorFlags { get; set; } = "";
    public string Tool { get; set; } = "";
}

public sealed class GameStats
{
    public int Types { get; set; }
    public int Classes { get; set; }
    public int Structs { get; set; }
    public int Enums { get; set; }
    public int Interfaces { get; set; }
    public int Delegates { get; set; }
    public int NestedTypes { get; set; }
    public int GenericTypes { get; set; }
    public int CompilerGeneratedTypes { get; set; }
    public int AbstractClasses { get; set; }
    public int SealedClasses { get; set; }
    public int ExplicitLayoutTypes { get; set; }
    public int TypesWithClassLayout { get; set; }
    public int Methods { get; set; }
    public int MethodsWithBody { get; set; }
    public int AbstractMethods { get; set; }
    public int VirtualMethods { get; set; }
    public int NewSlotVirtualMethods { get; set; }
    public int OverrideVirtualMethods { get; set; }
    public int StaticMethods { get; set; }
    public int InstanceConstructors { get; set; }
    public int StaticConstructors { get; set; }
    public int GenericMethods { get; set; }
    public int RuntimeImplementedMethods { get; set; }
    public int ExplicitMethodImpls { get; set; }
    public int Fields { get; set; }
    public int StaticFields { get; set; }
    public int LiteralFields { get; set; }
    public int FieldsWithRva { get; set; }
    public long FieldRvaBytes { get; set; }
    public int FieldsWithExplicitOffset { get; set; }
    public int Properties { get; set; }
    public int Events { get; set; }
    public long TotalILBytes { get; set; }
    public long TotalMethodBodyBytes { get; set; }
    public int MaxILBytes { get; set; }
    public int MaxStack { get; set; }
    public int MethodsWithLocals { get; set; }
    public long TotalLocals { get; set; }
    public int MaxLocals { get; set; }
    public long Instructions { get; set; }
    public int ManifestResources { get; set; }
    public int DistinctStringLiterals { get; set; }
    public int TypeRefRows { get; set; }
    public int MemberRefRows { get; set; }
    public int TypeSpecRows { get; set; }
    public int MethodSpecRows { get; set; }
    public int StandAloneSigRows { get; set; }
    public int CustomAttributeRows { get; set; }
    public Dictionary<string, int> ILSizeBuckets { get; set; } = new();
}

public sealed class AsmRefOut
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string PublicKeyToken { get; set; } = "";
    public string Group { get; set; } = "";
    public int TypeRefs { get; set; }
    public int MemberRefRows { get; set; }
    public int DistinctMembers { get; set; }
    public long ILSites { get; set; }
    public int UsingMethods { get; set; }
}

public sealed class TypeRefOut
{
    public string Assembly { get; set; } = "";
    public string Group { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";   // valuetype / class / unknown
    public long ILTokenUses { get; set; }    // newarr, box, castclass, ldtoken, ... (incl. via TypeSpec head)
    public long SignatureMentions { get; set; }
    public int DistinctMembers { get; set; }
    public long MemberILSites { get; set; }
    public int GameTypesDerived { get; set; }
    public int GameTypesImplementing { get; set; }
    public int CatchClauses { get; set; }
    public int AttributeUses { get; set; }
}

public sealed class ApiOut
{
    public string Group { get; set; } = "";
    public string Assembly { get; set; } = "";
    public string Type { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Signature { get; set; } = "";
    public string SignatureMasked { get; set; } = "";
    public string Category { get; set; } = "";
    public int MemberRefRows { get; set; }
    public long ILSites { get; set; }
    public int UsingMethodCount { get; set; }
    public Dictionary<string, long> ByOpcode { get; set; } = new();
    public int AttributeUses { get; set; }
    public int MethodImplUses { get; set; }
    public List<string> TypeInstantiations { get; set; } = new();
    public List<string> MethodInstantiations { get; set; } = new();
    public List<string> UsedBy { get; set; } = new();
}

public sealed class TypeSpecOut
{
    public string Type { get; set; } = "";
    public string Masked { get; set; } = "";
    public string HeadAssembly { get; set; } = "";
    public long ILUses { get; set; }
    public int MemberRefParents { get; set; }
}

public sealed class MethodSpecOut
{
    public string Method { get; set; } = "";
    public string Masked { get; set; } = "";
    public string TargetAssembly { get; set; } = "";
    public bool TargetIsVirtual { get; set; }
    public long ILUses { get; set; }
    public Dictionary<string, long> ByOpcode { get; set; } = new();
}

public sealed class InstOut
{
    public string Type { get; set; } = "";
    public string Masked { get; set; } = "";
    public string Head { get; set; } = "";
    public bool HeadIsGame { get; set; }
    public bool HasValueTypeArg { get; set; }
    public bool IsOpen { get; set; }
}

public sealed class FeatureOut
{
    public string Area { get; set; } = "";
    public string Name { get; set; } = "";
    public long Count { get; set; }
    public string Detail { get; set; } = "";
}

public sealed class BaseOut
{
    public string Base { get; set; } = "";
    public int DirectGameSubclasses { get; set; }
    public int AllGameDescendants { get; set; }
}

public sealed class IfaceOut
{
    public string Interface { get; set; } = "";
    public int GameTypes { get; set; }
}

public sealed class OverrideOut
{
    public string FrameworkRoot { get; set; } = "";
    public string Method { get; set; } = "";
    public int GameOverrides { get; set; }
}

public sealed class CountOut
{
    public string Name { get; set; } = "";
    public long Count { get; set; }
}

public sealed class GameMethodSize
{
    public string Method { get; set; } = "";
    public int ILBytes { get; set; }
}
