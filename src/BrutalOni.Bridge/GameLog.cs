using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// Warnings and errors the game and its mods have logged since this mod loaded. Repeats are counted
    /// rather than stored again, and the kind least recently seen is dropped when the list is full.
    /// Safe to read from network threads without touching the main thread.
    /// </summary>
    internal static class GameLog
    {
        private const int MaxKinds = 200;
        private const int MaxStackChars = 1500;
        private static readonly TimeSpan ErrorEventCooldown = TimeSpan.FromSeconds(5);

        private sealed class Entry
        {
            internal LogType Type;
            internal string Message, Stack;
            internal int Count;
            internal System.DateTime First, Last, LastEvent;
        }

        private static readonly Dictionary<(LogType, string), Entry> Entries = new Dictionary<(LogType, string), Entry>();
        private static string _logFile;

        internal static void Start()
        {
            _logFile = Application.consoleLogPath;
            Application.logMessageReceivedThreaded += Record;
        }

        internal static void Stop()
        {
            Application.logMessageReceivedThreaded -= Record;
            EventFeed.Stop();
        }

        // Any thread may log.
        private static void Record(string message, string stack, LogType type)
        {
            if (type == LogType.Log) return;
            System.DateTime now = System.DateTime.UtcNow;
            int count;
            bool notify = false;
            lock (Entries)
            {
                bool isNew = !Entries.TryGetValue((type, message), out Entry entry);
                if (isNew)
                {
                    if (Entries.Count >= MaxKinds) Entries.Remove(Entries.OrderBy(e => e.Value.Last).First().Key);
                    Entries[(type, message)] = entry = new Entry
                    {
                        Type = type, Message = message, First = now,
                        Stack = stack == null || stack.Length <= MaxStackChars ? stack : stack.Substring(0, MaxStackChars) + "...",
                    };
                }
                entry.Count++;
                entry.Last = now;
                count = entry.Count;
                if (type != LogType.Warning && (isNew || now - entry.LastEvent >= ErrorEventCooldown))
                {
                    entry.LastEvent = now;
                    notify = true;
                }
            }
            if (notify) EventFeed.RecordError(type.ToString(), message, count, now);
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

        internal static JToken Read(JObject args)
        {
            bool errorsOnly = Flag(args, "errors_only");
            string query = Text(args, "query");
            int limit = Int(args, "limit", 30, 1, 200);
            return Read(errorsOnly, query, limit);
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
                    ["log_file"] = _logFile,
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

        private static string Text(JObject args, string key)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return null;
            string text = value.ToString().Trim();
            return text.Length == 0 ? null : text;
        }

        private static int Int(JObject args, string key, int fallback, int min, int max)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return fallback;
            if (value.Type != JTokenType.Integer) throw new BridgeException($"'{key}' must be a whole number.");
            long number = (long)value;
            if (number < min || number > max) throw new BridgeException($"'{key}' must be from {min} to {max}.");
            return (int)number;
        }

        private static bool Flag(JObject args, string key)
        {
            JToken value = args[key];
            if (value == null || value.Type == JTokenType.Null) return false;
            if (value.Type != JTokenType.Boolean) throw new BridgeException($"'{key}' must be true or false.");
            return (bool)value;
        }
    }

    /// <summary>
    /// Thread-safe ring buffer of recent alerts, game errors and colony unloads. Network threads
    /// block here for long-poll 'wait' requests with zero main-thread cost while waiting.
    /// </summary>
    internal static class EventFeed
    {
        private const int MaxEvents = 200;
        private const int DefaultTimeoutSeconds = 20;
        private const int MaxTimeoutSeconds = 120;
        private const int DisconnectPollMs = 250;

        private static readonly HashSet<string> ValidKinds = new HashSet<string>(StringComparer.Ordinal)
        {
            "alert", "error", "colony_unloaded",
        };

        private static readonly Regex RichText = new Regex(@"</?(link|color|b|i|u|size|style|sprite|sub|sup|smallcaps|indent|alpha)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private sealed class Item
        {
            internal long Seq;
            internal string Kind;
            internal System.DateTime Utc;
            internal string Type;
            internal string Title;
            internal string About;
            internal string World;
            internal int? X, Y;
            internal string Message;
            internal int? Count;

            internal JObject ToJson()
            {
                var obj = new JObject
                {
                    ["seq"] = Seq,
                    ["kind"] = Kind,
                    ["utc"] = Utc.ToString("o"),
                };
                if (Type != null) obj["type"] = Type;
                if (Title != null) obj["title"] = Title;
                if (About != null) obj["about"] = About;
                if (World != null)
                {
                    obj["world"] = World;
                    obj["x"] = X;
                    obj["y"] = Y;
                }
                if (Message != null) obj["message"] = Message;
                if (Count.HasValue) obj["count"] = Count.Value;
                return obj;
            }
        }

        private static readonly object Gate = new object();
        private static readonly LinkedList<Item> Buffer = new LinkedList<Item>();
        private static long _seq;
        private static bool _stopped;

        internal static void Stop()
        {
            lock (Gate)
            {
                _stopped = true;
                Monitor.PulseAll(Gate);
            }
        }

        internal static void RecordError(string type, string message, int count, System.DateTime utc)
        {
            Push(new Item { Kind = "error", Utc = utc, Type = type, Message = message, Count = count });
        }

        internal static void RecordColonyUnloaded()
        {
            Push(new Item { Kind = "colony_unloaded", Utc = System.DateTime.UtcNow });
        }

        private static void RecordAlert(Notification notification)
        {
            if (notification == null || notification.Type == NotificationType.Tutorial) return;
            string title = Clean(notification.titleText);
            string about = Clean(notification.NotifierName)?.TrimStart('•', ' ');
            if (string.IsNullOrEmpty(about)) about = null;
            string worldName = null;
            int? x = null, y = null;
            Transform target = notification.clickFocus != null
                ? notification.clickFocus
                : (notification.Notifier != null && notification.Notifier.TryGetComponent(out KPrefabID _) ? notification.Notifier.transform : null);
            if (target != null && ClusterManager.Instance != null)
            {
                int cell = Grid.PosToCell(target.position);
                WorldContainer world = Grid.IsValidCell(cell) ? ClusterManager.Instance.GetWorld(Grid.WorldIdx[cell]) : null;
                if (world != null)
                {
                    worldName = Clean(world.GetProperName());
                    Grid.CellToXY(cell, out int gx, out int gy);
                    x = gx - world.WorldOffset.x;
                    y = gy - world.WorldOffset.y;
                }
            }
            Push(new Item
            {
                Kind = "alert",
                Utc = System.DateTime.UtcNow,
                Type = notification.Type.ToString(),
                Title = title,
                About = about,
                World = worldName,
                X = x,
                Y = y,
            });
        }

        private static void Push(Item item)
        {
            lock (Gate)
            {
                if (_stopped) return;
                item.Seq = ++_seq;
                Buffer.AddLast(item);
                while (Buffer.Count > MaxEvents) Buffer.RemoveFirst();
                Monitor.PulseAll(Gate);
            }
        }

        /// <summary>
        /// Waits until a matching event with seq &gt; since arrives, or timeout expires.
        /// Returns null if the client disconnected while waiting.
        /// </summary>
        internal static JToken Wait(JObject args, Func<bool> isDisconnected, CancellationToken stop)
        {
            long? since = ParseSince(args);
            double timeoutSeconds = ParseTimeout(args);
            HashSet<string> kinds = ParseKinds(args);

            long deadline = Stopwatch.GetTimestamp() + (long)(timeoutSeconds * Stopwatch.Frequency);
            lock (Gate)
            {
                bool reset = since.HasValue && since.Value > _seq;
                long after = reset ? 0 : (since ?? _seq);
                while (true)
                {
                    if (_stopped || stop.IsCancellationRequested) throw new BridgeException("The game is closing.");

                    long oldest = Buffer.First?.Value.Seq ?? 0;
                    long missed = !reset && since.HasValue && oldest > 0 && after + 1 < oldest ? oldest - (after + 1) : 0;
                    var matched = new List<Item>();
                    for (LinkedListNode<Item> node = Buffer.First; node != null; node = node.Next)
                    {
                        Item item = node.Value;
                        if (item.Seq > after && (kinds == null || kinds.Contains(item.Kind))) matched.Add(item);
                    }

                    if (matched.Count > 0 || missed > 0 || reset)
                    {
                        var result = new JObject
                        {
                            ["timed_out"] = false,
                            ["seq"] = _seq,
                            ["events"] = new JArray(matched.Select(e => e.ToJson())),
                        };
                        if (reset)
                        {
                            result["reset"] = true;
                            result["note"] = "Event sequence reset (game restarted); returning retained events.";
                        }
                        else if (missed > 0)
                        {
                            result["missed"] = missed;
                            result["note"] = "Older events were evicted; call alerts or log for the current full state.";
                        }
                        return result;
                    }

                    long remainingTicks = deadline - Stopwatch.GetTimestamp();
                    if (remainingTicks <= 0)
                    {
                        return new JObject
                        {
                            ["timed_out"] = true,
                            ["seq"] = _seq,
                            ["events"] = new JArray(),
                        };
                    }

                    if (isDisconnected()) return null;

                    int remainingMs = (int)Math.Min(int.MaxValue, remainingTicks * 1000 / Stopwatch.Frequency);
                    int sliceMs = Math.Max(1, Math.Min(remainingMs, DisconnectPollMs));
                    Monitor.Wait(Gate, sliceMs);
                }
            }
        }

        private static long? ParseSince(JObject args)
        {
            JToken value = args["since"];
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type != JTokenType.Integer) throw new BridgeException("'since' must be a non-negative whole number.");
            long number = (long)value;
            if (number < 0) throw new BridgeException("'since' must be a non-negative whole number.");
            return number;
        }

        private static double ParseTimeout(JObject args)
        {
            JToken value = args["timeout"];
            if (value == null || value.Type == JTokenType.Null) return DefaultTimeoutSeconds;
            if (value.Type != JTokenType.Integer && value.Type != JTokenType.Float)
                throw new BridgeException($"'timeout' must be from 0 to {MaxTimeoutSeconds} seconds.");
            double seconds = (double)value;
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0 || seconds > MaxTimeoutSeconds)
                throw new BridgeException($"'timeout' must be from 0 to {MaxTimeoutSeconds} seconds.");
            return seconds;
        }

        private static HashSet<string> ParseKinds(JObject args)
        {
            JToken value = args["kinds"];
            if (value == null || value.Type == JTokenType.Null) return null;
            if (!(value is JArray array) || array.Count == 0)
                throw new BridgeException("'kinds' must be a non-empty list of: alert, error, colony_unloaded.");
            var kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken token in array)
            {
                if (token.Type != JTokenType.String || !ValidKinds.Contains((string)token))
                    throw new BridgeException("'kinds' entries must be: alert, error, colony_unloaded.");
                kinds.Add((string)token);
            }
            return kinds;
        }

        private static string Clean(string text) => text == null ? null : RichText.Replace(text, "").Trim();

        [HarmonyPatch(typeof(NotificationManager), "DoAddNotification")]
        private static class AlertWatcher
        {
            private static void Postfix(Notification notification)
            {
                try { RecordAlert(notification); }
                catch (Exception ex) { UnityEngine.Debug.LogWarning($"[BrutalOni.Bridge] Alert watcher failed: {ex.Message}"); }
            }
        }
    }
}
