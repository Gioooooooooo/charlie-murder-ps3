// Microsoft.Xna.Framework.Graphics over cmgfx (xna/native/rsx on the PS3, xna/native/pc on
// Windows). Enum values are XNA 4.0's (cmgfx takes them unchanged). Every SpriteBatch.Begin in
// the game uses SpriteSortMode.Deferred, so sprites go to cmgfx in call order and cmgfx
// batches them per texture; the device state of a batch is applied at Begin.
using System;
using System.Collections.Generic;
using System.Text;

namespace Microsoft.Xna.Framework.Graphics
{
    public enum Blend
    {
        One = 0, Zero = 1, SourceColor = 2, InverseSourceColor = 3, SourceAlpha = 4, InverseSourceAlpha = 5,
        DestinationColor = 6, InverseDestinationColor = 7, DestinationAlpha = 8, InverseDestinationAlpha = 9,
        BlendFactor = 10, InverseBlendFactor = 11, SourceAlphaSaturation = 12
    }
    public enum BlendFunction { Add = 0, Subtract = 1, ReverseSubtract = 2, Min = 3, Max = 4 }
    [Flags] public enum ColorWriteChannels { None = 0, Red = 1, Green = 2, Blue = 4, Alpha = 8, All = 15 }
    public enum TextureFilter
    {
        Linear = 0, Point = 1, Anisotropic = 2, LinearMipPoint = 3, PointMipLinear = 4,
        MinLinearMagPointMipLinear = 5, MinLinearMagPointMipPoint = 6, MinPointMagLinearMipLinear = 7, MinPointMagLinearMipPoint = 8
    }
    public enum TextureAddressMode { Wrap = 0, Clamp = 1, Mirror = 2 }
    [Flags] public enum SpriteEffects { None = 0, FlipHorizontally = 1, FlipVertically = 2 }
    public enum SpriteSortMode { Deferred = 0, Immediate = 1, Texture = 2, BackToFront = 3, FrontToBack = 4 }
    [Flags] public enum ClearOptions { Target = 1, DepthBuffer = 2, Stencil = 4 }
    public enum CullMode { None = 0, CullClockwiseFace = 1, CullCounterClockwiseFace = 2 }
    public enum FillMode { Solid = 0, WireFrame = 1 }
    public enum CompareFunction { Always = 0, Never = 1, Less = 2, LessEqual = 3, Equal = 4, GreaterEqual = 5, Greater = 6, NotEqual = 7 }
    public enum SurfaceFormat
    {
        Color = 0, Bgr565 = 1, Bgra5551 = 2, Bgra4444 = 3, Dxt1 = 4, Dxt3 = 5, Dxt5 = 6, NormalizedByte2 = 7,
        NormalizedByte4 = 8, Rgba1010102 = 9, Rg32 = 10, Rgba64 = 11, Alpha8 = 12, Single = 13, Vector2 = 14,
        Vector4 = 15, HalfSingle = 16, HalfVector2 = 17, HalfVector4 = 18, HdrBlendable = 19
    }
    public enum DepthFormat { None = 0, Depth16 = 1, Depth24 = 2, Depth24Stencil8 = 3 }
    public enum RenderTargetUsage { DiscardContents = 0, PreserveContents = 1, PlatformContents = 2 }

    public abstract class GraphicsResource : IDisposable
    {
        private bool disposed;
        public bool IsDisposed { get { return disposed; } }
        public string Name { get; set; }
        public object Tag { get; set; }
        public GraphicsDevice GraphicsDevice { get { return GraphicsDevice.Instance; } }
        public void Dispose()
        {
            if (disposed) return;
            Dispose(true);
            disposed = true;
        }
        protected virtual void Dispose(bool disposing) { }
    }

    public abstract class Texture : GraphicsResource
    {
        internal IntPtr handle;
        public SurfaceFormat Format { get { return SurfaceFormat.Color; } }
        public int LevelCount { get { return 1; } }
        protected override void Dispose(bool disposing)
        {
            if (handle != IntPtr.Zero) { Native.DestroyTexture(handle); handle = IntPtr.Zero; }
        }
    }

    public class Texture2D : Texture
    {
        private readonly int width, height;

        internal Texture2D(IntPtr handle, int width, int height)
        {
            this.handle = handle;
            this.width = width;
            this.height = height;
        }

        public int Width { get { return width; } }
        public int Height { get { return height; } }
        public Rectangle Bounds { get { return new Rectangle(0, 0, width, height); } }
    }

    public class RenderTarget2D : Texture2D
    {
        public RenderTarget2D(GraphicsDevice graphicsDevice, int width, int height)
            : base(CreateTarget(width, height), width, height) { }

        static IntPtr CreateTarget(int width, int height)
        {
            int err;
            IntPtr h = Native.CreateRenderTarget(width, height, out err);
            if (h == IntPtr.Zero) throw new OutOfMemoryException("RenderTarget2D " + width.ToString() + "x" + height.ToString() + " failed (" + err.ToString() + ")");
            return h;
        }

        public RenderTargetUsage RenderTargetUsage { get { return RenderTargetUsage.DiscardContents; } }
    }

    public class BlendState : GraphicsResource
    {
        public static readonly BlendState Additive = Make(Blend.SourceAlpha, Blend.One, "BlendState.Additive");
        public static readonly BlendState AlphaBlend = Make(Blend.One, Blend.InverseSourceAlpha, "BlendState.AlphaBlend");
        public static readonly BlendState NonPremultiplied = Make(Blend.SourceAlpha, Blend.InverseSourceAlpha, "BlendState.NonPremultiplied");
        public static readonly BlendState Opaque = Make(Blend.One, Blend.Zero, "BlendState.Opaque");

        static BlendState Make(Blend src, Blend dst, string name)
        {
            BlendState b = new BlendState();
            b.ColorSourceBlend = src; b.AlphaSourceBlend = src;
            b.ColorDestinationBlend = dst; b.AlphaDestinationBlend = dst;
            b.Name = name;
            return b;
        }

        public BlendState()
        {
            ColorSourceBlend = Blend.One; ColorDestinationBlend = Blend.Zero; ColorBlendFunction = BlendFunction.Add;
            AlphaSourceBlend = Blend.One; AlphaDestinationBlend = Blend.Zero; AlphaBlendFunction = BlendFunction.Add;
            ColorWriteChannels = ColorWriteChannels.All;
            BlendFactor = Color.White;
            MultiSampleMask = -1;
        }

        public BlendFunction AlphaBlendFunction { get; set; }
        public Blend AlphaDestinationBlend { get; set; }
        public Blend AlphaSourceBlend { get; set; }
        public BlendFunction ColorBlendFunction { get; set; }
        public Blend ColorDestinationBlend { get; set; }
        public Blend ColorSourceBlend { get; set; }
        public ColorWriteChannels ColorWriteChannels { get; set; }
        public Color BlendFactor { get; set; }
        public int MultiSampleMask { get; set; }

        internal void Apply()
        {
            Native.SetBlendState((int)ColorSourceBlend, (int)ColorDestinationBlend, (int)ColorBlendFunction,
                (int)AlphaSourceBlend, (int)AlphaDestinationBlend, (int)AlphaBlendFunction,
                BlendFactor.PackedValue, (uint)ColorWriteChannels);
        }
    }

    public class SamplerState : GraphicsResource
    {
        public static readonly SamplerState AnisotropicClamp = Make(TextureFilter.Anisotropic, TextureAddressMode.Clamp, "SamplerState.AnisotropicClamp");
        public static readonly SamplerState AnisotropicWrap = Make(TextureFilter.Anisotropic, TextureAddressMode.Wrap, "SamplerState.AnisotropicWrap");
        public static readonly SamplerState LinearClamp = Make(TextureFilter.Linear, TextureAddressMode.Clamp, "SamplerState.LinearClamp");
        public static readonly SamplerState LinearWrap = Make(TextureFilter.Linear, TextureAddressMode.Wrap, "SamplerState.LinearWrap");
        public static readonly SamplerState PointClamp = Make(TextureFilter.Point, TextureAddressMode.Clamp, "SamplerState.PointClamp");
        public static readonly SamplerState PointWrap = Make(TextureFilter.Point, TextureAddressMode.Wrap, "SamplerState.PointWrap");

        static SamplerState Make(TextureFilter f, TextureAddressMode a, string name)
        {
            SamplerState s = new SamplerState();
            s.Filter = f; s.AddressU = a; s.AddressV = a; s.AddressW = a; s.Name = name;
            return s;
        }

        public SamplerState()
        {
            Filter = TextureFilter.Linear;
            AddressU = AddressV = AddressW = TextureAddressMode.Wrap;
            MaxAnisotropy = 4;
        }

        public TextureFilter Filter { get; set; }
        public TextureAddressMode AddressU { get; set; }
        public TextureAddressMode AddressV { get; set; }
        public TextureAddressMode AddressW { get; set; }
        public int MaxAnisotropy { get; set; }
        public int MaxMipLevel { get; set; }
        public float MipMapLevelOfDetailBias { get; set; }

        internal void Apply(int unit)
        {
            Native.SetSamplerState((uint)unit, (int)Filter, (int)AddressU, (int)AddressV, (int)AddressW, MaxAnisotropy, MipMapLevelOfDetailBias, MaxMipLevel);
        }
    }

    public class DepthStencilState : GraphicsResource
    {
        public static readonly DepthStencilState Default = new DepthStencilState(true, true);
        public static readonly DepthStencilState DepthRead = new DepthStencilState(true, false);
        public static readonly DepthStencilState None = new DepthStencilState(false, false);
        public DepthStencilState() : this(true, true) { }
        DepthStencilState(bool enable, bool write) { DepthBufferEnable = enable; DepthBufferWriteEnable = write; DepthBufferFunction = CompareFunction.LessEqual; }
        public bool DepthBufferEnable { get; set; }
        public bool DepthBufferWriteEnable { get; set; }
        public CompareFunction DepthBufferFunction { get; set; }
    }

    public class RasterizerState : GraphicsResource
    {
        public static readonly RasterizerState CullClockwise = new RasterizerState(CullMode.CullClockwiseFace);
        public static readonly RasterizerState CullCounterClockwise = new RasterizerState(CullMode.CullCounterClockwiseFace);
        public static readonly RasterizerState CullNone = new RasterizerState(CullMode.None);
        public RasterizerState() : this(CullMode.CullCounterClockwiseFace) { }
        RasterizerState(CullMode c) { CullMode = c; FillMode = FillMode.Solid; }
        public CullMode CullMode { get; set; }
        public FillMode FillMode { get; set; }
        public bool ScissorTestEnable { get; set; }
    }

    public struct Viewport
    {
        private int x, y, width, height;
        private float minDepth, maxDepth;

        public Viewport(int x, int y, int width, int height)
        {
            this.x = x; this.y = y; this.width = width; this.height = height; minDepth = 0f; maxDepth = 1f;
        }
        public Viewport(Rectangle bounds) : this(bounds.X, bounds.Y, bounds.Width, bounds.Height) { }

        public int X { get { return x; } set { x = value; } }
        public int Y { get { return y; } set { y = value; } }
        public int Width { get { return width; } set { width = value; } }
        public int Height { get { return height; } set { height = value; } }
        public float MinDepth { get { return minDepth; } set { minDepth = value; } }
        public float MaxDepth { get { return maxDepth; } set { maxDepth = value; } }
        public Rectangle Bounds { get { return new Rectangle(x, y, width, height); } set { x = value.X; y = value.Y; width = value.Width; height = value.Height; } }
        public Rectangle TitleSafeArea { get { return new Rectangle(x, y, width, height); } }

        public float AspectRatio
        {
            get
            {
                if (height != 0 && width != 0) return (float)width / (float)height;
                return 0f;
            }
        }

        public Vector3 Project(Vector3 source, Matrix projection, Matrix view, Matrix world)
        {
            Matrix matrix = Matrix.Multiply(Matrix.Multiply(world, view), projection);
            Vector3 vector = Vector3.Transform(source, matrix);
            float a = source.X * matrix.M14 + source.Y * matrix.M24 + source.Z * matrix.M34 + matrix.M44;
            if (!WithinEpsilon(a, 1f)) vector /= a;
            vector.X = (vector.X + 1f) * 0.5f * (float)width + (float)x;
            vector.Y = (0f - vector.Y + 1f) * 0.5f * (float)height + (float)y;
            vector.Z = vector.Z * (maxDepth - minDepth) + minDepth;
            return vector;
        }

        static bool WithinEpsilon(float a, float b)
        {
            float num = a - b;
            return -1.401298E-45f <= num && num <= 1.401298E-45f;
        }
    }

    public sealed class TextureCollection
    {
        private readonly Texture[] textures = new Texture[16];
        internal TextureCollection() { }
        public Texture this[int index]
        {
            get { return textures[index]; }
            set
            {
                textures[index] = value;
                Native.SetTexture((uint)index, value != null ? value.handle : IntPtr.Zero);
            }
        }
    }

    public sealed class SamplerStateCollection
    {
        private readonly SamplerState[] states = new SamplerState[16];
        internal SamplerStateCollection() { }
        public SamplerState this[int index]
        {
            get { return states[index]; }
            set { states[index] = value; if (value != null) value.Apply(index); }
        }
    }

    public class GraphicsDevice : IDisposable
    {
        internal static GraphicsDevice Instance;
        private readonly TextureCollection textures = new TextureCollection();
        private readonly SamplerStateCollection samplers = new SamplerStateCollection();
        private readonly int bbWidth, bbHeight;
        private RenderTarget2D currentTarget;
        private BlendState blendState;

        internal GraphicsDevice(int backBufferWidth, int backBufferHeight)
        {
            bbWidth = backBufferWidth;
            bbHeight = backBufferHeight;
            Instance = this;
            BlendState = BlendState.Opaque;
            for (int i = 0; i < 4; i++) samplers[i] = SamplerState.LinearWrap;
        }

        public TextureCollection Textures { get { return textures; } }
        public SamplerStateCollection SamplerStates { get { return samplers; } }
        public BlendState BlendState
        {
            get { return blendState; }
            set { blendState = value; if (value != null) value.Apply(); }
        }
        public DepthStencilState DepthStencilState { get; set; }
        public RasterizerState RasterizerState { get; set; }
        public bool IsDisposed { get { return false; } }

        public Viewport Viewport
        {
            get
            {
                int x, y, w, h;
                Native.GetViewport(out x, out y, out w, out h);
                return new Viewport(x, y, w, h);
            }
            set { Native.SetViewport(value.X, value.Y, value.Width, value.Height, value.MinDepth, value.MaxDepth); }
        }

        public void Clear(Color color) { Native.Clear(1u, color.PackedValue, 1f, 0); }
        public void Clear(ClearOptions options, Color color, float depth, int stencil) { Native.Clear((uint)options, color.PackedValue, depth, stencil); }

        public void SetRenderTarget(RenderTarget2D renderTarget)
        {
            currentTarget = renderTarget;
            Native.SetRenderTarget(renderTarget != null ? renderTarget.handle : IntPtr.Zero);
        }

        internal void Present() { Native.Present(); }
        public void Dispose() { }
    }

    // ------------------------------------------------------------------------------ effects

    public sealed class EffectParameter
    {
        private readonly Effect effect;
        private readonly string name;
        private readonly List<int> consts;      // looked up once: the game sets 75 parameters a frame
        private int index = -2;
        private float value;

        internal EffectParameter(Effect effect, string name) { this.effect = effect; this.name = name; consts = effect.ConstantsOf(name, 0); }
        public string Name { get { return name; } }

        public void SetValue(float value)
        {
            this.value = value;
            IntPtr p = effect.program;
            if (p == IntPtr.Zero) return;
            if (consts != null)
            {
                // a scalar lives in .x of its Xenos float4 register
                for (int i = 0; i < consts.Count; i++) Native.ProgramSetVector(p, consts[i], value, 0f, 0f, 0f);
                return;
            }
            if (index == -2) index = Native.ProgramFindParam(p, name);
            if (index >= 0) Native.ProgramSetFloat(p, index, value);
        }
        public float GetValueSingle() { return value; }
    }

    public sealed class EffectParameterCollection
    {
        private readonly Effect effect;
        private readonly Dictionary<string, EffectParameter> parameters = new Dictionary<string, EffectParameter>();
        internal EffectParameterCollection(Effect effect) { this.effect = effect; }
        public int Count { get { return parameters.Count; } }
        public EffectParameter this[string name]
        {
            get
            {
                EffectParameter p;
                if (!parameters.TryGetValue(name, out p))
                {
                    p = new EffectParameter(effect, name);
                    parameters.Add(name, p);
                }
                return p;
            }
        }
    }

    public sealed class EffectPass
    {
        private readonly Effect effect;
        internal EffectPass(Effect effect) { this.effect = effect; }
        public string Name { get { return "P0"; } }
        public void Apply() { Native.SetProgram(effect.program); }
    }

    public sealed class EffectPassCollection
    {
        private readonly EffectPass pass;
        internal EffectPassCollection(EffectPass pass) { this.pass = pass; }
        public int Count { get { return 1; } }
        public EffectPass this[int index] { get { return pass; } }
        public EffectPass this[string name] { get { return pass; } }
    }

    public sealed class EffectTechnique
    {
        private readonly EffectPassCollection passes;
        internal EffectTechnique(Effect effect) { passes = new EffectPassCollection(new EffectPass(effect)); }
        public EffectPassCollection Passes { get { return passes; } }
    }

    /// <summary>A translated pixel shader. Without a translated program for the current
    /// backend (program == 0) sprites drawn with the effect use the default sprite shader.</summary>
    public class Effect : GraphicsResource
    {
        internal IntPtr program;
        private readonly EffectParameterCollection parameters;
        private readonly EffectTechnique technique;

        // parameter name + element -> native constant handles of the translated program
        private readonly Dictionary<string, List<int>> constants = new Dictionary<string, List<int>>();

        internal Effect(IntPtr program, string name)
        {
            this.program = program;
            Name = name;
            parameters = new EffectParameterCollection(this);
            technique = new EffectTechnique(this);
        }

        internal List<int> ConstantsOf(string parameter, int element)
        {
            List<int> l;
            return constants.TryGetValue(parameter + "#" + element.ToString(), out l) ? l : null;
        }

        /// <summary>Reads a tools/build_effects.py ".params" description: "map &lt;param&gt; &lt;element&gt;
        /// &lt;constant&gt;" lines bind effect parameters to program constants, "default &lt;constant&gt; x y z w"
        /// lines give the effect file's initial values.</summary>
        internal void ApplyParameterMap(string text)
        {
            if (program == IntPtr.Zero) return;
            string[] lines = text.Split(new char[] { '\n' });
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] t = line.Split(new char[] { ' ' });
                if (t[0] == "map" && t.Length >= 4)
                {
                    int handle = Native.ProgramFindParam(program, t[3]);
                    if (handle < 0) continue;
                    string key = t[1] + "#" + t[2];
                    List<int> l;
                    if (!constants.TryGetValue(key, out l)) { l = new List<int>(); constants.Add(key, l); }
                    l.Add(handle);
                }
                else if (t[0] == "default" && t.Length >= 6)
                {
                    int handle = Native.ProgramFindParam(program, t[1]);
                    if (handle < 0) continue;
                    Native.ProgramSetVector(program, handle, float.Parse(t[2]), float.Parse(t[3]), float.Parse(t[4]), float.Parse(t[5]));
                }
            }
        }

        public EffectParameterCollection Parameters { get { return parameters; } }
        public EffectTechnique CurrentTechnique { get { return technique; } set { } }
    }

    // ------------------------------------------------------------------------------ sprites

    public class SpriteBatch : GraphicsResource
    {
        private static SpriteBatch open;      // between Begin and End
        private readonly GraphicsDevice device;
        private bool inBegin;
        private Effect effect;
        private readonly float[] matrix = new float[16];

        public SpriteBatch(GraphicsDevice graphicsDevice)
        {
            if (graphicsDevice == null) throw new ArgumentNullException("graphicsDevice", "The GraphicsDevice must not be null when creating new resources.");
            device = graphicsDevice;
        }

        public void Begin() { Begin(SpriteSortMode.Deferred, null, null, null, null, null, Matrix.Identity); }
        public void Begin(SpriteSortMode sortMode, BlendState blendState) { Begin(sortMode, blendState, null, null, null, null, Matrix.Identity); }
        public void Begin(SpriteSortMode sortMode, BlendState blendState, SamplerState samplerState, DepthStencilState depthStencilState, RasterizerState rasterizerState)
        { Begin(sortMode, blendState, samplerState, depthStencilState, rasterizerState, null, Matrix.Identity); }
        public void Begin(SpriteSortMode sortMode, BlendState blendState, SamplerState samplerState, DepthStencilState depthStencilState, RasterizerState rasterizerState, Effect effect)
        { Begin(sortMode, blendState, samplerState, depthStencilState, rasterizerState, effect, Matrix.Identity); }

        public void Begin(SpriteSortMode sortMode, BlendState blendState, SamplerState samplerState, DepthStencilState depthStencilState, RasterizerState rasterizerState, Effect effect, Matrix transformMatrix)
        {
            if (inBegin) throw new InvalidOperationException("Begin cannot be called again until End has been successfully called.");
            inBegin = true;
            open = this;
            this.effect = effect;
            device.BlendState = blendState ?? BlendState.AlphaBlend;
            device.SamplerStates[0] = samplerState ?? SamplerState.LinearClamp;
            Native.SetProgram(effect != null ? effect.program : IntPtr.Zero);
            if (transformMatrix == Matrix.Identity) Native.SpriteBegin(null);
            else
            {
                matrix[0] = transformMatrix.M11; matrix[1] = transformMatrix.M12; matrix[2] = transformMatrix.M13; matrix[3] = transformMatrix.M14;
                matrix[4] = transformMatrix.M21; matrix[5] = transformMatrix.M22; matrix[6] = transformMatrix.M23; matrix[7] = transformMatrix.M24;
                matrix[8] = transformMatrix.M31; matrix[9] = transformMatrix.M32; matrix[10] = transformMatrix.M33; matrix[11] = transformMatrix.M34;
                matrix[12] = transformMatrix.M41; matrix[13] = transformMatrix.M42; matrix[14] = transformMatrix.M43; matrix[15] = transformMatrix.M44;
                Native.SpriteBegin(matrix);
            }
        }

        public void End()
        {
            if (!inBegin) throw new InvalidOperationException("Begin must be called before calling End.");
            Native.SpriteEnd();
            if (effect != null) Native.SetProgram(IntPtr.Zero);
            effect = null;
            inBegin = false;
            open = null;
        }

        /// <summary>After an exception in the game's Draw: the next frame must be able to call Begin.</summary>
        internal static void EndOpen() { if (open != null) open.End(); }

        private void InternalDraw(Texture2D texture, float dx, float dy, float dw, float dh, bool scaleDestination,
            Rectangle? sourceRectangle, Color color, float rotation, float originX, float originY, SpriteEffects effects)
        {
            if (texture == null) throw new ArgumentNullException("texture");
            if (!inBegin) throw new InvalidOperationException("Begin must be called successfully before a Draw can be called.");
            float sx, sy, sw, sh;
            if (sourceRectangle.HasValue)
            {
                Rectangle r = sourceRectangle.GetValueOrDefault();
                sx = r.X; sy = r.Y; sw = r.Width; sh = r.Height;
            }
            else
            {
                sx = 0f; sy = 0f; sw = texture.Width; sh = texture.Height;
            }
            if (scaleDestination) { dw *= sw; dh *= sh; }
            if (texture.handle == IntPtr.Zero) return;
            Native.SpriteDraw(texture.handle, dx, dy, dw, dh, sx, sy, sw, sh, color.PackedValue, rotation, originX, originY, (int)effects);
        }

        public void Draw(Texture2D texture, Vector2 position, Color color)
        { InternalDraw(texture, position.X, position.Y, 1f, 1f, true, null, color, 0f, 0f, 0f, SpriteEffects.None); }
        public void Draw(Texture2D texture, Vector2 position, Rectangle? sourceRectangle, Color color)
        { InternalDraw(texture, position.X, position.Y, 1f, 1f, true, sourceRectangle, color, 0f, 0f, 0f, SpriteEffects.None); }
        public void Draw(Texture2D texture, Vector2 position, Rectangle? sourceRectangle, Color color, float rotation, Vector2 origin, float scale, SpriteEffects effects, float layerDepth)
        { InternalDraw(texture, position.X, position.Y, scale, scale, true, sourceRectangle, color, rotation, origin.X, origin.Y, effects); }
        public void Draw(Texture2D texture, Vector2 position, Rectangle? sourceRectangle, Color color, float rotation, Vector2 origin, Vector2 scale, SpriteEffects effects, float layerDepth)
        { InternalDraw(texture, position.X, position.Y, scale.X, scale.Y, true, sourceRectangle, color, rotation, origin.X, origin.Y, effects); }
        public void Draw(Texture2D texture, Rectangle destinationRectangle, Color color)
        { InternalDraw(texture, destinationRectangle.X, destinationRectangle.Y, destinationRectangle.Width, destinationRectangle.Height, false, null, color, 0f, 0f, 0f, SpriteEffects.None); }
        public void Draw(Texture2D texture, Rectangle destinationRectangle, Rectangle? sourceRectangle, Color color)
        { InternalDraw(texture, destinationRectangle.X, destinationRectangle.Y, destinationRectangle.Width, destinationRectangle.Height, false, sourceRectangle, color, 0f, 0f, 0f, SpriteEffects.None); }
        public void Draw(Texture2D texture, Rectangle destinationRectangle, Rectangle? sourceRectangle, Color color, float rotation, Vector2 origin, SpriteEffects effects, float layerDepth)
        { InternalDraw(texture, destinationRectangle.X, destinationRectangle.Y, destinationRectangle.Width, destinationRectangle.Height, false, sourceRectangle, color, rotation, origin.X, origin.Y, effects); }

        public void DrawString(SpriteFont spriteFont, string text, Vector2 position, Color color)
        { DrawString(spriteFont, text, position, color, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f); }
        public void DrawString(SpriteFont spriteFont, string text, Vector2 position, Color color, float rotation, Vector2 origin, float scale, SpriteEffects effects, float layerDepth)
        { DrawString(spriteFont, text, position, color, rotation, origin, new Vector2(scale, scale), effects, layerDepth); }
        public void DrawString(SpriteFont spriteFont, string text, Vector2 position, Color color, float rotation, Vector2 origin, Vector2 scale, SpriteEffects effects, float layerDepth)
        {
            if (spriteFont == null) throw new ArgumentNullException("spriteFont");
            if (text == null) throw new ArgumentNullException("text");
            spriteFont.InternalDraw(new SpriteFont.Chars(text), this, position, color, rotation, origin, scale, effects, layerDepth);
        }
        public void DrawString(SpriteFont spriteFont, StringBuilder text, Vector2 position, Color color)
        { DrawString(spriteFont, text, position, color, 0f, Vector2.Zero, Vector2.One, SpriteEffects.None, 0f); }
        public void DrawString(SpriteFont spriteFont, StringBuilder text, Vector2 position, Color color, float rotation, Vector2 origin, float scale, SpriteEffects effects, float layerDepth)
        { DrawString(spriteFont, text, position, color, rotation, origin, new Vector2(scale, scale), effects, layerDepth); }
        public void DrawString(SpriteFont spriteFont, StringBuilder text, Vector2 position, Color color, float rotation, Vector2 origin, Vector2 scale, SpriteEffects effects, float layerDepth)
        {
            if (spriteFont == null) throw new ArgumentNullException("spriteFont");
            if (text == null) throw new ArgumentNullException("text");
            spriteFont.InternalDraw(new SpriteFont.Chars(text), this, position, color, rotation, origin, scale, effects, layerDepth);
        }
    }

    public sealed class SpriteFont
    {
        /// <summary>A string or a StringBuilder, read character by character (XNA's StringProxy).</summary>
        internal struct Chars
        {
            private readonly string s;
            private readonly StringBuilder sb;
            public Chars(string s) { this.s = s; sb = null; }
            public Chars(StringBuilder sb) { s = null; this.sb = sb; }
            public int Length { get { return s != null ? s.Length : sb.Length; } }
            public char this[int i] { get { return s != null ? s[i] : sb[i]; } }
        }

        private readonly Texture2D texture;
        private readonly List<Rectangle> glyphData;
        private readonly List<Rectangle> croppingData;
        private readonly List<char> characterMap;
        private readonly List<Vector3> kerning;
        private int lineSpacing;
        private float spacing;
        private char? defaultCharacter;

        internal SpriteFont(Texture2D texture, List<Rectangle> glyphs, List<Rectangle> cropping, List<char> characters,
                            int lineSpacing, float spacing, List<Vector3> kerning, char? defaultCharacter)
        {
            this.texture = texture;
            glyphData = glyphs;
            croppingData = cropping;
            characterMap = characters;
            this.lineSpacing = lineSpacing;
            this.spacing = spacing;
            this.kerning = kerning;
            this.defaultCharacter = defaultCharacter;
        }

        public int LineSpacing { get { return lineSpacing; } set { lineSpacing = value; } }
        public float Spacing { get { return spacing; } set { spacing = value; } }
        public char? DefaultCharacter { get { return defaultCharacter; } set { defaultCharacter = value; } }

        public Vector2 MeasureString(string text)
        {
            if (text == null) throw new ArgumentNullException("text");
            return InternalMeasure(new Chars(text));
        }
        public Vector2 MeasureString(StringBuilder text)
        {
            if (text == null) throw new ArgumentNullException("text");
            return InternalMeasure(new Chars(text));
        }

        private int GetIndexForCharacter(char character)
        {
            int lo = 0, hi = characterMap.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                char c = characterMap[mid];
                if (c == character) return mid;
                if (c < character) lo = mid + 1; else hi = mid - 1;
            }
            if (defaultCharacter.HasValue && defaultCharacter.GetValueOrDefault() != character)
                return GetIndexForCharacter(defaultCharacter.GetValueOrDefault());
            throw new ArgumentException("The character '" + character.ToString() + "' (0x" + ((int)character).ToString("x4") + ") is not available in this SpriteFont.", "character");
        }

        internal Vector2 InternalMeasure(Chars text)
        {
            if (text.Length == 0) return Vector2.Zero;
            Vector2 zero = Vector2.Zero;
            zero.Y = lineSpacing;
            float num = 0f;
            int num2 = 0;
            float z = 0f;
            bool flag = true;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r') continue;
                if (c == '\n')
                {
                    zero.X += Math.Max(z, 0f);
                    z = 0f;
                    num = Math.Max(zero.X, num);
                    zero = Vector2.Zero;
                    zero.Y = lineSpacing;
                    flag = true;
                    num2++;
                    continue;
                }
                int idx = GetIndexForCharacter(c);
                Vector3 k = kerning[idx];
                if (flag) k.X = Math.Max(k.X, 0f);
                else zero.X += spacing + z;
                zero.X += k.X + k.Y;
                z = k.Z;
                Rectangle crop = croppingData[idx];
                zero.Y = Math.Max(zero.Y, (float)crop.Height);
                flag = false;
            }
            zero.X += Math.Max(z, 0f);
            zero.Y += (float)(num2 * lineSpacing);
            zero.X = Math.Max(zero.X, num);
            return zero;
        }

        internal void InternalDraw(Chars text, SpriteBatch spriteBatch, Vector2 textblockPosition, Color color, float rotation,
                                   Vector2 origin, Vector2 scale, SpriteEffects spriteEffects, float depth)
        {
            Matrix matrix = Matrix.Multiply(Matrix.CreateTranslation(0f - origin.X * scale.X, 0f - origin.Y * scale.Y, 0f), Matrix.CreateRotationZ(rotation));
            bool flipH = (spriteEffects & SpriteEffects.FlipHorizontally) != 0;
            bool flipV = (spriteEffects & SpriteEffects.FlipVertically) != 0;
            int dir = 1;
            float x = 0f, y = 0f;
            bool first = true;
            if (flipH) { x = InternalMeasure(text).X * scale.X; dir = -1; }
            if (flipV) y = (InternalMeasure(text).Y - (float)lineSpacing) * scale.Y;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r') continue;
                if (c == '\n')
                {
                    first = true;
                    x = flipH ? InternalMeasure(text).X * scale.X : 0f;
                    if (flipV) y -= (float)lineSpacing * scale.Y; else y += (float)lineSpacing * scale.Y;
                    continue;
                }
                int idx = GetIndexForCharacter(c);
                Vector3 k = kerning[idx];
                if (first) k.X = Math.Max(k.X, 0f);
                else x += spacing * scale.X * (float)dir;
                x += k.X * scale.X * (float)dir;
                Rectangle glyph = glyphData[idx];
                Rectangle crop = croppingData[idx];
                if (flipV) crop.Y = lineSpacing - glyph.Height - crop.Y;
                if (flipH) crop.X -= crop.Width;
                Vector2 pos;
                pos.X = x + (float)crop.X * scale.X;
                pos.Y = y + (float)crop.Y * scale.Y;
                pos = Vector2.Transform(pos, matrix);
                pos += textblockPosition;
                spriteBatch.Draw(texture, pos, glyph, color, rotation, Vector2.Zero, scale, spriteEffects, depth);
                first = false;
                x += (k.Y + k.Z) * scale.X * (float)dir;
            }
        }
    }
}
