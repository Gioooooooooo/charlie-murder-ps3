// Microsoft.Xna.Framework.Game: the application model (Game, GameTime, components, services,
// GraphicsDeviceManager) and TitleLocation. Game.Run drives XNA's fixed-timestep loop:
// Initialize (which ends with LoadContent), then Update at TargetElapsedTime steps and one
// Draw + present per frame.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace Microsoft.Xna.Framework
{
    public interface IGameComponent { void Initialize(); }
    public interface IUpdateable { void Update(GameTime gameTime); }
    public interface IDrawable { void Draw(GameTime gameTime); }

    public class GameComponent : IGameComponent, IUpdateable, IDisposable
    {
        private readonly Game game;
        public GameComponent(Game game) { this.game = game; Enabled = true; }
        public Game Game { get { return game; } }
        public bool Enabled { get; set; }
        public int UpdateOrder { get; set; }
        public virtual void Initialize() { }
        public virtual void Update(GameTime gameTime) { }
        public void Dispose() { }
    }

    public sealed class GameComponentCollection : Collection<IGameComponent>
    {
    }

    public class GameServiceContainer : IServiceProvider
    {
        public object GetService(Type serviceType) { return null; }
    }

    public class GameTime
    {
        private TimeSpan elapsed, total;
        private bool runningSlowly;
        public GameTime() { }
        public GameTime(TimeSpan totalGameTime, TimeSpan elapsedGameTime) { total = totalGameTime; elapsed = elapsedGameTime; }
        public GameTime(TimeSpan totalGameTime, TimeSpan elapsedGameTime, bool isRunningSlowly) { total = totalGameTime; elapsed = elapsedGameTime; runningSlowly = isRunningSlowly; }
        public TimeSpan ElapsedGameTime { get { return elapsed; } }
        public TimeSpan TotalGameTime { get { return total; } }
        public bool IsRunningSlowly { get { return runningSlowly; } }
        internal void Set(TimeSpan totalGameTime, TimeSpan elapsedGameTime, bool slow) { total = totalGameTime; elapsed = elapsedGameTime; runningSlowly = slow; }
    }

    /// <summary>Read through reflection by the game (CharlieText): the folder of the title's files.</summary>
    public static class TitleLocation
    {
        public static string Path { get { return Native.TitlePath(); } }
    }

    public class Game : IDisposable
    {
        private readonly GameServiceContainer services = new GameServiceContainer();
        private readonly GameComponentCollection components = new GameComponentCollection();
        private ContentManager content;
        internal GraphicsDeviceManager graphicsDeviceManager;
        private bool exitRequested;
        private TimeSpan targetElapsedTime = new TimeSpan(166667);
        private bool fixedTimeStep = true;
        private int frame;
        private readonly GameTime gameTime = new GameTime();
        private TimeSpan total = TimeSpan.Zero;
        private long last, accumulated;
        private bool lockstep;
        private static Game running;
        private bool hostLoop;
        private long drift;      // of the display from 60 or 120 Hz: ticks per half of an Update's time, on average

        public Game()
        {
            Native.PlatformInit();
            // The game reads TitleLocation.Path through reflection (Assembly.GetType + GetMethod + Invoke).
            Cil2C.Runtime.ReflectionTable.Register("Microsoft.Xna.Framework.TitleLocation", "get_Path", InvokeTitleLocationPath);
            content = new ContentManager(services);
        }

        static object InvokeTitleLocationPath(object target, object[] args) { return TitleLocation.Path; }

        public GameComponentCollection Components { get { return components; } }
        public ContentManager Content { get { return content; } set { content = value; } }
        public GameServiceContainer Services { get { return services; } }
        public GraphicsDevice GraphicsDevice { get { return graphicsDeviceManager != null ? graphicsDeviceManager.GraphicsDevice : null; } }
        public bool IsActive { get { return true; } }
        public bool IsMouseVisible { get; set; }
        public bool IsFixedTimeStep { get { return fixedTimeStep; } set { fixedTimeStep = value; } }
        public TimeSpan TargetElapsedTime { get { return targetElapsedTime; } set { targetElapsedTime = value; } }

        public void Exit() { exitRequested = true; }

        protected virtual void Initialize()
        {
            for (int i = 0; i < components.Count; i++) components[i].Initialize();
            if (GraphicsDevice != null) LoadContent();
        }
        protected virtual void LoadContent() { }
        protected virtual void UnloadContent() { }
        protected virtual void BeginRun() { }
        protected virtual void EndRun() { }
        protected virtual bool BeginDraw() { return true; }
        protected virtual void EndDraw() { }

        protected virtual void Update(GameTime gameTime)
        {
            for (int i = 0; i < components.Count; i++)
            {
                IUpdateable u = components[i] as IUpdateable;
                if (u != null) u.Update(gameTime);
            }
        }

        protected virtual void Draw(GameTime gameTime)
        {
            for (int i = 0; i < components.Count; i++)
            {
                IDrawable d = components[i] as IDrawable;
                if (d != null) d.Draw(gameTime);
            }
        }

        // Other players can make the game throw (NetworkSession.Recover); any other exception ends it.
        private void UpdateOnce(GameTime gameTime)
        {
            try { Update(gameTime); }
            catch (Exception e) { if (!Microsoft.Xna.Framework.Net.NetworkSession.Recover(e)) throw; }
        }

        private void DrawOnce(GameTime gameTime)
        {
            try
            {
                if (!BeginDraw()) return;
                Draw(gameTime);
                EndDraw();
            }
            catch (Exception e)
            {
                if (!Microsoft.Xna.Framework.Net.NetworkSession.Recover(e)) throw;
                SpriteBatch.EndOpen();
                if (GraphicsDevice != null) GraphicsDevice.SetRenderTarget(null);
            }
        }

        public void Run()
        {
            if (graphicsDeviceManager != null) graphicsDeviceManager.CreateDevice();
            Native.Log("xna: Game.Run: Initialize");
            Initialize();
            Native.Log("xna: Game.Run: entering the game loop");
            BeginRun();

            last = Native.Ticks();
            accumulated = targetElapsedTime.Ticks;   // the first frame updates once
            // Test automation (lockstep=1): one Update of TargetElapsedTime per frame whatever the
            // real time, so a scripted run is the same sequence of game steps on every machine
            // and build (slower than real time when the machine is slow, faster with novsync).
            lockstep = Native.AutomationLockstep();
            Microsoft.Xna.Framework.Net.NetworkSession.FrameWhileWaiting = FrameWhileWaiting;
            running = this;
            hostLoop = Native.HostLoop() != 0;
            if (hostLoop) return;   // a browser calls HostFrame for every picture, after Main has returned
            while (HostFrame()) { }
        }

        /// <summary>One turn of the game loop: Run's own loop, or a host that cannot be blocked
        /// (web/charlie_web.c calls this by its C name). False when the game has ended.</summary>
        private static bool HostFrame()
        {
            Game g = running;
            if (!g.Ending) { g.Tick(Native.HostLoop() == 1); return true; }
            g.Finish();
            return false;
        }

        private void Finish()
        {
            Microsoft.Xna.Framework.Net.NetworkSession.LeaveCurrent();
            Microsoft.Xna.Framework.Net.NetCellLink.Current.Close();
            EndRun();
            UnloadContent();
            Native.Log("xna: Game.Run: exit after " + frame.ToString() + " frames");
        }

        private bool Ending { get { return exitRequested || Native.QuitRequested(); } }

        /// <summary>One frame from inside Update, for a thread that waits for something only the game
        /// loop can bring (threads run inside Thread.Start). False when the game is ending.</summary>
        private bool FrameWhileWaiting()
        {
            while (!Ending)
            {
                bool drawn = Tick(false);
                if (hostLoop) Native.NetWait(drawn ? 0 : 5000);   // SleepMicroseconds does nothing there; the sound needs a turn after every frame
                if (drawn) return !Ending;
            }
            return false;
        }

        /// <summary>The Updates that are due, then a Draw. False when it is too early for an Update.
        /// paced: a display calls, at its own rate.</summary>
        private bool Tick(bool paced)
        {
            long target = targetElapsedTime.Ticks;
            long now = Native.Ticks();
            long delta = now - last;
            if (delta < 0) delta = 0;
            last = now;
            if (paced && !lockstep)
            {
                // Whole halves of a frame time keep one Update for every picture of a 60 Hz display and for
                // every second one at 120 Hz, where the clock's jitter would now and then move it. A display
                // that is more than 1 % off would change the game's speed: there the clock counts.
                long halves = (delta * 2 + target / 2) / target, whole = (halves * target + 1) / 2, off = delta - whole;
                if (halves > 0 && off > -20000 && off < 20000)
                {
                    drift = Math.Max(-1000, Math.Min(1000, drift + (off / halves - drift) / 256));   // limited, so that it soon fits again on another display
                    if (drift > -833 && drift < 833) delta = whole;
                }
            }
            if (lockstep)
            {
                Step(targetElapsedTime, false);
            }
            else if (fixedTimeStep)
            {
                accumulated += delta;
                if (accumulated < target)
                {
                    int waitUs = (int)((target - accumulated) / 10);
                    if (waitUs > 1000) Native.SleepMicroseconds(waitUs - 500);
                    return false;
                }
                // XNA catches up with several Updates, then gives up and reports running slowly.
                int updates = 0;
                bool slow = accumulated > target * 2;
                while (accumulated >= target && updates < 4 && !exitRequested)
                {
                    accumulated -= target;
                    updates++;
                    Step(targetElapsedTime, slow);
                }
                // Drop the backlog. On a display a little stays: from exactly 0 a single late call would cost a picture.
                if (accumulated >= target) accumulated = paced ? target / 16 : 0;
            }
            else
            {
                Step(new TimeSpan(delta), false);
            }
            if (exitRequested) return true;
            DrawOnce(gameTime);
            if (graphicsDeviceManager != null) graphicsDeviceManager.GraphicsDevice.Present();
            Native.FrameEnd(frame);
            frame++;
            return true;
        }

        private void Step(TimeSpan elapsed, bool slow)
        {
            total = total + elapsed;
            gameTime.Set(total, elapsed, slow);
            Microsoft.Xna.Framework.Net.NetCellLink.Current.Update();
            UpdateOnce(gameTime);
        }

        public void Dispose() { }
    }

    public class GraphicsDeviceManager
    {
        private readonly Game game;
        private GraphicsDevice device;
        private int width = 1280, height = 720;
        private bool vsync = true;

        public const int DefaultBackBufferWidth = 800;
        public const int DefaultBackBufferHeight = 480;

        public GraphicsDeviceManager(Game game)
        {
            if (game == null) throw new ArgumentNullException("game");
            this.game = game;
            game.graphicsDeviceManager = this;
        }

        public GraphicsDevice GraphicsDevice { get { return device; } }
        public int PreferredBackBufferWidth { get { return width; } set { width = value; } }
        public int PreferredBackBufferHeight { get { return height; } set { height = value; } }
        public bool SynchronizeWithVerticalRetrace { get { return vsync; } set { vsync = value; } }
        public bool PreferMultiSampling { get; set; }
        public bool IsFullScreen { get; set; }

        internal void CreateDevice()
        {
            if (device != null) return;
            int rc = Native.GfxInit(width, height, vsync ? 1 : 0);
            if (rc != 0) throw new InvalidOperationException("graphics device creation failed (" + rc.ToString() + ")");
            device = new GraphicsDevice(width, height);
        }

        /// <summary>The native back buffer is created once (1280x720, what the game asks for); later
        /// changes only update the managed view of it.</summary>
        public void ApplyChanges()
        {
            if (device == null) CreateDevice();
        }

        public void ToggleFullScreen() { }
    }
}

namespace Microsoft.Xna.Framework.GamerServices
{
    /// <summary>Pumps nothing: there is no Xbox LIVE service behind this port.</summary>
    public class GamerServicesComponent : GameComponent
    {
        public GamerServicesComponent(Game game) : base(game) { }
    }
}
