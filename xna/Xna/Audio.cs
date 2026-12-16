// Microsoft.Xna.Framework.Audio (XACT) on the cmaudio runtime (xna/native/audio, docs/AUDIO.md).
//
// The objects are thin handles: the engine, banks, categories, cue selection (variations),
// instance limits, fades, RPC curves and the mixer live in C. A Cue holds the sound bank and
// the cue index until Play; Play returns an instance id whose state the runtime reports (an id
// whose instance has ended reads as stopped). Without converted banks (content/audio_banks.py)
// the engine handle is 0 and every played cue is stopped at once.
using System;
using Cil2C.Runtime;

namespace Microsoft.Xna.Framework.Audio
{
    public enum AudioStopOptions { AsAuthored = 0, Immediate = 1 }

    internal static class AudioNative
    {
        internal const int Playing = 1, Paused = 2, Stopping = 4, Stopped = 8;
        internal const int OpPause = 0, OpResume = 1, OpStop = 2, OpStopAsAuthored = 3;

        [RuntimeImport("cmaudio_engine_create")] internal static extern IntPtr EngineCreate(string settingsFile);
        [RuntimeImport("cmaudio_engine_update")] internal static extern void EngineUpdate(IntPtr engine);
        [RuntimeImport("cmaudio_category_find")] internal static extern int CategoryFind(IntPtr engine, string name);
        [RuntimeImport("cmaudio_category_set_volume")] internal static extern void CategorySetVolume(IntPtr engine, int category, float volume);
        [RuntimeImport("cmaudio_category_control")] internal static extern void CategoryControl(IntPtr engine, int category, int op);
        [RuntimeImport("cmaudio_global_set")] internal static extern void GlobalSet(IntPtr engine, string name, float value);
        [RuntimeImport("cmaudio_global_get")] internal static extern float GlobalGet(IntPtr engine, string name);
        [RuntimeImport("cmaudio_wavebank_create")] internal static extern IntPtr WaveBankCreate(IntPtr engine, string path, int streaming);
        [RuntimeImport("cmaudio_soundbank_create")] internal static extern IntPtr SoundBankCreate(IntPtr engine, string path);
        [RuntimeImport("cmaudio_cue_find")] internal static extern int CueFind(IntPtr soundBank, string name);
        [RuntimeImport("cmaudio_cue_play")] internal static extern int CuePlay(IntPtr soundBank, int cue);
        [RuntimeImport("cmaudio_cue_play_name")] internal static extern void CuePlayName(IntPtr soundBank, string name);
        [RuntimeImport("cmaudio_cue_state")] internal static extern int CueState(int id);
        [RuntimeImport("cmaudio_cue_control")] internal static extern void CueControl(int id, int op);
    }

    public struct AudioCategory : IEquatable<AudioCategory>
    {
        private readonly string name;
        private readonly AudioEngine engine;
        private readonly int index;     // -1: not in the project

        internal AudioCategory(AudioEngine engine, string name, int index)
        {
            this.engine = engine;
            this.name = name;
            this.index = index;
        }

        public string Name { get { return name; } }
        public void SetVolume(float volume)
        {
            if (engine != null && index >= 0) AudioNative.CategorySetVolume(engine.handle, index, volume);
        }
        public void Pause() { Control(AudioNative.OpPause); }
        public void Resume() { Control(AudioNative.OpResume); }
        public void Stop(AudioStopOptions options)
        {
            Control(options == AudioStopOptions.Immediate ? AudioNative.OpStop : AudioNative.OpStopAsAuthored);
        }
        private void Control(int op)
        {
            if (engine != null && index >= 0) AudioNative.CategoryControl(engine.handle, index, op);
        }
        public bool Equals(AudioCategory other) { return string.Equals(name, other.name); }
        public override bool Equals(object obj) { return obj is AudioCategory && Equals((AudioCategory)obj); }
        public override int GetHashCode() { return name == null ? 0 : name.GetHashCode(); }
    }

    public class AudioEngine : IDisposable
    {
        internal IntPtr handle;
        private bool disposed;

        public AudioEngine(string settingsFile)
        {
            if (settingsFile == null) throw new ArgumentNullException("settingsFile");
            handle = AudioNative.EngineCreate(settingsFile);
        }
        public AudioEngine(string settingsFile, TimeSpan lookAheadTime, string rendererId) : this(settingsFile) { }

        public AudioCategory GetCategory(string name)
        {
            if (name == null) throw new ArgumentNullException("name");
            return new AudioCategory(this, name, AudioNative.CategoryFind(handle, name));
        }
        public float GetGlobalVariable(string name) { return AudioNative.GlobalGet(handle, name); }
        public void SetGlobalVariable(string name, float value) { AudioNative.GlobalSet(handle, name, value); }
        public void Update() { AudioNative.EngineUpdate(handle); }
        public bool IsDisposed { get { return disposed; } }
        public void Dispose() { disposed = true; }
    }

    public class WaveBank : IDisposable
    {
        internal IntPtr handle;
        private bool disposed;

        public WaveBank(AudioEngine audioEngine, string nonStreamingWaveBankFilename)
        {
            if (audioEngine == null) throw new ArgumentNullException("audioEngine");
            handle = AudioNative.WaveBankCreate(audioEngine.handle, nonStreamingWaveBankFilename, 0);
        }
        public WaveBank(AudioEngine audioEngine, string streamingWaveBankFilename, int offset, short packetsize)
        {
            if (audioEngine == null) throw new ArgumentNullException("audioEngine");
            handle = AudioNative.WaveBankCreate(audioEngine.handle, streamingWaveBankFilename, 1);
        }
        public bool IsPrepared { get { return true; } }
        public bool IsInUse { get { return false; } }
        public bool IsDisposed { get { return disposed; } }
        public void Dispose() { disposed = true; }
    }

    public class SoundBank : IDisposable
    {
        internal IntPtr handle;
        private bool disposed;

        public SoundBank(AudioEngine audioEngine, string filename)
        {
            if (audioEngine == null) throw new ArgumentNullException("audioEngine");
            handle = AudioNative.SoundBankCreate(audioEngine.handle, filename);
        }
        public Cue GetCue(string name)
        {
            if (name == null) throw new ArgumentNullException("name");
            return new Cue(this, name, AudioNative.CueFind(handle, name));
        }
        public void PlayCue(string name)
        {
            if (name == null) throw new ArgumentNullException("name");
            AudioNative.CuePlayName(handle, name);
        }
        public bool IsInUse { get { return false; } }
        public bool IsDisposed { get { return disposed; } }
        public void Dispose() { disposed = true; }
    }

    public sealed class Cue : IDisposable
    {
        private readonly SoundBank bank;
        private readonly string name;
        private readonly int index;     // cue index in the bank, -1: unknown name
        private bool played;            // Play or Stop was called
        private int id;                 // runtime instance, 0: none
        private bool disposed;

        internal Cue(SoundBank bank, string name, int index)
        {
            this.bank = bank;
            this.name = name;
            this.index = index;
        }

        public string Name { get { return name; } }

        private int State()
        {
            if (!played) return 0;
            if (id == 0) return AudioNative.Stopped;
            return AudioNative.CueState(id);
        }

        // XNA throws when Play is called twice; the game catches and ignores that, so a second
        // Play does nothing here.
        public void Play()
        {
            if (played) return;
            played = true;
            if (index >= 0) id = AudioNative.CuePlay(bank.handle, index);
        }
        public void Pause() { if (id != 0) AudioNative.CueControl(id, AudioNative.OpPause); }
        public void Resume() { if (id != 0) AudioNative.CueControl(id, AudioNative.OpResume); }
        public void Stop(AudioStopOptions options)
        {
            played = true;
            if (id != 0)
                AudioNative.CueControl(id, options == AudioStopOptions.Immediate ? AudioNative.OpStop : AudioNative.OpStopAsAuthored);
        }
        public void Apply3D(object listener, object emitter) { }
        public float GetVariable(string name) { return 0f; }
        public void SetVariable(string name, float value) { }

        public bool IsPrepared { get { return !played; } }
        public bool IsPreparing { get { return false; } }
        public bool IsPlaying { get { return (State() & AudioNative.Playing) != 0; } }
        public bool IsPaused { get { return (State() & AudioNative.Paused) != 0; } }
        public bool IsStopped { get { return (State() & AudioNative.Stopped) != 0; } }
        public bool IsStopping { get { return (State() & AudioNative.Stopping) != 0; } }
        public bool IsCreated { get { return true; } }
        public bool IsDisposed { get { return disposed; } }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Stop(AudioStopOptions.Immediate);
        }
    }
}
