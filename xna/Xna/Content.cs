// Microsoft.Xna.Framework.Content.ContentManager over the converter's output
// (tools/convert_content.py, docs/CONTENT.md): "<asset>.rsxt" textures, "<asset>.font.json" +
// "<asset>.rsxt" sprite fonts, effects as translated programs ("<asset>.fpo" for the RSX,
// "<asset>.glsl" for the PC backend; looked up by the native layer). Paths are relative to the
// title folder, like on the Xbox 360 (the runtime resolves them, see runtime/cil_io.c).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework.Graphics;

namespace Microsoft.Xna.Framework.Content
{
    public class ContentLoadException : Exception
    {
        public ContentLoadException() : base("Error loading content.") { }
        public ContentLoadException(string message) : base(message) { }
    }

    /// <summary>Which reader serves Load&lt;T&gt;: set per instantiation by ContentManager's type initializer
    /// (cil2c compiles every generic instantiation separately, so this is a compile-time table).</summary>
    internal static class AssetKind<T>
    {
        internal static int Kind;
    }

    public class ContentManager : IDisposable
    {
        private const int KindTexture = 1, KindFont = 2, KindEffect = 3;

        static ContentManager()
        {
            AssetKind<Texture2D>.Kind = KindTexture;
            AssetKind<SpriteFont>.Kind = KindFont;
            AssetKind<Effect>.Kind = KindEffect;
        }

        private readonly IServiceProvider serviceProvider;
        private string rootDirectory;
        private readonly Dictionary<string, object> loadedAssets = new Dictionary<string, object>();
        private readonly List<GraphicsResource> disposableAssets = new List<GraphicsResource>();

        public ContentManager(IServiceProvider serviceProvider) : this(serviceProvider, "") { }
        public ContentManager(IServiceProvider serviceProvider, string rootDirectory)
        {
            if (serviceProvider == null) throw new ArgumentNullException("serviceProvider");
            if (rootDirectory == null) throw new ArgumentNullException("rootDirectory");
            this.serviceProvider = serviceProvider;
            this.rootDirectory = rootDirectory;
        }

        public IServiceProvider ServiceProvider { get { return serviceProvider; } }
        public string RootDirectory
        {
            get { return rootDirectory; }
            set
            {
                if (value == null) throw new ArgumentNullException("value");
                if (loadedAssets.Count > 0) throw new InvalidOperationException("You cannot change the ContentManager.RootDirectory property once assets have been loaded by the ContentManager.");
                rootDirectory = value;
            }
        }

        string AssetPath(string assetName)
        {
            string p = rootDirectory.Length > 0 ? rootDirectory + "/" + assetName : assetName;
            return p.Replace('\\', '/');
        }

        // Not virtual (XNA's is): cil2c has no generic virtual methods, and the game never overrides it.
        public T Load<T>(string assetName)
        {
            if (assetName == null) throw new ArgumentNullException("assetName");
            if (disposed) throw new ObjectDisposedException("ContentManager");
            string key = assetName.Replace('\\', '/');
            object asset;
            if (loadedAssets.TryGetValue(key, out asset)) return (T)asset;
            string path = AssetPath(assetName);
            switch (AssetKind<T>.Kind)
            {
                case KindTexture: asset = LoadTexture(path); break;
                case KindFont: asset = LoadFont(path); break;
                case KindEffect: asset = LoadEffect(path, assetName); break;
                default: throw new ContentLoadException("Error loading \"" + assetName + "\": no reader for this asset type in the port's ContentManager.");
            }
            loadedAssets.Add(key, asset);
            GraphicsResource gr = asset as GraphicsResource;
            if (gr != null) disposableAssets.Add(gr);
            return (T)asset;
        }

        public virtual void Unload()
        {
            for (int i = 0; i < disposableAssets.Count; i++) disposableAssets[i].Dispose();
            disposableAssets.Clear();
            loadedAssets.Clear();
        }

        private bool disposed;
        public void Dispose() { if (!disposed) { Unload(); disposed = true; } }

        // ---------------------------------------------------------------- readers

        internal static Texture2D LoadTexture(string path)
        {
            int w, h, err;
            IntPtr handle = NativeContent.LoadTextureFile(path + ".rsxt", out w, out h, out err);
            // XNA throws OutOfMemoryException when there is no memory for a texture; the game
            // catches it in XTexture.GetTexture and unloads a texture sheet to make room
            if (handle == IntPtr.Zero && err == -2)
                throw new OutOfMemoryException("No video or mapped main memory for \"" + path + "\".");
            if (handle == IntPtr.Zero)
                throw new ContentLoadException("Error loading \"" + path + "\": " + (err == -100 ? "file not found." : "texture creation failed (" + err.ToString() + ")."));
            return new Texture2D(handle, w, h);
        }

        static Effect LoadEffect(string path, string assetName)
        {
            IntPtr program = Native.ProgramLoad(path);
            Effect e = new Effect(program, assetName);
            string map = path + ".params";
            if (program != IntPtr.Zero && File.Exists(map))
                e.ApplyParameterMap(Encoding.UTF8.GetString(File.ReadAllBytes(map)));
            return e;
        }

        static SpriteFont LoadFont(string path)
        {
            string jsonPath = path + ".font.json";
            if (!File.Exists(jsonPath)) throw new ContentLoadException("Error loading \"" + path + "\": file not found.");
            byte[] bytes = File.ReadAllBytes(jsonPath);
            string text = Encoding.UTF8.GetString(bytes);
            Dictionary<string, object> root = new Json(text).ParseValue() as Dictionary<string, object>;
            if (root == null) throw new ContentLoadException("Error loading \"" + path + "\": bad font description.");

            List<Rectangle> glyphs = Rects(root, "glyphs");
            List<Rectangle> cropping = Rects(root, "cropping");
            List<char> chars = new List<char>();
            List<object> cm = (List<object>)root["characterMap"];
            for (int i = 0; i < cm.Count; i++) chars.Add(((string)cm[i])[0]);
            List<Vector3> kerning = new List<Vector3>();
            List<object> kl = (List<object>)root["kerning"];
            for (int i = 0; i < kl.Count; i++)
            {
                Dictionary<string, object> k = (Dictionary<string, object>)kl[i];
                kerning.Add(new Vector3((float)Num(k, "x"), (float)Num(k, "y"), (float)Num(k, "z")));
            }
            int lineSpacing = (int)Num(root, "verticalLineSpacing");
            float spacing = (float)Num(root, "horizontalSpacing");
            char? def = null;
            object d;
            if (root.TryGetValue("defaultCharacter", out d) && d is string && ((string)d).Length > 0) def = ((string)d)[0];
            Texture2D tex = LoadTexture(path);
            return new SpriteFont(tex, glyphs, cropping, chars, lineSpacing, spacing, kerning, def);
        }

        static double Num(Dictionary<string, object> o, string key) { return (double)o[key]; }

        static List<Rectangle> Rects(Dictionary<string, object> root, string key)
        {
            List<object> l = (List<object>)root[key];
            List<Rectangle> r = new List<Rectangle>(l.Count);
            for (int i = 0; i < l.Count; i++)
            {
                Dictionary<string, object> o = (Dictionary<string, object>)l[i];
                r.Add(new Rectangle((int)Num(o, "x"), (int)Num(o, "y"), (int)Num(o, "width"), (int)Num(o, "height")));
            }
            return r;
        }
    }

    internal static class NativeContent
    {
        [Cil2C.Runtime.RuntimeImport("xna_tex_load_file")]
        internal static extern IntPtr LoadTextureFile(string path, out int width, out int height, out int err);
    }

    /// <summary>Minimal JSON reader (objects, arrays, strings, numbers, true/false/null) for the
    /// converter's font descriptions. Numbers become boxed doubles.</summary>
    internal sealed class Json
    {
        private readonly string s;
        private int p;
        internal Json(string text) { s = text; }

        void Ws() { while (p < s.Length && (s[p] == ' ' || s[p] == '\n' || s[p] == '\r' || s[p] == '\t')) p++; }
        Exception Err(string what) { return new ContentLoadException("JSON: " + what + " at offset " + p.ToString()); }

        internal object ParseValue()
        {
            Ws();
            if (p >= s.Length) throw Err("unexpected end");
            char c = s[p];
            if (c == '{')
            {
                p++;
                Dictionary<string, object> d = new Dictionary<string, object>();
                Ws();
                if (s[p] == '}') { p++; return d; }
                while (true)
                {
                    Ws();
                    string k = ParseString();
                    Ws();
                    if (s[p] != ':') throw Err("':' expected");
                    p++;
                    d[k] = ParseValue();
                    Ws();
                    if (s[p] == ',') { p++; continue; }
                    if (s[p] == '}') { p++; return d; }
                    throw Err("',' or '}' expected");
                }
            }
            if (c == '[')
            {
                p++;
                List<object> l = new List<object>();
                Ws();
                if (s[p] == ']') { p++; return l; }
                while (true)
                {
                    l.Add(ParseValue());
                    Ws();
                    if (s[p] == ',') { p++; continue; }
                    if (s[p] == ']') { p++; return l; }
                    throw Err("',' or ']' expected");
                }
            }
            if (c == '"') return ParseString();
            if (c == 't' && Match("true")) return true;
            if (c == 'f' && Match("false")) return false;
            if (c == 'n' && Match("null")) return null;
            return ParseNumber();
        }

        bool Match(string w)
        {
            if (p + w.Length > s.Length) return false;
            for (int i = 0; i < w.Length; i++) if (s[p + i] != w[i]) return false;
            p += w.Length;
            return true;
        }

        string ParseString()
        {
            if (s[p] != '"') throw Err("string expected");
            p++;
            StringBuilder sb = new StringBuilder();
            while (true)
            {
                if (p >= s.Length) throw Err("unterminated string");
                char c = s[p++];
                if (c == '"') break;
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[p++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        {
                            int v = 0;
                            for (int i = 0; i < 4; i++)
                            {
                                char h = s[p++];
                                int d = h >= '0' && h <= '9' ? h - '0' : (h >= 'a' && h <= 'f' ? h - 'a' + 10 : (h >= 'A' && h <= 'F' ? h - 'A' + 10 : -1));
                                if (d < 0) throw Err("bad \\u escape");
                                v = v * 16 + d;
                            }
                            sb.Append((char)v);
                            break;
                        }
                    default: sb.Append(e); break;
                }
            }
            return sb.ToString();
        }

        object ParseNumber()
        {
            bool neg = false;
            if (s[p] == '-') { neg = true; p++; }
            double v = 0;
            int start = p;
            while (p < s.Length && s[p] >= '0' && s[p] <= '9') { v = v * 10 + (s[p] - '0'); p++; }
            if (p < s.Length && s[p] == '.')
            {
                p++;
                double scale = 0.1;
                while (p < s.Length && s[p] >= '0' && s[p] <= '9') { v += (s[p] - '0') * scale; scale *= 0.1; p++; }
            }
            if (p < s.Length && (s[p] == 'e' || s[p] == 'E'))
            {
                p++;
                bool eneg = false;
                if (s[p] == '+') p++; else if (s[p] == '-') { eneg = true; p++; }
                int ex = 0;
                while (p < s.Length && s[p] >= '0' && s[p] <= '9') { ex = ex * 10 + (s[p] - '0'); p++; }
                double f = 1;
                for (int i = 0; i < ex; i++) f *= 10;
                v = eneg ? v / f : v * f;
            }
            if (p == start) throw Err("value expected");
            return neg ? -v : v;
        }
    }
}
