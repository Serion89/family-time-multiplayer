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
    /// Whose pup is whose, kept in the host's saves as a section of its own. The game ignores sections it does not
    /// know, so such a save also loads without the mod. A family key says nothing about the player's own key.
    /// </summary>
    internal static class PupLedger
    {
        private const string SectionId = "familytimemp.pups";
        // Directly before the locks of the pups (110): the mod's own locks must not get into a save.
        private const int Order = 109;

        private static GameObject _owner;
        private static WorldSerializer _serializer;
        private static Func<Dictionary<string, List<FamilyBook.Pup>>> _live;
        private static Action _beforeLocks;
        private static Dictionary<string, List<FamilyBook.Pup>> _last;

        /// <summary>Host: the pups of friends, by family key, as the open world knows them.</summary>
        public static Dictionary<string, List<FamilyBook.Pup>> Open(Func<Dictionary<string, List<FamilyBook.Pup>>> live, Action beforeLocks)
        {
            Dictionary<string, List<FamilyBook.Pup>> known = _last != null && _serializer == World.worldSerializer ? _last : ReadSave();
            _live = live;
            _beforeLocks = beforeLocks;
            _last = null;
            Register();
            return known;
        }

        /// <summary>The session ended, but the world may stay open and be saved again.</summary>
        public static void Close()
        {
            if (_live != null) _last = _live();
            _live = null;
            _beforeLocks = null;
        }

        /// <summary>Every frame, also without a session. The game warns about a world that lacks a registered section.</summary>
        public static void Tick()
        {
            if (_serializer == null)
            {
                // Destroyed with its world, or never there.
                if (_owner != null) Forget();
                return;
            }
            if (GameAccess.IsLoading || (GameSession.Instance != null && GameSession.Instance.State == GameSessionState.Loading)) Forget();
        }

        private static void Forget()
        {
            if (_serializer != null && _serializer == World.worldSerializer) GameAccess.UnregisterSection(SectionId);
            if (_owner != null) UnityEngine.Object.Destroy(_owner);
            _owner = null;
            _serializer = null;
            _last = null;
        }

        private static void Register()
        {
            if (!GameAccess.CanEmbedSection || World.worldSerializer == null || (_serializer == World.worldSerializer && _owner != null)) return;
            if (_owner != null) Forget();
            _serializer = World.worldSerializer;
            _owner = new GameObject("FamilyTimeMP pups");
            _serializer.Register(SectionId, _owner.AddComponent<SnapshotMarker>(), Order, Save, delegate { return Nothing(); }, delegate { });
        }

        private static IEnumerator Nothing() { yield break; }

        private static IEnumerator Save(MemoryStream stream)
        {
            try
            {
                if (_beforeLocks != null) _beforeLocks();
                byte[] data = FamilyBook.Write(_live != null ? _live() : _last);
                stream.Write(data, 0, data.Length);
            }
            catch (Exception ex) { Log.Error("Saving whose pup is whose failed", ex); } // the world itself must still be saved
            return Nothing();
        }

        private static Dictionary<string, List<FamilyBook.Pup>> ReadSave()
        {
            try
            {
                string name = World.worldSerializer == null ? null : World.worldSerializer.LastSaveName;
                if (string.IsNullOrEmpty(name)) return null; // a new world
                string path = Path.Combine(WorldSerializer.GetSessionsFolder(), name + WorldSerializer.SaveExtension);
                byte[] data = File.Exists(path) ? WorldSerializer.ReadSectionPayload(path, SectionId) : null;
                return data == null || data.Length == 0 ? null : FamilyBook.Read(data);
            }
            catch (Exception ex)
            {
                Log.Warn("Whose pup is whose could not be read from the save: " + ex.Message);
                return null;
            }
        }
    }
}
