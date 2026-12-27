namespace FamilyTimeMP
{
    /// <summary>
    /// Keeps one kind of world state equal on all machines. Modules run only while the local player is in
    /// the shared world: Begin and End also surround every world load.
    /// </summary>
    internal abstract class SyncModule
    {
        protected readonly Session Session;

        protected SyncModule(Session session) { Session = session; }

        /// <summary>Subscribe to game events and read the current state.</summary>
        public abstract void Begin();

        /// <summary>Unsubscribe and forget everything. The game objects may already be destroyed.</summary>
        public abstract void End();

        public virtual void Tick(float dt) { }

        /// <summary>
        /// Applies a packet. Returns false when it belongs to another module. As host, the module also
        /// passes accepted changes on to the other guests.
        /// </summary>
        public abstract bool Handle(PacketType type, int sender, ByteReader reader);

        /// <summary>Host: true when guests may change buildings, terrain and plants.</summary>
        protected bool MayBuild(int sender) { return !Session.IsHost || Session.Config.GuestsCanBuild; }
    }
}
