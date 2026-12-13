using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace CilSurface;

/// <summary>A decoded type name. Full = real name; Masked = game-defined types replaced by
/// a kind placeholder such as "&lt;game class&gt;" (used for the Markdown report so that no
/// game identifiers end up in the repository). VT = known to be a value type.</summary>
public readonly record struct TN(string Full, string Masked, bool VT = false)
{
    public override string ToString() => Full;
}

/// <summary>Signature decoder. While <see cref="Record"/> is true it also counts the
/// signature-level features (pointers, pinned locals, generic instantiations, ...).
/// The analyzer decodes every signature-bearing metadata row exactly once with Record on.</summary>
public sealed class SigProvider : ISignatureTypeProvider<TN, object?>
{
    readonly Analyzer a;
    public bool Record;

    public SigProvider(Analyzer a) { this.a = a; }

    public TN GetPrimitiveType(PrimitiveTypeCode c)
    {
        string s = c switch
        {
            PrimitiveTypeCode.Boolean => "bool",
            PrimitiveTypeCode.Char => "char",
            PrimitiveTypeCode.SByte => "sbyte",
            PrimitiveTypeCode.Byte => "byte",
            PrimitiveTypeCode.Int16 => "short",
            PrimitiveTypeCode.UInt16 => "ushort",
            PrimitiveTypeCode.Int32 => "int",
            PrimitiveTypeCode.UInt32 => "uint",
            PrimitiveTypeCode.Int64 => "long",
            PrimitiveTypeCode.UInt64 => "ulong",
            PrimitiveTypeCode.Single => "float",
            PrimitiveTypeCode.Double => "double",
            PrimitiveTypeCode.IntPtr => "IntPtr",
            PrimitiveTypeCode.UIntPtr => "UIntPtr",
            PrimitiveTypeCode.Object => "object",
            PrimitiveTypeCode.String => "string",
            PrimitiveTypeCode.TypedReference => "TypedReference",
            PrimitiveTypeCode.Void => "void",
            _ => c.ToString(),
        };
        bool vt = c is not (PrimitiveTypeCode.Object or PrimitiveTypeCode.String or PrimitiveTypeCode.Void);
        if (Record && c == PrimitiveTypeCode.TypedReference) a.TypedRefSigs++;
        return new TN(s, s, vt);
    }

    public TN GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte raw)
        => new(a.TypeDefName(h), a.TypeDefMasked(h), raw == 0x11);

    public TN GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte raw)
    {
        a.NoteTypeRefKind(h, raw);
        if (Record) a.NoteSigMention(h);
        var n = a.TypeRefName(h);
        return new TN(n, n, raw == 0x11);
    }

    public TN GetTypeFromSpecification(MetadataReader r, object? ctx, TypeSpecificationHandle h, byte raw)
        => r.GetTypeSpecification(h).DecodeSignature(this, ctx);

    public TN GetSZArrayType(TN e) => new(e.Full + "[]", e.Masked + "[]");

    public TN GetArrayType(TN e, ArrayShape s)
    {
        var suf = "[" + new string(',', Math.Max(0, s.Rank - 1)) + "]";
        var t = new TN(e.Full + suf, e.Masked + suf);
        if (Record) a.NoteMdArray(t);
        return t;
    }

    public TN GetByReferenceType(TN e) => new(e.Full + "&", e.Masked + "&");

    public TN GetPointerType(TN e)
    {
        if (Record) a.PointerSigs++;
        return new(e.Full + "*", e.Masked + "*");
    }

    public TN GetFunctionPointerType(MethodSignature<TN> s)
    {
        if (Record) a.FnPtrSigs++;
        var f = "method " + s.ReturnType.Full + " *(" + string.Join(", ", s.ParameterTypes.Select(p => p.Full)) + ")";
        var m = "method " + s.ReturnType.Masked + " *(" + string.Join(", ", s.ParameterTypes.Select(p => p.Masked)) + ")";
        return new(f, m);
    }

    public TN GetGenericInstantiation(TN g, ImmutableArray<TN> args)
    {
        var t = new TN(g.Full + "<" + string.Join(", ", args.Select(x => x.Full)) + ">",
                       g.Masked + "<" + string.Join(", ", args.Select(x => x.Masked)) + ">", g.VT);
        if (Record) a.NoteInst(t, g, args);
        return t;
    }

    public TN GetGenericMethodParameter(object? ctx, int i) => new("!!" + i, "!!" + i);
    public TN GetGenericTypeParameter(object? ctx, int i) => new("!" + i, "!" + i);

    public TN GetModifiedType(TN mod, TN un, bool req)
    {
        if (Record && mod.Full == "System.Runtime.CompilerServices.IsVolatile") a.VolatileModreqs++;
        var k = req ? "modreq" : "modopt";
        return new($"{un.Full} {k}({mod.Full})", $"{un.Masked} {k}({mod.Masked})", un.VT);
    }

    public TN GetPinnedType(TN e)
    {
        if (Record) a.PinnedLocals++;
        return new(e.Full + " pinned", e.Masked + " pinned", e.VT);
    }
}
