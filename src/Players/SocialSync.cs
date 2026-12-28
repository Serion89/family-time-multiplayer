using System.Collections.Generic;
using family;
using GAT;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace FamilyTimeMP
{
    /// <summary>
    /// What players do with and next to each other: the tool in the hand, the preview of what someone is about to
    /// build, handing things over, high fives, lying down to sleep and what a marker points at.
    /// </summary>
    internal sealed class SocialSync
    {
        private const float Reach = 2.5f, HostReach = 3.5f, RaisedSeconds = 2f;
        private const float PreviewInterval = 0.2f, PreviewRepeat = 0.6f, PreviewSeconds = 1.1f;
        private const int Gave = 1, HighFive = 2, Raised = 3;

        private struct Ghost { public int Template; public Vector3Int Cell; public int Rotation; public float Until; public Matrix4x4 Placement; public Material Material; }
        private struct Hand { public int To; public float At; }

        private readonly Session _session;
        private readonly PlayerSync _people;
        private readonly Dictionary<int, Ghost> _ghosts = new Dictionary<int, Ghost>();
        private readonly Dictionary<int, Hand> _raised = new Dictionary<int, Hand>(); // host
        private readonly Dictionary<int, PlayerSync.Budget> _requests = new Dictionary<int, PlayerSync.Budget>(),
            _ownRequests = new Dictionary<int, PlayerSync.Budget>(), _previews = new Dictionary<int, PlayerSync.Budget>();
        private float _previewAt, _sentAt;
        private int _template = -1, _rotation;
        private Vector3Int _cell;
        private bool _atBedPrompt, _inBed;
        private Vector3 _bedAt;
        private int _bedDay;

        public SocialSync(Session session, PlayerSync people)
        {
            _session = session;
            _people = people;
        }

        // ---- The local player ----

        /// <summary>Tool (3 bits) and what <see cref="RemotePlayer"/> names, sent with the position.</summary>
        public byte LocalPose(PlayerController player)
        {
            Tool tool = player.CurrentTool;
            int pose = tool == null ? 0 : (int)tool.toolEnum & 7;
            if (pose != 0 && !PlayerController.showCursor.value && Mouse.current != null && Mouse.current.leftButton.isPressed) pose |= RemotePlayer.Using;
            if (_people.Night.InBed) pose |= RemotePlayer.Bedded;
            if (GameAccess.MamaInBed) pose |= RemotePlayer.MamaBedded;
            if (_session.Creatures.AwakePups > 0) pose |= RemotePlayer.AwakePups;
            if (Lying(player)) pose |= RemotePlayer.Asleep;
            return (byte)pose;
        }

        // The game has no lying pose of its own: the player is in bed while its question is open and after saying yes.
        private bool Lying(PlayerController player)
        {
            bool prompt = World.promptUI != null && World.promptUI.IsShowing;
            HandService hand = PlayerController.hand;
            BedManager bed;
            if (!prompt) _atBedPrompt = false;
            else if (hand != null && hand.LastWorldHit.interactivityData != null && World.buildPartManager != null
                && World.buildPartManager.TryGetLogicManager<BedManager>(hand.LastWorldHit.interactivityData, out bed)) _atBedPrompt = true;
            int day = World.dayManager == null ? 0 : World.dayManager.Day;
            if (GameSession.Instance != null && GameSession.Instance.IsSleeping)
            {
                if (!_inBed)
                {
                    _bedAt = player.CachedInstancePosition;
                    _bedDay = day;
                }
                _inBed = true;
            }
            else if (_inBed && (day != _bedDay || (player.CachedInstancePosition - _bedAt).sqrMagnitude > 4f)) _inBed = false;
            return _atBedPrompt || _inBed || _people.Night.InBed;
        }

        public void Tick(PlayerController player)
        {
            if (player == null || Time.unscaledTime < _previewAt) return;
            _previewAt = Time.unscaledTime + PreviewInterval;
            int template;
            Vector3Int cell;
            BuildPart.Rotation rotation;
            if (!GameAccess.TryGetPreview(player, out template, out cell, out rotation))
            {
                _template = -1;
                return;
            }
            // Only a change is sent, and now and then a sign that the preview is still there.
            if (template == _template && cell == _cell && (int)rotation == _rotation && Time.unscaledTime - _sentAt < PreviewRepeat) return;
            _template = template;
            _cell = cell;
            _rotation = (int)rotation;
            _sentAt = Time.unscaledTime;
            ByteWriter packet = Protocol.Packet(PacketType.Preview);
            if (_session.IsHost) _session.Broadcast(WritePreview(packet.Int(_session.LocalId), template, cell, (int)rotation).ToArray(), 0, true);
            else _session.Send(Protocol.HostId, WritePreview(packet, template, cell, (int)rotation).ToArray(), true);
        }

        private static ByteWriter WritePreview(ByteWriter writer, int template, Vector3Int cell, int rotation)
        {
            return writer.UShort((ushort)template).Int(cell.x).Int(cell.y).Int(cell.z).Byte((byte)rotation);
        }

        /// <summary>Draws the previews of the others. Called every frame.</summary>
        public void Draw()
        {
            if (_ghosts.Count == 0 || World.buildPartManager == null) return;
            Material preview, stencil;
            if (!GameAccess.TryGetPreviewMaterials(out preview, out stencil)) return;
            foreach (KeyValuePair<int, Ghost> pair in _ghosts)
            {
                Ghost ghost = pair.Value;
                if (Time.unscaledTime > ghost.Until || ghost.Material == null) continue;
                BuildPart part = World.buildPartManager.BuildPartTemplates[ghost.Template];
                for (int i = 0; part != null && i < part.MeshMaterialCount; i++)
                {
                    Mesh mesh = part.GetMesh(i);
                    if (mesh == null) continue;
                    Graphics.DrawMesh(mesh, ghost.Placement, stencil, 0, null, 0, null, ShadowCastingMode.Off, false);
                    Graphics.DrawMesh(mesh, ghost.Placement, ghost.Material, 0, null, 0, null, ShadowCastingMode.Off, false);
                }
            }
        }

        private void ReadPreview(int owner, ByteReader reader)
        {
            int template = reader.UShort();
            Vector3Int cell = new Vector3Int(reader.Int(), reader.Int(), reader.Int());
            int rotation = reader.Byte() & 3;
            BuildPartManager parts = World.buildPartManager;
            PlayerInfo info;
            if (parts == null || template >= parts.BuildPartTemplates.Count || parts.BuildPartTemplates[template] == null
                || !Cell.IsCellCoordInBounds(cell) || owner == _session.LocalId || !_session.Players.TryGetValue(owner, out info)) return;
            if (_session.IsHost)
            {
                if (!_session.Config.GuestsCanBuild || !PlayerSync.Spend(_previews, owner, 10f)) return;
                _session.Broadcast(WritePreview(Protocol.Packet(PacketType.Preview).Int(owner), template, cell, rotation).ToArray(), owner, true);
            }
            Ghost ghost;
            _ghosts.TryGetValue(owner, out ghost);
            if (ghost.Material == null)
            {
                Material preview, stencil;
                if (!GameAccess.TryGetPreviewMaterials(out preview, out stencil)) return;
                ghost.Material = new Material(preview);
                ghost.Material.color = new Color(info.Color.r, info.Color.g, info.Color.b, 0.4f);
                ghost.Template = -1;
            }
            if (ghost.Template != template || ghost.Cell != cell || ghost.Rotation != rotation)
                ghost.Placement = parts.BuildPartTemplates[template].GetPlacementMatrix(cell, (BuildPart.Rotation)rotation);
            ghost.Template = template;
            ghost.Cell = cell;
            ghost.Rotation = rotation;
            ghost.Until = Time.unscaledTime + PreviewSeconds;
            _ghosts[owner] = ghost;
        }

        // ---- Hand to hand ----

        /// <summary>The player in front of the local one, close enough to reach.</summary>
        public RemotePlayer Target()
        {
            Camera camera = Camera.main;
            PlayerInfo me;
            if (camera == null || !_session.Players.TryGetValue(_session.LocalId, out me)) return null;
            Vector3 eye = camera.transform.position, forward = camera.transform.forward;
            RemotePlayer found = null;
            float best = 0.82f;
            foreach (KeyValuePair<int, RemotePlayer> pair in _people.ById)
            {
                RemotePlayer remote = pair.Value;
                if (!remote.Visible || (remote.Position - me.Position).sqrMagnitude > Reach * Reach) continue;
                float aim = Vector3.Dot(forward, (remote.Position + Vector3.up * 1.2f - eye).normalized);
                if (aim <= best) continue;
                best = aim;
                found = remote;
            }
            return found;
        }

        public void Interact()
        {
            RemotePlayer target = _session.State == SessionState.InWorld ? Target() : null;
            if (target == null || !PlayerSync.Spend(_ownRequests, _session.LocalId)) return;
            int item = _session.Items.IdInHand();
            if (item == 0) _people.Gesture(PlayerSync.RaiseHand);
            if (_session.IsHost) Request(_session.LocalId, target.Info.Id, item);
            else _session.Send(Protocol.HostId, Protocol.Packet(PacketType.Interact).Int(target.Info.Id).Int(item).ToArray());
        }

        // Host: the only place that decides who gets what.
        private void Request(int from, int to, int item)
        {
            PlayerInfo a, b;
            if (from == to || !_session.Players.TryGetValue(from, out a) || !_session.Players.TryGetValue(to, out b)
                || !a.IsInWorld || !b.IsInWorld || (a.Position - b.Position).sqrMagnitude > HostReach * HostReach) return;
            if (item != 0)
            {
                if (!_session.Transfer.IsReceiving(to) && _session.Items.Give(from, to, item)) Announce(Gave, from, to);
                return;
            }
            Hand waiting;
            if (_raised.TryGetValue(to, out waiting) && waiting.To == from && Time.unscaledTime - waiting.At <= RaisedSeconds)
            {
                _raised.Remove(to);
                Announce(HighFive, to, from);
                return;
            }
            _raised[from] = new Hand { To = to, At = Time.unscaledTime };
            Announce(Raised, from, to);
        }

        private void Announce(int kind, int a, int b)
        {
            _session.Broadcast(Protocol.Packet(PacketType.Social).Byte((byte)kind).Int(a).Int(b).ToArray());
            Show(kind, a, b);
        }

        private void Show(int kind, int a, int b)
        {
            int me = _session.LocalId;
            PlayerInfo other;
            if ((a != me && b != me) || !_session.Players.TryGetValue(a == me ? b : a, out other)) return;
            if (kind == HighFive)
            {
                _people.Gesture(PlayerSync.HighFive);
                _session.Notify("High five with " + other.Name + "!");
            }
            else if (kind == Raised) _session.Notify(a == me ? "You hold up a hand." : other.Name + " holds up a hand. Look at them and press " + _session.Config.InteractKey + ".");
            else if (kind == Gave) _session.Notify(a == me ? "You hand it to " + other.Name + "." : other.Name + " hands you something.");
        }

        public void Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type == PacketType.Preview) ReadPreview(_session.IsHost ? sender : reader.Int(), reader);
            else if (type == PacketType.Interact)
            {
                int to = reader.Int(), item = reader.Int();
                if (_session.IsHost && PlayerSync.Spend(_requests, sender)) Request(sender, to, item);
            }
            else if (type == PacketType.Social && !_session.IsHost) Show(reader.Byte(), reader.Int(), reader.Int());
        }

        // ---- Markers ----

        /// <summary>What a marker points at, or "" when nothing is known.</summary>
        public string Describe(Vector3 eye, World.HitInfo hit)
        {
            Vector3 ray = hit.point - eye;
            float length = ray.magnitude;
            if (length > 0.01f)
            {
                ray /= length;
                foreach (KeyValuePair<int, RemotePlayer> pair in _people.ById)
                {
                    Vector3 body = pair.Value.Position + Vector3.up - eye;
                    float along = Vector3.Dot(body, ray);
                    if (pair.Value.Visible && along > 0f && along < length + 0.5f && (body - ray * along).sqrMagnitude < 0.36f) return pair.Value.Info.Name;
                }
            }
            string name = _session.Items.NameAt(hit.point) ?? _session.Creatures.NameAt(hit.point);
            if (name != null) return name;
            int template;
            Vector3Int cell;
            BuildPart.Rotation rotation;
            BuildPartManager parts = World.buildPartManager;
            if (parts == null || !parts.TryGetBuildPart(hit, out template, out cell, out rotation)) return "";
            return parts.BuildPartTemplates[template].displayName ?? "";
        }

        // ---- Leaving ----

        public void Remove(int id)
        {
            Ghost ghost;
            if (_ghosts.TryGetValue(id, out ghost) && ghost.Material != null) Object.Destroy(ghost.Material);
            _ghosts.Remove(id);
            _raised.Remove(id);
            _requests.Remove(id);
            _previews.Remove(id);
        }

        public void Reset()
        {
            foreach (Ghost ghost in _ghosts.Values) if (ghost.Material != null) Object.Destroy(ghost.Material);
            _ghosts.Clear();
            _raised.Clear();
            _requests.Clear();
            _ownRequests.Clear();
            _previews.Clear();
            _template = -1;
            _atBedPrompt = _inBed = false;
        }
    }
}
