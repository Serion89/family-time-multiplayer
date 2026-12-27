namespace FamilyTimeMP
{
    /// <summary>
    /// Packet ids. The first byte of every packet. Values are part of the wire format:
    /// never reuse or renumber one, and raise <see cref="Protocol.Version"/> when a payload changes.
    /// </summary>
    internal enum PacketType : byte
    {
        // Handshake
        Challenge = 1,      // host -> client
        Hello = 2,          // client -> host
        Welcome = 3,        // host -> client
        Reject = 4,         // host -> client
        PlayerJoined = 5,   // host -> client
        PlayerLeft = 6,     // host -> client
        PlayerPings = 7,    // host -> client

        // Players
        PlayerState = 10,
        Chat = 11,
        FamilyCall = 12,

        // World snapshot
        WorldRequest = 20,  // client -> host
        WorldMark = 21,     // host -> client: buffer every world change from here on
        WorldBegin = 22,
        WorldChunk = 23,
        WorldEnd = 24,
        WorldFailed = 25,
        WorldReady = 26,    // client -> host

        // World changes (reliable, buffered while a client loads)
        BuildPart = 30,
        BuildPlan = 31,
        Heights = 32,
        Effects = 33,
        Props = 34,
        ItemSpawn = 35,
        ItemRemove = 36,
        ItemGrab = 37,
        ItemRelease = 38,
        CreatureRemove = 40,
        CreatureHunger = 41,
        CreatureName = 42,
        CreatureCreated = 43, // client -> host
        CreatureMapped = 44,  // host -> client

        // World state (latest value wins, may be dropped)
        ItemMoves = 50,
        CreatureStates = 51,
        TimeState = 52,

        // Third-party mods
        ModMessage = 60
    }

    internal static class Protocol
    {
        public const int Version = 2;
        public const int DefaultPort = 7777;
        public const int DiscoveryPort = 7778;
        public const int MaxPacketBytes = 1024 * 1024;
        public const int WorldChunkBytes = 32 * 1024;
        public const long MaxWorldBytes = 1024L * 1024L * 1024L;
        public const int HostId = 1;
        public const int PlayerLimit = 32;

        /// <summary>World changes that must be replayed after a client finishes loading a snapshot.</summary>
        public static bool IsWorldChange(PacketType type)
        {
            return type >= PacketType.BuildPart && type <= PacketType.CreatureMapped;
        }

        public static bool IsWorldState(PacketType type)
        {
            return type >= PacketType.ItemMoves && type <= PacketType.TimeState;
        }

        public static ByteWriter Packet(PacketType type)
        {
            return new ByteWriter().Byte((byte)type);
        }
    }
}
