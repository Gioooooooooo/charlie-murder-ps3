// Microsoft.Xna.Framework.Audio (XACT), silent for now: every object is valid and keeps the
// state a real cue would report, but nothing is mixed. All 655 waves of the game are XMA,
// which needs a decoder first (docs/CONTENT.md). A played cue reports IsPlaying for a short
// while (counted in AudioEngine.Update calls) and then stops, so game code that waits for
// a cue to finish keeps going.
using System;
using System.Collections.Generic;

namespace Microsoft.Xna.Framework.Audio
{
    public enum AudioStopOptions { AsAuthored = 0, Immediate = 1 }

    public struct AudioCategory : IEquatable<AudioCategory>
    {
        private readonly string name;
        internal AudioCategory(string name) { this.name = name; }
        public string Name { get { return name; } }
        public void SetVolume(float volume) { }
        public void Pause() { }
        public void Resume() { }
        public void Stop(AudioStopOptions options) { }
        public bool Equals(AudioCategory other) { return string.Equals(name, other.name); }
        public override bool Equals(object obj) { return obj is AudioCategory && Equals((AudioCategory)obj); }
        public override int GetHashCode() { return name == null ? 0 : name.GetHashCode(); }
    }

    public class AudioEngine : IDisposable
    {
        internal static int updateCount;
        public AudioEngine(string settingsFile) { }
        public AudioEngine(string settingsFile, TimeSpan lookAheadTime, string rendererId) { }
        public AudioCategory GetCategory(string name) { return new AudioCategory(name); }
        public float GetGlobalVariable(string name) { return 0f; }
        public void SetGlobalVariable(string name, float value) { }
        public void Update() { updateCount++; }
        public bool IsDisposed { get { return false; } }
        public void Dispose() { }
    }

    public class WaveBank : IDisposable
    {
        public WaveBank(AudioEngine audioEngine, string nonStreamingWaveBankFilename) { }
        public WaveBank(AudioEngine audioEngine, string streamingWaveBankFilename, int offset, short packetsize) { }
        public bool IsPrepared { get { return true; } }
        public bool IsInUse { get { return false; } }
        public bool IsDisposed { get { return false; } }
        public void Dispose() { }
    }

    public class SoundBank : IDisposable
    {
        public SoundBank(AudioEngine audioEngine, string filename) { }
        public Cue GetCue(string name)
        {
            if (name == null) throw new ArgumentNullException("name");
            return new Cue(name);
        }
        public void PlayCue(string name) { }
        public bool IsInUse { get { return false; } }
        public bool IsDisposed { get { return false; } }
        public void Dispose() { }
    }

    public sealed class Cue : IDisposable
    {
        private const int PlayUpdates = 120;   // ~2 s of AudioEngine.Update calls at 60 Hz
        private readonly string name;
        private int state;                     // 0 prepared, 1 playing, 2 paused, 3 stopped
        private int startedAt;

        internal Cue(string name) { this.name = name; }

        public string Name { get { return name; } }
        void Tick() { if ((state == 1) && AudioEngine.updateCount - startedAt > PlayUpdates) state = 3; }

        public void Play()
        {
            state = 1;
            startedAt = AudioEngine.updateCount;
        }
        public void Pause() { Tick(); if (state == 1) state = 2; }
        public void Resume() { if (state == 2) { state = 1; } }
        public void Stop(AudioStopOptions options) { state = 3; }
        public void Apply3D(object listener, object emitter) { }
        public float GetVariable(string name) { return 0f; }
        public void SetVariable(string name, float value) { }

        public bool IsPrepared { get { Tick(); return state == 0; } }
        public bool IsPreparing { get { return false; } }
        public bool IsPlaying { get { Tick(); return state == 1 || state == 2; } }
        public bool IsPaused { get { Tick(); return state == 2; } }
        public bool IsStopped { get { Tick(); return state == 3; } }
        public bool IsStopping { get { return false; } }
        public bool IsCreated { get { return true; } }
        public bool IsDisposed { get { return false; } }
        public void Dispose() { }
    }
}
