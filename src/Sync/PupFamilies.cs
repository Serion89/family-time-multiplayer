using System.Collections.Generic;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>A few words over a pup.</summary>
    internal sealed class PupLine
    {
        public string Text;
        public Vector3 Position;
        public float Until;
    }

    /// <summary>
    /// Every pup belongs to one player. Only this player can call and command it, and this player's game leads it,
    /// so there it behaves as in the normal game. Everybody may pick it up, and to them it says "Uncle!".
    ///
    /// The host knows the owners. A pup of a player who is not here is looked after by the host. On every machine
    /// the pups of others are locked with the game's own lock, which keeps them out of calls, orders and work.
    /// </summary>
    internal sealed partial class CreatureSync
    {
        private const float BirthSeconds = 180f, LineSeconds = 2f, LineDelay = 0.25f, LinePause = 2.5f, OwnersInterval = 0.25f;

        private readonly Dictionary<ushort, int> _ownerOf = new Dictionary<ushort, int>();   // guest: pups that are not the host's
        private readonly Dictionary<ushort, bool> _locks = new Dictionary<ushort, bool>();   // guest: its own pups, and which it locked
        private readonly List<Creature> _relocked = new List<Creature>();                    // guest: to tell the host
        private readonly List<Handle> _toLock = new List<Handle>(), _toFree = new List<Handle>();
        private readonly List<string> _parents = new List<string>();                          // host: who gets the pups of this night
        private readonly List<int> _starters = new List<int>();                               // host: players to look at for a first pup
        private readonly List<Creature> _talking = new List<Creature>();
        private readonly List<PupLine> _lines = new List<PupLine>();
        private readonly PupVoice _voice = new PupVoice();
        private int _friendPups, _awake, _nextParent;
        private bool _ownersDue;
        private float _ownersAt, _birthsUntil;

        /// <summary>"Uncle!" is off until its sound is good enough.</summary>
        internal static readonly bool SaysUncle = false;

        /// <summary>What pups say right now.</summary>
        public List<PupLine> Lines { get { return _lines; } }

        /// <summary>How often a pup said "Uncle!" here, and whether it can be heard. For diagnostics.</summary>
        public int UnclesSaid { get; private set; }

        public bool CanSpeak { get { return _voice.IsReady; } }

        /// <summary>How many of the local player's pups do not sleep in a bed.</summary>
        public int AwakePups { get { return _awake; } }

        /// <summary>How many pups a player has.</summary>
        public int PupsOf(int player)
        {
            int count = 0;
            for (int i = 0; i < _all.Count; i++) if (IsPup(_all[i]) && _all[i].OwnerId == player) count++;
            return count;
        }

        private bool IsPup(Creature c) { return c.Template == _pupTemplate; }

        private bool IsOwn(Creature c) { return IsPup(c) && c.OwnerId == Session.LocalId; }

        // Another player has it in the hand.
        private bool CarriedByOther(Creature c, float now)
        {
            return c.TargetCarried && now - c.TargetTime < CreatureRules.ClaimSeconds && !_inHand.Contains(c.Handle);
        }

        // ---- Owners ----

        // A new session of the host, or another world.
        private void OpenFamilies()
        {
            Dictionary<string, List<FamilyBook.Pup>> known = PupLedger.Open(CaptureFamilies, ReleaseLocks);
            if (known == null || known.Count == 0) return;
            // Only these pups are looked at until a guest comes.
            GameAccess.GetStoredCreatures(_store);
            foreach (KeyValuePair<string, List<FamilyBook.Pup>> family in known)
            {
                for (int i = 0; i < family.Value.Count; i++)
                {
                    ushort h = family.Value[i].Handle;
                    Handle handle = ToHandle(h);
                    GameAccess.StoredCreature away;
                    Creature c = null;
                    if (!handle.isNull && _byHandle[h] == null && _gat.IsHandleValid(handle) && _gat.GetTemplateIndexFromHandle(handle) == _pupTemplate) c = Add(FreeId(h), h, _pupTemplate);
                    else if (_store.TryGetValue(h, out away) && away.Template == _pupTemplate && !IsStored(h))
                    {
                        c = Add(FreeId(h), h, _pupTemplate, true);
                        c.Position = away.Position;
                    }
                    if (c == null) continue;
                    Give(c, family.Key);
                    c.LockWanted = family.Value[i].Locked;
                }
            }
            _idle = _friendPups == 0;
            Log.Info("Pups of friends in this world: " + _friendPups + ".");
        }

        private void CloseFamilies()
        {
            if (Session.IsHost) PupLedger.Close();
            ReleaseLocks();
            _parents.Clear();
            _starters.Clear();
            _talking.Clear();
            _lines.Clear();
            _voice.Reset();
            _relocked.Clear();
            _birthsUntil = 0f;
            _awake = 0;
        }

        /// <summary>The session is over, so the ids of this host mean nothing any more.</summary>
        public void ForgetOwners()
        {
            _ownerOf.Clear();
            _locks.Clear();
        }

        private Dictionary<string, List<FamilyBook.Pup>> CaptureFamilies()
        {
            Dictionary<string, List<FamilyBook.Pup>> families = new Dictionary<string, List<FamilyBook.Pup>>();
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (c.OwnerKey == null) continue;
                List<FamilyBook.Pup> pups;
                if (!families.TryGetValue(c.OwnerKey, out pups)) families[c.OwnerKey] = pups = new List<FamilyBook.Pup>();
                pups.Add(new FamilyBook.Pup { Handle = c.Handle, Locked = c.LockWanted });
            }
            return families;
        }

        // Host: a pup gets an owner. Null is the host.
        private void Give(Creature c, string key)
        {
            if (!IsPup(c) || c.OwnerKey == key) return;
            if (c.OwnerKey == null) _friendPups++;
            else if (key == null) _friendPups--;
            c.OwnerKey = key;
            c.OwnerId = Session.PlayerOfFamily(key);
            _ownersDue = true;
        }

        // Host: a pup that nobody made on purpose. After a night it is one of the pups that were born.
        private void Adopt(Creature c)
        {
            if (!IsPup(c) || _parents.Count == 0 || Time.unscaledTime > _birthsUntil) return;
            Give(c, _parents[_nextParent++ % _parents.Count]);
        }

        /// <summary>Host: the night starts. The pups of this night go in turn to those whose Wolf Mama is in bed.</summary>
        public void NightBegins(List<int> players)
        {
            _parents.Clear();
            for (int i = 0; i < players.Count; i++) _parents.Add(Session.FamilyOf(players[i]));
            _birthsUntil = Time.unscaledTime + BirthSeconds;
        }

        /// <summary>Host: a guest is in the world now. It needs to know the owners, and pups of its own.</summary>
        public void Arrived(int player, bool first)
        {
            _ownersDue = true;
            if (first && !_starters.Contains(player)) _starters.Add(player);
        }

        private void GiveStarters()
        {
            for (int i = _starters.Count - 1; i >= 0; i--)
            {
                PlayerInfo player;
                int id = _starters[i];
                if (!Session.Players.TryGetValue(id, out player))
                {
                    _starters.RemoveAt(i);
                    continue;
                }
                if (_idle || !player.IsInWorld || !Session.People.HasPosition(id) || Session.Transfer.IsReceiving(id)) continue;
                _starters.RemoveAt(i);
                string key = Session.FamilyOf(id);
                int pups = Session.Config.StarterPups;
                for (int k = 0; k < _all.Count && pups > 0; k++) if (_all[k].OwnerKey == key && IsPup(_all[k])) pups = 0;
                if (pups <= 0 || key == null || _pupTemplate < 0) continue;
                for (int k = 0; k < pups; k++)
                {
                    float angle = (k + 0.5f) / pups * 6.2831853f;
                    Vector3 place = player.Position + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * 0.8f;
                    if (World.heightfield != null) place.y = Mathf.Max(place.y, World.heightfield.GetWorldHeight(place.x, place.z));
                    Creature c = Create(CreatureRules.NoId, _pupTemplate, place, angle * 57.29578f + 180f, false);
                    Session.SendWorld(WriteCreated(c));
                    Give(c, key);
                }
                Log.Info(player.Name + " got " + pups + " pups.");
            }
        }

        private void ShareOwners(float now)
        {
            // Players come and go. Whoever is here has their own pups, the host has the rest.
            for (int i = 0; _friendPups > 0 && i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (c.OwnerKey == null) continue;
                int owner = Session.PlayerOfFamily(c.OwnerKey);
                if (owner == c.OwnerId) continue;
                c.OwnerId = owner;
                _ownersDue = true;
            }
            if (!_ownersDue || now < _ownersAt) return;
            _ownersDue = false;
            _ownersAt = now + OwnersInterval;
            if (!Session.HasGuests) return;
            int count = 0;
            ByteWriter packet = Protocol.Packet(PacketType.PupOwners).UShort(0);
            for (int i = 0; i < _all.Count; i++)
            {
                if (_all[i].OwnerId == Protocol.HostId || !IsPup(_all[i])) continue;
                packet.UShort(_all[i].Id).UShort((ushort)_all[i].OwnerId).Bool(_all[i].LockWanted);
                count++;
            }
            Session.Broadcast(packet.SetUShort(1, (ushort)count).ToArray());
        }

        /// <summary>Guest: every pup that is not the host's. Also comes while the world is loading.</summary>
        public void ReadOwners(ByteReader reader)
        {
            int count = reader.Count(5);
            _ownerOf.Clear();
            for (int i = 0; i < count; i++)
            {
                ushort id = reader.UShort();
                int owner = _ownerOf[id] = reader.UShort();
                bool locked = reader.Bool();
                // The host tells what it kept. From then on this game knows better.
                if (owner == Session.LocalId && !_locks.ContainsKey(id)) _locks[id] = locked;
            }
            for (int i = 0; i < _all.Count; i++) _all[i].OwnerId = OwnerOf(_all[i].Id);
        }

        private int OwnerOf(ushort id)
        {
            int owner;
            return _ownerOf.TryGetValue(id, out owner) ? owner : Protocol.HostId;
        }

        /// <summary>Host: a guest locked or unlocked some of its own pups. Kept for its next copy of the world.</summary>
        public void ReadLocks(int sender, ByteReader reader)
        {
            int count = reader.Count(3);
            for (int i = 0; i < count; i++)
            {
                ushort id = reader.UShort();
                bool locked = reader.Bool();
                Creature c;
                if (_byId.TryGetValue(id, out c) && IsPup(c) && c.OwnerKey != null && c.OwnerKey == Session.FamilyOf(sender)) c.LockWanted = locked;
            }
        }

        private void ShareLocks()
        {
            if (_relocked.Count == 0) return;
            ByteWriter packet = Protocol.Packet(PacketType.PupLocks).UShort((ushort)_relocked.Count);
            for (int i = 0; i < _relocked.Count; i++) packet.UShort(_relocked[i].Id).Bool(_relocked[i].LockWanted);
            if (Session.SendWorld(packet)) _relocked.Clear();
        }

        // A pup of the local player. Its lock is the player's own, and has to outlive a new copy of the world.
        private void KeepLock(Creature c, Handle handle, bool locked)
        {
            if (!c.LockKnown)
            {
                bool kept;
                if (!Session.IsHost && _locks.TryGetValue(c.Id, out kept)) c.LockWanted = kept;
                // The host's own pups have their locks from the save.
                else if (c.OwnerKey == null && !c.Locked) c.LockWanted = locked;
                c.LockKnown = true;
            }
            else if (!c.Locked)
            {
                if (locked == c.LockWanted) return;
                c.LockWanted = locked;
                if (Session.IsHost) return;
                _locks[c.Id] = locked;
                _relocked.Add(c);
                return;
            }
            c.Locked = false;
            if (locked != c.LockWanted) (c.LockWanted ? _toLock : _toFree).Add(handle);
        }

        // ---- Every pass ----

        private void TickFamilies(float now)
        {
            if (Session.IsHost) ShareOwners(now);
            CommandOwnershipService ownership = World.commandOwnershipService;
            GATStationManager stations = World.gatStationManager;
            bool saving = GameAccess.IsSerializerBusy || Session.Transfer.IsSaving;
            _toLock.Clear();
            _toFree.Clear();
            _awake = 0;
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (!IsPup(c) || c.Stored || c.Gone) continue;
                Handle handle = ToHandle(c.Handle);
                if (!_gat.IsHandleValid(handle)) continue;
                bool own = c.OwnerId == Session.LocalId;
                if (own && (stations == null || !stations.IsHandleAssignedToSleepingStation(handle))) _awake++;
                Greet(c, now);
                if (saving || ownership == null) continue;
                bool locked = ownership.IsCommandLocked(handle);
                if (own)
                {
                    KeepLock(c, handle, locked);
                    continue;
                }
                // Again every pass: the game's own keys can take a lock away.
                if (!locked) _toLock.Add(handle);
                c.Locked = true;
            }
            ShareLocks();
            if (_toFree.Count > 0) ownership.SetCommandLocked(_toFree.ToArray(), false);
            if (_toLock.Count > 0) ownership.SetCommandLocked(_toLock.ToArray(), true);
        }

        /// <summary>Takes the mod's own locks away, so that they do not get into a save. The next pass sets them again.</summary>
        public void ReleaseLocks()
        {
            CommandOwnershipService ownership = World.commandOwnershipService;
            _toFree.Clear();
            for (int i = 0; i < _all.Count; i++)
            {
                Creature c = _all[i];
                if (!c.Locked) continue;
                c.Locked = c.LockKnown = false;
                if (!c.Stored && !c.Gone && _gat != null && _gat.IsHandleValid(ToHandle(c.Handle))) _toFree.Add(ToHandle(c.Handle));
            }
            if (ownership != null && _toFree.Count > 0) ownership.SetCommandLocked(_toFree.ToArray(), false);
        }

        // ---- "Uncle!" ----

        // Every machine sees who holds which pup, so nothing has to be sent.
        private void Greet(Creature c, float now)
        {
            int holder = _inHand.Contains(c.Handle) ? Session.LocalId : CarriedByOther(c, now) ? c.Controller : 0;
            bool stranger = SaysUncle && CreatureRules.SaysUncle(holder, c.OwnerId);
            if (stranger && !c.WithStranger && now >= c.SpeaksAgain)
            {
                c.SpeaksAgain = now + LinePause;
                c.SpeakAt = now + LineDelay;
                if (!_talking.Contains(c)) _talking.Add(c);
            }
            c.WithStranger = stranger;
        }

        // Every frame.
        private void TickLines(float dt)
        {
            float now = Time.unscaledTime;
            if (SaysUncle && _pupTemplate >= 0 && (Session.HasGuests || !Session.IsHost)) _voice.Tick(_gat.GetTemplateEntries()[_pupTemplate].template);
            for (int i = _talking.Count - 1; i >= 0; i--)
            {
                Creature c = _talking[i];
                bool here = !c.Stored && !c.Gone && _byHandle[c.Handle] == c;
                if (here && c.Line == null && now >= c.SpeakAt)
                {
                    c.Line = new PupLine { Text = "Uncle!", Position = c.Position, Until = now + LineSeconds };
                    _lines.Add(c.Line);
                    UnclesSaid++;
                    if (_voice.Say(c.Position + Vector3.up * 0.5f)) GameAccess.MoveMouth(ToHandle(c.Handle), AudioGroupEnum.UPPIES);
                }
                if (c.Line != null) c.Line.Position = Vector3.Lerp(c.Line.Position, c.Position, 1f - Mathf.Exp(-15f * dt));
                if (here && (c.Line == null || now < c.Line.Until)) continue;
                if (c.Line != null) _lines.Remove(c.Line);
                c.Line = null;
                _talking.RemoveAt(i);
            }
        }
    }
}
