using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// Warnings and errors the game and its mods have logged since this mod loaded. Repeats are counted
    /// rather than stored again, and the kind least recently seen is dropped when the list is full.
    /// </summary>
    internal static class GameLog
    {
        private const int MaxKinds = 200;
        private const int MaxStackChars = 1500;

        private sealed class Entry
        {
            internal LogType Type;
            internal string Message, Stack;
            internal int Count;
            internal System.DateTime First, Last;
        }

        private static readonly Dictionary<(LogType, string), Entry> Entries = new Dictionary<(LogType, string), Entry>();

        internal static void Start() => Application.logMessageReceivedThreaded += Record;

        // Any thread may log.
        private static void Record(string message, string stack, LogType type)
        {
            if (type == LogType.Log) return;
            lock (Entries)
            {
                if (!Entries.TryGetValue((type, message), out Entry entry))
                {
                    if (Entries.Count >= MaxKinds) Entries.Remove(Entries.OrderBy(e => e.Value.Last).First().Key);
                    Entries[(type, message)] = entry = new Entry
                    {
                        Type = type, Message = message, First = System.DateTime.UtcNow,
                        Stack = stack == null || stack.Length <= MaxStackChars ? stack : stack.Substring(0, MaxStackChars) + "...",
                    };
                }
                entry.Count++;
                entry.Last = System.DateTime.UtcNow;
            }
        }

        /// <summary>The game prints its own warnings straight to the console, so Unity's event only sees its errors.</summary>
        [HarmonyPatch(typeof(global::Debug), "WriteTimeStamped")]
        private static class GameWarnings
        {
            private static void Postfix(object[] objs)
            {
                if (objs.Length > 1 && objs[0] as string == "[WARNING]") Record(string.Join(" ", objs.Skip(1)), null, LogType.Warning);
            }
        }

        internal static JToken Read(bool errorsOnly, string query, int limit)
        {
            lock (Entries)
            {
                List<Entry> found = Entries.Values.Where(e => !errorsOnly || e.Type != LogType.Warning)
                    .Where(e => query == null || (e.Message + e.Stack).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderByDescending(e => e.Last).ToList();
                return new JObject
                {
                    ["now_utc"] = System.DateTime.UtcNow.ToString("o"),
                    ["log_file"] = Application.consoleLogPath,
                    ["matching"] = found.Count,
                    ["entries"] = new JArray(found.Take(limit).Select(e => new JObject
                    {
                        ["type"] = e.Type.ToString(), ["message"] = e.Message, ["count"] = e.Count,
                        ["first_utc"] = e.First.ToString("o"), ["last_utc"] = e.Last.ToString("o"),
                        ["stack"] = e.Type == LogType.Warning ? null : e.Stack,
                    })),
                };
            }
        }
    }
}
