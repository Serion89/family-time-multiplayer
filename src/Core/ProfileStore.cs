using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Remembers where each guest was in each world: Multiplayer/Worlds/(world)/(player key hash).txt</summary>
    internal static class ProfileStore
    {
        private static string PathFor(string world, string keyHash)
        {
            return Path.Combine(Path.Combine(Path.Combine(Plugin.Folder, "Worlds"), Text.WorldName(world)), keyHash.Substring(0, 32) + ".txt");
        }

        public static void Save(string world, string keyHash, string name, Vector3 position)
        {
            try
            {
                string path = PathFor(world, keyHash);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                CultureInfo c = CultureInfo.InvariantCulture;
                File.WriteAllText(path, position.x.ToString("0.00", c) + "\n" + position.y.ToString("0.00", c) + "\n"
                    + position.z.ToString("0.00", c) + "\n" + name + "\n");
            }
            catch (IOException ex) { Log.Warn("Could not save a player position: " + ex.Message); }
        }

        public static bool TryLoad(string world, string keyHash, out Vector3 position)
        {
            position = Vector3.zero;
            try
            {
                string path = PathFor(world, keyHash);
                if (!File.Exists(path)) return false;
                string[] lines = File.ReadAllLines(path);
                float x, y, z;
                if (lines.Length < 3 || !Parse(lines[0], out x) || !Parse(lines[1], out y) || !Parse(lines[2], out z)) return false;
                position = new Vector3(x, y, z);
                return true;
            }
            catch (IOException) { return false; }
        }

        private static bool Parse(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !float.IsNaN(value) && Math.Abs(value) < 5000f;
        }
    }
}
