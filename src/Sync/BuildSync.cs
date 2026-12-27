using System.Collections.Generic;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Placed building parts and blueprints.</summary>
    internal sealed class BuildSync : SyncModule
    {
        private BuildPartManager _parts;
        private BuildPlanManager _plans;

        public BuildSync(Session session) : base(session) { }

        public override void Begin()
        {
            _parts = World.buildPartManager;
            _plans = World.buildPlanManager;
            if (_parts != null)
            {
                _parts.onBuildPartCreated += OnPartCreated;
                _parts.onBuildPartRemoved += OnPartRemoved;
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
            }
            if ((object)_plans != null)
            {
                _plans.onBuildPlanCreated -= OnPlanCreated;
                _plans.onBuildPlanRemoved -= OnPlanRemoved;
                _plans.onBuildPlanConstructed -= OnPlanRemoved;
            }
            _parts = null;
            _plans = null;
        }

        private void OnPartCreated(BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (Session.IsLocalAction) Send(PacketType.BuildPart, true, _parts.GetTemplateIndex(part), cell, rotation, 0);
        }

        private void OnPartRemoved(BuildPart part, Vector3Int cell, BuildPart.Rotation rotation)
        {
            if (Session.IsLocalAction) Send(PacketType.BuildPart, false, _parts.GetTemplateIndex(part), cell, rotation, 0);
        }

        private void OnPlanCreated(BuildPlanManager.BuildPlan plan)
        {
            if (Session.IsLocalAction) Send(PacketType.BuildPlan, true, plan.templateIndex, plan.gridPosition, plan.rotation, 0);
        }

        // Finishing a blueprint also raises the "part created" or "item spawned" event, so the others
        // only have to remove the blueprint. Completing it there too would build everything twice.
        private void OnPlanRemoved(BuildPlanManager.BuildPlan plan)
        {
            if (Session.IsLocalAction) Send(PacketType.BuildPlan, false, plan.templateIndex, plan.gridPosition, plan.rotation, 0);
        }

        private void Send(PacketType type, bool create, int template, Vector3Int cell, BuildPart.Rotation rotation, int except)
        {
            if (template >= 0) Session.SendWorld(Write(type, create, template, cell, rotation), except);
        }

        private static ByteWriter Write(PacketType type, bool create, int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            return Protocol.Packet(type).Bool(create).UShort((ushort)template).Int(cell.x).Int(cell.y).Int(cell.z).Byte((byte)rotation);
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type != PacketType.BuildPart && type != PacketType.BuildPlan) return false;
            bool create = reader.Bool();
            int template = reader.UShort();
            Vector3Int cell = new Vector3Int(reader.Int(), reader.Int(), reader.Int());
            BuildPart.Rotation rotation = (BuildPart.Rotation)(reader.Byte() & 3);
            if (_parts == null || _plans == null || template >= _parts.BuildPartTemplates.Count || !Cell.IsCellCoordInBounds(cell)) return true;
            BuildPart part = _parts.BuildPartTemplates[template];
            if (part == null) return true;

            if (!MayBuild(sender))
            {
                // Undo it on the guest's screen.
                Session.Send(sender, Write(type, !create, template, cell, rotation).ToArray());
                return true;
            }
            if (Session.IsHost) Send(type, create, template, cell, rotation, sender);

            if (type == PacketType.BuildPart)
            {
                bool placed = _parts.IsBuildPartPlaced(part, cell, rotation);
                if (create && !placed) _parts.CreateBuildPart(template, cell, rotation);
                else if (!create && placed) _parts.RemoveBuildPart(template, cell, rotation);
            }
            else
            {
                BuildPlanManager.BuildPlan plan = GameAccess.FindPlan(template, cell, rotation);
                if (create && plan == null) _plans.CreateBuildPlan(template, cell, rotation, 1f);
                else if (!create && plan != null) _plans.RemoveBuildPlan(plan);
            }
            return true;
        }
    }
}
