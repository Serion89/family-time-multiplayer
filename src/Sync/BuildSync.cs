using System.Collections.Generic;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Placed building parts and blueprints.</summary>
    internal sealed class BuildSync : SyncModule
    {
        // A station part that was just removed. Whether that is a removal or a change of state shows a moment later.
        private struct Held { public int Family, Template, Number; public Vector3Int Cell; public BuildPart.Rotation Rotation; }

        private BuildPartManager _parts;
        private BuildPlanManager _plans;
        private readonly List<Held> _held = new List<Held>();
        private int _unlocked, _toUnlock; // blueprints, one bit per construction material

        public BuildSync(Session session) : base(session) { }

        public override void Begin()
        {
            _parts = World.buildPartManager;
            _plans = World.buildPlanManager;
            if (_parts != null)
            {
                _parts.onBuildPartCreated += OnPartCreated;
                _parts.onBuildPartRemoved += OnPartRemoved;
                _parts.onBlueprintProgressChanged += OnUnlocked;
                _unlocked = GameAccess.UnlockedMaterials;
            }
            if (_plans != null)
            {
                _plans.onBuildPlanCreated += OnPlanCreated;
                _plans.onBuildPlanRemoved += OnPlanRemoved;
                _plans.onBuildPlanConstructed += OnPlanRemoved;
            }
        }

        public override void End()
        {
            if ((object)_parts != null)
            {
                _parts.onBuildPartCreated -= OnPartCreated;
                _parts.onBuildPartRemoved -= OnPartRemoved;
                _parts.onBlueprintProgressChanged -= OnUnlocked;
            }
            if ((object)_plans != null)
            {
                _plans.onBuildPlanCreated -= OnPlanCreated;
                _plans.onBuildPlanRemoved -= OnPlanRemoved;
                _plans.onBuildPlanConstructed -= OnPlanRemoved;
            }
            _parts = null;
            _plans = null;
            _held.Clear();
            _unlocked = _toUnlock = 0;
        }

        // Blueprints somebody found are everybody's.
        private void OnUnlocked()
        {
            if (!Session.IsLocalAction) return;
            int now = GameAccess.UnlockedMaterials, fresh = now & ~_unlocked;
            _unlocked |= now;
            if (fresh != 0) Session.SendWorld(Protocol.Packet(PacketType.BlueprintUnlock).Int(fresh));
        }

        private void Unlock()
        {
            // The game ignores unlocks while it is saving.
            if (_parts == null || (World.worldSerializer != null && World.worldSerializer.IsBusy)) return;
            int mask = _toUnlock;
            _toUnlock = 0;
            _unlocked |= mask; // before the game's event, so that it is not sent back
            for (int i = 0; i < 31; i++) if ((mask & (1 << i)) != 0) _parts.UnlockConstructionMaterial((ConstructionMaterial)i);
        }

        public override void Tick(float dt)
        {
            if (_toUnlock != 0) Unlock();
            for (int i = 0; i < _held.Count; i++)
            {
                Held held = _held[i];
                if (held.Family == StationSync.Door && GameAccess.InTransition(held.Cell, held.Rotation)) continue;
                _held.RemoveAt(i--);
                Session.Actions.Note(KeyOf(PacketType.BuildPart, held.Template, held.Cell, held.Rotation), Session.LocalId);
                Session.SendWorld(Write(PacketType.BuildPart, false, held.Template, held.Cell, held.Rotation, held.Number));
            }
        }

        private void OnPartCreated(BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (!Session.IsLocalAction) return;
            int template = _parts.GetTemplateIndex(part);
            int family = Session.Stations.Family(part);
            for (int i = 0; family != 0 && i < _held.Count; i++)
            {
                Held held = _held[i];
                if (held.Family != family || held.Cell != cell || held.Rotation != rotation) continue;
                _held.RemoveAt(i);
                // The contents of cauldrons and wells travel as state. A door sends one change of state.
                if (family == StationSync.Door && held.Template != template) Session.Stations.SendDoor(cell, rotation, held.Template, template);
                return;
            }
            Session.Actions.Forget(KeyOf(PacketType.BuildPart, template, cell, rotation));
            Session.Actions.Note(Actions.Key(Actions.Made, Cell.Pack(cell)), Session.LocalId);
            Send(PacketType.BuildPart, true, template, cell, rotation);
        }

        private void OnPartRemoved(BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (!Session.IsLocalAction) return;
            int template = _parts.GetTemplateIndex(part);
            int family = Session.Stations.Family(part);
            // The frame that stands in while a door swings is nobody's business.
            if (family == StationSync.DoorGap && GameAccess.InTransition(cell, rotation)) return;
            if (family != 0 && family != StationSync.DoorGap && template >= 0)
            {
                _held.Add(new Held { Family = family, Template = template, Cell = cell, Rotation = rotation, Number = Session.Actions.Current });
                return;
            }
            Session.Actions.Note(KeyOf(PacketType.BuildPart, template, cell, rotation), Session.LocalId);
            Send(PacketType.BuildPart, false, template, cell, rotation);
        }

        private void OnPlanCreated(BuildPlanManager.BuildPlan plan)
        {
            // It may be gone again already, and then there is nothing to tell.
            if (!Session.IsLocalAction || GameAccess.FindPlan(plan.templateIndex, plan.gridPosition, plan.rotation) == null) return;
            Session.Actions.Forget(KeyOf(PacketType.BuildPlan, plan.templateIndex, plan.gridPosition, plan.rotation));
            Send(PacketType.BuildPlan, true, plan.templateIndex, plan.gridPosition, plan.rotation);
        }

        // Finishing a blueprint also raises the "part created" or "item spawned" event, so the others
        // only have to remove the blueprint. Completing it there too would build everything twice.
        private void OnPlanRemoved(BuildPlanManager.BuildPlan plan)
        {
            if (!Session.IsLocalAction) return;
            Session.Actions.Note(KeyOf(PacketType.BuildPlan, plan.templateIndex, plan.gridPosition, plan.rotation), Session.LocalId);
            Send(PacketType.BuildPlan, false, plan.templateIndex, plan.gridPosition, plan.rotation);
        }

        private static long KeyOf(PacketType type, int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            return Actions.Key(type == PacketType.BuildPart ? Actions.Part : Actions.Plan, Cell.Pack(cell), template, (int)rotation);
        }

        private void Send(PacketType type, bool create, int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (template >= 0) Session.SendWorld(Write(type, create, template, cell, rotation));
        }

        private ByteWriter Write(PacketType type, bool create, int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            return Write(type, create, template, cell, rotation, Session.Actions.Current);
        }

        private static ByteWriter Write(PacketType type, bool create, int template, Vector3Int cell, BuildPart.Rotation rotation, int number)
        {
            return Protocol.Packet(type).Bool(create).UShort((ushort)template).Int(cell.x).Int(cell.y).Int(cell.z).Byte((byte)rotation)
                .Int(number);
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type == PacketType.BlueprintUnlock)
            {
                int mask = reader.Int(), valid = 0;
                for (int i = 0; i < 31; i++)
                    if (BlueprintProgress.IsDiscoverable((ConstructionMaterial)i)) valid |= mask & (1 << i);
                _toUnlock |= valid;
                if (Session.IsHost && valid != 0) Session.SendWorld(Protocol.Packet(type).Int(valid), sender);
                return true;
            }
            if (type != PacketType.BuildPart && type != PacketType.BuildPlan) return false;
            bool create = reader.Bool();
            int template = reader.UShort();
            Vector3Int cell = new Vector3Int(reader.Int(), reader.Int(), reader.Int());
            BuildPart.Rotation rotation = (BuildPart.Rotation)(reader.Byte() & 3);
            int number = reader.Int();
            if (_parts == null || _plans == null || template >= _parts.BuildPartTemplates.Count || !Cell.IsCellCoordInBounds(cell)) return true;
            BuildPart part = _parts.BuildPartTemplates[template];
            if (part == null) return true;
            // A station may be in another state here than on the machine that removed it.
            if (!create && type == PacketType.BuildPart && !_parts.IsBuildPartPlaced(part, cell, rotation))
            {
                BuildPart other = Session.Stations.PartAt(Session.Stations.Family(part), cell, rotation);
                if (other != null)
                {
                    part = other;
                    template = _parts.GetTemplateIndex(other);
                }
            }

            if (Session.IsHost) ApplyFromGuest(type, sender, create, template, part, cell, rotation, number);
            else if (!Apply(type, create, template, part, cell, rotation)) Log.Warn("No room here for the host's " + (type == PacketType.BuildPart ? "part " : "blueprint ") + part.name + " at " + cell + ".");
            return true;
        }

        private void ApplyFromGuest(PacketType type, int sender, bool create, int template, BuildPart part, Vector3Int cell,
            BuildPart.Rotation rotation, int number)
        {
            Actions actions = Session.Actions;
            Actions.Record record = actions.Get(sender, number);
            bool there = Exists(type, template, part, cell, rotation);
            if (!MayBuild(sender) || record.Refused)
            {
                actions.Refuse(record);
                // Put the guest's screen right.
                if (create ? !there : there) Tell(sender, type, !create, template, cell, rotation);
                return;
            }
            long key = KeyOf(type, template, cell, rotation), made = Actions.Key(Actions.Made, Cell.Pack(cell));
            if (create && !there)
            {
                // Two walls in the same place: the one that was there first stays.
                if (type == PacketType.BuildPart && actions.Taken(made, sender) && Overlaps(part, cell, rotation))
                {
                    Tell(sender, type, false, template, cell, rotation);
                    actions.Refuse(record);
                    return;
                }
                if (!Apply(type, true, template, part, cell, rotation))
                {
                    Tell(sender, type, false, template, cell, rotation);
                    // The guest may have had no room for ours while its own was in the way.
                    if (type == PacketType.BuildPlan)
                        foreach (BuildPlanManager.BuildPlan plan in GameAccess.PlansAt(cell))
                            Tell(sender, type, true, plan.templateIndex, plan.gridPosition, plan.rotation);
                    return;
                }
                record.Add(new Actions.Created { Plan = type == PacketType.BuildPlan, Template = template, Cell = cell, Rotation = rotation });
                actions.Forget(key);
                if (type == PacketType.BuildPart) actions.Note(made, sender);
            }
            else if (!create && there)
            {
                Apply(type, false, template, part, cell, rotation);
                actions.Note(key, sender);
            }
            else if (!create && actions.Taken(key, sender))
            {
                actions.Refuse(record); // somebody else was first
                return;
            }
            Session.SendWorld(Write(type, create, template, cell, rotation), sender);
        }

        internal void Tell(int guest, PacketType type, bool create, int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            Session.Send(guest, Write(type, create, template, cell, rotation).ToArray());
        }

        private bool Exists(PacketType type, int template, BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            return type == PacketType.BuildPart ? _parts.IsBuildPartPlaced(part, cell, rotation) : GameAccess.FindPlan(template, cell, rotation) != null;
        }

        /// <summary>Makes the world match. False when the game refuses to create it.</summary>
        private bool Apply(PacketType type, bool create, int template, BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (Exists(type, template, part, cell, rotation) == create) return true;
            if (type == PacketType.BuildPart)
            {
                if (create) return _parts.CreateBuildPart(template, cell, rotation);
                _parts.RemoveBuildPart(template, cell, rotation);
                return true;
            }
            if (create) return GameAccess.ShowPlan(template, cell, rotation);
            _plans.RemoveBuildPlan(GameAccess.FindPlan(template, cell, rotation));
            return true;
        }

        private static bool Overlaps(BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (World.blockManager == null) return false;
            Matrix4x4 placement = part.GetPlacementMatrix(cell, rotation);
            for (int i = 0; i < part.CollisionShapeCount; i++)
            {
                Matrix4x4 shape = placement * part.GetCollisionShape(i);
                if (World.blockManager.BoxEncapsulates(shape.GetPosition(), shape.rotation, shape.lossyScale, 0.5f)) return true;
            }
            return false;
        }

        /// <summary>Host: removes what a refused action had built.</summary>
        public void Undo(Actions.Created created)
        {
            if (_parts == null || _plans == null || created.Template >= _parts.BuildPartTemplates.Count) return;
            PacketType type = created.Plan ? PacketType.BuildPlan : PacketType.BuildPart;
            BuildPart part = _parts.BuildPartTemplates[created.Template];
            if (part == null || !Exists(type, created.Template, part, created.Cell, created.Rotation)) return;
            Apply(type, false, created.Template, part, created.Cell, created.Rotation);
            Session.SendWorld(Write(type, false, created.Template, created.Cell, created.Rotation));
        }
    }
}
