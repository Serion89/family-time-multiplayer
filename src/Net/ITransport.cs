namespace FamilyTimeMP
{
    public enum TransportEventType { Connected, Data, Disconnected }

    public struct TransportEvent
    {
        public TransportEventType Type;
        public int PeerId;
        /// <summary>The packet, for <see cref="TransportEventType.Data"/>.</summary>
        public byte[] Data;
        /// <summary>A sentence for the player, for <see cref="TransportEventType.Disconnected"/>.</summary>
        public string Reason;
    }

    /// <summary>
    /// Moves packets between machines. The default is <see cref="TcpTransport"/>. A mod can supply another one
    /// (a relay, Steam sockets, ...) with <see cref="MultiplayerApi.UseTransport"/>.
    /// Packets must arrive complete and in order. All members are called from the main thread.
    /// </summary>
    public interface ITransport
    {
        /// <summary>Starts accepting players. Peer ids given to them must be 2 or higher and unique in a session.</summary>
        bool StartServer(int port, int maxPeers, out string error);

        /// <summary>Starts connecting without blocking. Reports Connected or Disconnected through <see cref="Poll"/>, with peer id 1.</summary>
        void StartClient(string address, int port);

        void Stop();

        /// <summary>
        /// Queues a packet. A droppable packet may be refused when the connection is congested.
        /// Returns false when it was not queued.
        /// </summary>
        bool Send(int peerId, byte[] packet, bool droppable);

        /// <summary>Closes a connection after sending everything queued, then <paramref name="lastPacket"/> when it is not null.</summary>
        void Disconnect(int peerId, byte[] lastPacket);

        /// <summary>Returns the next event, or false when there is none.</summary>
        bool Poll(out TransportEvent transportEvent);

        /// <summary>Bytes waiting to be sent. The world download uses this to pace itself.</summary>
        int QueuedBytes(int peerId);

        /// <summary>Round trip time in milliseconds, or -1 when unknown.</summary>
        int GetPing(int peerId);
    }
}
