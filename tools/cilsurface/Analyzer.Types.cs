using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace CilSurface;

// Type-level structure: game type/method counts, framework base types, interfaces, overrides, attributes.
public sealed partial class Analyzer
{
    readonly Dictionary<string, (int direct, int all)> bases = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> ifaces = new(StringComparer.Ordinal);
    readonly Dictionary<(string, string), int> overrides = new();
    long finalizers, cctors, beforeFieldInit, pinvokeMethods, internalCallMethods, gvmDefs, genericVirtualInIfaces;
    long explicitImplsOfFramework, synchronizedMethods;

    string SpecOrRefMasked(EntityHandle h) => h.Kind switch
    {
        HandleKind.TypeReference => tr[MetadataTokens.GetRowNumber(h)].Name,
        HandleKind.TypeSpecification => ts[MetadataTokens.GetRowNumber(h)].Name.Masked,
        HandleKind.TypeDefinition => tdMasked[MetadataTokens.GetRowNumber(h)],
        _ => "?",
    };

    bool IsExternalType(EntityHandle h) => h.Kind switch
    {
        HandleKind.TypeReference => true,
        HandleKind.TypeSpecification => !ts[MetadataTokens.GetRowNumber(h)].HeadIsGame,
        _ => false,
    };

    string AttrTypeName(EntityHandle ctor) => ctor.Kind switch
    {
        HandleKind.MemberReference => mr[MetadataTokens.GetRowNumber(ctor)].OwnerMasked,
        HandleKind.MethodDefinition => tdMasked[MetadataTokens.GetRowNumber(md.GetMethodDefinition((MethodDefinitionHandle)ctor).GetDeclaringType())],
        _ => "?",
    };

    void TypeLevel()
    {
        var g = S.Game;
        var cgAttr = new HashSet<int>();
        foreach (var cah in md.CustomAttributes)
        {
            var ca = md.GetCustomAttribute(cah);
            if (ca.Parent.Kind == HandleKind.TypeDefinition
                && AttrTypeName(ca.Constructor) == "System.Runtime.CompilerServices.CompilerGeneratedAttribute")
                cgAttr.Add(MetadataTokens.GetRowNumber(ca.Parent));
        }
        // ClassLayout size by type name, for FieldRVA blob sizes
        var layoutSize = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var th in md.TypeDefinitions)
        {
            var lay = md.GetTypeDefinition(th).GetLayout();
            if (!lay.IsDefault) layoutSize[tdName[MetadataTokens.GetRowNumber(th)]] = lay.Size;
        }

        foreach (var th in md.TypeDefinitions)
        {
            int row = MetadataTokens.GetRowNumber(th);
            var td = md.GetTypeDefinition(th);
            bool isModule = row == 1 && md.GetString(td.Name) == "<Module>";
            if (!isModule)
            {
                g.Types++;
                switch (tdKind[row])
                {
                    case "class": g.Classes++; break;
                    case "struct": g.Structs++; break;
                    case "enum": g.Enums++; break;
                    case "interface": g.Interfaces++; break;
                    case "delegate": g.Delegates++; break;
                }
                if (!td.GetDeclaringType().IsNil) g.NestedTypes++;
                if (td.GetGenericParameters().Count > 0) g.GenericTypes++;
                if (md.GetString(td.Name).Contains('<') || cgAttr.Contains(row)) g.CompilerGeneratedTypes++;
                if (tdKind[row] == "class" && (td.Attributes & TypeAttributes.Abstract) != 0) g.AbstractClasses++;
                if (tdKind[row] == "class" && (td.Attributes & TypeAttributes.Sealed) != 0) g.SealedClasses++;
                if ((td.Attributes & TypeAttributes.LayoutMask) == TypeAttributes.ExplicitLayout) g.ExplicitLayoutTypes++;
                if (!td.GetLayout().IsDefault) g.TypesWithClassLayout++;
                if ((td.Attributes & TypeAttributes.BeforeFieldInit) != 0) beforeFieldInit++;
            }

            // ---- direct framework base (any kind of type, enums and delegates included)
            if (td.BaseType.Kind == HandleKind.TypeReference) tr[MetadataTokens.GetRowNumber(td.BaseType)].Derived++;
            else if (td.BaseType.Kind == HandleKind.TypeSpecification && ts[MetadataTokens.GetRowNumber(td.BaseType)].HeadTypeRef != 0)
                tr[ts[MetadataTokens.GetRowNumber(td.BaseType)].HeadTypeRef].Derived++;

            // ---- framework root of the base-type chain (classes and structs), and overrides of framework virtuals
            if (tdKind[row] is "class" or "struct" && !td.BaseType.IsNil)
            {
                var chain = new List<int> { row };
                EntityHandle b = td.BaseType;
                for (int guard = 0; guard < 64; guard++)
                {
                    if (b.Kind == HandleKind.TypeDefinition)
                    {
                        chain.Add(MetadataTokens.GetRowNumber(b));
                        b = md.GetTypeDefinition((TypeDefinitionHandle)b).BaseType;
                    }
                    else if (b.Kind == HandleKind.TypeSpecification && ts[MetadataTokens.GetRowNumber(b)].HeadIsGame)
                        b = SpecHead((TypeSpecificationHandle)b).head;
                    else break;
                }
                if (!b.IsNil && IsExternalType(b))
                {
                    string root = SpecOrRefMasked(b);
                    bool direct = IsExternalType(td.BaseType);
                    var cur = bases.GetValueOrDefault(root);
                    bases[root] = (cur.direct + (direct ? 1 : 0), cur.all + 1);

                    // a virtual, non-newslot method overrides a framework virtual unless a game ancestor introduced it
                    var ancestorVirtuals = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var a in chain.Skip(1))
                        foreach (var amh in md.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(a)).GetMethods())
                        {
                            var am = md.GetMethodDefinition(amh);
                            if ((am.Attributes & MethodAttributes.Virtual) != 0 && (am.Attributes & MethodAttributes.NewSlot) != 0)
                                ancestorVirtuals.Add(md.GetString(am.Name) + "/" + mSig[MetadataTokens.GetRowNumber(amh)]!.Value.ParameterTypes.Length);
                        }
                    foreach (var mh in td.GetMethods())
                    {
                        var m = md.GetMethodDefinition(mh);
                        if ((m.Attributes & MethodAttributes.Virtual) == 0 || (m.Attributes & MethodAttributes.NewSlot) != 0) continue;
                        var sig = mSig[MetadataTokens.GetRowNumber(mh)]!.Value;
                        if (ancestorVirtuals.Contains(md.GetString(m.Name) + "/" + sig.ParameterTypes.Length)) continue;
                        var k = (root, FmtMethod(md.GetString(m.Name), sig, true));
                        overrides[k] = overrides.GetValueOrDefault(k) + 1;
                    }
                }
            }

            foreach (var ih in td.GetInterfaceImplementations())
            {
                var iface = md.GetInterfaceImplementation(ih).Interface;
                if (!IsExternalType(iface)) continue;
                var n = SpecOrRefMasked(iface);
                ifaces[n] = ifaces.GetValueOrDefault(n) + 1;
                if (iface.Kind == HandleKind.TypeReference) tr[MetadataTokens.GetRowNumber(iface)].Implementing++;
                else if (ts[MetadataTokens.GetRowNumber(iface)].HeadTypeRef != 0) tr[ts[MetadataTokens.GetRowNumber(iface)].HeadTypeRef].Implementing++;
            }

            foreach (var mih in td.GetMethodImplementations())
            {
                g.ExplicitMethodImpls++;
                var decl = md.GetMethodImplementation(mih).MethodDeclaration;
                if (decl.Kind == HandleKind.MemberReference)
                {
                    var r = mr[MetadataTokens.GetRowNumber(decl)];
                    r.ImplUses++;
                    if (!r.OwnerGame) explicitImplsOfFramework++;
                }
            }

            foreach (var mh in td.GetMethods())
            {
                var m = md.GetMethodDefinition(mh);
                var a = m.Attributes;
                var name = md.GetString(m.Name);
                var sig = mSig[MetadataTokens.GetRowNumber(mh)]!.Value;
                g.Methods++;
                bool isVirtual = (a & MethodAttributes.Virtual) != 0;
                bool generic = m.GetGenericParameters().Count > 0;
                if ((a & MethodAttributes.Abstract) != 0) g.AbstractMethods++;
                if (isVirtual)
                {
                    g.VirtualMethods++;
                    if ((a & MethodAttributes.NewSlot) != 0) g.NewSlotVirtualMethods++; else g.OverrideVirtualMethods++;
                }
                if ((a & MethodAttributes.Static) != 0) g.StaticMethods++;
                if (name == ".ctor") g.InstanceConstructors++;
                if (name == ".cctor") { g.StaticConstructors++; cctors++; }
                if (generic) g.GenericMethods++;
                if (generic && isVirtual) { gvmDefs++; if (tdKind[row] == "interface") genericVirtualInIfaces++; }
                if ((m.ImplAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.Runtime) g.RuntimeImplementedMethods++;
                if ((m.ImplAttributes & MethodImplAttributes.InternalCall) != 0) internalCallMethods++;
                if ((m.ImplAttributes & MethodImplAttributes.Synchronized) != 0) synchronizedMethods++;
                if ((a & MethodAttributes.PinvokeImpl) != 0) pinvokeMethods++;
                if (name == "Finalize" && isVirtual && sig.ParameterTypes.Length == 0 && sig.Header.IsInstance
                    && sig.ReturnType.Full == "void") finalizers++;
            }

            foreach (var fh in td.GetFields())
            {
                var f = md.GetFieldDefinition(fh);
                g.Fields++;
                if ((f.Attributes & FieldAttributes.Static) != 0) g.StaticFields++;
                if ((f.Attributes & FieldAttributes.Literal) != 0) g.LiteralFields++;
                if ((f.Attributes & FieldAttributes.HasFieldRVA) != 0)
                {
                    g.FieldsWithRva++;
                    var ft = f.DecodeSignature(prov, null);
                    g.FieldRvaBytes += layoutSize.GetValueOrDefault(ft.Full) switch
                    {
                        > 0 and var n => n,
                        _ => ft.Full switch { "long" or "ulong" or "double" => 8, "int" or "uint" or "float" => 4, "short" or "ushort" or "char" => 2, "byte" or "sbyte" or "bool" => 1, _ => 0 },
                    };
                }
                if (f.GetOffset() >= 0) g.FieldsWithExplicitOffset++;
            }
            g.Properties += td.GetProperties().Count;
            g.Events += td.GetEvents().Count;
        }
        g.ManifestResources = md.ManifestResources.Count;
        g.TypeRefRows = tr.Length - 1;
        g.MemberRefRows = mr.Length - 1;
        g.TypeSpecRows = ts.Length - 1;
        g.MethodSpecRows = msp.Length - 1;
        g.StandAloneSigRows = md.GetTableRowCount(TableIndex.StandAloneSig);
        g.CustomAttributeRows = md.GetTableRowCount(TableIndex.CustomAttribute);
    }

    void Attributes()
    {
        foreach (var cah in md.CustomAttributes)
        {
            var ca = md.GetCustomAttribute(cah);
            var n = AttrTypeName(ca.Constructor);
            attrTypes[n] = attrTypes.GetValueOrDefault(n) + 1;
            if (ca.Constructor.Kind == HandleKind.MemberReference)
            {
                mr[MetadataTokens.GetRowNumber(ca.Constructor)].AttrUses++;
                var p = md.GetMemberReference((MemberReferenceHandle)ca.Constructor).Parent;
                if (p.Kind == HandleKind.TypeReference) tr[MetadataTokens.GetRowNumber(p)].Attr++;
            }
        }
    }
}
