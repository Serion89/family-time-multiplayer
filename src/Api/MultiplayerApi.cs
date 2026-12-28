using System;
using System.Collections.Generic;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>A player in the current session.</summary>
    public sealed class PlayerInfo
    {
        /// <summary>1 is always the host. Ids are not reused in a session.</summary>
        public int Id { get; internal set; }
        public string Name { get; internal set; }
        public Color Color { get; internal set; }
        public bool IsLocal { get; internal set; }
        public bool IsHost { get { return Id == Protocol.HostId; } }
        /// <summary>False while the player is still downloading or loading the world.</summary>
        public bool IsInWorld { get; internal set; }
        /// <summary>Feet position in the world.</summary>
        public Vector3 Position { get; internal set; }
        public float Yaw { get; internal set; }
        /// <summary>Round trip to the host in milliseconds, or -1 when unknown.</summary>
        public int Ping { get; internal set; }
    }

    /// <summary>Implement this in a DLL in FamilyTime_Data/Multiplayer/Mods. The class needs a public constructor without parameters.</summary>
    public interface IMultiplayerMod
    {
        /// <summary>Unique and stable, for example "yourname.trading". Also the id of your message channel.</summary>
        string Id { get; }

        string Version { get; }

        /// <summary>True when every player needs the same version. Players without it are refused with a clear message.</summary>
        bool RequiredForEveryone { get; }

        /// <summary>Called once, after the game started. Subscribe to <see cref="MultiplayerApi"/> events here.</summary>
        void OnLoad();

        /// <summary>Called every frame, also in the menu.</summary>
        void OnUpdate();
    }

    /// <summary>
    /// The public API. Everything outside this namespace's public types can change in any release.
    /// Call it from the main thread. An exception in your handler is logged and does not stop the session.
    /// </summary>
    public static class MultiplayerApi
    {
        /// <summary>Raised by one when members are added. Existing members keep working within a major mod version.</summary>
        public const int ApiVersion = 1;

        public const string ModVersion = "1.1.0";

        private static readonly Dictionary<string, Action<int, ByteReader>> Channels = new Dictionary<string, Action<int, ByteReader>>();

        internal static Session Session;
        internal static Func<ITransport> TransportFactory = delegate { return new TcpTransport(); };

        /// <summary>The local player is in a world with others (or hosts one).</summary>
        public static bool InSession { get { return Session != null && Session.State == SessionState.InWorld; } }

        public static bool IsHost { get { return Session != null && Session.IsHost; } }

        /// <summary>0 outside a session.</summary>
        public static int LocalPlayerId { get { return Session == null ? 0 : Session.LocalId; } }

        /// <summary>Everyone in the session, including the local player. A copy that you can keep.</summary>
        public static List<PlayerInfo> Players
        {
            get { return Session == null ? new List<PlayerInfo>() : new List<PlayerInfo>(Session.Players.Values); }
        }

        /// <summary>The local player entered a shared world.</summary>
        public static event Action SessionStarted;
        /// <summary>The session ended. The argument tells the player why.</summary>
        public static event Action<string> SessionEnded;
        public static event Action<PlayerInfo> PlayerJoined;
        public static event Action<PlayerInfo> PlayerLeft;
        /// <summary>Sender and text. Host only: return false to block the message.</summary>
        public static event Func<PlayerInfo, string, bool> ChatFilter;
        public static event Action<PlayerInfo, string> ChatReceived;
        /// <summary>Host only: return a sentence to refuse a player, or null to accept. Arguments: name, player key hash.</summary>
        public static event Func<string, string, string> JoinFilter;

        /// <summary>
        /// Receives messages of one channel. The handler gets the sender's player id and the payload.
        /// Messages from guests always go through the host. Validate what you read: guests can be modified.
        /// </summary>
        public static void OnMessage(string channel, Action<int, ByteReader> handler)
        {
            if (string.IsNullOrEmpty(channel) || channel.Length > 64) throw new ArgumentException("A channel name has 1 to 64 characters.");
            if (handler == null) Channels.Remove(channel);
            else Channels[channel] = handler;
        }

        /// <summary>
        /// Sends a message. As host, <paramref name="targetPlayerId"/> 0 means every guest. As guest, messages always go to the host.
        /// Unreliable messages may be dropped on a slow connection: use them for values you send often.
        /// Returns false when there is no session or the payload is over 512 KB.
        /// </summary>
        public static bool Send(string channel, ByteWriter payload, int targetPlayerId = 0, bool reliable = true)
        {
            if (Session == null || Session.State != SessionState.InWorld || payload == null || payload.Length > 512 * 1024) return false;
            byte[] packet = Protocol.Packet(PacketType.ModMessage).String(channel).Bytes(payload.ToArray(), 0, payload.Length).ToArray();
            if (Session.IsHost && targetPlayerId == 0) Session.Broadcast(packet, 0, !reliable);
            else Session.Send(Session.IsHost ? targetPlayerId : Protocol.HostId, packet, !reliable);
            return true;
        }

        /// <summary>Shows a line in the chat of the local player only.</summary>
        public static void ShowMessage(string text)
        {
            if (Plugin.Instance != null) Plugin.Instance.Hud.AddLine(Text.Clean(text, 200));
        }

        /// <summary>Moves the local player.</summary>
        public static bool Teleport(Vector3 position)
        {
            return Session != null && Session.TeleportLocalPlayer(position);
        }

        /// <summary>Replaces the network connection. Call it in OnLoad. The factory runs once per connection: again for each try to reconnect.</summary>
        public static void UseTransport(Func<ITransport> factory)
        {
            if (factory == null) throw new ArgumentNullException("factory");
            TransportFactory = factory;
        }

        /// <summary>Reads a value from the section [modId] of config.ini.</summary>
        public static string GetSetting(string modId, string key, string fallback)
        {
            return Plugin.Instance.Config.Get(modId + "." + key, fallback);
        }

        public static void SetSetting(string modId, string key, string value)
        {
            Plugin.Instance.Config.Set(modId + "." + key, value);
            Plugin.Instance.Config.Save();
        }

        internal static void Deliver(int sender, ByteReader reader)
        {
            string channel = reader.String();
            Action<int, ByteReader> handler;
            if (Channels.TryGetValue(channel, out handler)) Guard(channel, delegate { handler(sender, reader); });
        }

        internal static void RaiseStarted() { Each(SessionStarted, delegate (Delegate d) { ((Action)d)(); }); }
        internal static void RaiseEnded(string reason) { Each(SessionEnded, delegate (Delegate d) { ((Action<string>)d)(reason); }); }
        internal static void RaiseJoined(PlayerInfo p) { Each(PlayerJoined, delegate (Delegate d) { ((Action<PlayerInfo>)d)(p); }); }
        internal static void RaiseLeft(PlayerInfo p) { Each(PlayerLeft, delegate (Delegate d) { ((Action<PlayerInfo>)d)(p); }); }
        internal static void RaiseChat(PlayerInfo p, string text) { Each(ChatReceived, delegate (Delegate d) { ((Action<PlayerInfo, string>)d)(p, text); }); }

        internal static bool AllowChat(PlayerInfo player, string text)
        {
            bool allowed = true;
            Each(ChatFilter, delegate (Delegate d) { if (!((Func<PlayerInfo, string, bool>)d)(player, text)) allowed = false; });
            return allowed;
        }

        internal static string RefuseJoin(string name, string keyHash)
        {
            string reason = null;
            Each(JoinFilter, delegate (Delegate d) { reason = reason ?? ((Func<string, string, string>)d)(name, keyHash); });
            return reason;
        }

        // Each subscriber runs on its own, so one broken mod cannot silence the others.
        private static void Each(Delegate handlers, Action<Delegate> call)
        {
            if (handlers == null) return;
            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                Delegate handler = list[i];
                Guard(handler.Method.DeclaringType == null ? "mod" : handler.Method.DeclaringType.FullName, delegate { call(handler); });
            }
        }

        internal static void Guard(string who, Action action)
        {
            try { action(); }
            catch (Exception ex) { Log.Error("Mod \"" + who + "\" failed", ex); }
        }
    }
}
