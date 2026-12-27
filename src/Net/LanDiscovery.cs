using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

namespace FamilyTimeMP
{
    internal sealed class LanGame
    {
        public string Id;
        public string WorldName;
        public string HostName;
        public string Address;
        public int Port;
        public int Players;
        public int MaxPlayers;
        public bool HasPassword;
        public int Protocol;
        public int LastSeenTick;
    }

    /// <summary>
    /// Finds games on the local network. The host broadcasts a small UDP beacon that contains its own
    /// addresses, because the game's stripped Socket class cannot report who sent a datagram.
    /// </summary>
    internal sealed class LanDiscovery
    {
        private const int Magic = 0x504D5446; // "FTMP"
        private const float BeaconInterval = 1.5f;
        private const int ExpireMs = 6000;

        private readonly Dictionary<string, LanGame> _games = new Dictionary<string, LanGame>();
        private readonly string _beaconId = Guid.NewGuid().ToString("N");
        private Socket _listener;
        private readonly Dictionary<string, Socket> _senders = new Dictionary<string, Socket>();
        private float _nextBeacon;

        public void StartListening()
        {
            if (_listener != null) return;
            try
            {
                Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, 1);
                socket.Bind(new IPEndPoint(IPAddress.Any, Protocol.DiscoveryPort));
                _listener = socket;
                Thread thread = new Thread(delegate () { ListenLoop(socket); });
                thread.IsBackground = true;
                thread.Name = "FamilyTimeMP discovery";
                thread.Start();
            }
            catch (SocketException ex)
            {
                Log.Warn("LAN discovery is unavailable: " + ex.Message);
            }
        }

        public void StopListening()
        {
            Socket socket = _listener;
            _listener = null;
            if (socket != null) socket.Close();
            lock (_games) _games.Clear();
        }

        public List<LanGame> GetGames()
        {
            List<LanGame> result = new List<LanGame>();
            lock (_games)
            {
                foreach (LanGame game in _games.Values)
                {
                    if (unchecked(Environment.TickCount - game.LastSeenTick) < ExpireMs) result.Add(game);
                }
            }
            result.Sort(delegate (LanGame a, LanGame b) { return string.CompareOrdinal(a.HostName + a.Id, b.HostName + b.Id); });
            return result;
        }

        public void Broadcast(string worldName, string hostName, int port, int players, int maxPlayers, bool hasPassword)
        {
            if (Time.unscaledTime < _nextBeacon) return;
            _nextBeacon = Time.unscaledTime + BeaconInterval;
            // Once per network adapter, each time with the address of that adapter. This way the game also shows
            // up in virtual networks such as Hamachi or Radmin VPN, and always with an address that works there.
            List<string> addresses = LocalAddresses.Get();
            for (int i = 0; i < addresses.Count; i++)
            {
                byte[] beacon = new ByteWriter().Int(Magic).Int(Protocol.Version).String(_beaconId).String(worldName).String(hostName)
                    .String(addresses[i]).UShort((ushort)port).Byte((byte)players).Byte((byte)maxPlayers).Bool(hasPassword).ToArray();
                Socket sender = null;
                try
                {
                    if (!_senders.TryGetValue(addresses[i], out sender))
                    {
                        sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                        sender.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Broadcast, 1);
                        sender.Bind(new IPEndPoint(IPAddress.Parse(addresses[i]), 0));
                        sender.Connect(new IPEndPoint(IPAddress.Broadcast, Protocol.DiscoveryPort));
                        _senders[addresses[i]] = sender;
                    }
                    sender.Send(beacon, 0, beacon.Length, SocketFlags.None);
                }
                catch (SocketException)
                {
                    // This network is gone or allows no broadcasts. Try again with a new socket next time.
                    if (sender != null) sender.Close();
                    _senders.Remove(addresses[i]);
                }
            }
        }

        public void StopBroadcast()
        {
            foreach (Socket sender in _senders.Values) sender.Close();
            _senders.Clear();
        }

        private void ListenLoop(Socket socket)
        {
            byte[] buffer = new byte[2048];
            while (_listener == socket)
            {
                try
                {
                    int count = socket.Receive(buffer, 0, buffer.Length, SocketFlags.None);
                    byte[] data = new byte[count];
                    Buffer.BlockCopy(buffer, 0, data, 0, count);
                    Read(data);
                }
                catch (System.IO.InvalidDataException) { /* not one of ours */ }
                catch (Exception)
                {
                    if (_listener != socket) return;
                    Thread.Sleep(200);
                }
            }
        }

        private void Read(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            if (reader.Int() != Magic) return;
            LanGame game = new LanGame { Protocol = reader.Int() };
            game.Id = reader.String();
            game.WorldName = Text.Clean(reader.String(), 32);
            game.HostName = Text.Clean(reader.String(), 20);
            game.Address = reader.String();
            game.Port = reader.UShort();
            game.Players = reader.Byte();
            game.MaxPlayers = reader.Byte();
            game.HasPassword = reader.Bool();
            game.LastSeenTick = Environment.TickCount;
            IPAddress ignored;
            if (game.Id == _beaconId || !IPAddress.TryParse(game.Address, out ignored)) return;
            lock (_games)
            {
                // The same game can arrive through several networks. Stay with one address while it is alive.
                LanGame known;
                if (_games.TryGetValue(game.Id, out known) && known.Address != game.Address
                    && unchecked(Environment.TickCount - known.LastSeenTick) < ExpireMs) return;
                if (_games.Count < 64 || _games.ContainsKey(game.Id)) _games[game.Id] = game;
            }
        }
    }

    internal static class LocalAddresses
    {
        private static List<string> _cached = new List<string>();
        private static int _cachedTick;

        /// <summary>IPv4 addresses of this computer, the one friends most likely need first.</summary>
        public static List<string> Get()
        {
            if (_cached.Count > 0 && unchecked(Environment.TickCount - _cachedTick) < 15000) return _cached;
            List<string> result = new List<string>();
            string preferred = GetRouteAddress();
            if (preferred != null) result.Add(preferred);
            try
            {
                IPAddress[] all = Dns.GetHostAddresses(Dns.GetHostName());
                for (int i = 0; i < all.Length; i++)
                {
                    string text = all[i].ToString();
                    if (all[i].AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(all[i])
                        && !text.StartsWith("169.254.") && !result.Contains(text)) result.Add(text);
                }
            }
            catch (SocketException) { /* offline */ }
            _cached = result;
            _cachedTick = Environment.TickCount;
            return result;
        }

        /// <summary>The app that made this address, recognised by the range it uses. Null for normal networks.</summary>
        public static string VirtualNetwork(string address)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(address, out ip)) return null;
            byte[] bytes = ip.GetAddressBytes();
            if (bytes.Length != 4) return null;
            if (bytes[0] == 25) return "Hamachi";
            if (bytes[0] == 26) return "Radmin VPN";
            if (bytes[0] == 100 && bytes[1] >= 64 && bytes[1] < 128) return "Tailscale";
            return null;
        }

        // Connecting a UDP socket sends nothing, but makes the system choose the adapter it would use.
        private static string GetRouteAddress()
        {
            Socket socket = null;
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.Connect(new IPEndPoint(IPAddress.Parse("192.168.255.254"), 9));
                return ((IPEndPoint)socket.LocalEndPoint).Address.ToString();
            }
            catch (Exception) { return null; }
            finally { if (socket != null) socket.Close(); }
        }
    }
}
