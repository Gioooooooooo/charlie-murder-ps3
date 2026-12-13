// Microsoft.Xna.Framework.Storage: one local storage device. A container is a folder under the
// native save path (PC: <title>/save, PS3: the game's USRDIR/save); the selector and the
// container open complete at once.
using System;
using System.IO;
using Microsoft.Xna.Framework.GamerServices;

namespace Microsoft.Xna.Framework.Storage
{
    public sealed class StorageDevice
    {
        internal StorageDevice() { }

        public static IAsyncResult BeginShowSelector(PlayerIndex player, AsyncCallback callback, object state)
        { return CompletedAsyncResult.Run(callback, state, new StorageDevice()); }
        public static IAsyncResult BeginShowSelector(AsyncCallback callback, object state)
        { return CompletedAsyncResult.Run(callback, state, new StorageDevice()); }
        public static StorageDevice EndShowSelector(IAsyncResult result)
        {
            CompletedAsyncResult r = result as CompletedAsyncResult;
            return r != null && r.Result is StorageDevice ? (StorageDevice)r.Result : new StorageDevice();
        }

        public bool IsConnected { get { return true; } }
        public long FreeSpace { get { return 64L * 1024 * 1024; } }
        public long TotalSpace { get { return 64L * 1024 * 1024; } }

        public IAsyncResult BeginOpenContainer(string displayName, AsyncCallback callback, object state)
        { return CompletedAsyncResult.Run(callback, state, new StorageContainer(this, displayName)); }
        public StorageContainer EndOpenContainer(IAsyncResult result)
        {
            CompletedAsyncResult r = result as CompletedAsyncResult;
            if (r == null || !(r.Result is StorageContainer)) throw new InvalidOperationException("not a container open result");
            return (StorageContainer)r.Result;
        }
    }

    public sealed class StorageContainer : IDisposable
    {
        private readonly StorageDevice device;
        private readonly string displayName;
        private readonly string folder;
        private bool disposed;

        internal StorageContainer(StorageDevice device, string displayName)
        {
            this.device = device;
            this.displayName = displayName;
            string root = Native.SavePath();
            Native.MakeDir(root);
            folder = root + "/" + Sanitize(displayName);
            Native.MakeDir(folder);
        }

        static string Sanitize(string name)
        {
            if (name == null || name.Length == 0) return "default";
            char[] c = name.ToCharArray();
            for (int i = 0; i < c.Length; i++)
            {
                char ch = c[i];
                bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-' || ch == '.';
                if (!ok) c[i] = '_';
            }
            return new string(c);
        }

        string PathOf(string file) { return folder + "/" + file.Replace('\\', '/'); }

        public string DisplayName { get { return displayName; } }
        public StorageDevice StorageDevice { get { return device; } }
        public bool IsDisposed { get { return disposed; } }
        public bool FileExists(string file) { return File.Exists(PathOf(file)); }
        public Stream OpenFile(string file, FileMode fileMode, FileAccess fileAccess) { return new FileStream(PathOf(file), fileMode, fileAccess); }
        public Stream OpenFile(string file, FileMode fileMode) { return new FileStream(PathOf(file), fileMode); }
        public Stream CreateFile(string file) { return new FileStream(PathOf(file), FileMode.Create, FileAccess.ReadWrite); }
        public void DeleteFile(string file) { }
        public void Dispose() { disposed = true; }
    }
}
