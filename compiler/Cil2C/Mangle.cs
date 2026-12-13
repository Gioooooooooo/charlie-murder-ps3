using System.Text;

namespace Cil2C;

/// <summary>
/// Name mangling (documented in docs/COMPILER.md, "Name mangling").
///
/// Identifier escaping: [A-Za-z0-9] stay; every other UTF-16 unit c becomes "_" + 2 uppercase
/// hex digits (c &lt; 0x100) or "_u" + 4 uppercase hex digits. So an escaped identifier only
/// contains '_' followed by [0-9A-F] or 'u'.
///
/// Structure markers are '_' followed by an uppercase letter that is not a hex digit:
///   __  namespace separator      _N  nested type          _K  assembly qualifier (ambiguous names)
///   _G  generic arguments open   _J  argument separator   _Z  generic arguments close
///   _Y  single-dim array of      _P  pointer to           _R  byref to
///   _T<n> / _V<n>  type / method generic parameter (only in open signatures)
///   _M  method name follows      _S  signature (return type, then _J + each parameter)
///   _H  static field name follows                         _I  interface (itables)
///   _W<rank>  multi-dimensional array of
/// Every token is prefix-free, so the encoding is unambiguous.
/// </summary>
public static class Mangle
{
    public static string Id(string s)
    {
        var sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) sb.Append(c);
            else if (c < 0x100) sb.Append('_').Append(((int)c).ToString("X2"));
            else sb.Append("_u").Append(((int)c).ToString("X4"));
        }
        return sb.ToString();
    }

    public static string Type(TType t) => t switch
    {
        NamedType n => Qual(n.Def) + (n.Args.Length > 0 ? "_G" + string.Join("_J", n.Args.Select(Type)) + "_Z" : ""),
        ArrayType a => "_Y" + Type(a.Elem),
        MDArrayType a => "_W" + a.Rank + Type(a.Elem),
        PtrType p => "_P" + Type(p.Elem),
        ByRefType r => "_R" + Type(r.Elem),
        GenParamType g => (g.IsMethod ? "_V" : "_T") + g.Index,
        _ => throw new CompileError("cannot mangle " + t),
    };

    static string Qual(TypeDefInfo d)
    {
        if (d.Enclosing != null) return Qual(d.Enclosing) + "_N" + Id(d.Name);
        var sb = new StringBuilder();
        if (d.NameIsAmbiguous) sb.Append(Id(d.M.Name)).Append("_K");
        if (d.Namespace.Length > 0)
            foreach (var part in d.Namespace.Split('.')) sb.Append(Id(part)).Append("__");
        sb.Append(Id(d.Name));
        return sb.ToString();
    }

    public static string Method(MethodInst m)
    {
        var os = m.Def.OpenSig;
        var sb = new StringBuilder("m_");
        sb.Append(Type(m.Owner)).Append("_M").Append(Id(m.Def.Name));
        if (m.MArgs.Length > 0) sb.Append("_G").Append(string.Join("_J", m.MArgs.Select(Type))).Append("_Z");
        sb.Append("_S").Append(Type(os.ReturnType));
        foreach (var p in os.ParameterTypes) sb.Append("_J").Append(Type(p));
        return sb.ToString();
    }
}
