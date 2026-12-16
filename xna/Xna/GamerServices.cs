// Microsoft.Xna.Framework.GamerServices (+ the Xdk extensions): one local profile, signed in on
// PlayerIndex.One (the 360 always has the profile that started the title signed in). It counts as
// signed in to LIVE and may play online, because sessions work over the local network
// (NetworkSession.cs). There are no friends, leaderboards are empty, the Guide never shows and the
// title is the full (non-trial) version.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Microsoft.Xna.Framework.GamerServices
{
    public class GamerServicesException : Exception
    {
        public GamerServicesException() : base("Gamer services are not available.") { }
        public GamerServicesException(string message) : base(message) { }
    }
    public class GamerPrivilegeException : Exception
    {
        public GamerPrivilegeException() : base("The gamer does not have the privilege.") { }
    }

    /// <summary>An IAsyncResult that is complete when it is returned; the callback runs at once.</summary>
    internal sealed class CompletedAsyncResult : IAsyncResult
    {
        internal readonly object State;
        internal readonly object Result;
        internal CompletedAsyncResult(object state, object result) { State = state; Result = result; }
        public bool IsCompleted { get { return true; } }
        public object AsyncState { get { return State; } }
        public bool CompletedSynchronously { get { return true; } }
        internal static IAsyncResult Run(AsyncCallback callback, object state, object result)
        {
            CompletedAsyncResult r = new CompletedAsyncResult(state, result);
            if (callback != null) callback(r);
            return r;
        }
    }

    public enum GamerZone { Unknown = 0, Recreation = 1, Pro = 2, Family = 3, Underground = 4 }
    public enum LeaderboardKey { BestScoreLifeTime = 0, BestScoreRecent = 1, BestTimeLifeTime = 2, BestTimeRecent = 3 }
    public enum ConsoleRegion { NorthAmerica = 0, Japan = 1, China = 2, RestOfAsia = 3, Europe = 4, AustraliaNewZealand = 5, RestOfWorld = 6 }

    public sealed class GamerPrivileges
    {
        public bool AllowOnlineSessions { get { return true; } }
        public bool AllowPurchaseContent { get { return false; } }
        public bool AllowCommunication { get { return false; } }
        public bool AllowProfileViewing { get { return false; } }
        public bool AllowTradeContent { get { return false; } }
        public bool AllowUserCreatedContent { get { return false; } }
    }

    public sealed class GamerPresence
    {
        internal readonly PropertyDictionary properties = new PropertyDictionary();
        internal string modeString;
    }

    public sealed class PropertyDictionary
    {
        private readonly Dictionary<string, object> values = new Dictionary<string, object>();
        public object this[string key]
        {
            get { object o; return values.TryGetValue(key, out o) ? o : null; }
            set { values[key] = value; }
        }
    }

    public abstract class Gamer
    {
        private static SignedInGamerCollection signedInGamers;
        private readonly string gamertag;
        private LeaderboardWriter writer;

        internal Gamer(string gamertag) { this.gamertag = gamertag; }

        public string Gamertag { get { return gamertag; } }
        public string DisplayName { get { return gamertag; } }
        public object Tag { get; set; }
        public bool IsDisposed { get { return false; } }
        public LeaderboardWriter LeaderboardWriter
        {
            get { if (writer == null) writer = new LeaderboardWriter(this); return writer; }
        }
        public override string ToString() { return gamertag; }

        public static SignedInGamerCollection SignedInGamers
        {
            get
            {
                if (signedInGamers == null)
                {
                    List<SignedInGamer> l = new List<SignedInGamer>();
                    l.Add(new SignedInGamer(Native.NetPlayerName(), PlayerIndex.One));
                    signedInGamers = new SignedInGamerCollection(l);
                }
                return signedInGamers;
            }
        }
    }

    public class GamerCollection<T> : ReadOnlyCollection<T>, IEnumerable<Gamer> where T : Gamer
    {
        internal GamerCollection(IList<T> list) : base(list) { }

        // games use a GamerCollection<NetworkGamer> as an IEnumerable<Gamer>; cil2c has no covariance
        IEnumerator<Gamer> IEnumerable<Gamer>.GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }

        public new GamerCollectionEnumerator GetEnumerator() { return new GamerCollectionEnumerator(this); }

        public struct GamerCollectionEnumerator : IEnumerator<T>
        {
            private readonly GamerCollection<T> collection;
            private int index;
            internal GamerCollectionEnumerator(GamerCollection<T> c) { collection = c; index = -1; }
            public T Current { get { return collection[index]; } }
            object System.Collections.IEnumerator.Current { get { return collection[index]; } }
            public bool MoveNext() { index++; return index < collection.Count; }
            public void Reset() { index = -1; }
            public void Dispose() { }
        }
    }

    public sealed class SignedInGamerCollection : GamerCollection<SignedInGamer>
    {
        internal SignedInGamerCollection(IList<SignedInGamer> list) : base(list) { }
        public SignedInGamer this[PlayerIndex index]
        {
            get
            {
                for (int i = 0; i < Count; i++) if (this[i].PlayerIndex == index) return this[i];
                return null;
            }
        }
    }

    public sealed class FriendCollection : GamerCollection<FriendGamer>, IDisposable
    {
        internal FriendCollection() : base(new List<FriendGamer>()) { }
        public void Dispose() { }
    }

    public sealed class FriendGamer : Gamer
    {
        internal FriendGamer(string tag) : base(tag) { }
        public bool FriendRequestReceivedFrom { get { return false; } }
        public bool FriendRequestSentTo { get { return false; } }
        public bool IsOnline { get { return false; } }
    }

    public class SignedInEventArgs : EventArgs
    {
        private readonly SignedInGamer gamer;
        public SignedInEventArgs(SignedInGamer gamer) { this.gamer = gamer; }
        public SignedInGamer Gamer { get { return gamer; } }
    }

    public class SignedOutEventArgs : EventArgs
    {
        private readonly SignedInGamer gamer;
        public SignedOutEventArgs(SignedInGamer gamer) { this.gamer = gamer; }
        public SignedInGamer Gamer { get { return gamer; } }
    }

    public class InviteAcceptedEventArgs : EventArgs
    {
        private readonly SignedInGamer gamer;
        private readonly bool current;
        public InviteAcceptedEventArgs(SignedInGamer gamer, bool isCurrentSession) { this.gamer = gamer; current = isCurrentSession; }
        public SignedInGamer Gamer { get { return gamer; } }
        public bool IsCurrentSession { get { return current; } }
    }

    public sealed class SignedInGamer : Gamer
    {
        private readonly PlayerIndex index;
        private readonly GamerPresence presence = new GamerPresence();
        private readonly GamerPrivileges privileges = new GamerPrivileges();

        internal SignedInGamer(string tag, PlayerIndex index) : base(tag) { this.index = index; }

        public static event EventHandler<SignedInEventArgs> SignedIn;
        public static event EventHandler<SignedOutEventArgs> SignedOut;

        public PlayerIndex PlayerIndex { get { return index; } }
        public bool IsGuest { get { return false; } }
        public bool IsSignedInToLive { get { return true; } }
        public int PartySize { get { return 0; } }
        public GamerPresence Presence { get { return presence; } }
        public GamerPrivileges Privileges { get { return privileges; } }
        public FriendCollection GetFriends() { return new FriendCollection(); }
        public void AwardAchievement(string achievementKey) { Native.Log("xna: achievement " + achievementKey); }
        public IAsyncResult BeginAwardAchievement(string achievementKey, AsyncCallback callback, object state)
        {
            AwardAchievement(achievementKey);
            return CompletedAsyncResult.Run(callback, state, null);
        }
        public void EndAwardAchievement(IAsyncResult result) { }

        internal static void RaiseNothing() { SignedIn = null; SignedOut = null; }
    }

    public static class Guide
    {
        public static bool IsTrialMode { get { return false; } }
        public static bool IsVisible { get { return false; } }
        public static bool SimulateTrialMode { get { return false; } set { } }
        public static bool IsScreenSaverEnabled { get; set; }
        public static void ShowFriends(PlayerIndex player) { }
        public static void ShowGamerCard(PlayerIndex player, Gamer gamer) { }
        public static void ShowMarketplace(PlayerIndex player) { }
        public static void ShowPartySessions(PlayerIndex player) { }
        public static void ShowSignIn(int paneCount, bool onlineOnly) { }
    }

    public struct LeaderboardIdentity
    {
        private string key;
        private int gameMode;
        public string Key { get { return key; } set { key = value; } }
        public int GameMode { get { return gameMode; } set { gameMode = value; } }
        public static LeaderboardIdentity Create(LeaderboardKey key, int gameMode)
        {
            LeaderboardIdentity id = new LeaderboardIdentity();
            id.key = key.ToString();
            id.gameMode = gameMode;
            return id;
        }
    }

    public sealed class LeaderboardEntry
    {
        private readonly Gamer gamer;
        private long rating;
        internal int rank;
        internal LeaderboardEntry(Gamer gamer) { this.gamer = gamer; }
        public Gamer Gamer { get { return gamer; } }
        public long Rating { get { return rating; } set { rating = value; } }
    }

    public sealed class LeaderboardWriter : IDisposable
    {
        private readonly Gamer gamer;
        private readonly Dictionary<string, LeaderboardEntry> entries = new Dictionary<string, LeaderboardEntry>();
        internal LeaderboardWriter(Gamer gamer) { this.gamer = gamer; }
        public LeaderboardEntry GetLeaderboard(LeaderboardIdentity leaderboardId)
        {
            string k = (leaderboardId.Key ?? "") + "/" + leaderboardId.GameMode.ToString();
            LeaderboardEntry e;
            if (!entries.TryGetValue(k, out e)) { e = new LeaderboardEntry(gamer); entries.Add(k, e); }
            return e;
        }
        public void Dispose() { }
    }

    public sealed class LeaderboardReader : IDisposable
    {
        private readonly ReadOnlyCollection<LeaderboardEntry> entries = new ReadOnlyCollection<LeaderboardEntry>(new List<LeaderboardEntry>());
        internal LeaderboardReader() { }

        public static IAsyncResult BeginRead(LeaderboardIdentity leaderboardId, Gamer pivotGamer, int pageSize, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, new LeaderboardReader()); }
        public static IAsyncResult BeginRead(LeaderboardIdentity leaderboardId, IEnumerable<Gamer> gamers, Gamer pivotGamer, int pageSize, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, new LeaderboardReader()); }
        public static IAsyncResult BeginRead(LeaderboardIdentity leaderboardId, int pageStart, int pageSize, AsyncCallback callback, object asyncState)
        { return CompletedAsyncResult.Run(callback, asyncState, new LeaderboardReader()); }
        public static LeaderboardReader EndRead(IAsyncResult result)
        {
            CompletedAsyncResult r = result as CompletedAsyncResult;
            return r != null ? (LeaderboardReader)r.Result : new LeaderboardReader();
        }

        public IAsyncResult BeginPageDown(AsyncCallback callback, object asyncState) { return CompletedAsyncResult.Run(callback, asyncState, this); }
        public IAsyncResult BeginPageUp(AsyncCallback callback, object asyncState) { return CompletedAsyncResult.Run(callback, asyncState, this); }
        public void EndPageDown(IAsyncResult result) { }
        public void EndPageUp(IAsyncResult result) { }
        public bool CanPageDown { get { return false; } }
        public bool CanPageUp { get { return false; } }
        public ReadOnlyCollection<LeaderboardEntry> Entries { get { return entries; } }
        public int TotalLeaderboardSize { get { return 0; } }
        public void Dispose() { }
    }

    // ---- Microsoft.Xna.Framework.Xdk extension classes
    public static class GamerExtensions
    {
        public static ulong GetXuid(Gamer gamer) { return 0x0009000000000001UL; }
    }

    public static class GamerPresenceExtensions
    {
        public static PropertyDictionary GetProperties(GamerPresence presence) { return presence.properties; }
        public static void SetPresenceModeString(GamerPresence presence, string modeString) { presence.modeString = modeString; }
    }

    public static class GuideExtensions
    {
        public static void ShowAchievements(PlayerIndex player) { }
        public static void ShowMarketplace(PlayerIndex player, ulong offerId) { }
        public static ConsoleRegion ConsoleRegion { get { return ConsoleRegion.NorthAmerica; } }
    }

    public static class LeaderboardEntryExtensions
    {
        public static int GetRank(LeaderboardEntry entry) { return entry.rank; }
    }

    public static class SignedInGamerExtensions
    {
        public static void AwardAvatarAssets(SignedInGamer gamer, string[] assetKeys) { }
        public static void AwardGamerPicture(SignedInGamer gamer, string pictureKey) { }
        public static IAsyncResult BeginAwardAvatarAssets(SignedInGamer gamer, string[] assetKeys, AsyncCallback callback, object state)
        { return CompletedAsyncResult.Run(callback, state, null); }
        public static IAsyncResult BeginAwardGamerPicture(SignedInGamer gamer, string pictureKey, AsyncCallback callback, object state)
        { return CompletedAsyncResult.Run(callback, state, null); }
        public static void EndAwardAvatarAssets(SignedInGamer gamer, IAsyncResult result) { }
        public static void EndAwardGamerPicture(SignedInGamer gamer, IAsyncResult result) { }
    }
}
