namespace XCompat;

/// <summary>
/// Framework area of a referenced type, decided by its namespace (cil2c binds by namespace +
/// name, so the namespace is what the replacement libraries must provide). The assembly name
/// only decides between "BCL" and "Third-party" when the namespace does not.
/// </summary>
public static class Areas
{
    public const string Bcl = "BCL", Xna = "XNA", Third = "Third-party";

    static readonly HashSet<string> MathTypes = new(StringComparer.Ordinal)
    {
        "Vector2", "Vector3", "Vector4", "Matrix", "Quaternion", "MathHelper", "Point", "Rectangle", "Color",
        "BoundingBox", "BoundingSphere", "BoundingFrustum", "Plane", "Ray", "ContainmentType", "PlaneIntersectionType",
        "Curve", "CurveKey", "CurveKeyCollection", "CurveLoopType", "CurveTangent", "CurveContinuity",
    };

    static readonly HashSet<string> GameTypes = new(StringComparer.Ordinal)
    {
        "Game", "GameTime", "GameComponent", "DrawableGameComponent", "GameComponentCollection", "GameComponentCollectionEventArgs",
        "GameServiceContainer", "GraphicsDeviceManager", "GameWindow", "TitleContainer", "TitleLocation", "IDrawable", "IUpdateable",
        "IGameComponent", "IGraphicsDeviceService", "IGraphicsDeviceManager", "PreparingDeviceSettingsEventArgs",
        "GraphicsDeviceInformation", "LaunchParameters", "PlayerIndex", "DisplayOrientation", "FrameworkDispatcher",
    };

    /// <summary>3D-pipeline types of XNA 4.0 (the 2D game path never needs them).</summary>
    public static readonly HashSet<string> ThreeDTypes = new(StringComparer.Ordinal)
    {
        "BasicEffect", "SkinnedEffect", "AlphaTestEffect", "DualTextureEffect", "EnvironmentMapEffect", "IEffectMatrices", "IEffectLights",
        "IEffectFog", "DirectionalLight", "Model", "ModelMesh", "ModelMeshPart", "ModelBone", "ModelMeshCollection", "ModelMeshPartCollection",
        "ModelBoneCollection", "ModelEffectCollection", "VertexBuffer", "DynamicVertexBuffer", "IndexBuffer", "DynamicIndexBuffer",
        "VertexDeclaration", "VertexElement", "VertexBufferBinding", "IVertexType", "VertexPositionColor", "VertexPositionTexture",
        "VertexPositionNormalTexture", "VertexPositionColorTexture", "VertexElementFormat", "VertexElementUsage", "IndexElementSize",
        "PrimitiveType", "OcclusionQuery", "RenderTargetCube", "TextureCube", "Texture3D", "CubeMapFace",
    };

    public static readonly HashSet<string> ThreeDDeviceMembers = new(StringComparer.Ordinal)
    {
        "DrawPrimitives", "DrawIndexedPrimitives", "DrawUserPrimitives", "DrawUserIndexedPrimitives", "DrawInstancedPrimitives",
        "SetVertexBuffer", "SetVertexBuffers", "GetVertexBuffers", "set_Indices", "get_Indices",
    };

    public static readonly HashSet<string> EffectTypes = new(StringComparer.Ordinal)
    {
        "Effect", "EffectParameter", "EffectParameterCollection", "EffectTechnique", "EffectTechniqueCollection", "EffectPass",
        "EffectPassCollection", "EffectAnnotation", "EffectAnnotationCollection", "EffectMaterial",
    };

    public static bool IsBclAssembly(string asm) =>
        asm != null && (asm is "mscorlib" or "netstandard" or "System" or "Microsoft.CSharp" or "Microsoft.VisualBasic" or "WindowsBase"
            or "PresentationCore" or "PresentationFramework" or "Accessibility" or "System.Private.CoreLib"
            || asm.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || asm.StartsWith("Microsoft.Win32", StringComparison.OrdinalIgnoreCase));

    /// <summary>The XNA framework itself or a reimplementation of it (replaced by xna/Xna).</summary>
    public static bool IsXnaFrameworkAssembly(string asm) =>
        asm != null && (asm.StartsWith("Microsoft.Xna.Framework", StringComparison.OrdinalIgnoreCase)
            || asm.Equals("FNA", StringComparison.OrdinalIgnoreCase)
            || asm.StartsWith("MonoGame.Framework", StringComparison.OrdinalIgnoreCase));

    /// <summary>Short type name without namespace, nesting or generic arity.</summary>
    public static string ShortName(string typeName)
    {
        string t = typeName;
        int slash = t.LastIndexOf('/'); if (slash >= 0) t = t[(slash + 1)..];
        int dot = t.LastIndexOf('.'); if (dot >= 0) t = t[(dot + 1)..];
        int tick = t.IndexOf('`'); if (tick >= 0) t = t[..tick];
        return t;
    }

    public static (string Group, string Area) Of(string typeName, string asm)
    {
        if (asm == "(arrays)") return (Bcl, "Core");
        string outer = typeName ?? "";
        int slash = outer.IndexOf('/'); if (slash >= 0) outer = outer[..slash];
        int plus = outer.IndexOf('+'); if (plus >= 0) outer = outer[..plus];
        int dot = outer.LastIndexOf('.');
        string ns = dot > 0 ? outer[..dot] : "", tn = dot > 0 ? outer[(dot + 1)..] : outer;
        int tick = tn.IndexOf('`'); if (tick >= 0) tn = tn[..tick];

        if (ns == "Microsoft.Xna.Framework")
            return (Xna, MathTypes.Contains(tn) ? "Math" : GameTypes.Contains(tn) ? "Game" : "Framework");
        if (ns.StartsWith("Microsoft.Xna.Framework.", StringComparison.Ordinal))
        {
            string sub = ns["Microsoft.Xna.Framework.".Length..];
            int d = sub.IndexOf('.');
            return (Xna, d > 0 ? sub[..d] : sub);
        }
        if (ns == "MonoGame" || ns.StartsWith("MonoGame.", StringComparison.Ordinal)) return (Xna, "MonoGame-only");
        if (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) || ns.StartsWith("Microsoft.Win32", StringComparison.Ordinal)
            || ns.StartsWith("Microsoft.CSharp", StringComparison.Ordinal) || ns.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal)
            || IsBclAssembly(asm))
            return (Bcl, BclArea(ns, tn));
        return (Third, string.IsNullOrEmpty(asm) ? "?" : asm);
    }

    static string BclArea(string ns, string tn)
    {
        if (ns.StartsWith("System.Collections", StringComparison.Ordinal)) return "Collections";
        if (ns.StartsWith("System.IO", StringComparison.Ordinal)) return "IO";
        if (ns == "System.Text.RegularExpressions") return "Regex";
        if (ns.StartsWith("System.Text", StringComparison.Ordinal)) return "Text";
        if (ns.StartsWith("System.Threading", StringComparison.Ordinal)) return "Threading";
        if (ns.StartsWith("System.Reflection", StringComparison.Ordinal)
            || (ns == "System" && tn is "Type" or "Activator" or "RuntimeTypeHandle" or "RuntimeFieldHandle" or "RuntimeMethodHandle" or "AppDomain"))
            return "Reflection";
        if (ns.StartsWith("System.Xml", StringComparison.Ordinal) || ns.StartsWith("System.Runtime.Serialization", StringComparison.Ordinal)) return "Xml/Serialization";
        if (ns.StartsWith("System.Linq", StringComparison.Ordinal)) return "LINQ";
        if (ns.StartsWith("System.Globalization", StringComparison.Ordinal)) return "Globalization";
        if (ns.StartsWith("System.Diagnostics", StringComparison.Ordinal)) return "Diagnostics";
        if (ns == "System.Net" || ns.StartsWith("System.Net.", StringComparison.Ordinal)) return "Network";
        if (ns.StartsWith("System.Windows", StringComparison.Ordinal) || ns.StartsWith("System.Drawing", StringComparison.Ordinal)
            || ns.StartsWith("Microsoft.Win32", StringComparison.Ordinal) || ns.StartsWith("System.Management", StringComparison.Ordinal))
            return "Windows desktop";
        if (ns.StartsWith("System.Runtime.InteropServices", StringComparison.Ordinal)) return "Interop";
        if (ns.StartsWith("System.Security", StringComparison.Ordinal)) return "Security";
        if (ns.StartsWith("System.ComponentModel", StringComparison.Ordinal)) return "ComponentModel";
        return "Core";
    }
}
