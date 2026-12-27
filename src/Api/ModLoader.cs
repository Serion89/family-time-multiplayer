using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace FamilyTimeMP
{
    /// <summary>Loads third-party DLLs from Multiplayer/Mods. They run with full trust, like any game mod.</summary>
    internal sealed class ModLoader
    {
        public readonly List<IMultiplayerMod> Mods = new List<IMultiplayerMod>();
        private readonly HashSet<string> _failedUpdates = new HashSet<string>();

        public void LoadAll(string folder)
        {
            Directory.CreateDirectory(folder);
            string[] files = Directory.GetFiles(folder, "*.dll");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                try { Load(Assembly.LoadFrom(files[i])); }
                catch (Exception ex) { Log.Error("Could not load " + Path.GetFileName(files[i]), ex); }
            }
        }

        private void Load(Assembly assembly)
        {
            Type[] types = assembly.GetTypes();
            for (int i = 0; i < types.Length; i++)
            {
                if (types[i].IsAbstract || !typeof(IMultiplayerMod).IsAssignableFrom(types[i])) continue;
                IMultiplayerMod mod = (IMultiplayerMod)Activator.CreateInstance(types[i]);
                if (string.IsNullOrEmpty(mod.Id) || Find(mod.Id) != null)
                {
                    Log.Warn("Skipped a mod with a missing or duplicate id: " + types[i].FullName);
                    continue;
                }
                Mods.Add(mod);
                Log.Info("Loaded mod " + mod.Id + " " + mod.Version);
                MultiplayerApi.Guard(mod.Id, mod.OnLoad);
            }
        }

        public void Update()
        {
            for (int i = 0; i < Mods.Count; i++)
            {
                if (_failedUpdates.Contains(Mods[i].Id)) continue;
                try { Mods[i].OnUpdate(); }
                catch (Exception ex)
                {
                    // It would fail every frame.
                    _failedUpdates.Add(Mods[i].Id);
                    Log.Error("OnUpdate of mod " + Mods[i].Id + " failed and is now off", ex);
                }
            }
        }

        private IMultiplayerMod Find(string id)
        {
            for (int i = 0; i < Mods.Count; i++) if (Mods[i].Id == id) return Mods[i];
            return null;
        }

        public void WriteList(ByteWriter writer)
        {
            writer.UShort((ushort)Mods.Count);
            for (int i = 0; i < Mods.Count; i++) writer.String(Mods[i].Id).String(Mods[i].Version).Bool(Mods[i].RequiredForEveryone);
        }

        /// <summary>Compares a guest's mods with ours. Returns what the guest must fix, or null.</summary>
        public string Compare(ByteReader reader)
        {
            Dictionary<string, string> theirs = new Dictionary<string, string>();
            int count = reader.Count(5);
            string problem = null;
            for (int i = 0; i < count; i++)
            {
                string id = Text.Clean(reader.String(), 64), version = Text.Clean(reader.String(), 32);
                theirs[id] = version;
                if (reader.Bool() && Find(id) == null) problem = "The host does not have your mod \"" + id + "\". Remove it to join.";
            }
            for (int i = 0; i < Mods.Count; i++)
            {
                if (!Mods[i].RequiredForEveryone) continue;
                string version;
                if (!theirs.TryGetValue(Mods[i].Id, out version)) problem = "This world needs the mod \"" + Mods[i].Id + "\" " + Mods[i].Version + ".";
                else if (version != Mods[i].Version) problem = "Your mod \"" + Mods[i].Id + "\" is version " + version + ", the host has " + Mods[i].Version + ".";
            }
            return problem;
        }
    }
}
