using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    internal enum SessionState
    {
        Offline,
        OpeningWorld,   // host: the chosen world is loading
        Reconnecting,   // guest: the connection was lost, waiting for the next try
        Connecting,     // guest: handshake
        Downloading,    // guest: receiving the world
        LoadingWorld,   // guest: the game is loading it
        InWorld
    }

    internal enum WorldSource { Current, Saved, New }

    /// <summary>
    /// One multiplayer session, from the click on Host or Join until it ends. Owns the connection, the player
    /// list and the sync modules. The host decides everything; guests send requests and apply the result.
    /// </summary>
    internal sealed class Session
    {
        public const string GuestMap = "MP_Guest";
        private const float HandshakeTimeout = 15f;
        private const int HandshakeSlots = 8; // connections that did not log in yet cannot block real players
        private const float OpenWorldTimeout = 180f;

        private sealed class Guest
        {
            public int Id;
            public byte[] Nonce;
            public float ConnectedAt;
            public string KeyHash;
            public string Family;        // see FamilyOf
            public string Instance;      // random per running game
            public bool Accepted;
            public bool Following;      // has received a WorldMark, so it gets every world change
            public float NextWorldRequest;
            public bool WantsWorld;
            public float ChatBudget = 5f;
        }

        /// <summary>Seconds before each try to get back after a lost connection. Tests shorten them.</summary>
        internal static float[] RetryWaits = { 1f, 2f, 4f, 8f, 8f };
        // Tells the host that a new connection comes from the same running game as an old one.
        private static readonly string Instance = Guid.NewGuid().ToString("N");

        public readonly ModConfig Config;
        public readonly Actions Actions;
        public readonly Dictionary<int, PlayerInfo> Players = new Dictionary<int, PlayerInfo>();
        public readonly BuildSync Build;
        public readonly TerrainSync Terrain;
        public readonly PropSync Props;
        public readonly ItemSync Items;
        public readonly CreatureSync Creatures;
        public readonly TimeSync Clock;
        public readonly StationSync Stations;
        public readonly WorldTransfer Transfer;
        public readonly PlayerSync People;

        private readonly SyncModule[] _modules;
        private readonly ModLoader _mods;
        private readonly LanDiscovery _lan;
        private readonly Dictionary<int, Guest> _guests = new Dictionary<int, Guest>();
        private readonly List<byte[]> _pendingChanges = new List<byte[]>();
        private readonly List<int> _scratchIds = new List<int>();
        private ITransport _net;
        private GameSession _gameSession;
        private string _password = "";
        private string _sessionPassword = "";
        private float _stateSince;
        private float _nextAutosave;
        private float _nextPingBroadcast;
        private bool _modulesActive;
        private bool _buffering;
        private bool _wasSleeping;
        private int _lastDay;
        private bool _leftWorld;
        private int _refusals;
        private bool _hasSpawn;
        private Vector3 _spawn;
        private Vector3? _returnTo;
        private bool _wasHere;           // the shared world was entered in this session
        private string _host = "";
        private int _port;
        private int _tries;              // tries to reconnect since the connection was lost
        private float _retryAt;
        private Upnp _router;
        private string _routerStatus = "";

        public SessionState State { get; private set; }
        public bool IsHost { get; private set; }
        public int LocalId { get; private set; }
        public string WorldName { get; private set; }
        public string Address { get; private set; }
        /// <summary>Greater than 0 while the mod applies a change from the network. Events raised then are not local actions.</summary>
        public int Applying;

        /// <summary>A line for the chat log.</summary>
        public event Action<string> Notice;
        /// <summary>The session ended. The text is empty when the player chose to leave.</summary>
        public event Action<string> Ended;
        public event Action<PlayerInfo, string> Chat;

        public Session(ModConfig config, ModLoader mods, LanDiscovery lan)
        {
            Config = config;
            _mods = mods;
            _lan = lan;
            WorldName = Address = "";
            Actions = new Actions(this);
            Build = new BuildSync(this);
            Terrain = new TerrainSync(this);
            Props = new PropSync(this);
            Items = new ItemSync(this);
            Creatures = new CreatureSync(this);
            Clock = new TimeSync(this);
            Stations = new StationSync(this);
            Transfer = new WorldTransfer(this);
            People = new PlayerSync(this);
            _modules = new SyncModule[] { Build, Stations, Terrain, Props, Items, Creatures, Clock };
        }

        public bool HasGuests { get { return _guests.Count > 0; } }

        public bool CanStart { get { return State == SessionState.Offline; } }

        /// <summary>A guest whose screen shows the host's world, also while the connection is being restored.</summary>
        public bool InHostWorld { get { return !IsHost && _wasHere; } }

        /// <summary>Which try to get back is running, 0 when the connection is fine.</summary>
        public int Retry { get { return _tries; } }

        /// <summary>What UPnP has to say, empty when it is off.</summary>
        public string RouterStatus { get { return _routerStatus; } }

        /// <summary>True when an event raised by the game right now is something the local player or world did.</summary>
        public bool IsLocalAction
        {
            get { return Applying == 0 && State == SessionState.InWorld && !GameAccess.IsLoading; }
        }

        // ------------------------------------------------------------------
        // Starting
        // ------------------------------------------------------------------

        /// <summary>Opens a world to other players. <paramref name="saveName"/> is used with <see cref="WorldSource.Saved"/>.</summary>
        public bool Host(WorldSource source, string saveName, out string error)
        {
            error = null;
            if (!CanStart) { error = "Leave the current session first."; return false; }
            if (GameSession.Instance == null || GameSession.Instance.IsTransitioning || GameAccess.IsSerializerBusy)
            {
                error = "The game is busy. Try again in a moment.";
                return false;
            }
            if (source == WorldSource.Current && !GameAccess.IsPlaying) { error = "Start or load a world first."; return false; }

            WorldName = Config.WorldName;
            IsHost = true;
            LocalId = Protocol.HostId;
            _password = Config.Password;
            SetState(SessionState.OpeningWorld);
            if (source == WorldSource.Saved) GameSession.Instance.LoadGame(saveName);
            else if (source == WorldSource.New) GameSession.Instance.StartNewGame(GameSessionConfiguration.CreateRandomSeed(), GameMode.Happy);
            return true;
        }

        public bool Join(string address, int port, string password, out string error)
        {
            error = null;
            if (!CanStart) { error = "Leave the current session first."; return false; }
            address = (address ?? "").Trim();
            int colon = address.LastIndexOf(':');
            int typedPort;
            if (colon > 0 && int.TryParse(address.Substring(colon + 1), out typedPort))
            {
                port = typedPort;
                address = address.Substring(0, colon);
            }
            if (address.Length == 0) { error = "Enter the address of the host."; return false; }
            if (port < 1 || port > 65535) { error = "The port must be between 1 and 65535."; return false; }

            IsHost = false;
            _sessionPassword = password ?? "";
            Address = port == Protocol.DefaultPort ? address : address + ":" + port;
            Config.RememberHost(address, port);
            _host = address;
            _port = port;
            _net = MultiplayerApi.TransportFactory();
            SetState(SessionState.Connecting);
            _net.StartClient(address, port);
            return true;
        }

        private void OpenServer()
        {
            string error;
            _net = MultiplayerApi.TransportFactory();
            if (!_net.StartServer(Config.Port, Config.MaxPlayers - 1 + HandshakeSlots, out error))
            {
                _net = null;
                Stop(error);
                return;
            }
            Players[LocalId] = new PlayerInfo
            {
                Id = LocalId, Name = Config.PlayerName, Color = Config.PlayerColor, IsLocal = true, IsInWorld = true, Ping = 0
            };
            _nextAutosave = Time.unscaledTime + Config.AutosaveMinutes * 60f;
            _refusals = 0;
            if (Config.Upnp) _router = new Upnp(Config.Port);
            EnterWorld();
            Notify("Your world is open. Friends can join now.");
        }

        private void EnterWorld()
        {
            _wasHere = true;
            _gameSession = GameSession.Instance;
            SetState(SessionState.InWorld);
            BeginModules();
            _wasSleeping = false;
            _lastDay = World.dayManager == null ? 0 : World.dayManager.Day;
            MultiplayerApi.RaiseStarted();
        }

        private void BeginModules()
        {
            if (_modulesActive) return;
            _modulesActive = true;
            for (int i = 0; i < _modules.Length; i++) _modules[i].Begin();
        }

        private void EndModules()
        {
            if (!_modulesActive) return;
            _modulesActive = false;
            for (int i = 0; i < _modules.Length; i++) _modules[i].End();
            Actions.Reset();
        }

        // ------------------------------------------------------------------
        // Ending
        // ------------------------------------------------------------------

        /// <summary>Leaves because the player asked to. The host's world is saved first.</summary>
        public void Leave()
        {
            if (State == SessionState.InWorld && IsHost) SaveWorld(null);
            Stop("");
        }

        /// <summary>The game is closing.</summary>
        public void Quit()
        {
            _leftWorld = true;
            Upnp router = _router;
            Stop("");
            if (router != null) router.Wait(1500);
            WorldTransfer.DeleteGuestFiles();
        }

        public void Stop(string reason)
        {
            if (State == SessionState.Offline) return;
            bool started = _wasHere;
            // False when the player already went somewhere else, for example by loading one of their own saves.
            bool showsHostWorld = !IsHost && !_leftWorld && (started || State == SessionState.LoadingWorld || Transfer.IsResync);
            Log.Info("Session ended: " + (reason.Length == 0 ? "left" : reason));

            if (IsHost && _net != null)
            {
                byte[] goodbye = Protocol.Packet(PacketType.Reject).String("The host closed the world.").ToArray();
                foreach (int id in _guests.Keys) _net.Disconnect(id, goodbye);
                SaveProfiles();
            }
            if (_router != null) _router.Stop();
            _router = null;
            _routerStatus = "";
            EndModules();
            Creatures.ForgetOwners();
            Transfer.Reset();
            People.Reset();
            ITransport net = _net;
            _net = null;
            if (net != null)
            {
                if (IsHost && _guests.Count > 0) Plugin.Instance.RunLater(0.4f, net.Stop); // let the goodbye reach everyone
                else net.Stop();
            }
            _lan.StopBroadcast();
            _guests.Clear();
            Players.Clear();
            _pendingChanges.Clear();
            _buffering = false;
            _returnTo = null;
            _gameSession = null;
            _leftWorld = false;
            _wasHere = false;
            _tries = 0;
            Applying = 0;
            IsHost = false;
            LocalId = 0;
            SetState(SessionState.Offline);
            if (Ended != null) Ended(reason);
            if (started) MultiplayerApi.RaiseEnded(reason);
            // A guest must not keep playing in, or save, a world that belongs to the host.
            if (showsHostWorld) GameAccess.ReturnToMenu(reason.Length == 0 ? "You left the multiplayer world." : reason);
        }

        // ------------------------------------------------------------------
        // A lost connection
        // ------------------------------------------------------------------

        // Only a guest who was in the world is brought back. A refusal, a kick and a closing host send a Reject
        // packet first, which ends the session, so they never get here.
        private void Lost(string reason)
        {
            // While the game loads a world there is no safe way to let go of it.
            if (!_wasHere || State == SessionState.LoadingWorld)
            {
                Stop(reason);
                return;
            }
            if (GameSession.Instance != _gameSession || GameAccess.IsLoading) _leftWorld = true;
            if (_leftWorld || _tries >= RetryWaits.Length)
            {
                Stop(_leftWorld ? reason : "The connection was lost and could not be restored. " + reason);
                return;
            }
            if (State == SessionState.InWorld)
            {
                PlayerController player = World.playerController;
                if (player != null && player.IsPossessing) _returnTo = player.CachedInstancePosition;
                EndModules();
            }
            if (_net != null) _net.Stop();
            _net = null;
            Creatures.ForgetOwners();
            Transfer.Reset();
            People.Reset();
            foreach (PlayerInfo player in Players.Values) if (!player.IsLocal) MultiplayerApi.RaiseLeft(player);
            Players.Clear();
            _pendingChanges.Clear();
            _buffering = false;
            Applying = 0;
            _retryAt = Time.unscaledTime + RetryWaits[_tries++];
            SetState(SessionState.Reconnecting);
            Notify("The connection was lost. Trying to get back (" + _tries + " of " + RetryWaits.Length + ")...");
        }

        // The player went to the menu or loaded something else while the connection was being restored.
        private bool WalkedAway()
        {
            if (_tries == 0 || (GameSession.Instance == _gameSession && !GameAccess.IsLoading)) return false;
            _leftWorld = true;
            Stop("You left the world.");
            return true;
        }

        // ------------------------------------------------------------------
        // Every frame
        // ------------------------------------------------------------------

        public void Tick(float dt)
        {
            if (State == SessionState.Offline) return;
            ReceiveAll();
            switch (State)
            {
                case SessionState.Reconnecting:
                    if (WalkedAway() || Time.unscaledTime < _retryAt) break;
                    _net = MultiplayerApi.TransportFactory();
                    SetState(SessionState.Connecting);
                    _net.StartClient(_host, _port);
                    break;
                case SessionState.OpeningWorld: TickOpening(); break;
                case SessionState.Connecting:
                    if (!WalkedAway() && Time.unscaledTime - _stateSince > HandshakeTimeout) Lost("The host did not answer.");
                    break;
                case SessionState.Downloading:
                    if (!WalkedAway()) Transfer.TickGuest();
                    break;
                case SessionState.LoadingWorld:
                    Transfer.TickGuest();
                    break;
                case SessionState.InWorld: TickWorld(dt); break;
            }
            if (State == SessionState.Offline) return;
            People.Tick(dt);
        }

        private void TickOpening()
        {
            GameSession game = GameSession.Instance;
            if (GameAccess.IsPlaying && !GameAccess.IsSerializerBusy) OpenServer();
            else if (Time.unscaledTime - _stateSince > OpenWorldTimeout) Stop("The world did not open.");
            else if (game != null && Time.unscaledTime - _stateSince > 5f
                && (game.State == GameSessionState.Menu || game.State == GameSessionState.Failed || game.State == GameSessionState.Title))
                Stop("The world could not be opened.");
        }

        private void TickWorld(float dt)
        {
            if (GameSession.Instance != _gameSession)
            {
                _leftWorld = true;
                Stop(IsHost ? "You closed the world." : "You left the world.");
                return;
            }
            if (GameAccess.IsLoading)
            {
                if (!IsHost)
                {
                    _leftWorld = true;
                    Stop("You loaded another world.");
                    return;
                }
                // The host loaded another save. Nothing that happens now is a player action.
                EndModules();
                return;
            }
            if (!_modulesActive)
            {
                if (IsHost && GameAccess.IsSerializerBusy) return; // the name of the save is known at the very end
                BeginModules();
                if (IsHost) SendWorldToEveryone("The host loaded another world.");
            }
            for (int i = 0; i < _modules.Length; i++) _modules[i].Tick(dt);

            if (IsHost) TickHost(dt);
            else TickGuestWorld();
        }

        private void TickHost(float dt)
        {
            Transfer.TickHost();
            if (_router != null && _router.Status != _routerStatus)
            {
                _routerStatus = _router.Status;
                Notify(_routerStatus);
            }
            // A night changes far more than single events can describe, so everyone gets the new world.
            bool sleeping = _gameSession.IsSleeping;
            int day = World.dayManager == null ? _lastDay : World.dayManager.Day;
            if (!sleeping && (_wasSleeping || day != _lastDay))
            {
                _lastDay = day;
                SendWorldToEveryone("A new day begins.");
            }
            _wasSleeping = sleeping;

            float now = Time.unscaledTime;
            _scratchIds.Clear();
            foreach (Guest guest in _guests.Values)
            {
                guest.ChatBudget = Mathf.Min(5f, guest.ChatBudget + dt);
                if (!guest.Accepted && now - guest.ConnectedAt > HandshakeTimeout) _scratchIds.Add(guest.Id);
                if (!guest.WantsWorld || now < guest.NextWorldRequest) continue;
                guest.WantsWorld = false;
                guest.NextWorldRequest = now + 10f;
                Transfer.QueueFor(guest.Id, "");
            }
            for (int i = 0; i < _scratchIds.Count; i++) Refuse(_scratchIds[i], "The handshake took too long.");

            if (now >= _nextPingBroadcast)
            {
                _nextPingBroadcast = now + 2f;
                ByteWriter pings = Protocol.Packet(PacketType.PlayerPings).UShort((ushort)Players.Count);
                foreach (PlayerInfo player in Players.Values)
                {
                    if (!player.IsLocal) player.Ping = _net.GetPing(player.Id);
                    pings.Int(player.Id).UShort((ushort)Mathf.Clamp(player.Ping, 0, 9999));
                }
                Broadcast(pings.ToArray(), 0, true);
            }
            if (Config.ShowOnLan)
                _lan.Broadcast(WorldName, Config.PlayerName, Config.Port, Players.Count, Config.MaxPlayers, _password.Length > 0);
            if (Config.AutosaveMinutes > 0f && now >= _nextAutosave && _gameSession.IsPlaying && !GameAccess.IsSerializerBusy && !Transfer.IsBusy)
            {
                SaveWorld(null);
            }
        }

        private void TickGuestWorld()
        {
            bool sleeping = _gameSession.IsSleeping;
            if (_wasSleeping && !sleeping)
            {
                Notify("Only the host can end the day. Getting the host's world again...");
                RequestWorld();
            }
            _wasSleeping = sleeping;
        }

        private void SetState(SessionState state)
        {
            State = state;
            _stateSince = Time.unscaledTime;
            Log.Info("State: " + state);
        }

        public void Notify(string text)
        {
            Log.Info(text);
            if (Notice != null) Notice(text);
        }

        // ------------------------------------------------------------------
        // Saving
        // ------------------------------------------------------------------

        public static string SaveNameFor(string worldName) { return "MP_" + worldName; }

        /// <summary>Saves the shared world next to the normal saves as "MP_name". Never touches another save.</summary>
        public void SaveWorld(Action<bool> done)
        {
            _nextAutosave = Time.unscaledTime + Config.AutosaveMinutes * 60f;
            SaveProfiles();
            if (GameAccess.IsSerializerBusy || GameSession.Instance == null || !GameSession.Instance.IsPlaying)
            {
                if (done != null) done(false);
                return;
            }
            string name = SaveNameFor(WorldName);
            string path = Path.Combine(WorldSerializer.GetSessionsFolder(), name + WorldSerializer.SaveExtension);
            Transfer.SaveQuietly(path, name, delegate (bool ok, string ignored)
            {
                Notify(ok ? "World saved." : "The world could not be saved. See multiplayer.log.");
                if (done != null) done(ok);
            });
        }

        private void SaveProfiles()
        {
            foreach (Guest guest in _guests.Values)
            {
                PlayerInfo player;
                if (guest.Accepted && Players.TryGetValue(guest.Id, out player)) SaveProfile(guest, player);
            }
        }

        private void SaveProfile(Guest guest, PlayerInfo player)
        {
            if (player.IsInWorld && People.HasPosition(player.Id))
                ProfileStore.Save(WorldName, guest.KeyHash, player.Name, player.Position);
        }

        // ------------------------------------------------------------------
        // Sending
        // ------------------------------------------------------------------

        public bool Send(int peer, byte[] packet, bool droppable = false)
        {
            return _net != null && _net.Send(peer, packet, droppable);
        }

        public int QueuedBytes(int peer) { return _net == null ? 0 : _net.QueuedBytes(peer); }

        public bool IsConnected(int peer) { return _guests.ContainsKey(peer); }

        /// <summary>Host: sends to every accepted guest, except one.</summary>
        public bool Broadcast(byte[] packet, int except = 0, bool droppable = false)
        {
            bool sent = true;
            foreach (Guest guest in _guests.Values)
            {
                if (guest.Accepted && guest.Id != except) sent &= Send(guest.Id, packet, droppable);
            }
            return sent;
        }

        /// <summary>
        /// Sends a world change: as guest to the host, as host to everyone who already has (or is downloading) the world.
        /// </summary>
        public bool SendWorld(ByteWriter packet, int except = 0, bool droppable = false)
        {
            if (!IsHost) return State == SessionState.InWorld && Send(Protocol.HostId, packet.ToArray(), droppable);
            if (_guests.Count == 0) return true;
            byte[] data = packet.ToArray();
            bool sent = true;
            foreach (Guest guest in _guests.Values)
            {
                if (guest.Following && guest.Id != except) sent &= Send(guest.Id, data, droppable);
            }
            return sent;
        }

        // ------------------------------------------------------------------
        // Families: whose pup is whose
        // ------------------------------------------------------------------

        /// <summary>
        /// Host: what the pups of a player are remembered by, null for the host's own. Goes into saves, which can be
        /// shared, so it does not reveal the key the player joins with.
        /// </summary>
        public string FamilyOf(int player)
        {
            Guest guest;
            return _guests.TryGetValue(player, out guest) ? guest.Family : null;
        }

        /// <summary>Host: the player who looks after the pups of a family, the host while its player is not in the world.</summary>
        public int PlayerOfFamily(string family)
        {
            PlayerInfo player;
            if (family != null)
                foreach (Guest guest in _guests.Values)
                    if (guest.Family == family && Players.TryGetValue(guest.Id, out player) && player.IsInWorld) return guest.Id;
            return Protocol.HostId;
        }

        public void MarkFollowing(int guestId)
        {
            Guest guest;
            if (_guests.TryGetValue(guestId, out guest)) guest.Following = true;
        }

        public void SendChat(string text)
        {
            text = Text.Clean(text, 200);
            PlayerInfo me;
            if (text.Length == 0 || State != SessionState.InWorld || !Players.TryGetValue(LocalId, out me)) return;
            if (!IsHost)
            {
                Send(Protocol.HostId, Protocol.Packet(PacketType.Chat).String(text).ToArray());
                return;
            }
            if (MultiplayerApi.AllowChat(me, text)) PublishChat(me, text);
        }

        private void PublishChat(PlayerInfo player, string text)
        {
            Broadcast(Protocol.Packet(PacketType.Chat).Int(player.Id).String(text).ToArray());
            ShowChat(player, text);
        }

        private void ShowChat(PlayerInfo player, string text)
        {
            if (Chat != null) Chat(player, text);
            MultiplayerApi.RaiseChat(player, text);
        }

        public void Kick(int playerId)
        {
            PlayerInfo player;
            if (!IsHost || playerId == LocalId || !Players.TryGetValue(playerId, out player)) return;
            Refuse(playerId, "The host removed you from the world.");
        }

        // Port scanners must not be able to fill the disk.
        private void LogRefusal(string text)
        {
            if (++_refusals <= 50) Log.Info(text);
            else if (_refusals == 51) Log.Warn("Many refused connections. Further ones are not logged.");
        }

        private void Refuse(int peer, string reason)
        {
            LogRefusal("Refused peer " + peer + ": " + reason);
            _net.Disconnect(peer, Protocol.Packet(PacketType.Reject).String(reason).ToArray());
            RemoveGuest(peer, reason);
        }

        public void RequestWorld()
        {
            if (!IsHost && State == SessionState.InWorld) Send(Protocol.HostId, Protocol.Packet(PacketType.WorldRequest).ToArray());
        }

        public void SendWorldToEveryone(string reason)
        {
            if (!HasGuests) return;
            Notify(reason);
            foreach (Guest guest in _guests.Values) if (guest.Accepted) { guest.WantsWorld = false; Transfer.QueueFor(guest.Id, reason); }
        }

        public bool TeleportLocalPlayer(Vector3 position)
        {
            PlayerController player = World.playerController;
            if (player == null || !player.IsPossessing) return false;
            if (World.heightfield != null)
                position.y = Mathf.Max(position.y, World.heightfield.GetWorldHeight(position.x, position.z) + 0.1f);
            return player.TeleportTo(position);
        }

        public void TeleportToPlayer(int playerId)
        {
            PlayerInfo player;
            if (playerId != LocalId && Players.TryGetValue(playerId, out player) && player.IsInWorld && People.HasPosition(playerId))
                TeleportLocalPlayer(player.Position + new Vector3(1.2f, 0.2f, 0f));
        }

        // ------------------------------------------------------------------
        // Receiving
        // ------------------------------------------------------------------

        private void ReceiveAll()
        {
            TransportEvent e;
            ITransport net = _net;
            // A time budget instead of a packet count, so a burst cannot freeze a frame.
            float limit = Time.realtimeSinceStartup + 0.02f;
            while (net != null && net == _net && Time.realtimeSinceStartup < limit && net.Poll(out e))
            {
                switch (e.Type)
                {
                    case TransportEventType.Connected:
                        if (IsHost) Greet(e.PeerId);
                        break;
                    case TransportEventType.Disconnected:
                        if (IsHost) RemoveGuest(e.PeerId, e.Reason);
                        else Lost(e.Reason);
                        break;
                    case TransportEventType.Data:
                        try { Receive(e.PeerId, e.Data); }
                        catch (InvalidDataException ex)
                        {
                            LogRefusal("Bad packet " + (PacketType)e.Data[0] + " from " + e.PeerId + ": " + ex.Message);
                            if (IsHost && _guests.ContainsKey(e.PeerId)) Refuse(e.PeerId, "Your game sent invalid data.");
                        }
                        catch (Exception ex) { Log.Error("Packet " + (PacketType)e.Data[0] + " failed", ex); }
                        break;
                }
            }
        }

        private void Receive(int peer, byte[] data)
        {
            PacketType type = (PacketType)data[0];
            ByteReader reader = new ByteReader(data, 1);
            if (IsHost) ReceiveAsHost(peer, type, reader);
            else ReceiveAsGuest(type, reader, data);
        }

        private void ReceiveAsHost(int peer, PacketType type, ByteReader reader)
        {
            Guest guest;
            if (!_guests.TryGetValue(peer, out guest)) return; // refused, but its last packets are still arriving
            if (!guest.Accepted)
            {
                if (type == PacketType.Hello) Accept(guest, reader);
                return;
            }
            PlayerInfo player = Players[peer];
            switch (type)
            {
                case PacketType.WorldRequest:
                    guest.WantsWorld = true; // sent by TickHost, not more often than every 10 seconds
                    return;
                case PacketType.WorldReady:
                    Transfer.Forget(peer);
                    if (_modulesActive) Items.SendHolders(peer);
                    Creatures.Arrived(peer, !player.IsInWorld);
                    if (!player.IsInWorld)
                    {
                        player.IsInWorld = true;
                        Broadcast(Protocol.Packet(PacketType.WorldReady).Int(peer).ToArray(), peer);
                        Notify(player.Name + " is here.");
                    }
                    return;
                case PacketType.Chat:
                    string text = Text.Clean(reader.String(), 200);
                    if (text.Length == 0 || guest.ChatBudget < 1f) return;
                    guest.ChatBudget -= 1f;
                    if (MultiplayerApi.AllowChat(player, text)) PublishChat(player, text);
                    return;
                case PacketType.ModMessage: MultiplayerApi.Deliver(peer, reader); return;
                case PacketType.PupLocks: Creatures.ReadLocks(peer, reader); return; // also counts while a new world is on its way
                case PacketType.PlayerState:
                case PacketType.Marker:
                case PacketType.Preview:
                case PacketType.Interact:
                case PacketType.Mama:
                    People.Handle(type, peer, reader);
                    return;
            }
            if (!Protocol.IsWorldChange(type) && !Protocol.IsWorldState(type)) return;
            // A guest that is about to receive a new world still sends changes to its old one. Drop them.
            if (!player.IsInWorld || !_modulesActive || Transfer.IsReceiving(peer)) return;
            Dispatch(type, peer, reader);
        }

        private void ReceiveAsGuest(PacketType type, ByteReader reader, byte[] data)
        {
            if (_buffering && Protocol.IsWorldChange(type))
            {
                _pendingChanges.Add(data);
                return;
            }
            PlayerInfo player;
            switch (type)
            {
                case PacketType.Challenge: AnswerChallenge(reader); return;
                case PacketType.Welcome: ReadWelcome(reader); return;
                case PacketType.Reject: Stop(Text.Clean(reader.String(), 300)); return;
                case PacketType.PlayerJoined:
                    player = ReadPlayer(reader);
                    Players[player.Id] = player;
                    Notify(player.Name + " is joining.");
                    MultiplayerApi.RaiseJoined(player);
                    return;
                case PacketType.PlayerLeft: RemovePlayer(reader.Int()); return;
                case PacketType.PupOwners: Creatures.ReadOwners(reader); return;
                case PacketType.WorldReady:
                    if (Players.TryGetValue(reader.Int(), out player))
                    {
                        player.IsInWorld = true;
                        Notify(player.Name + " is here.");
                    }
                    return;
                case PacketType.PlayerPings:
                    int count = reader.Count(6);
                    for (int i = 0; i < count; i++)
                    {
                        int id = reader.Int(), ping = reader.UShort();
                        if (Players.TryGetValue(id, out player)) player.Ping = ping;
                    }
                    return;
                case PacketType.Chat:
                    if (Players.TryGetValue(reader.Int(), out player)) ShowChat(player, Text.Clean(reader.String(), 200));
                    return;
                case PacketType.ModMessage: MultiplayerApi.Deliver(Protocol.HostId, reader); return;
                case PacketType.PlayerState:
                case PacketType.Marker:
                case PacketType.Preview:
                case PacketType.Social:
                case PacketType.Mama:
                    People.Handle(type, Protocol.HostId, reader);
                    return;
                case PacketType.WorldMark:
                    BeginBuffering(reader.String());
                    return;
                case PacketType.WorldBegin:
                case PacketType.WorldChunk:
                case PacketType.WorldEnd:
                    if (State == SessionState.Downloading) Transfer.Receive(type, reader);
                    return;
                case PacketType.WorldFailed:
                    WorldUnavailable(Text.Clean(reader.String(), 200));
                    return;
            }
            if (State == SessionState.InWorld && _modulesActive) Dispatch(type, Protocol.HostId, reader);
        }

        private void Dispatch(PacketType type, int sender, ByteReader reader)
        {
            Applying++;
            try
            {
                for (int i = 0; i < _modules.Length; i++) if (_modules[i].Handle(type, sender, reader)) return;
            }
            finally
            {
                Applying--;
                if (Applying == 0) Items.RemoveSideEffects();
            }
        }

        // ------------------------------------------------------------------
        // Handshake
        // ------------------------------------------------------------------

        private void Greet(int peer)
        {
            byte[] nonce = Guid.NewGuid().ToByteArray();
            _guests[peer] = new Guest { Id = peer, Nonce = nonce, ConnectedAt = Time.unscaledTime };
            Send(peer, Protocol.Packet(PacketType.Challenge).Int(Protocol.Version).Int(GameAccess.GameBuild)
                .String(MultiplayerApi.ModVersion).Bool(_password.Length > 0).Blob(nonce).ToArray());
        }

        private static string Hash(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] input = Encoding.UTF8.GetBytes(text);
                return Text.Hex(sha.ComputeHash(input), 32);
            }
        }

        private static string ProvePassword(byte[] nonce, string password) { return Hash(Text.Hex(nonce, nonce.Length) + password); }

        private void AnswerChallenge(ByteReader reader)
        {
            if (State != SessionState.Connecting) return;
            int protocol = reader.Int(), build = reader.Int();
            string version = Text.Clean(reader.String(), 20);
            bool needsPassword = reader.Bool();
            byte[] nonce = reader.Blob();
            if (protocol != Protocol.Version)
            {
                Stop("The host uses multiplayer mod " + version + ", you have " + MultiplayerApi.ModVersion + ". Install the same version.");
                return;
            }
            if (build != 0 && GameAccess.GameBuild != 0 && build != GameAccess.GameBuild)
            {
                Stop("The host plays game build " + build + ", you have build " + GameAccess.GameBuild + ". Both need the same build.");
                return;
            }
            if (needsPassword && _sessionPassword.Length == 0)
            {
                Stop("This world needs a password.");
                return;
            }
            // The host only sees a hash of the key, so it cannot use it to pose as this player elsewhere.
            ByteWriter hello = Protocol.Packet(PacketType.Hello).String(Config.PlayerName).String(ModConfig.Hex(Config.PlayerColor))
                .String(Hash("player" + Config.PlayerKey)).String(ProvePassword(nonce, _sessionPassword)).String(Instance);
            _mods.WriteList(hello);
            Send(Protocol.HostId, hello.ToArray());
        }

        private void Accept(Guest guest, ByteReader reader)
        {
            string name = Text.PlayerName(reader.String());
            Color color = ParseColor(reader.String());
            string key = reader.String();
            string proof = reader.String();
            string instance = Text.Clean(reader.String(), 32);
            string problem = null;
            if (key.Length != 64 || !IsHex(key)) problem = "Your game sent invalid data.";
            else if (_password.Length > 0 && proof != ProvePassword(guest.Nonce, _password)) problem = "Wrong password.";
            if (problem == null)
            {
                // The same running game joining again means its old connection is dead, even if nobody noticed yet.
                // Another game with the same key (a copied settings file) is turned away, so that two of them
                // cannot keep pushing each other out.
                Guest old = null;
                foreach (Guest other in _guests.Values)
                {
                    if (other == guest || other.KeyHash != key) continue;
                    if (instance.Length > 0 && other.Instance == instance) old = other;
                    else problem = "You are already in this world.";
                }
                if (problem == null && old != null) Refuse(old.Id, "You joined again.");
            }
            if (problem == null)
                problem = Players.Count >= Config.MaxPlayers ? "This world is full." : _mods.Compare(reader) ?? MultiplayerApi.RefuseJoin(name, key);
            if (problem != null)
            {
                Refuse(guest.Id, problem);
                return;
            }

            guest.KeyHash = key;
            guest.Family = Hash("family" + key).Substring(0, 24);
            guest.Instance = instance;
            guest.Accepted = true;
            PlayerInfo player = new PlayerInfo { Id = guest.Id, Name = UniqueName(name), Color = color, Ping = -1 };
            Vector3 spawn;
            bool hasSpawn = ProfileStore.TryLoad(WorldName, key, out spawn);
            ByteWriter welcome = Protocol.Packet(PacketType.Welcome).Int(guest.Id).String(WorldName).Bool(hasSpawn).Vector3(spawn)
                .UShort((ushort)Players.Count);
            foreach (PlayerInfo other in Players.Values) WritePlayer(welcome, other);
            Players[guest.Id] = player;
            Send(guest.Id, welcome.String(player.Name).ToArray());

            ByteWriter joined = Protocol.Packet(PacketType.PlayerJoined);
            WritePlayer(joined, player);
            Broadcast(joined.ToArray(), guest.Id);
            Notify(player.Name + " is joining.");
            MultiplayerApi.RaiseJoined(player);
            Transfer.QueueFor(guest.Id, "");
        }

        private void ReadWelcome(ByteReader reader)
        {
            if (State != SessionState.Connecting) return;
            LocalId = reader.Int();
            WorldName = Text.WorldName(reader.String());
            _hasSpawn = reader.Bool();
            _spawn = reader.Vector3();
            int count = reader.Count(10);
            for (int i = 0; i < count; i++)
            {
                PlayerInfo player = ReadPlayer(reader);
                Players[player.Id] = player;
                if (_wasHere) MultiplayerApi.RaiseJoined(player); // back after a lost connection
            }
            Players[LocalId] = new PlayerInfo
            {
                Id = LocalId, Name = Text.PlayerName(reader.String()), Color = Config.PlayerColor, IsLocal = true
            };
            SetState(SessionState.Downloading);
        }

        private string UniqueName(string name)
        {
            string candidate = name;
            for (int number = 2; ; number++)
            {
                bool taken = false;
                foreach (PlayerInfo player in Players.Values) taken |= string.Equals(player.Name, candidate, StringComparison.OrdinalIgnoreCase);
                if (!taken) return candidate;
                candidate = name + " " + number;
            }
        }

        private static void WritePlayer(ByteWriter writer, PlayerInfo player)
        {
            writer.Int(player.Id).String(player.Name).String(ModConfig.Hex(player.Color)).Bool(player.IsInWorld);
        }

        private static PlayerInfo ReadPlayer(ByteReader reader)
        {
            return new PlayerInfo
            {
                Id = reader.Int(), Name = Text.PlayerName(reader.String()), Color = ParseColor(reader.String()), IsInWorld = reader.Bool(), Ping = -1
            };
        }

        private static bool IsHex(string text)
        {
            for (int i = 0; i < text.Length; i++) if ("0123456789abcdefABCDEF".IndexOf(text[i]) < 0) return false;
            return true;
        }

        private static Color ParseColor(string hex)
        {
            if (hex.Length != 6 || !IsHex(hex)) return ModConfig.Presets[0];
            int rgb = Convert.ToInt32(hex, 16);
            return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
        }

        private void RemoveGuest(int peer, string reason)
        {
            Guest guest;
            if (!_guests.TryGetValue(peer, out guest)) return;
            PlayerInfo player;
            if (guest.Accepted && Players.TryGetValue(peer, out player)) SaveProfile(guest, player);
            _guests.Remove(peer);
            Transfer.Forget(peer);
            Actions.Remove(peer);
            Items.ReleaseOwner(peer);
            Creatures.ReleaseOwner(peer);
            if (!guest.Accepted) return;
            Log.Info("Player " + peer + " left: " + reason);
            RemovePlayer(peer);
            Broadcast(Protocol.Packet(PacketType.PlayerLeft).Int(peer).ToArray());
        }

        private void RemovePlayer(int id)
        {
            PlayerInfo player;
            if (!Players.TryGetValue(id, out player) || player.IsLocal) return;
            Players.Remove(id);
            People.Remove(id);
            Notify(player.Name + " left.");
            MultiplayerApi.RaiseLeft(player);
        }

        // ------------------------------------------------------------------
        // Guest: receiving a world
        // ------------------------------------------------------------------

        private void BeginBuffering(string reason)
        {
            // The changes from here on belong to the new world, not to the one on screen.
            _pendingChanges.Clear();
            _buffering = true;
            bool resync = State == SessionState.InWorld;
            if (resync && World.playerController != null && World.playerController.IsPossessing)
                _returnTo = World.playerController.CachedInstancePosition;
            if (resync && reason.Length > 0) Notify(Text.Clean(reason, 100));
            EndModules();
            Transfer.BeginReceive(resync || _wasHere);
            SetState(SessionState.Downloading);
        }

        private void WorldUnavailable(string reason)
        {
            Stop("The host could not send the world: " + reason);
        }

        public void WorldDownloaded()
        {
            Plugin.Instance.Menu.CloseBook();
            SetState(SessionState.LoadingWorld);
        }

        /// <summary>The game finished loading the host's world.</summary>
        public void WorldLoaded()
        {
            bool first = !_wasHere;
            if (first) EnterWorld();
            else
            {
                _gameSession = GameSession.Instance;
                SetState(SessionState.InWorld);
                BeginModules();
                _wasSleeping = false;
            }
            Items.MapLoadedItems(Transfer.ItemIds);
            Creatures.MapLoadedCreatures(Transfer.CreatureIds);
            ReplayChanges();

            // After a lost connection the host says where we were.
            if (_tries > 0 && _hasSpawn) _returnTo = _spawn;
            PlayerInfo host;
            if (_returnTo.HasValue) TeleportLocalPlayer(_returnTo.Value);
            else if (_hasSpawn) TeleportLocalPlayer(_spawn);
            else if (Players.TryGetValue(Protocol.HostId, out host) && People.HasPosition(host.Id))
                TeleportLocalPlayer(host.Position + new Vector3(1.2f, 0.2f, 0f));
            _returnTo = null;
            People.Mamas.WorldLoaded();
            Players[LocalId].IsInWorld = true;
            Send(Protocol.HostId, Protocol.Packet(PacketType.WorldReady).ToArray());
            if (first) Notify("Welcome to " + WorldName + "!");
            else if (_tries > 0) Notify("You are back.");
            _tries = 0;
        }

        private void ReplayChanges()
        {
            _buffering = false;
            for (int i = 0; i < _pendingChanges.Count; i++)
            {
                try { Dispatch((PacketType)_pendingChanges[i][0], Protocol.HostId, new ByteReader(_pendingChanges[i], 1)); }
                catch (Exception ex) { Log.Error("Replaying " + (PacketType)_pendingChanges[i][0] + " failed", ex); }
            }
            _pendingChanges.Clear();
        }
    }
}
