using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace FamilyTimeMP
{
    /// <summary>
    /// TCP transport on raw sockets (TcpListener and UdpClient are stripped from the game).
    /// Frame: 4-byte little-endian length, then the packet. Keep-alive frames are answered on the
    /// network threads, so a player whose game freezes while loading a world is not dropped.
    /// </summary>
    public sealed class TcpTransport : ITransport
    {
        private const byte PingFrame = 255;
        private const byte PongFrame = 254;
        private const int ConnectTimeoutMs = 8000;
        private const int SilenceTimeoutMs = 30000;
        private const int PingIntervalMs = 2000;
        private const int DropAboveBytes = 256 * 1024;
        private const int CloseAboveBytes = 64 * 1024 * 1024;
        private const int IncomingLimitBytes = 32 * 1024 * 1024;

        private sealed class Peer
        {
            public int Id;
            public Socket Socket;
            public readonly Queue<byte[]> Outgoing = new Queue<byte[]>();
            public readonly AutoResetEvent Wake = new AutoResetEvent(false);
            public int OutgoingBytes;
            public int Closed;
            public volatile bool CloseWhenSent;
            public int LastReceiveTick = Environment.TickCount;
            public int Ping = -1;
        }

        // One running server or client. Threads keep a reference to theirs, so events
        // from a stopped session can never reach the next one.
        private sealed class Run
        {
            public volatile bool Active = true;
            public bool IsServer;
            public int MaxPeers;
            public Socket Listener;
            public int NextPeerId = Protocol.HostId + 1;
            public int IncomingBytes;
            public readonly Dictionary<int, Peer> Peers = new Dictionary<int, Peer>();
            public readonly Queue<TransportEvent> Events = new Queue<TransportEvent>();
        }

        private Run _run;
        private static long _sentBytes;

        /// <summary>Everything this game sent since it started. For measurements.</summary>
        internal static long SentBytes { get { return Interlocked.Read(ref _sentBytes); } }

        public bool StartServer(int port, int maxPeers, out string error)
        {
            Stop();
            error = null;
            Socket listener = null;
            try
            {
                listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                listener.Bind(new IPEndPoint(IPAddress.Any, port));
                listener.Listen(16);
            }
            catch (SocketException ex)
            {
                if (listener != null) listener.Close();
                error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? "Port " + port + " is already in use. Choose another port."
                    : "Could not open port " + port + ": " + ex.Message;
                return false;
            }
            Run run = new Run { IsServer = true, MaxPeers = maxPeers, Listener = listener };
            _run = run;
            StartThread("accept", delegate { AcceptLoop(run); });
            return true;
        }

        public void StartClient(string address, int port)
        {
            Stop();
            Run run = new Run();
            _run = run;
            StartThread("connect", delegate { Connect(run, address, port); });
        }

        public void Stop()
        {
            Run run = _run;
            _run = null;
            if (run == null) return;
            run.Active = false;
            if (run.Listener != null) CloseSocket(run.Listener);
            List<Peer> peers;
            lock (run)
            {
                peers = new List<Peer>(run.Peers.Values);
            }
            for (int i = 0; i < peers.Count; i++) Close(run, peers[i], null);
        }

        public bool Send(int peerId, byte[] packet, bool droppable)
        {
            Run run = _run;
            Peer peer = FindPeer(run, peerId);
            if (peer == null || peer.CloseWhenSent) return false;
            bool overflow = false;
            lock (peer.Outgoing)
            {
                if (droppable && peer.OutgoingBytes > DropAboveBytes) return false;
                if (peer.OutgoingBytes > CloseAboveBytes) overflow = true;
                else Enqueue(peer, packet);
            }
            if (overflow)
            {
                Close(run, peer, "The connection is too slow.");
                return false;
            }
            peer.Wake.Set();
            return true;
        }

        public void Disconnect(int peerId, byte[] lastPacket)
        {
            Peer peer = FindPeer(_run, peerId);
            if (peer == null) return;
            lock (peer.Outgoing)
            {
                if (lastPacket != null) Enqueue(peer, lastPacket);
                peer.CloseWhenSent = true;
            }
            peer.Wake.Set();
        }

        public bool Poll(out TransportEvent transportEvent)
        {
            Run run = _run;
            if (run != null)
            {
                lock (run.Events)
                {
                    if (run.Events.Count > 0)
                    {
                        transportEvent = run.Events.Dequeue();
                        if (transportEvent.Data != null) run.IncomingBytes -= transportEvent.Data.Length;
                        return true;
                    }
                }
            }
            transportEvent = default(TransportEvent);
            return false;
        }

        public int QueuedBytes(int peerId)
        {
            Peer peer = FindPeer(_run, peerId);
            if (peer == null) return 0;
            lock (peer.Outgoing) return peer.OutgoingBytes;
        }

        public int GetPing(int peerId)
        {
            Peer peer = FindPeer(_run, peerId);
            return peer == null ? -1 : peer.Ping;
        }

        private static Peer FindPeer(Run run, int peerId)
        {
            if (run == null) return null;
            lock (run)
            {
                Peer peer;
                return run.Peers.TryGetValue(peerId, out peer) ? peer : null;
            }
        }

        private static void Enqueue(Peer peer, byte[] packet)
        {
            peer.Outgoing.Enqueue(packet);
            peer.OutgoingBytes += packet.Length + 4;
        }

        private static void Raise(Run run, TransportEvent transportEvent)
        {
            lock (run.Events)
            {
                if (transportEvent.Data != null) run.IncomingBytes += transportEvent.Data.Length;
                run.Events.Enqueue(transportEvent);
            }
        }

        private static void StartThread(string name, ThreadStart body)
        {
            Thread thread = new Thread(body);
            thread.IsBackground = true;
            thread.Name = "FamilyTimeMP " + name;
            thread.Start();
        }

        private static void CloseSocket(Socket socket)
        {
            try { socket.Close(); }
            catch (Exception) { /* already closed */ }
        }

        private void AcceptLoop(Run run)
        {
            while (run.Active)
            {
                Socket socket;
                try { socket = run.Listener.Accept(); }
                catch (Exception)
                {
                    if (!run.Active) return;
                    Thread.Sleep(50);
                    continue;
                }
                int count;
                lock (run) count = run.Peers.Count;
                if (count >= run.MaxPeers)
                {
                    SendFullNotice(socket);
                    continue;
                }
                AddPeer(run, run.NextPeerId++, socket);
            }
        }

        private static void SendFullNotice(Socket socket)
        {
            StartThread("full", delegate
            {
                try { SendFrame(socket, Protocol.Packet(PacketType.Reject).String("This world is full.").ToArray()); }
                catch (Exception) { /* the player is gone */ }
                Thread.Sleep(500);
                CloseSocket(socket);
            });
        }

        private void Connect(Run run, string address, int port)
        {
            string failure = "Could not reach " + address + ":" + port + ". Check the address and that the host is running.";
            Socket socket = null;
            try
            {
                IPAddress ip = null;
                if (!IPAddress.TryParse(address, out ip))
                {
                    IPAddress[] found = Dns.GetHostAddresses(address);
                    for (int i = 0; i < found.Length && ip == null; i++)
                    {
                        if (found[i].AddressFamily == AddressFamily.InterNetwork) ip = found[i];
                    }
                }
                if (ip != null && ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    IAsyncResult attempt = socket.BeginConnect(new IPEndPoint(ip, port), null, null);
                    int waited = 0;
                    while (run.Active && waited < ConnectTimeoutMs && !attempt.AsyncWaitHandle.WaitOne(100, false)) waited += 100;
                    if (run.Active && attempt.IsCompleted)
                    {
                        socket.EndConnect(attempt);
                        AddPeer(run, Protocol.HostId, socket);
                        return;
                    }
                }
                else failure = "\"" + address + "\" is not a valid address.";
            }
            catch (Exception ex)
            {
                Log.Info("Connect to " + port + " failed: " + ex.Message);
            }
            if (socket != null) CloseSocket(socket);
            if (run.Active) Raise(run, new TransportEvent { Type = TransportEventType.Disconnected, PeerId = Protocol.HostId, Reason = failure });
        }

        private void AddPeer(Run run, int id, Socket socket)
        {
            socket.NoDelay = true;
            Peer peer = new Peer { Id = id, Socket = socket };
            lock (run) run.Peers[id] = peer;
            if (!run.Active)
            {
                Close(run, peer, null);
                return;
            }
            Raise(run, new TransportEvent { Type = TransportEventType.Connected, PeerId = id });
            StartThread("receive " + id, delegate { ReceiveLoop(run, peer); });
            StartThread("send " + id, delegate { SendLoop(run, peer); });
        }

        private static void Close(Run run, Peer peer, string reason)
        {
            if (Interlocked.Exchange(ref peer.Closed, 1) != 0) return;
            lock (run) run.Peers.Remove(peer.Id);
            CloseSocket(peer.Socket);
            peer.Wake.Set();
            if (run.Active && reason != null)
                Raise(run, new TransportEvent { Type = TransportEventType.Disconnected, PeerId = peer.Id, Reason = reason });
        }

        private static void SendLoop(Run run, Peer peer)
        {
            int lastPing = Environment.TickCount - PingIntervalMs;
            try
            {
                while (run.Active && peer.Closed == 0)
                {
                    int now = Environment.TickCount;
                    if (unchecked(now - lastPing) >= PingIntervalMs)
                    {
                        lastPing = now;
                        SendFrame(peer.Socket, new ByteWriter().Byte(PingFrame).Int(now).ToArray());
                        if (unchecked(now - peer.LastReceiveTick) > SilenceTimeoutMs)
                        {
                            Close(run, peer, "The connection timed out.");
                            return;
                        }
                    }
                    byte[] packet = null;
                    bool finished = false;
                    lock (peer.Outgoing)
                    {
                        if (peer.Outgoing.Count > 0) packet = peer.Outgoing.Dequeue();
                        else finished = peer.CloseWhenSent;
                    }
                    if (packet != null)
                    {
                        SendFrame(peer.Socket, packet);
                        lock (peer.Outgoing) peer.OutgoingBytes -= packet.Length + 4;
                    }
                    else if (finished)
                    {
                        // Give the other side time to read the last packet before the reset.
                        Thread.Sleep(300);
                        Close(run, peer, "Disconnected.");
                        return;
                    }
                    else peer.Wake.WaitOne(250);
                }
            }
            catch (Exception)
            {
                Close(run, peer, "The connection was lost.");
            }
        }

        private static void ReceiveLoop(Run run, Peer peer)
        {
            byte[] header = new byte[4];
            string reason = "The connection was closed.";
            try
            {
                while (run.Active && peer.Closed == 0)
                {
                    if (!ReadExact(peer.Socket, header)) break;
                    int length = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                    if (length < 1 || length > Protocol.MaxPacketBytes)
                    {
                        reason = "Invalid data received.";
                        break;
                    }
                    byte[] packet = new byte[length];
                    if (!ReadExact(peer.Socket, packet)) break;
                    peer.LastReceiveTick = Environment.TickCount;
                    if (packet[0] == PingFrame && length == 5)
                    {
                        packet[0] = PongFrame;
                        lock (peer.Outgoing) Enqueue(peer, packet);
                        peer.Wake.Set();
                        continue;
                    }
                    if (packet[0] == PongFrame && length == 5)
                    {
                        peer.Ping = Math.Max(0, unchecked(Environment.TickCount - new ByteReader(packet, 1).Int()));
                        continue;
                    }
                    Raise(run, new TransportEvent { Type = TransportEventType.Data, PeerId = peer.Id, Data = packet });
                    // Stop reading while the game is behind, so TCP slows the sender down.
                    while (run.Active && peer.Closed == 0 && Volatile.Read(ref run.IncomingBytes) > IncomingLimitBytes)
                    {
                        peer.LastReceiveTick = Environment.TickCount;
                        Thread.Sleep(10);
                    }
                }
            }
            catch (Exception)
            {
                reason = "The connection was lost.";
            }
            Close(run, peer, reason);
        }

        // Send and Ping frames of one peer are written by its send thread only.
        private static void SendFrame(Socket socket, byte[] packet)
        {
            byte[] frame = new byte[packet.Length + 4];
            frame[0] = (byte)packet.Length;
            frame[1] = (byte)(packet.Length >> 8);
            frame[2] = (byte)(packet.Length >> 16);
            frame[3] = (byte)(packet.Length >> 24);
            Buffer.BlockCopy(packet, 0, frame, 4, packet.Length);
            int sent = 0;
            while (sent < frame.Length)
            {
                int count = socket.Send(frame, sent, frame.Length - sent, SocketFlags.None);
                if (count <= 0) throw new SocketException();
                sent += count;
            }
            Interlocked.Add(ref _sentBytes, frame.Length);
        }

        private static bool ReadExact(Socket socket, byte[] buffer)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int count = socket.Receive(buffer, read, buffer.Length - read, SocketFlags.None);
                if (count <= 0) return false;
                read += count;
            }
            return true;
        }
    }
}
