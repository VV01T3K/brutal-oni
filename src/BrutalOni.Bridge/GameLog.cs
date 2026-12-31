using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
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

        private sealed class Entry
        {
            internal LogType Type;
            internal string Message, Stack;
            internal int Count;
            internal long LastRev;
            internal System.DateTime First, Last;
        }

        private static readonly Dictionary<(LogType, string), Entry> Entries = new Dictionary<(LogType, string), Entry>();
        private static string _logFile;
        private static long _logRev;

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
            lock (Entries)
            {
                if (!Entries.TryGetValue((type, message), out Entry entry))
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
                entry.LastRev = ++_logRev;
                count = entry.Count;
            }
            if (type != LogType.Warning) EventFeed.RecordError(type.ToString(), message, count, now);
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
            bool errorsOnly = Reads.Flag(args, "errors_only");
            string query = Reads.Text(args, "query");
            int limit = Reads.Int(args, "limit", 30, 1, 200);
            string since = Reads.Text(args, "since");
            long? sinceRev = null;
            bool sinceExpired = false;
            if (since != null)
            {
                int dash = since.IndexOf('-');
                if (dash > 0 && since.Substring(0, dash) == Reads.Launch && long.TryParse(since.Substring(dash + 1), out long parsed))
                    sinceRev = parsed;
                else
                    sinceExpired = true;
            }

            System.DateTime now = System.DateTime.UtcNow;
            lock (Entries)
            {
                string rev = $"{Reads.Launch}-{_logRev}";
                IEnumerable<Entry> matching = Entries.Values
                    .Where(e => !errorsOnly || e.Type != LogType.Warning)
                    .Where(e => query == null || (e.Message + e.Stack).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);

                if (sinceRev.HasValue)
                {
                    List<Entry> updated = matching.Where(e => e.LastRev > sinceRev.Value).OrderByDescending(e => e.Last).ToList();
                    if (updated.Count == 0)
                        return new JObject { ["rev"] = rev, ["unchanged"] = true };
                    var changedEntries = FormatEntries(updated, limit, now);
                    var delta = new JObject { ["matching"] = updated.Count, ["entries"] = changedEntries };
                    return new JObject { ["rev"] = rev, ["changed"] = Reads.ApplyFields(delta, args) };
                }

                List<Entry> found = matching.OrderByDescending(e => e.Last).ToList();
                var full = new JObject
                {
                    ["now_utc"] = now.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                    ["log_file"] = _logFile,
                    ["matching"] = found.Count,
                    ["entries"] = FormatEntries(found, limit, now),
                };
                JToken projected = Reads.ApplyFields(full, args);
                if (sinceExpired)
                    return new JObject { ["rev"] = rev, ["since_expired"] = true, ["full"] = projected };
                if (projected is JObject obj) obj["rev"] = rev;
                return projected;
            }
        }

        private static JArray FormatEntries(List<Entry> entries, int limit, System.DateTime now)
        {
            var result = new JArray();
            int shown = Math.Min(limit, entries.Count);
            for (int i = 0; i < shown; i++)
            {
                Entry e = entries[i];
                int agoS = (int)Math.Max(0, Math.Round((now - e.Last).TotalSeconds));
                var row = new JObject
                {
                    ["type"] = e.Type.ToString(),
                    ["message"] = e.Message,
                    ["count"] = e.Count,
                    ["ago_s"] = agoS,
                };
                if (e.Count > 1)
                {
                    int firstAgoS = (int)Math.Max(agoS, Math.Round((now - e.First).TotalSeconds));
                    if (firstAgoS != agoS) row["first_ago_s"] = firstAgoS;
                }
                if (e.Type != LogType.Warning && !string.IsNullOrEmpty(e.Stack)) row["stack"] = e.Stack;
                result.Add(row);
            }
            return result;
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
            "alert", "error", "watch", "colony_unloaded",
        };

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

            internal (string, string, string, string, string) Same => (Kind, Type, Title, Message, World);

            private string Place => X.HasValue ? $"{About} {X},{Y}" : About;

            /// <summary>Events that differ only in who or where become one, which lists them all.</summary>
            internal static JObject ToJson(IEnumerable<Item> same)
            {
                List<Item> items = same.ToList();
                JObject obj = items[items.Count - 1].ToJson();
                if (items.Count == 1) return obj;
                obj.Remove("about");
                obj.Remove("x");
                obj.Remove("y");
                obj["events"] = items.Count;
                obj["at"] = new JArray(items.GroupBy(i => i.Place).Where(g => g.Key != null).Select(g => g.Count() > 1 ? $"{g.Key} (x{g.Count()})" : g.Key));
                return obj;
            }

            private JObject ToJson()
            {
                var obj = new JObject
                {
                    ["kind"] = Kind,
                    ["utc"] = Utc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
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
        private static long _seq, _evictedThrough;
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

        internal static void RecordWatch(string ruleId, string status, string title, string message, string world, int? x, int? y)
        {
            Push(new Item { Kind = "watch", Utc = System.DateTime.UtcNow, Type = status, Title = title, About = ruleId, World = world, X = x, Y = y, Message = message });
        }

        private static void RecordAlert(Notification notification)
        {
            if (notification == null || notification.Type == NotificationType.Tutorial) return;
            string title = Reads.Clean(notification.titleText);
            string about = Reads.Clean(notification.NotifierName)?.TrimStart('•', ' ');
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
                    worldName = Reads.Clean(world.GetProperName());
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
                // An error can repeat every frame. The newest one carries the total, so it replaces the older one.
                if (item.Kind == "error")
                    for (LinkedListNode<Item> node = Buffer.Last; node != null; node = node.Previous)
                        if (node.Value.Same == item.Same) { Buffer.Remove(node); break; }
                Buffer.AddLast(item);
                if (Buffer.Count > MaxEvents)
                {
                    _evictedThrough = Buffer.First.Value.Seq;
                    Buffer.RemoveFirst();
                }
                Monitor.PulseAll(Gate);
            }
        }

        /// <summary>
        /// Waits until a matching event with seq &gt; since arrives, or timeout expires.
        /// Returns null if the client disconnected while waiting.
        /// </summary>
        internal static JToken Wait(JObject args, Func<bool> isDisconnected, CancellationToken stop)
        {
            long? since = ParseSince(args, out bool otherLaunch);
            double timeoutSeconds = ParseTimeout(args);
            HashSet<string> kinds = ParseKinds(args);

            long deadline = Stopwatch.GetTimestamp() + (long)(timeoutSeconds * Stopwatch.Frequency);
            lock (Gate)
            {
                bool reset = otherLaunch;
                long after = reset ? 0 : (since ?? _seq);
                while (true)
                {
                    if (_stopped || stop.IsCancellationRequested) throw new BridgeException("The game is closing.");

                    bool missed = after < _evictedThrough;
                    var matched = new List<Item>();
                    for (LinkedListNode<Item> node = Buffer.First; node != null; node = node.Next)
                    {
                        Item item = node.Value;
                        if (item.Seq > after && (kinds == null || kinds.Contains(item.Kind))) matched.Add(item);
                    }

                    if (matched.Count > 0 || missed || reset)
                    {
                        var result = new JObject
                        {
                            ["timed_out"] = false,
                            ["seq"] = $"{Reads.Launch}-{_seq}",
                            ["events"] = new JArray(matched.GroupBy(e => e.Same).Select(Item.ToJson)),
                        };
                        if (reset)
                        {
                            result["reset"] = true;
                            result["note"] = "The game restarted since then; these are its events so far.";
                        }
                        if (missed)
                        {
                            result["missed"] = true;
                            result["missed_note"] = "Older events were dropped; call alerts or log for the current full state.";
                        }
                        return result;
                    }

                    long remainingTicks = deadline - Stopwatch.GetTimestamp();
                    if (remainingTicks <= 0)
                    {
                        return new JObject
                        {
                            ["timed_out"] = true,
                            ["seq"] = $"{Reads.Launch}-{_seq}",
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

        private static long? ParseSince(JObject args, out bool otherLaunch)
        {
            otherLaunch = false;
            string since = Reads.Text(args, "since");
            if (since == null) return null;
            int dash = since.IndexOf('-');
            if (dash < 0 || !long.TryParse(since.Substring(dash + 1), out long number)) throw new BridgeException("'since' must be the 'seq' of an earlier wait.");
            otherLaunch = since.Substring(0, dash) != Reads.Launch;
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
                throw new BridgeException("'kinds' must be a non-empty list of: alert, error, watch, colony_unloaded.");
            var kinds = new HashSet<string>(StringComparer.Ordinal);
            foreach (JToken token in array)
            {
                if (token.Type != JTokenType.String || !ValidKinds.Contains((string)token))
                    throw new BridgeException("'kinds' entries must be: alert, error, watch, colony_unloaded.");
                kinds.Add((string)token);
            }
            return kinds;
        }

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
