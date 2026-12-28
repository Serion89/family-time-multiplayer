using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Copies the whole world from the host to a guest. The host saves a snapshot without interrupting play and
    /// streams the file. Every change after the WorldMark packet is buffered by the guest and replayed when the
    /// game has loaded the snapshot, so nothing is lost in between.
    /// </summary>
    internal sealed class WorldTransfer
    {
        private const string SectionId = "familytimemp.ids";
        private const int Window = 512 * 1024;
        private const float LoadTimeout = 180f;

        private sealed class Upload
        {
            public byte[] World;
            public byte[] Ids;
            public int Offset = -1; // -1: the header is not sent yet
        }

        private readonly Session _session;

        // Host
        private readonly HashSet<int> _waiting = new HashSet<int>();
        private readonly Dictionary<int, Upload> _uploads = new Dictionary<int, Upload>();
        private readonly HashSet<int> _receiving = new HashSet<int>();
        private readonly List<int> _finished = new List<int>();
        private string _reason = "";
        private bool _saving;
        private int _attempts;
        private GameObject _marker;

        // Guest
        private FileStream _file;
        private string _path;
        private long _received;
        private long _total;
        private bool _downloaded;
        private bool _loadStarted;
        private float _loadSince;
        private GameSession _loadingSession;

        public List<int> ItemIds = new List<int>();
        public List<CreatureSync.Known> CreatureIds = new List<CreatureSync.Known>();

        /// <summary>The guest already has a world and gets a newer copy.</summary>
        public bool IsResync { get; private set; }

        public WorldTransfer(Session session) { _session = session; }

        public bool IsBusy { get { return _saving || _uploads.Count > 0; } }

        /// <summary>The mod itself is saving the world, for a file or for a guest.</summary>
        public bool IsSaving { get { return _saving; } }

        public float Progress { get { return _total <= 0 ? 0f : Mathf.Clamp01((float)_received / _total); } }

        public float ReceivedMegabytes { get { return _received / 1048576f; } }

        public float TotalMegabytes { get { return _total / 1048576f; } }

        // ------------------------------------------------------------------
        // Saving
        // ------------------------------------------------------------------

        /// <summary>Saves without fade or pause menu. The callback gets the path that was written.</summary>
        public void SaveQuietly(string path, string fallbackName, Action<bool, string> done)
        {
            _saving = true;
            _session.Creatures.ReleaseLocks();
            // Bowls and rods in the hands of pups cannot be saved. The game drops them one frame earlier, too.
            if (World.commandService != null) World.commandService.DropHeldItemsForSave();
            Plugin.Instance.RunLater(0f, delegate
            {
                try
                {
                    if (GameAccess.IsSerializerBusy) throw new InvalidOperationException("Another save is running.");
                    GameAccess.SaveQuietly(path, fallbackName, delegate (bool ok, string written)
                    {
                        _saving = false;
                        done(ok, written);
                    });
                }
                catch (Exception ex)
                {
                    _saving = false;
                    Log.Error("Saving failed", ex);
                    done(false, path);
                }
            });
        }

        // ------------------------------------------------------------------
        // Host
        // ------------------------------------------------------------------

        public void QueueFor(int guest, string reason)
        {
            _waiting.Add(guest);
            if (reason.Length > 0) _reason = reason;
            _uploads.Remove(guest);
        }

        /// <summary>The guest has not confirmed its latest world yet, so changes it sends belong to an old one.</summary>
        public bool IsReceiving(int guest) { return _receiving.Contains(guest); }

        public void Forget(int guest)
        {
            _receiving.Remove(guest);
            if (_session.IsConnected(guest)) return;
            _waiting.Remove(guest);
            _uploads.Remove(guest);
        }

        public void TickHost()
        {
            if (_waiting.Count > 0 && !_saving && !GameAccess.IsSerializerBusy && GameSession.Instance.IsPlaying) StartSnapshot();
            if (_uploads.Count == 0) return;
            _finished.Clear();
            foreach (KeyValuePair<int, Upload> pair in _uploads) if (Continue(pair.Key, pair.Value)) _finished.Add(pair.Key);
            for (int i = 0; i < _finished.Count; i++) _uploads.Remove(_finished[i]);
        }

        private void StartSnapshot()
        {
            List<int> guests = new List<int>(_waiting);
            _waiting.Clear();
            byte[] mark = Protocol.Packet(PacketType.WorldMark).String(_reason).ToArray();
            _reason = "";
            for (int i = 0; i < guests.Count; i++)
            {
                _session.Send(guests[i], mark);
                _session.MarkFollowing(guests[i]);
                _receiving.Add(guests[i]);
            }

            // Item ids must be read in the same instant in which the game saves the items. A temporary section
            // that sorts directly behind "rigid.transforms" (140) does exactly that.
            byte[] ids = null;
            if (GameAccess.CanEmbedSection)
            {
                _marker = new GameObject("FamilyTimeMP snapshot");
                World.worldSerializer.Register(SectionId, _marker.AddComponent<SnapshotMarker>(), 141,
                    delegate (MemoryStream stream) { ids = WriteIds(); return Empty(); },
                    delegate (MemoryStream stream) { return Empty(); }, delegate { });
            }
            else ids = WriteIds();

            string path = Path.Combine(Plugin.Folder, "host-snapshot.family");
            float started = Time.realtimeSinceStartup;
            SaveQuietly(path, "MP_Host_Snapshot", delegate (bool ok, string written)
            {
                GameAccess.UnregisterSection(SectionId);
                if (_marker != null) UnityEngine.Object.Destroy(_marker);
                byte[] world = null;
                try { if (ok && ids != null) world = File.ReadAllBytes(written); File.Delete(written); }
                catch (IOException ex) { Log.Error("Reading the snapshot failed", ex); }
                if (world == null) { SnapshotFailed(guests); return; }
                _attempts = 0;
                Log.Info("Snapshot: " + (world.Length / 1048576f).ToString("0.0") + " MB in "
                    + (Time.realtimeSinceStartup - started).ToString("0.00") + " s for " + guests.Count + " player(s).");
                for (int i = 0; i < guests.Count; i++)
                {
                    if (_session.IsConnected(guests[i]) && !_waiting.Contains(guests[i])) _uploads[guests[i]] = new Upload { World = world, Ids = ids };
                }
            });
        }

        private void SnapshotFailed(List<int> guests)
        {
            if (++_attempts < 4)
            {
                // For example a save by the host at the same moment.
                Plugin.Instance.RunLater(1f, delegate
                {
                    for (int i = 0; i < guests.Count; i++) if (_session.IsConnected(guests[i])) _waiting.Add(guests[i]);
                });
                return;
            }
            _attempts = 0;
            byte[] failed = Protocol.Packet(PacketType.WorldFailed).String("saving failed on the host.").ToArray();
            for (int i = 0; i < guests.Count; i++)
            {
                _receiving.Remove(guests[i]);
                _session.Send(guests[i], failed);
            }
        }

        private static IEnumerator Empty() { yield break; }

        private byte[] WriteIds()
        {
            List<int> items = _session.Items.CaptureIds();
            List<CreatureSync.Known> creatures = _session.Creatures.CaptureIds();
            ByteWriter writer = new ByteWriter().Int(items.Count);
            for (int i = 0; i < items.Count; i++) writer.Int(items[i]);
            writer.Int(creatures.Count);
            for (int i = 0; i < creatures.Count; i++)
                writer.UShort(creatures[i].Id).UShort(creatures[i].Handle).Byte(creatures[i].Template).Vector3(creatures[i].Position);
            return writer.ToArray();
        }

        // Fills the send window. Returns true when everything is sent.
        private bool Continue(int guest, Upload upload)
        {
            if (!_session.IsConnected(guest)) return true;
            if (upload.Offset < 0)
            {
                _session.Send(guest, Protocol.Packet(PacketType.WorldBegin).Long(upload.World.Length).Blob(upload.Ids).ToArray());
                upload.Offset = 0;
            }
            while (upload.Offset < upload.World.Length)
            {
                if (_session.QueuedBytes(guest) > Window) return false;
                int count = Math.Min(Protocol.WorldChunkBytes, upload.World.Length - upload.Offset);
                byte[] chunk = new byte[count + 1];
                chunk[0] = (byte)PacketType.WorldChunk;
                Buffer.BlockCopy(upload.World, upload.Offset, chunk, 1, count);
                _session.Send(guest, chunk);
                upload.Offset += count;
            }
            _session.Send(guest, Protocol.Packet(PacketType.WorldEnd).ToArray());
            return true;
        }

        // ------------------------------------------------------------------
        // Guest
        // ------------------------------------------------------------------

        private static string GuestPath
        {
            get { return Path.Combine(WorldSerializer.GetSessionsFolder(), Session.GuestMap + WorldSerializer.SaveExtension); }
        }

        public void BeginReceive(bool resync)
        {
            CloseFile();
            IsResync = resync;
            _received = _total = 0;
            _downloaded = _loadStarted = false;
        }

        public void Receive(PacketType type, ByteReader reader)
        {
            if (type == PacketType.WorldBegin)
            {
                CloseFile();
                _total = reader.Long();
                if (_total <= 0 || _total > Protocol.MaxWorldBytes) throw new InvalidDataException("The world size is invalid.");
                ByteReader ids = new ByteReader(reader.Blob());
                ItemIds = new List<int>();
                CreatureIds = new List<CreatureSync.Known>();
                int items = ids.Int();
                for (int i = 0; i < items; i++) ItemIds.Add(ids.Int());
                int creatures = ids.Int();
                for (int i = 0; i < creatures; i++)
                    CreatureIds.Add(new CreatureSync.Known { Id = ids.UShort(), Handle = ids.UShort(), Template = ids.Byte(), Position = ids.Vector3() });
                _received = 0;
                Directory.CreateDirectory(WorldSerializer.GetSessionsFolder());
                _path = GuestPath + ".part";
                _file = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None);
                return;
            }
            if (_file == null) return;
            if (type == PacketType.WorldChunk)
            {
                byte[] data = reader.Bytes(reader.Remaining);
                if (_received + data.Length > _total) throw new InvalidDataException("The world is larger than announced.");
                try { _file.Write(data, 0, data.Length); }
                catch (IOException ex)
                {
                    _session.Stop("The world could not be written to disk: " + ex.Message);
                    return;
                }
                _received += data.Length;
                return;
            }
            // WorldEnd
            string part = _path;
            _file.Close();
            _file = null;
            if (_received != _total) { _session.Stop("The world arrived incomplete."); return; }
            if (File.Exists(GuestPath)) File.Delete(GuestPath);
            File.Move(part, GuestPath);
            _downloaded = true;
            _loadSince = Time.unscaledTime;
            _session.WorldDownloaded();
        }

        public void TickGuest()
        {
            if (!_downloaded) return;
            GameSession game = GameSession.Instance;
            if (Time.unscaledTime - _loadSince > LoadTimeout) { _session.Stop("Loading the world took too long."); return; }
            if (!_loadStarted)
            {
                // Wait until the game can load: it may still be saving, sleeping or building its title screen.
                if (game == null || game.IsTransitioning || GameAccess.IsSerializerBusy) return;
                _session.Items.WatchLoading();
                _loadingSession = game;
                game.LoadGame(Session.GuestMap);
                _loadStarted = game.State == GameSessionState.Loading;
                return;
            }
            if (game != _loadingSession || game.State == GameSessionState.Ending || game.State == GameSessionState.Failed)
            {
                _session.Stop("The host's world could not be loaded.");
                return;
            }
            if (!game.IsPlaying || GameAccess.IsSerializerBusy) return;
            if (!GameAccess.LastLoadSucceeded) { _session.Stop("The host's world could not be loaded."); return; }
            _downloaded = _loadStarted = false;
            DeleteGuestFiles();
            _session.WorldLoaded();
            IsResync = false;
        }

        private void CloseFile()
        {
            if (_file == null) return;
            _file.Close();
            _file = null;
        }

        /// <summary>The host's world must not stay behind as a save of the guest.</summary>
        public static void DeleteGuestFiles()
        {
            string[] files =
            {
                GuestPath, GuestPath + ".part",
                Path.Combine(WorldSerializer.GetSessionsFolder(), Session.GuestMap + "_Autosave" + WorldSerializer.SaveExtension)
            };
            for (int i = 0; i < files.Length; i++)
            {
                try { if (File.Exists(files[i])) File.Delete(files[i]); }
                catch (IOException ex) { Log.Warn("Could not delete " + files[i] + ": " + ex.Message); }
            }
        }

        public void Reset()
        {
            _waiting.Clear();
            _uploads.Clear();
            _receiving.Clear();
            _attempts = 0;
            _session.Items.StopWatching();
            CloseFile();
            _downloaded = _loadStarted = IsResync = false;
            _received = _total = 0;
            _loadingSession = null;
            DeleteGuestFiles();
        }
    }

    /// <summary>Owner of the temporary save section. The game needs a component to register one.</summary>
    internal sealed class SnapshotMarker : MonoBehaviour { }
}
