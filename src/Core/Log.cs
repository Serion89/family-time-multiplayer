using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Writes to Multiplayer/multiplayer.log. Safe to call from any thread.</summary>
    internal static class Log
    {
        private static readonly object Sync = new object();
        private static string _path;

        public static void Open(string path)
        {
            lock (Sync)
            {
                _path = path;
                try
                {
                    if (File.Exists(path)) File.Copy(path, path + ".old", true);
                    File.WriteAllText(path, "");
                }
                catch (IOException) { /* a second copy of the game has it open */ }
            }
        }

        public static void Info(string message) { Write("INFO ", message); }

        public static void Warn(string message) { Write("WARN ", message); }

        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", ex == null ? message : message + ": " + ex);
            Debug.LogError("[FamilyTimeMP] " + message + (ex == null ? "" : ": " + ex.Message));
        }

        private static void Write(string level, string message)
        {
            lock (Sync)
            {
                if (_path == null) return;
                byte[] line = Encoding.UTF8.GetBytes(DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " " + message + "\r\n");
                try
                {
                    using (FileStream file = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        file.Write(line, 0, line.Length);
                }
                catch (IOException) { /* logging must never break the game */ }
            }
        }
    }

    internal static class Text
    {
        /// <summary>Makes text from other players safe to show: one line, limited length, no rich-text tags.</summary>
        public static string Clean(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value)) return "";
            StringBuilder result = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length && result.Length < maxLength; i++)
            {
                char c = value[i];
                if (c == '<') c = '\u2039';
                else if (c == '>') c = '\u203A';
                else if (char.IsControl(c)) c = ' ';
                result.Append(c);
            }
            return result.ToString().Trim();
        }

        public static string PlayerName(string value)
        {
            string name = Clean(value, 20);
            return name.Length == 0 ? "Player" : name;
        }

        /// <summary>A world name that is also a valid file name.</summary>
        public static string WorldName(string value)
        {
            StringBuilder result = new StringBuilder();
            string source = Clean(value, 32);
            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_' || c == '\'') result.Append(c);
            }
            string name = result.ToString().Trim();
            return name.Length == 0 ? "Our World" : name;
        }

        public static string Hex(byte[] data, int count)
        {
            StringBuilder result = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++) result.Append(data[i].ToString("x2"));
            return result.ToString();
        }
    }
}
