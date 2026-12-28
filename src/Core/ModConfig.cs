using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Multiplayer/config.ini. Every value has a default, unknown keys are kept, and the file is
    /// rewritten with comments, so it stays editable by hand.
    /// </summary>
    internal sealed class ModConfig
    {
        // Player
        public string PlayerName = "Player";
        public string PlayerKey = "";
        public Color PlayerColor = Presets[0];

        // Join
        public string LastAddress = "";
        public int LastPort = Protocol.DefaultPort;
        public List<string> RecentHosts = new List<string>();

        // Host
        public string WorldName = "Our World";
        public string Password = "";
        public int Port = Protocol.DefaultPort;
        public int MaxPlayers = 8;
        public bool ShowOnLan = true;
        public bool GuestsCanBuild = true;
        public float AutosaveMinutes = 5f;
        public bool Upnp;

        // Gameplay
        public int StarterPups = 3;
        public bool NameTags = true;
        public bool PlayerArrows = true;

        // Keys
        public string MenuKey = "F4";
        public string ChatKey = "T";
        public string MarkerKey = "G";
        public string WaveKey = "Z";
        public string PointKey = "X";
        public string CheerKey = "C";
        public string SitKey = "V";
        public string InteractKey = "H";

        // Tuning
        public float PlayerRate = 20f;
        public float ItemRate = 10f;
        public float CreatureRate = 5f;
        public float InterpolationDelay = 0.12f;
        public float ChatScale = 1f;

        public static readonly Color[] Presets =
        {
            new Color(0.80f, 0.64f, 0.47f), new Color(0.72f, 0.22f, 0.20f), new Color(0.88f, 0.50f, 0.16f), new Color(0.88f, 0.74f, 0.28f),
            new Color(0.32f, 0.55f, 0.28f), new Color(0.24f, 0.45f, 0.68f), new Color(0.50f, 0.36f, 0.66f), new Color(0.25f, 0.24f, 0.27f)
        };

        private readonly string _path;
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ModConfig(string path)
        {
            _path = path;
            try
            {
                if (File.Exists(path)) Parse(File.ReadAllLines(path));
            }
            catch (IOException ex) { Log.Warn("Could not read config.ini: " + ex.Message); }

            PlayerName = Text.PlayerName(Get("player.name", PlayerName));
            PlayerKey = Get("player.key", "");
            if (PlayerKey.Length != 32) PlayerKey = Guid.NewGuid().ToString("N");
            PlayerColor = Get("player.color", PlayerColor);
            LastAddress = Get("join.address", LastAddress);
            LastPort = Get("join.port", LastPort, 1, 65535);
            string recent = Get("join.recent", "");
            if (recent.Length > 0) RecentHosts.AddRange(recent.Split('|'));
            WorldName = Text.WorldName(Get("host.world", WorldName));
            Password = Get("host.password", Password);
            Port = Get("host.port", Port, 1, 65535);
            MaxPlayers = Get("host.max_players", MaxPlayers, 2, Protocol.PlayerLimit);
            ShowOnLan = Get("host.show_on_lan", ShowOnLan);
            GuestsCanBuild = Get("host.guests_can_build", GuestsCanBuild);
            AutosaveMinutes = Get("host.autosave_minutes", AutosaveMinutes, 0f, 120f);
            NameTags = Get("game.name_tags", NameTags);
            Upnp = Get("host.upnp", Upnp);
            StarterPups = Get("host.starter_pups", StarterPups, 0, 50);
            PlayerArrows = Get("game.player_arrows", PlayerArrows);
            MenuKey = Get("keys.menu", MenuKey);
            ChatKey = Get("keys.chat", ChatKey);
            MarkerKey = Get("keys.marker", MarkerKey);
            WaveKey = Get("keys.wave", WaveKey);
            PointKey = Get("keys.point", PointKey);
            CheerKey = Get("keys.cheer", CheerKey);
            SitKey = Get("keys.sit", SitKey);
            InteractKey = Get("keys.interact", InteractKey);
            PlayerRate = Get("tuning.player_rate", PlayerRate, 5f, 60f);
            ItemRate = Get("tuning.item_rate", ItemRate, 2f, 30f);
            CreatureRate = Get("tuning.creature_rate", CreatureRate, 1f, 15f);
            InterpolationDelay = Get("tuning.interpolation_delay", InterpolationDelay, 0.02f, 0.5f);
            ChatScale = Get("ui.chat_scale", ChatScale, 0.6f, 1.6f);
            Save();
        }

        public void RememberHost(string address, int port)
        {
            LastAddress = address;
            LastPort = port;
            string entry = port == Protocol.DefaultPort ? address : address + ":" + port;
            RecentHosts.Remove(entry);
            RecentHosts.Insert(0, entry);
            if (RecentHosts.Count > 4) RecentHosts.RemoveRange(4, RecentHosts.Count - 4);
            Save();
        }

        public void Save()
        {
            StringBuilder o = new StringBuilder();
            HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> section = delegate (string title, string note)
            {
                if (o.Length > 0) o.AppendLine();
                o.AppendLine("[" + title + "]");
                if (note != null) o.AppendLine("; " + note);
            };
            string prefix = "";
            Action<string, string> put = delegate (string key, string value)
            {
                known.Add(prefix + key);
                _values[prefix + key] = value;
                o.AppendLine(key + " = " + value);
            };
            o.AppendLine("; Family Time Multiplayer settings. Close the game before editing.");
            section("player", "key identifies you to hosts so you get your position back. Do not share it."); prefix = "player.";
            put("name", PlayerName); put("key", PlayerKey); put("color", Hex(PlayerColor));
            section("join", null); prefix = "join.";
            put("address", LastAddress); put("port", LastPort.ToString()); put("recent", string.Join("|", RecentHosts.ToArray()));
            section("host", "autosave_minutes = 0 turns autosave off. starter_pups: a friend without pups gets so many."); prefix = "host.";
            put("world", WorldName); put("password", Password); put("port", Port.ToString()); put("max_players", MaxPlayers.ToString());
            put("show_on_lan", Flag(ShowOnLan)); put("guests_can_build", Flag(GuestsCanBuild)); put("autosave_minutes", Number(AutosaveMinutes));
            put("upnp", Flag(Upnp)); put("starter_pups", StarterPups.ToString());
            section("game", null); prefix = "game.";
            put("name_tags", Flag(NameTags)); put("player_arrows", Flag(PlayerArrows));
            section("keys", "Key names of the Unity Input System: F4, T, Backquote, Numpad0 ..."); prefix = "keys.";
            put("menu", MenuKey); put("chat", ChatKey); put("marker", MarkerKey);
            put("wave", WaveKey); put("point", PointKey); put("cheer", CheerKey); put("sit", SitKey); put("interact", InteractKey);
            section("tuning", "Updates per second, and seconds. Higher rates are smoother and use more bandwidth."); prefix = "tuning.";
            put("player_rate", Number(PlayerRate)); put("item_rate", Number(ItemRate)); put("creature_rate", Number(CreatureRate));
            put("interpolation_delay", Number(InterpolationDelay));
            section("ui", "Size of chat and name tags."); prefix = "ui.";
            put("chat_scale", Number(ChatScale));

            // Settings of other mods, stored through MultiplayerApi.GetSetting and SetSetting.
            List<string> extra = new List<string>();
            foreach (string key in _values.Keys) if (!known.Contains(key)) extra.Add(key);
            extra.Sort(StringComparer.OrdinalIgnoreCase);
            string current = null;
            for (int i = 0; i < extra.Count; i++)
            {
                int dot = extra[i].LastIndexOf('.');
                string name = dot < 0 ? "other" : extra[i].Substring(0, dot);
                if (name != current) section(current = name, null);
                o.AppendLine(extra[i].Substring(dot + 1) + " = " + _values[extra[i]]);
            }
            try { File.WriteAllText(_path, o.ToString()); }
            catch (IOException ex) { Log.Warn("Could not save config.ini: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Log.Warn("Could not save config.ini: " + ex.Message); }
        }

        public string Get(string key, string fallback)
        {
            string value;
            return _values.TryGetValue(key, out value) ? value : fallback ?? "";
        }

        public void Set(string key, string value)
        {
            _values[key] = (value ?? "").Replace("\r", " ").Replace("\n", " ");
        }

        private void Parse(string[] lines)
        {
            string section = "";
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']') { section = line.Substring(1, line.Length - 2).Trim() + "."; continue; }
                int split = line.IndexOf('=');
                if (split > 0) _values[section + line.Substring(0, split).Trim()] = line.Substring(split + 1).Trim();
            }
        }

        private int Get(string key, int fallback, int min, int max)
        {
            int value;
            return int.TryParse(Get(key, ""), out value) ? Mathf.Clamp(value, min, max) : fallback;
        }

        private float Get(string key, float fallback, float min, float max)
        {
            float value;
            return float.TryParse(Get(key, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value)
                ? Mathf.Clamp(value, min, max) : fallback;
        }

        private bool Get(string key, bool fallback)
        {
            string value = Get(key, "").ToLowerInvariant();
            return value.Length == 0 ? fallback : value == "yes" || value == "true" || value == "1" || value == "on";
        }

        private Color Get(string key, Color fallback)
        {
            string value = Get(key, "").TrimStart('#');
            int rgb;
            if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return fallback;
            return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
        }

        private static string Flag(bool value) { return value ? "yes" : "no"; }

        private static string Number(float value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        public static string Hex(Color c)
        {
            return Mathf.RoundToInt(Mathf.Clamp01(c.r) * 255f).ToString("X2") + Mathf.RoundToInt(Mathf.Clamp01(c.g) * 255f).ToString("X2")
                + Mathf.RoundToInt(Mathf.Clamp01(c.b) * 255f).ToString("X2");
        }
    }
}
