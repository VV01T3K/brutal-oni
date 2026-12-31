using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Klei.AI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private const int MaxWatchRules = 100;
        private const int MaxWatchAreaSize = 64;
        private const int WatchMinStepMs = 40;
        private const int WatchMinRuleIntervalMs = 1000;
        private const int WatchBoolRearmChecks = 2;
        private const float WatchBoolRearmSeconds = 5f;
        private const float DefaultOverheatMarginC = 10f;

        private static readonly long WatchMinStepTicks = Stopwatch.Frequency * WatchMinStepMs / 1000;
        private static readonly AccessTools.FieldRef<Overheatable, AttributeInstance> OverheatAttr =
            AccessTools.FieldRefAccess<Overheatable, AttributeInstance>("overheatTemp");

        private enum WatchState { Armed, Fired, Unavailable }

        private sealed class WatchRule
        {
            internal string Id;
            internal string Label;
            internal string Kind;       // area | building | dupe | stock | rocket
            internal string Target;     // building id string, dupe name (or "any"), rocket name
            internal int BuildingId;    // parsed target for kind == "building"
            internal int WorldId = -1;  // for area, stock
            internal int X, Y, Width = 1, Height = 1; // for area
            internal string Element;    // element/material name for area:element or stock:material
            internal string Metric;
            internal string Agg;        // max | min | avg | sum (for area)
            internal string Op;         // above | below | is | not
            internal float Threshold;   // for numeric ops
            internal bool BoolTarget;   // for bool metrics
            internal string StringTarget; // for rocket:state
            internal float Hysteresis;
            internal bool CustomHysteresis;

            // Runtime / persisted state
            internal WatchState State = WatchState.Armed;
            internal string LastSummary;
            internal string LastDetail;
            internal string LastUnavailableReason;
            internal int FalseStreak;
            internal float FalseSinceGameTime = -1f;
            internal int LastCheckedCycle = -1;
            internal int UnexploredTiles;
            internal bool StillCounting;
        }

        private readonly struct EvalResult
        {
            internal readonly bool Available;
            internal readonly bool Deferred;
            internal readonly bool Matched;
            internal readonly bool ClearedForRearm;
            internal readonly string CurrentText;
            internal readonly string Detail;
            internal readonly string Reason;
            internal readonly string World;
            internal readonly int? X;
            internal readonly int? Y;
            internal readonly int UnexploredTiles;

            private EvalResult(bool available, bool deferred, bool matched, bool cleared, string currentText, string detail, string reason, string world, int? x, int? y, int unexploredTiles)
            {
                Available = available;
                Deferred = deferred;
                Matched = matched;
                ClearedForRearm = cleared;
                CurrentText = currentText;
                Detail = detail;
                Reason = reason;
                World = world;
                X = x;
                Y = y;
                UnexploredTiles = unexploredTiles;
            }

            internal static EvalResult Ok(bool matched, bool cleared, string currentText, string detail = null, string world = null, int? x = null, int? y = null, int unexploredTiles = 0) =>
                new EvalResult(true, false, matched, cleared, currentText, detail, null, world, x, y, unexploredTiles);

            internal static EvalResult Unavailable(string reason, string world = null, int? x = null, int? y = null) =>
                new EvalResult(false, false, false, false, null, null, reason, world, x, y, 0);

            internal static EvalResult Defer(string reason) =>
                new EvalResult(false, true, false, false, null, null, reason, null, null, null, 0);
        }

        private static Game _watchGame;
        private static string _watchColonyUid;
        private static int _watchNextId = 1;
        private static readonly List<WatchRule> WatchRules = new List<WatchRule>();
        private static int _watchCursor;
        private static long _nextWatchTick;

        private static string _watchFileError;

        private static string WatchFilePath
        {
            get
            {
                string dir = Path.GetDirectoryName(BridgeServer.SessionPath);
                if (string.IsNullOrEmpty(dir)) dir = Application.persistentDataPath;
                return Path.Combine(dir, "brutal-oni-watches.json");
            }
        }

        // ---- Entry point for Reads.Methods["watch"] ----

        private static JToken Watch(JObject args)
        {
            EnsureWatchesLoaded();
            string action = (Text(args, "action") ?? InferWatchAction(args)).ToLowerInvariant();
            JToken answer;
            switch (action)
            {
                case "list": answer = WatchList(); break;
                case "add": answer = WatchAdd(args); break;
                case "remove": answer = WatchRemove(args); break;
                default:
                    throw new BridgeException($"Unknown watch action '{action}'. Use: list, add, remove.");
            }
            if (_watchFileError != null) answer["file_error"] = _watchFileError;
            return answer;
        }

        private static string InferWatchAction(JObject args)
        {
            if (Text(args, "kind") != null || Text(args, "metric") != null) return "add";
            if (Text(args, "id") != null) return "remove";
            return "list";
        }

        // ---- Periodic checker called from MainThread.Postfix() ----

        /// <summary>
        /// Evaluates at most one watch rule per frame, spread across time so 50 rules cost next to nothing.
        /// Call from MainThread.Postfix() when not stopped and not transitioning.
        /// </summary>
        internal static void TickWatches()
        {
            if (!ColonyReady) return;
            EnsureWatchesLoaded();
            if (WatchRules.Count == 0 || SpeedControlScreen.Instance.IsPaused) return;

            long now = Stopwatch.GetTimestamp();
            if (now < _nextWatchTick) return;

            long intervalMs = Math.Max(WatchMinStepMs, WatchMinRuleIntervalMs / Math.Max(1, WatchRules.Count));
            _nextWatchTick = now + Math.Max(WatchMinStepTicks, Stopwatch.Frequency * intervalMs / 1000);

            if (_watchCursor >= WatchRules.Count) _watchCursor = 0;
            WatchRule rule = WatchRules[_watchCursor];
            _watchCursor = (_watchCursor + 1) % WatchRules.Count;

            if (EvaluateAndStep(rule, emitEvents: true)) SaveWatchesForCurrentColony();
        }

        // ---- Actions: list, add, remove ----

        private static JToken WatchList()
        {
            int armed = 0, fired = 0, unavailable = 0;
            var firedIds = new List<string>();
            var unavailIds = new List<string>();
            var rows = new JArray();

            for (int i = 0; i < WatchRules.Count; i++)
            {
                WatchRule r = WatchRules[i];
                switch (r.State)
                {
                    case WatchState.Armed: armed++; break;
                    case WatchState.Fired: fired++; firedIds.Add(r.Id); break;
                    case WatchState.Unavailable: unavailable++; unavailIds.Add(r.Id); break;
                }

                string nowText = r.StillCounting ? "still counting"
                    : r.State == WatchState.Unavailable ? $"unavailable: {r.LastUnavailableReason}"
                    : (r.LastSummary ?? "not checked yet");
                string note = BuildRuleNote(r);
                var row = new JArray
                {
                    r.Id,
                    r.State.ToString().ToLowerInvariant(),
                    DescribeRule(r),
                    nowText,
                    string.IsNullOrEmpty(note) ? JValue.CreateNull() : (JToken)note,
                };
                TrimTrailingNulls(row);
                rows.Add(row);
            }

            string summary;
            if (WatchRules.Count == 0)
            {
                summary = "0 watch rules for this colony.";
            }
            else
            {
                var parts = new List<string> { $"{armed} armed" };
                if (fired > 0) parts.Add($"{fired} fired ({string.Join(", ", firedIds)})");
                if (unavailable > 0) parts.Add($"{unavailable} unavailable ({string.Join(", ", unavailIds)})");
                summary = $"{WatchRules.Count} watch rule{(WatchRules.Count == 1 ? "" : "s")}: {string.Join(", ", parts)}.";
            }

            var result = new JObject
            {
                ["result"] = summary,
                ["colony"] = SaveGame.Instance.BaseName,
                ["count"] = WatchRules.Count,
            };
            if (rows.Count > 0)
                result["rules"] = MakeTable(new[] { "id", "state", "rule", "now", "note" }, rows);
            return result;
        }

        private static JToken WatchAdd(JObject args)
        {
            if (WatchRules.Count >= MaxWatchRules)
                throw new BridgeException($"Limit of {MaxWatchRules} watch rules reached for this colony. Remove unused rules first.");

            WatchRule rule = ParseNewRule(args);
            rule.Id = $"w{_watchNextId++}";

            EvalResult eval = EvaluateRule(rule);
            ApplyInitialEval(rule, eval);

            WatchRules.Add(rule);
            SaveWatchesForCurrentColony();

            string stateStr = rule.State.ToString().ToLowerInvariant();
            string desc = DescribeRule(rule);
            string oneLine;
            if (eval.Deferred)
                oneLine = $"Added {rule.Id} ({stateStr}, waiting for inventory count): {desc}.";
            else if (!eval.Available)
                oneLine = $"Added {rule.Id} (unavailable: {eval.Reason}): {desc}.";
            else if (eval.Matched)
                oneLine = $"Added {rule.Id} (already true, state=fired): {desc}; now {eval.CurrentText}.";
            else
                oneLine = $"Added {rule.Id} (armed): {desc}; now {eval.CurrentText}.";

            var result = new JObject
            {
                ["result"] = oneLine,
                ["id"] = rule.Id,
                ["state"] = stateStr,
                ["rule"] = desc,
                ["rearms"] = DescribeRearm(rule),
            };
            if (eval.Available)
            {
                result["now"] = eval.CurrentText;
                if (!string.IsNullOrEmpty(eval.Detail)) result["detail"] = eval.Detail;
                if (eval.UnexploredTiles > 0) result["unexplored_tiles"] = eval.UnexploredTiles;
            }
            else
            {
                result["reason"] = eval.Reason;
            }
            return result;
        }

        private static JToken WatchRemove(JObject args)
        {
            string id = Text(args, "id");
            if (id == null) throw new BridgeException("Give 'id' (e.g. 'w1') or 'all' to remove watch rules.");

            if (string.Equals(id, "all", StringComparison.OrdinalIgnoreCase))
            {
                int removed = WatchRules.Count;
                WatchRules.Clear();
                _watchCursor = 0;
                SaveWatchesForCurrentColony();
                return new JObject
                {
                    ["result"] = $"Removed all {removed} watch rule{(removed == 1 ? "" : "s")}.",
                    ["removed"] = removed,
                    ["remaining"] = 0,
                };
            }

            int idx = WatchRules.FindIndex(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                throw new BridgeException($"No watch rule with id '{id}'. Use watch action:'list' to see current ids.");

            string removedId = WatchRules[idx].Id;
            WatchRules.RemoveAt(idx);
            if (_watchCursor >= WatchRules.Count) _watchCursor = 0;
            SaveWatchesForCurrentColony();

            return new JObject
            {
                ["result"] = $"Removed watch rule {removedId}. {WatchRules.Count} remaining.",
                ["removed"] = removedId,
                ["remaining"] = WatchRules.Count,
            };
        }

        // ---- Rule parsing & validation ----

        private static WatchRule ParseNewRule(JObject args)
        {
            string kind = (Text(args, "kind") ?? "").ToLowerInvariant();
            string metric = (Text(args, "metric") ?? "").ToLowerInvariant();
            string label = Text(args, "label");
            string op = Text(args, "op")?.ToLowerInvariant();

            if (kind.Length == 0)
                throw new BridgeException("Give 'kind': area, building, dupe, stock, or rocket.");
            if (metric.Length == 0)
                throw new BridgeException($"Give 'metric' for kind '{kind}'.");

            var rule = new WatchRule { Kind = kind, Metric = metric, Label = label };

            switch (kind)
            {
                case "area":
                    ParseAreaRule(rule, args, op);
                    break;
                case "building":
                    ParseBuildingRule(rule, args, op);
                    break;
                case "dupe":
                    ParseDupeRule(rule, args, op);
                    break;
                case "stock":
                    ParseStockRule(rule, args, op);
                    break;
                case "rocket":
                    ParseRocketRule(rule, args, op);
                    break;
                default:
                    throw new BridgeException($"Unknown kind '{kind}'. Use: area, building, dupe, stock, rocket.");
            }

            if (args["hysteresis"] != null && args["hysteresis"].Type != JTokenType.Null)
            {
                float h = FloatArg(args, "hysteresis", 0f, 1e9f);
                rule.Hysteresis = h;
                rule.CustomHysteresis = true;
            }
            else if (IsNumericMetric(rule.Kind, rule.Metric))
            {
                rule.Hysteresis = DefaultHysteresis(rule.Kind, rule.Metric, rule.Threshold);
            }
            LimitHysteresis(rule);

            return rule;
        }

        private static void ParseAreaRule(WatchRule rule, JObject args, string op)
        {
            if (rule.Metric != "temp" && rule.Metric != "pressure" && rule.Metric != "element")
                throw new BridgeException("For kind 'area', metric must be: temp, pressure, or element.");

            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            rule.WorldId = world.id;
            int maxHeight = Math.Max(1, world.Height - world.HiddenYOffset);
            if (args["x"] == null || args["y"] == null)
                throw new BridgeException("For kind 'area', give 'x' and 'y' (and optional 'width', 'height').");
            rule.X = Int(args, "x", 0, 0, world.Width - 1);
            rule.Y = Int(args, "y", 0, 0, maxHeight - 1);
            rule.Width = Int(args, "width", 1, 1, Math.Min(MaxWatchAreaSize, world.Width - rule.X));
            rule.Height = Int(args, "height", 1, 1, Math.Min(MaxWatchAreaSize, maxHeight - rule.Y));

            string agg = (Text(args, "agg") ?? (rule.Metric == "element" ? "sum" : "avg")).ToLowerInvariant();
            if (agg != "max" && agg != "min" && agg != "avg" && agg != "sum")
                throw new BridgeException("For kind 'area', 'agg' must be: max, min, avg, or sum.");
            rule.Agg = agg;

            if (rule.Metric == "element")
            {
                string elemName = Text(args, "element") ?? Text(args, "material");
                if (elemName == null)
                    throw new BridgeException("For area metric 'element', give 'element' (e.g. 'Steam', 'Oxygen').");
                Element found = FindElement(elemName);
                if (found == null)
                    throw new BridgeException($"Unknown element '{elemName}'. Use lookup to find element ids.");
                rule.Element = found.id.ToString();
            }

            ParseNumericCondition(rule, args, op);
        }

        private static void ParseBuildingRule(WatchRule rule, JObject args, string op)
        {
            if (rule.Metric != "not_working" && rule.Metric != "broken" && rule.Metric != "overheating_soon"
                && rule.Metric != "storage" && rule.Metric != "battery")
                throw new BridgeException("For kind 'building', metric must be: not_working, broken, overheating_soon, storage, or battery.");

            JToken targetTok = args["target"] ?? args["building_id"];
            if (targetTok == null || targetTok.Type == JTokenType.Null)
                throw new BridgeException("For kind 'building', give 'target' (the building's integer id from buildings/area/inspect).");
            if (!int.TryParse(targetTok.ToString(), out int bid))
                throw new BridgeException("For kind 'building', 'target' must be a whole number building id.");
            rule.BuildingId = bid;
            rule.Target = bid.ToString();

            // Catch typos immediately at add time.
            KPrefabID kpid = KPrefabIDTracker.Get().GetInstance(bid);
            if (kpid == null)
                throw new BridgeException($"No building with id {bid} exists right now. Get building ids from buildings, area, or inspect.");
            WorldContainer w = kpid.gameObject.GetMyWorld();
            if (w == null || !w.IsDiscovered || !Grid.IsVisible(Grid.PosToCell(kpid.gameObject)))
                throw new BridgeException($"Building {bid} is not in a visible area.");

            if (rule.Metric == "not_working" || rule.Metric == "broken")
            {
                ParseBoolCondition(rule, args, op);
            }
            else if (rule.Metric == "overheating_soon")
            {
                if (!kpid.gameObject.TryGetComponent(out Overheatable _))
                    throw new BridgeException($"Building {bid} ({Clean(kpid.gameObject.GetProperName())}) cannot overheat.");
                rule.Op = op ?? "below";
                if (rule.Op != "below" && rule.Op != "above")
                    throw new BridgeException("For 'overheating_soon', 'op' must be 'below' (headroom in C) or 'above'.");
                rule.Threshold = (args["value"] == null || args["value"].Type == JTokenType.Null)
                    ? DefaultOverheatMarginC
                    : FloatArg(args, "value", -1000f, 10000f);
            }
            else if (rule.Metric == "storage")
            {
                if (kpid.gameObject.GetComponents<Storage>().Length == 0)
                    throw new BridgeException($"Building {bid} ({Clean(kpid.gameObject.GetProperName())}) has no Storage.");
                ParseNumericCondition(rule, args, op);
            }
            else if (rule.Metric == "battery")
            {
                if (!kpid.gameObject.TryGetComponent(out Battery _))
                    throw new BridgeException($"Building {bid} ({Clean(kpid.gameObject.GetProperName())}) is not a Battery.");
                ParseNumericCondition(rule, args, op);
            }
        }

        private static void ParseDupeRule(WatchRule rule, JObject args, string op)
        {
            if (rule.Metric != "breath" && rule.Metric != "calories" && rule.Metric != "stress"
                && rule.Metric != "health" && rule.Metric != "stuck" && rule.Metric != "in_rocket")
                throw new BridgeException("For kind 'dupe', metric must be: breath, calories, stress, health, stuck, or in_rocket.");

            string target = Text(args, "target") ?? "any";
            if (!string.Equals(target, "any", StringComparison.OrdinalIgnoreCase))
            {
                MinionIdentity found = FindDupe(target);
                if (found == null)
                    throw new BridgeException($"No live Duplicant named '{target}'. Pass a Duplicant's name or 'any'.");
                rule.Target = Clean(found.GetProperName());
            }
            else
            {
                rule.Target = "any";
            }

            if (rule.Metric == "stuck" || rule.Metric == "in_rocket")
                ParseBoolCondition(rule, args, op);
            else
                ParseNumericCondition(rule, args, op);
        }

        private static void ParseStockRule(WatchRule rule, JObject args, string op)
        {
            if (rule.Metric != "food" && rule.Metric != "oxygen" && rule.Metric != "material")
                throw new BridgeException("For kind 'stock', metric must be: food, oxygen, or material.");

            WorldContainer world = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
            rule.WorldId = world.id;

            if (rule.Metric == "material")
            {
                string mat = Text(args, "element") ?? Text(args, "material") ?? Text(args, "target");
                if (mat == null)
                    throw new BridgeException("For stock metric 'material', give 'element' (e.g. 'Coal', 'Water', 'Steel').");
                Tag tag = ResolveMaterialTag(mat);
                if (!tag.IsValid)
                    throw new BridgeException($"Unknown material '{mat}'. Use resources or lookup to find its id.");
                rule.Element = tag.Name;
            }

            ParseNumericCondition(rule, args, op);
        }

        private static void ParseRocketRule(WatchRule rule, JObject args, string op)
        {
            NeedSpacedOut();
            if (rule.Metric != "state" && rule.Metric != "oxygen" && rule.Metric != "fuel")
                throw new BridgeException("For kind 'rocket', metric must be: state, oxygen, or fuel.");

            string target = Text(args, "target");
            if (target == null)
                throw new BridgeException("For kind 'rocket', give 'target' (the rocket's name from rockets).");
            Clustercraft craft = FindRocket(target);
            if (craft == null)
                throw new BridgeException($"No rocket named '{target}'. Use rockets to see rocket names.");
            rule.Target = Clean(craft.Name);

            if (rule.Metric == "state")
            {
                rule.Op = op ?? "is";
                if (rule.Op != "is" && rule.Op != "not")
                    throw new BridgeException("For rocket metric 'state', 'op' must be 'is' or 'not'.");
                string stateVal = Text(args, "value");
                if (stateVal == null || !TryNormalizeCraftStatus(stateVal, out string canonical))
                    throw new BridgeException("For rocket metric 'state', 'value' must be: Grounded, Launching, InFlight, or Landing.");
                rule.StringTarget = canonical;
            }
            else
            {
                ParseNumericCondition(rule, args, op);
            }
        }

        private static void ParseNumericCondition(WatchRule rule, JObject args, string op)
        {
            if (op != "above" && op != "below")
                throw new BridgeException($"Numeric metric '{rule.Metric}' needs 'op': 'above' or 'below'.");
            if (args["value"] == null || args["value"].Type == JTokenType.Null)
                throw new BridgeException($"Numeric metric '{rule.Metric}' needs a numeric 'value'.");
            rule.Op = op;
            rule.Threshold = FloatArg(args, "value", -1e9f, 1e9f);
        }

        private static void ParseBoolCondition(WatchRule rule, JObject args, string op)
        {
            rule.Op = op ?? "is";
            if (rule.Op != "is" && rule.Op != "not")
                throw new BridgeException($"Boolean metric '{rule.Metric}' needs 'op': 'is' or 'not' (optional, defaults to 'is' true).");
            JToken val = args["value"];
            if (val == null || val.Type == JTokenType.Null) rule.BoolTarget = true;
            else if (val.Type == JTokenType.Boolean) rule.BoolTarget = (bool)val;
            else throw new BridgeException($"Boolean metric '{rule.Metric}' expects true or false for 'value'.");
        }

        private static float FloatArg(JObject args, string key, float min, float max)
        {
            JToken val = args[key];
            if (val == null || (val.Type != JTokenType.Integer && val.Type != JTokenType.Float))
                throw new BridgeException($"'{key}' must be a number.");
            float number = (float)(double)val;
            if (float.IsNaN(number) || float.IsInfinity(number) || number < min || number > max)
                throw new BridgeException($"'{key}' must be from {min} to {max}.");
            return number;
        }

        private static bool IsNumericMetric(string kind, string metric) =>
            !(metric == "not_working" || metric == "broken" || metric == "stuck" || metric == "in_rocket" || (kind == "rocket" && metric == "state"));

        /// <summary>Keeps the re-arm value within what the number can reach; past it the rule would fire once and never again.</summary>
        private static void LimitHysteresis(WatchRule rule)
        {
            if (rule.Metric == "temp" || rule.Metric == "overheating_soon") return; // The only numbers that go below 0.
            float room = rule.Op == "above" ? rule.Threshold : HighestValue(rule) - rule.Threshold;
            rule.Hysteresis = Mathf.Clamp(rule.Hysteresis, 0f, Mathf.Max(0f, room));
        }

        private static float HighestValue(WatchRule rule)
        {
            switch (rule.Metric)
            {
                case "breath":
                case "stress":
                case "health":
                case "battery":
                    return 100f;
                case "calories":
                    return TUNING.DUPLICANTSTATS.STANDARD.BaseStats.MAX_CALORIES / 1000f;
                case "storage":
                    KPrefabID building = KPrefabIDTracker.Get().GetInstance(rule.BuildingId);
                    return building != null ? building.GetComponents<Storage>().Sum(s => s.capacityKg) : float.MaxValue;
                case "fuel":
                    Clustercraft craft = FindRocket(rule.Target);
                    return craft != null ? craft.ModuleInterface.FuelCapacity : float.MaxValue;
                default:
                    return float.MaxValue;
            }
        }

        private static float DefaultHysteresis(string kind, string metric, float threshold)
        {
            float abs = Math.Abs(threshold);
            switch (metric)
            {
                case "temp":
                case "overheating_soon":
                    return Math.Max(2f, abs * 0.05f);
                case "pressure":
                    return Math.Min(abs * 0.5f, Math.Max(0.1f, abs * 0.1f));
                case "breath":
                case "stress":
                case "health":
                case "battery":
                    return 5f;
                case "calories":
                    return 50f; // A Duplicant holds about 4000 kcal, so a share of the value could be out of reach.
                case "food":
                    return Math.Min(abs * 0.5f, Math.Max(500f, abs * 0.1f));
                default: // element, oxygen, material, storage, fuel
                    return Math.Min(abs * 0.5f, Math.Max(1f, abs * 0.1f)); // Half of a small limit, so that it can be reached.
            }
        }

        // ---- State machine: Armed / Fired / Unavailable ----

        private static void ApplyInitialEval(WatchRule rule, EvalResult eval)
        {
            rule.LastCheckedCycle = GameClock.Instance.GetCycle() + 1;
            rule.StillCounting = eval.Deferred;
            rule.UnexploredTiles = eval.UnexploredTiles;
            if (eval.Deferred)
            {
                rule.State = WatchState.Armed;
                rule.LastSummary = "still counting";
                return;
            }
            if (!eval.Available)
            {
                rule.State = WatchState.Unavailable;
                rule.LastUnavailableReason = eval.Reason;
                rule.LastSummary = null;
                return;
            }
            rule.LastSummary = eval.CurrentText;
            rule.LastDetail = eval.Detail;
            rule.LastUnavailableReason = null;
            rule.State = eval.Matched ? WatchState.Fired : WatchState.Armed;
            rule.FalseStreak = 0;
            rule.FalseSinceGameTime = -1f;
        }

        private static bool EvaluateAndStep(WatchRule rule, bool emitEvents)
        {
            EvalResult eval = EvaluateRule(rule);
            rule.LastCheckedCycle = GameClock.Instance.GetCycle() + 1;
            rule.StillCounting = eval.Deferred;
            rule.UnexploredTiles = eval.UnexploredTiles;

            if (eval.Deferred) return false;

            WatchState prevState = rule.State;

            if (!eval.Available)
            {
                rule.LastUnavailableReason = eval.Reason;
                rule.LastSummary = null;
                rule.LastDetail = null;
                rule.FalseStreak = 0;
                rule.FalseSinceGameTime = -1f;
                if (rule.State != WatchState.Unavailable)
                {
                    rule.State = WatchState.Unavailable;
                    if (emitEvents)
                    {
                        string title = rule.Label ?? DescribeRule(rule);
                        string msg = $"{title}: unavailable ({eval.Reason}).";
                        EventFeed.RecordWatch(rule.Id, "unavailable", title, msg, eval.World, eval.X, eval.Y);
                    }
                    return true;
                }
                return false;
            }

            rule.LastSummary = eval.CurrentText;
            rule.LastDetail = eval.Detail;
            rule.LastUnavailableReason = null;

            if (rule.State == WatchState.Unavailable)
            {
                // Target came back; re-arm first, then fall through to check if it matches now.
                rule.State = WatchState.Armed;
                rule.FalseStreak = 0;
                rule.FalseSinceGameTime = -1f;
            }

            if (rule.State == WatchState.Armed)
            {
                if (eval.Matched)
                {
                    rule.State = WatchState.Fired;
                    rule.FalseStreak = 0;
                    rule.FalseSinceGameTime = -1f;
                    if (emitEvents)
                    {
                        string title = rule.Label ?? DescribeRule(rule);
                        string extra = string.IsNullOrEmpty(eval.Detail) ? "" : $"; {eval.Detail}";
                        string unexp = eval.UnexploredTiles > 0 ? $"; {eval.UnexploredTiles} tiles unexplored" : "";
                        string msg = $"{title}: now {eval.CurrentText} ({DescribeCondition(rule)}, {DescribeRearm(rule)}{extra}{unexp}).";
                        EventFeed.RecordWatch(rule.Id, "fired", title, msg, eval.World, eval.X, eval.Y);
                    }
                    return true;
                }
                return prevState != rule.State;
            }

            // State == Fired: wait until value has clearly returned before re-arming.
            if (IsNumericMetric(rule.Kind, rule.Metric))
            {
                if (eval.ClearedForRearm)
                {
                    rule.State = WatchState.Armed;
                    return true;
                }
            }
            else
            {
                if (eval.ClearedForRearm)
                {
                    float nowGame = GameClock.Instance.GetTime();
                    if (rule.FalseStreak == 0) rule.FalseSinceGameTime = nowGame;
                    rule.FalseStreak++;
                    if (rule.FalseStreak >= WatchBoolRearmChecks && nowGame - rule.FalseSinceGameTime >= WatchBoolRearmSeconds)
                    {
                        rule.State = WatchState.Armed;
                        rule.FalseStreak = 0;
                        rule.FalseSinceGameTime = -1f;
                        return true;
                    }
                }
                else
                {
                    rule.FalseStreak = 0;
                    rule.FalseSinceGameTime = -1f;
                }
            }
            return false;
        }

        // ---- Evaluators (strictly read-only) ----

        private static EvalResult EvaluateRule(WatchRule rule)
        {
            try { return Evaluate(rule); }
            catch (Exception ex)
            {
                // An exception escaping here would break Global.Update. The rule turns "unavailable", which is reported as an event.
                if (rule.State != WatchState.Unavailable) UnityEngine.Debug.LogWarning($"[BrutalOni.Bridge] Watch rule {rule.Id} failed: {ex}");
                return EvalResult.Unavailable($"the check failed: {ex.Message}");
            }
        }

        private static EvalResult Evaluate(WatchRule rule)
        {
            switch (rule.Kind)
            {
                case "area": return EvalArea(rule);
                case "building": return EvalBuilding(rule);
                case "dupe": return EvalDupe(rule);
                case "stock": return EvalStock(rule);
                case "rocket": return EvalRocket(rule);
                default: return EvalResult.Unavailable($"unknown kind '{rule.Kind}'");
            }
        }

        private static EvalResult EvalArea(WatchRule rule)
        {
            WorldContainer world = ClusterManager.Instance.GetWorld(rule.WorldId);
            if (world == null || !world.IsDiscovered)
                return EvalResult.Unavailable($"world {rule.WorldId} is gone or undiscovered");

            string worldName = WorldName(world);
            int maxY = Math.Max(1, world.Height - world.HiddenYOffset);
            int x0 = rule.X, y0 = rule.Y;
            int x1 = Math.Min(world.Width, x0 + rule.Width);
            int y1 = Math.Min(maxY, y0 + rule.Height);
            if (x0 >= x1 || y0 >= y1)
                return EvalResult.Unavailable("box is outside world bounds", worldName, x0, y0);

            SimHashes wantedElem = SimHashes.Vacuum;
            if (rule.Metric == "element" && !Enum.TryParse(rule.Element, ignoreCase: true, out wantedElem))
                return EvalResult.Unavailable($"unknown element '{rule.Element}'", worldName, x0, y0);

            bool singleTile = rule.Width == 1 && rule.Height == 1;
            int explored = 0, unexplored = 0, sampled = 0;
            float min = float.MaxValue, max = float.MinValue, sum = 0f;
            int extremeCell = -1;

            for (int ry = y0; ry < y1; ry++)
            {
                int gy = world.WorldOffset.y + ry;
                for (int rx = x0; rx < x1; rx++)
                {
                    int cell = Grid.XYToCell(world.WorldOffset.x + rx, gy);
                    if (!Grid.IsValidCell(cell)) continue;
                    if (!Grid.IsVisible(cell)) { unexplored++; continue; }
                    explored++;

                    Element elem = Grid.Element[cell];
                    float v;
                    if (rule.Metric == "temp")
                    {
                        if (elem.IsVacuum) continue;
                        v = Grid.Temperature[cell] - 273.15f;
                    }
                    else if (rule.Metric == "pressure")
                    {
                        if (!singleTile && elem.IsSolid) continue;
                        v = elem.IsVacuum ? 0f : Grid.Mass[cell];
                    }
                    else // element
                    {
                        v = elem.id == wantedElem ? Grid.Mass[cell] : 0f;
                    }

                    sampled++;
                    sum += v;
                    if (v < min) { min = v; if (rule.Agg == "min") extremeCell = cell; }
                    if (v > max) { max = v; if (rule.Agg == "max") extremeCell = cell; }
                }
            }

            if (explored == 0)
                return EvalResult.Unavailable($"box ({x0},{y0} {rule.Width}x{rule.Height}) is unexplored", worldName, x0, y0);
            if (sampled == 0)
            {
                string why = rule.Metric == "temp" ? "box is all vacuum" : "box is all solid tiles";
                return EvalResult.Unavailable(why, worldName, x0, y0);
            }

            float val = rule.Agg switch
            {
                "max" => max,
                "min" => min,
                "sum" => sum,
                _ => sum / sampled,
            };

            int reportX = x0, reportY = y0;
            if (extremeCell >= 0)
            {
                Grid.CellToXY(extremeCell, out int gx, out int gy);
                reportX = gx - world.WorldOffset.x;
                reportY = gy - world.WorldOffset.y;
            }

            string unit = rule.Metric == "temp" ? "C" : "kg";
            string text = $"{FmtNum(val, rule.Metric == "pressure" ? 2 : 1)} {unit}";
            string detail = singleTile ? null : $"{sampled}/{explored} tiles sampled";
            EvalNumeric(rule, val, out bool matched, out bool cleared);
            return EvalResult.Ok(matched, cleared, text, detail, worldName, reportX, reportY, unexplored);
        }

        private static EvalResult EvalBuilding(WatchRule rule)
        {
            KPrefabID kpid = KPrefabIDTracker.Get().GetInstance(rule.BuildingId);
            if (kpid == null)
                return EvalResult.Unavailable($"building {rule.BuildingId} is gone (deconstructed or destroyed)");

            GameObject go = kpid.gameObject;
            int cell = Grid.PosToCell(go);
            WorldContainer world = go.GetMyWorld();
            if (world == null || !world.IsDiscovered || !Grid.IsVisible(cell))
                return EvalResult.Unavailable($"building {rule.BuildingId} is unexplored");

            string worldName = WorldName(world);
            Grid.CellToXY(cell, out int gx, out int gy);
            int rx = gx - world.WorldOffset.x;
            int ry = gy - world.WorldOffset.y;
            string name = Clean(go.GetProperName());

            switch (rule.Metric)
            {
                case "not_working":
                {
                    bool disabled = go.TryGetComponent(out BuildingEnabledButton btn) && !btn.IsEnabled;
                    bool hasOp = go.TryGetComponent(out Operational op);
                    bool broken = go.TryGetComponent(out BuildingHP hp) && hp.IsBroken;
                    if (!hasOp && !go.TryGetComponent(out BuildingEnabledButton _) && !go.TryGetComponent(out BuildingHP _))
                        return EvalResult.Unavailable($"{name} ({rule.BuildingId}) has no operational state", worldName, rx, ry);
                    bool notWorking = disabled || broken || (hasOp && !op.IsOperational);
                    EvalBool(rule, notWorking, out bool matched, out bool cleared);
                    StatusInfo(go, out _, out _, out string problemText);
                    string text = notWorking ? "not working" : "working";
                    string detail = string.IsNullOrEmpty(problemText) ? name : $"{name}: {problemText}";
                    return EvalResult.Ok(matched, cleared, text, detail, worldName, rx, ry);
                }
                case "broken":
                {
                    if (!go.TryGetComponent(out BuildingHP hp))
                        return EvalResult.Unavailable($"{name} ({rule.BuildingId}) has no BuildingHP", worldName, rx, ry);
                    bool broken = hp.IsBroken;
                    EvalBool(rule, broken, out bool matched, out bool cleared);
                    string text = broken ? "broken" : $"intact ({hp.HitPoints}/{hp.MaxHitPoints} hp)";
                    return EvalResult.Ok(matched, cleared, text, name, worldName, rx, ry);
                }
                case "overheating_soon":
                {
                    if (!go.TryGetComponent(out Overheatable overheatable) || !go.TryGetComponent(out PrimaryElement pe))
                        return EvalResult.Unavailable($"{name} ({rule.BuildingId}) cannot overheat", worldName, rx, ry);
                    // Read overheatTemp attribute directly instead of OverheatTemperature getter (which calls InitializeModifiers).
                    AttributeInstance attr = OverheatAttr(overheatable);
                    float overheatK = attr != null ? attr.GetTotalValue() : overheatable.baseOverheatTemp;
                    float tempK = pe.Temperature;
                    float headroomC = overheatK - tempK;
                    EvalNumeric(rule, headroomC, out bool matched, out bool cleared);
                    string text = $"{FmtNum(headroomC, 1)} C headroom ({FmtNum(tempK - 273.15f, 1)}/{FmtNum(overheatK - 273.15f, 1)} C)";
                    return EvalResult.Ok(matched, cleared, text, name, worldName, rx, ry);
                }
                case "storage":
                {
                    Storage[] storages = go.GetComponents<Storage>();
                    if (storages.Length == 0)
                        return EvalResult.Unavailable($"{name} ({rule.BuildingId}) has no Storage", worldName, rx, ry);
                    float stored = 0f, cap = 0f;
                    for (int i = 0; i < storages.Length; i++)
                    {
                        stored += storages[i].MassStored();
                        cap += storages[i].capacityKg;
                    }
                    EvalNumeric(rule, stored, out bool matched, out bool cleared);
                    string text = $"{FmtNum(stored, 1)} kg";
                    string detail = cap > 0f ? $"{name} (capacity {FmtNum(cap, 0)} kg)" : name;
                    return EvalResult.Ok(matched, cleared, text, detail, worldName, rx, ry);
                }
                case "battery":
                {
                    if (!go.TryGetComponent(out Battery battery))
                        return EvalResult.Unavailable($"{name} ({rule.BuildingId}) is not a Battery", worldName, rx, ry);
                    float pct = battery.Capacity > 0f ? battery.PercentFull * 100f : 0f;
                    EvalNumeric(rule, pct, out bool matched, out bool cleared);
                    string text = $"{FmtNum(pct, 1)}%";
                    string detail = $"{name} ({FmtNum(battery.JoulesAvailable / 1000f, 1)}/{FmtNum(battery.Capacity / 1000f, 0)} kJ)";
                    return EvalResult.Ok(matched, cleared, text, detail, worldName, rx, ry);
                }
                default:
                    return EvalResult.Unavailable($"unknown building metric '{rule.Metric}'", worldName, rx, ry);
            }
        }

        private static EvalResult EvalDupe(WatchRule rule)
        {
            var live = Components.LiveMinionIdentities.Items;
            if (live.Count == 0)
                return EvalResult.Unavailable("no live Duplicants");

            if (!string.Equals(rule.Target, "any", StringComparison.OrdinalIgnoreCase))
            {
                MinionIdentity dupe = FindDupe(rule.Target);
                if (dupe == null)
                    return EvalResult.Unavailable($"Duplicant '{rule.Target}' is gone (dead or missing)");
                return EvalSingleDupe(rule, dupe);
            }

            // "any": evaluate across all live dupes; pick the most extreme applicable one.
            bool numeric = IsNumericMetric(rule.Kind, rule.Metric);
            bool anyApplicable = false;
            bool anyMatched = false;
            bool allCleared = true;
            float worstVal = rule.Op == "above" ? float.MinValue : float.MaxValue;
            EvalResult worstEval = default;
            EvalResult matchedEval = default;

            for (int i = 0; i < live.Count; i++)
            {
                MinionIdentity dupe = live[i];
                if (dupe == null) continue;
                EvalResult res = EvalSingleDupe(rule, dupe, out float numVal);
                if (!res.Available) continue;
                anyApplicable = true;
                if (res.Matched && !anyMatched)
                {
                    anyMatched = true;
                    matchedEval = res;
                }
                if (!res.ClearedForRearm) allCleared = false;
                if (numeric)
                {
                    bool worse = rule.Op == "above" ? numVal > worstVal : numVal < worstVal;
                    if (worse) { worstVal = numVal; worstEval = res; }
                }
                else if (res.Matched)
                {
                    worstEval = res;
                }
                else if (worstEval.CurrentText == null)
                {
                    worstEval = res;
                }
            }

            if (!anyApplicable)
                return EvalResult.Unavailable($"no Duplicant has metric '{rule.Metric}'");

            EvalResult chosen = anyMatched ? matchedEval : worstEval;
            return EvalResult.Ok(anyMatched, allCleared, chosen.CurrentText, chosen.Detail, chosen.World, chosen.X, chosen.Y);
        }

        private static EvalResult EvalSingleDupe(WatchRule rule, MinionIdentity dupe) =>
            EvalSingleDupe(rule, dupe, out _);

        private static EvalResult EvalSingleDupe(WatchRule rule, MinionIdentity dupe, out float numVal)
        {
            numVal = 0f;
            Db db = Db.Get();
            string name = Clean(dupe.GetProperName());
            WorldContainer world = dupe.GetMyWorld();
            string worldName = world != null ? WorldName(world) : null;
            int? rx = null, ry = null;
            if (world != null)
            {
                Grid.CellToXY(Grid.PosToCell(dupe), out int gx, out int gy);
                rx = gx - world.WorldOffset.x;
                ry = gy - world.WorldOffset.y;
            }

            switch (rule.Metric)
            {
                case "breath":
                {
                    AmountInstance amt = db.Amounts.Breath.Lookup(dupe);
                    bool bionic = false;
                    if (amt == null)
                    {
                        amt = db.Amounts.BionicOxygenTank.Lookup(dupe);
                        bionic = amt != null;
                    }
                    if (amt == null || amt.GetMax() <= 0f)
                        return EvalResult.Unavailable($"{name} has no breath/oxygen tank amount", worldName, rx, ry);
                    numVal = amt.value / amt.GetMax() * 100f;
                    EvalNumeric(rule, numVal, out bool matched, out bool cleared);
                    return EvalResult.Ok(matched, cleared, $"{FmtNum(numVal, 0)}%", bionic ? $"{name} (bionic O2)" : name, worldName, rx, ry);
                }
                case "calories":
                {
                    AmountInstance amt = db.Amounts.Calories.Lookup(dupe);
                    if (amt == null)
                        return EvalResult.Unavailable($"{name} has no calories amount (bionic)", worldName, rx, ry);
                    numVal = amt.value / 1000f;
                    EvalNumeric(rule, numVal, out bool matched, out bool cleared);
                    return EvalResult.Ok(matched, cleared, $"{FmtNum(numVal, 0)} kcal", name, worldName, rx, ry);
                }
                case "stress":
                {
                    AmountInstance amt = db.Amounts.Stress.Lookup(dupe);
                    if (amt == null || amt.GetMax() <= 0f)
                        return EvalResult.Unavailable($"{name} has no stress amount", worldName, rx, ry);
                    numVal = amt.value / amt.GetMax() * 100f;
                    EvalNumeric(rule, numVal, out bool matched, out bool cleared);
                    return EvalResult.Ok(matched, cleared, $"{FmtNum(numVal, 0)}%", name, worldName, rx, ry);
                }
                case "health":
                {
                    AmountInstance amt = db.Amounts.HitPoints.Lookup(dupe);
                    if (amt == null || amt.GetMax() <= 0f)
                        return EvalResult.Unavailable($"{name} has no health amount", worldName, rx, ry);
                    numVal = amt.value / amt.GetMax() * 100f;
                    EvalNumeric(rule, numVal, out bool matched, out bool cleared);
                    return EvalResult.Ok(matched, cleared, $"{FmtNum(numVal, 0)}%", name, worldName, rx, ry);
                }
                case "stuck":
                {
                    bool stuck = IsDupeStuck(dupe, out string why);
                    EvalBool(rule, stuck, out bool matched, out bool cleared);
                    return EvalResult.Ok(matched, cleared, stuck ? $"stuck ({why})" : "not stuck", name, worldName, rx, ry);
                }
                case "in_rocket":
                {
                    bool inRocket = world != null && world.IsModuleInterior;
                    EvalBool(rule, inRocket, out bool matched, out bool cleared);
                    return EvalResult.Ok(matched, cleared, inRocket ? $"in rocket ({worldName})" : "not in rocket", name, worldName, rx, ry);
                }
                default:
                    return EvalResult.Unavailable($"unknown dupe metric '{rule.Metric}'", worldName, rx, ry);
            }
        }

        /// <summary>
        /// Mirrors TrappedDuplicantDiagnostic.CheckTrapped (TrappedDuplicantDiagnostic.cs:16-112)
        /// plus entombed check (GameTags.Entombed / DuplicantStatusItems.EntombedChore). Pure read-only.
        /// </summary>
        private static bool IsDupeStuck(MinionIdentity dupe, out string why)
        {
            why = null;
            KPrefabID kpid = dupe.GetComponent<KPrefabID>();
            if (kpid != null && kpid.HasTag(GameTags.Entombed)) { why = "entombed"; return true; }

            if (dupe.TryGetComponent(out KSelectable selectable))
            {
                StatusItemGroup group = selectable.GetStatusItemGroup();
                if (group != null)
                {
                    StatusItem entombedItem = Db.Get().DuplicantStatusItems.EntombedChore;
                    foreach (StatusItemGroup.Entry entry in group)
                        if (entry.item == entombedItem) { why = "entombed"; return true; }
                }
            }

            WorldContainer world = dupe.GetMyWorld();
            if (world == null || world.IsModuleInterior) return false;
            if (!IsBasicallyIdle(kpid)) return false;

            if (!dupe.TryGetComponent(out Navigator nav)) return false;
            List<MinionIdentity> worldMinions = Components.LiveMinionIdentities.GetWorldItems(world.id);
            for (int i = 0; i < worldMinions.Count; i++)
            {
                MinionIdentity other = worldMinions[i];
                if (other == null || other == dupe) continue;
                if (!IsBasicallyIdle(other.GetComponent<KPrefabID>()) && nav.CanReach(other.GetComponent<IApproachable>()))
                    return false;
            }
            if (CanReachEscape(dupe, nav, world)) return false;
            why = "trapped";
            return true;
        }

        private static bool IsBasicallyIdle(KPrefabID kpid) =>
            kpid != null && (kpid.HasTag(GameTags.Idle) || kpid.HasTag(GameTags.RecoveringBreath) || kpid.HasTag(GameTags.MakingMess));

        private static bool CanReachEscape(MinionIdentity dupe, Navigator nav, WorldContainer world)
        {
            List<Telepad> telepads = Components.Telepads.GetWorldItems(world.id);
            if (telepads.Count > 0 && nav.CanReach(telepads[0].GetComponent<IApproachable>())) return true;

            List<WarpReceiver> receivers = Components.WarpReceivers.GetWorldItems(world.id);
            if (receivers.Count > 0 && nav.CanReach(receivers[0].GetComponent<IApproachable>())) return true;

            if (CanReachAssignedBed(dupe, nav, ItemsOn(Components.NormalBeds, world.id))) return true;
            foreach (int childWorldId in world.GetChildWorldIds())
                if (CanReachAssignedBed(dupe, nav, ItemsOn(Components.NormalBeds, childWorldId))) return true;
            return false;
        }

        private static bool CanReachAssignedBed(MinionIdentity dupe, Navigator nav, List<Sleepable> beds)
        {
            if (beds == null) return false;
            for (int i = 0; i < beds.Count; i++)
            {
                Assignable assignable = beds[i].assignable;
                if (assignable != null && assignable.IsAssignedTo(dupe) && nav.CanReach(beds[i].approachable))
                    return true;
            }
            return false;
        }

        private static EvalResult EvalStock(WatchRule rule)
        {
            WorldContainer world = ClusterManager.Instance.GetWorld(rule.WorldId);
            if (world == null || !world.IsDiscovered)
                return EvalResult.Unavailable($"world {rule.WorldId} is gone or undiscovered");

            string worldName = WorldName(world);
            if (rule.Metric == "food")
            {
                float kcal = WorldResourceAmountTracker<RationTracker>.Get().CountAmount(null, world.worldInventory) / 1000f;
                EvalNumeric(rule, kcal, out bool matched, out bool cleared);
                return EvalResult.Ok(matched, cleared, $"{FmtNum(kcal, 0)} kcal", worldName, worldName);
            }
            if (rule.Metric == "oxygen")
            {
                float gasKg = SumBreathableGasKg(world, out int exploredTiles, out int unexploredTiles);
                if (exploredTiles == 0)
                    return EvalResult.Unavailable($"{worldName} has no explored tiles", worldName);
                float storedKg = world.worldInventory.GetTotalAmount(SimHashes.Oxygen.CreateTag(), false);
                float totalKg = gasKg + storedKg;
                EvalNumeric(rule, totalKg, out bool matched, out bool cleared);
                string detail = storedKg > 0.1f
                    ? $"{worldName} ({FmtNum(gasKg, 1)} kg gas + {FmtNum(storedKg, 1)} kg bottled)"
                    : $"{worldName} (breathable gas in explored tiles)";
                return EvalResult.Ok(matched, cleared, $"{FmtNum(totalKg, 1)} kg", detail, worldName, null, null, unexploredTiles);
            }
            if (rule.Metric == "material")
            {
                // Avoid firing false "below" alerts while WorldInventory is still recounting after save load.
                if (StillCounting(world))
                    return EvalResult.Defer($"{worldName} inventory is still counting");

                Tag tag = new Tag(rule.Element);
                float amount = world.worldInventory.GetTotalAmount(tag, false);
                bool isElement = ElementLoader.GetElement(tag) != null;
                string unit = isElement ? "kg" : "units";
                EvalNumeric(rule, amount, out bool matched, out bool cleared);
                return EvalResult.Ok(matched, cleared, $"{FmtNum(amount, 1)} {unit}", $"{rule.Element} in {worldName}", worldName);
            }
            return EvalResult.Unavailable($"unknown stock metric '{rule.Metric}'", worldName);
        }

        private static EvalResult EvalRocket(WatchRule rule)
        {
            if (!DlcManager.IsExpansion1Active() || ClusterGrid.Instance == null)
                return EvalResult.Unavailable("Spaced Out is not active");

            Clustercraft craft = FindRocket(rule.Target);
            if (craft == null)
                return EvalResult.Unavailable($"rocket '{rule.Target}' is gone (dismantled or destroyed)");

            CraftModuleInterface parts = craft.ModuleInterface;
            string name = Clean(craft.Name);

            switch (rule.Metric)
            {
                case "state":
                {
                    string status = craft.Status.ToString();
                    bool eq = string.Equals(status, rule.StringTarget, StringComparison.OrdinalIgnoreCase);
                    bool matched = rule.Op == "is" ? eq : !eq;
                    return EvalResult.Ok(matched, !matched, status, name);
                }
                case "fuel":
                {
                    RocketEngineCluster engine = parts.GetEngine();
                    if (engine == null)
                        return EvalResult.Unavailable($"rocket '{name}' has no engine");
                    float fuelKg = parts.FuelRemaining;
                    EvalNumeric(rule, fuelKg, out bool matched, out bool cleared);
                    string detail = $"{name} (capacity {FmtNum(parts.FuelCapacity, 0)} kg, range {parts.RangeInTiles} hex)";
                    return EvalResult.Ok(matched, cleared, $"{FmtNum(fuelKg, 1)} kg", detail);
                }
                case "oxygen":
                {
                    WorldContainer interior = parts.GetInteriorWorld();
                    if (interior == null)
                        return EvalResult.Unavailable($"rocket '{name}' has no interior cabin");

                    float gasKg = SumBreathableGasKg(interior, out _, out _);
                    float storedKg = SumRocketStoredOxygenKg(craft, interior);
                    float totalKg = gasKg + storedKg;
                    EvalNumeric(rule, totalKg, out bool matched, out bool cleared);
                    string detail = storedKg > 0.1f
                        ? $"{name} ({FmtNum(gasKg, 1)} kg cabin gas + {FmtNum(storedKg, 1)} kg stored O2/Oxylite)"
                        : $"{name} (cabin breathable gas)";
                    return EvalResult.Ok(matched, cleared, $"{FmtNum(totalKg, 1)} kg", detail, WorldName(interior));
                }
                default:
                    return EvalResult.Unavailable($"unknown rocket metric '{rule.Metric}'");
            }
        }

        private static float SumBreathableGasKg(WorldContainer world, out int explored, out int unexplored)
        {
            explored = 0;
            unexplored = 0;
            float kg = 0f;
            int x0 = world.WorldOffset.x;
            int y0 = world.WorldOffset.y;
            int x1 = x0 + world.Width;
            int y1 = y0 + Math.Max(0, world.Height - world.HiddenYOffset);

            for (int gy = y0; gy < y1; gy++)
            {
                int rowStart = gy * Grid.WidthInCells + x0;
                for (int i = 0; i < x1 - x0; i++)
                {
                    int cell = rowStart + i;
                    if (!Grid.IsValidCell(cell)) continue;
                    if (!Grid.IsVisible(cell)) { unexplored++; continue; }
                    explored++;
                    Element elem = Grid.Element[cell];
                    if (elem.IsGas && (elem.id == SimHashes.Oxygen || elem.id == SimHashes.ContaminatedOxygen || elem.HasTag(GameTags.Breathable)))
                        kg += Grid.Mass[cell];
                }
            }
            return kg;
        }

        private static float SumRocketStoredOxygenKg(Clustercraft craft, WorldContainer interior)
        {
            float kg = 0f;
            if (interior.worldInventory != null)
            {
                kg += interior.worldInventory.GetTotalAmount(SimHashes.Oxygen.CreateTag(), false);
                kg += interior.worldInventory.GetTotalAmount(SimHashes.ContaminatedOxygen.CreateTag(), false);
                kg += interior.worldInventory.GetTotalAmount(SimHashes.OxyRock.CreateTag(), false);
            }
            foreach (CargoBayCluster bay in craft.GetAllCargoBays())
            {
                if (bay == null || bay.storage == null) continue;
                List<GameObject> items = bay.storage.items;
                for (int i = 0; i < items.Count; i++)
                {
                    GameObject item = items[i];
                    if (item == null || !item.TryGetComponent(out PrimaryElement pe)) continue;
                    SimHashes id = pe.ElementID;
                    if (id == SimHashes.Oxygen || id == SimHashes.ContaminatedOxygen || id == SimHashes.OxyRock)
                        kg += pe.Mass;
                }
            }
            return kg;
        }

        private static void EvalNumeric(WatchRule rule, float val, out bool matched, out bool cleared)
        {
            if (rule.Op == "above")
            {
                matched = val > rule.Threshold;
                cleared = val <= rule.Threshold - rule.Hysteresis;
            }
            else
            {
                matched = val < rule.Threshold;
                cleared = val >= rule.Threshold + rule.Hysteresis;
            }
        }

        private static void EvalBool(WatchRule rule, bool actual, out bool matched, out bool cleared)
        {
            bool eq = actual == rule.BoolTarget;
            matched = rule.Op == "is" ? eq : !eq;
            cleared = !matched;
        }

        // ---- Lookups ----

        private static MinionIdentity FindDupe(string name)
        {
            var live = Components.LiveMinionIdentities.Items;
            for (int i = 0; i < live.Count; i++)
            {
                MinionIdentity dupe = live[i];
                if (dupe != null && string.Equals(Clean(dupe.GetProperName()), name, StringComparison.OrdinalIgnoreCase))
                    return dupe;
            }
            return null;
        }

        private static Clustercraft FindRocket(string name)
        {
            var crafts = Components.Clustercrafts.Items;
            for (int i = 0; i < crafts.Count; i++)
            {
                Clustercraft c = crafts[i];
                if (c != null && string.Equals(Clean(c.Name), name, StringComparison.OrdinalIgnoreCase))
                    return c;
            }
            return null;
        }

        private static Element FindElement(string query)
        {
            if (Enum.TryParse(query, ignoreCase: true, out SimHashes hash))
            {
                Element exact = ElementLoader.FindElementByHash(hash);
                if (exact != null) return exact;
            }
            List<Element> all = ElementLoader.elements;
            for (int i = 0; i < all.Count; i++)
            {
                Element e = all[i];
                if (string.Equals(e.id.ToString(), query, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Clean(e.name), query, StringComparison.OrdinalIgnoreCase))
                    return e;
            }
            return null;
        }

        private static Tag ResolveMaterialTag(string query)
        {
            Element elem = FindElement(query);
            if (elem != null) return elem.tag;
            Tag direct = new Tag(query); // TagManager.Create would add an unknown name to the game's own list.
            if (Assets.TryGetPrefab(direct) != null) return direct;
            return Tag.Invalid;
        }

        private static bool TryNormalizeCraftStatus(string text, out string canonical)
        {
            foreach (string name in Enum.GetNames(typeof(Clustercraft.CraftStatus)))
            {
                if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase))
                {
                    canonical = name;
                    return true;
                }
            }
            canonical = null;
            return false;
        }

        // ---- Formatting ----

        private static string DescribeRule(WatchRule r)
        {
            string prefix = string.IsNullOrEmpty(r.Label) ? "" : $"[{r.Label}] ";
            string subject;
            switch (r.Kind)
            {
                case "area":
                {
                    string box = r.Width == 1 && r.Height == 1
                        ? $"w{r.WorldId} ({r.X},{r.Y})"
                        : $"w{r.WorldId} ({r.X},{r.Y} {r.Width}x{r.Height})";
                    string what = r.Metric == "element" ? $"{r.Agg} {r.Element}" : $"{r.Agg} {r.Metric}";
                    subject = $"area {box} {what}";
                    break;
                }
                case "building":
                    subject = $"building #{r.BuildingId} {r.Metric}";
                    break;
                case "dupe":
                    subject = $"dupe {r.Target} {r.Metric}";
                    break;
                case "stock":
                    subject = r.Metric == "material" ? $"stock w{r.WorldId} {r.Element}" : $"stock w{r.WorldId} {r.Metric}";
                    break;
                case "rocket":
                    subject = $"rocket {r.Target} {r.Metric}";
                    break;
                default:
                    subject = $"{r.Kind} {r.Metric}";
                    break;
            }
            return $"{prefix}{subject} {DescribeCondition(r)}";
        }

        private static string DescribeCondition(WatchRule r)
        {
            if (r.Kind == "rocket" && r.Metric == "state")
                return $"{r.Op} {r.StringTarget}";
            if (!IsNumericMetric(r.Kind, r.Metric))
                return r.Op == "is" ? (r.BoolTarget ? "is true" : "is false") : (r.BoolTarget ? "is not true" : "is not false");
            string sym = r.Op == "above" ? ">" : "<";
            return $"{sym} {FmtNum(r.Threshold, 2)}";
        }

        private static string DescribeRearm(WatchRule r)
        {
            if (!IsNumericMetric(r.Kind, r.Metric))
                return $"re-arms after {WatchBoolRearmSeconds:0}s clear";
            float target = r.Op == "above" ? r.Threshold - r.Hysteresis : r.Threshold + r.Hysteresis;
            string sym = r.Op == "above" ? "<=" : ">=";
            return $"re-arms {sym} {FmtNum(target, 2)}";
        }

        private static string BuildRuleNote(WatchRule r)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(r.LastDetail)) parts.Add(r.LastDetail);
            if (r.UnexploredTiles > 0) parts.Add($"{r.UnexploredTiles} unexplored tiles");
            parts.Add(DescribeRearm(r));
            return string.Join("; ", parts);
        }

        private static string FmtNum(float val, int digits)
        {
            JToken tok = Num(val, digits);
            return tok.Type == JTokenType.Null ? "null" : tok.ToString(Formatting.None);
        }

        // ---- Per-colony persistence in our own file (never in the save) ----

        private static string CurrentColonyUid()
        {
            if (SaveLoader.Instance != null)
            {
                string uid = SaveGame.GetSaveUniqueID(SaveLoader.Instance.GameInfo);
                if (!string.IsNullOrEmpty(uid)) return uid;
            }
            return SaveGame.Instance != null ? SaveGame.Instance.BaseName : "unknown";
        }

        private static void EnsureWatchesLoaded()
        {
            if (ReferenceEquals(_watchGame, Game.Instance)) return;
            _watchGame = Game.Instance;
            _watchColonyUid = CurrentColonyUid();
            _watchCursor = 0;
            _nextWatchTick = 0;
            WatchRules.Clear();
            _watchNextId = 1;
            _watchFileError = null;

            try
            {
                JObject root = ReadWatchFile();
                JObject colonyObj = root["colonies"]?[_watchColonyUid] as JObject;
                if (colonyObj == null) return;

                _watchNextId = Math.Max(1, colonyObj["next_id"]?.Value<int>() ?? 1);
                if (colonyObj["rules"] is JArray arr)
                {
                    for (int i = 0; i < arr.Count && WatchRules.Count < MaxWatchRules; i++)
                    {
                        if (arr[i] is JObject obj && TryDeserializeRule(obj, out WatchRule rule))
                            WatchRules.Add(rule);
                    }
                }
            }
            catch (Exception ex)
            {
                WatchFileFailed($"Saved watch rules could not be read, so none are active and nothing is saved over them ({WatchFilePath}): {ex.Message}");
            }
        }

        /// <summary>The caller sees it in every watch answer and as an event, until a save works again.</summary>
        private static void WatchFileFailed(string message)
        {
            _watchFileError = message;
            UnityEngine.Debug.LogWarning("[BrutalOni.Bridge] " + message);
            EventFeed.RecordWatch("file", "unavailable", "Watch rule file", message, null, null, null);
        }

        private static void SaveWatchesForCurrentColony()
        {
            if (string.IsNullOrEmpty(_watchColonyUid)) return;
            _watchFileError = null;
            try
            {
                JObject root = ReadWatchFile();
                root["version"] = 1;
                // Only when missing: assigning an object that already has a parent stores a copy of it.
                if (!(root["colonies"] is JObject)) root["colonies"] = new JObject();
                var colonies = (JObject)root["colonies"];

                if (WatchRules.Count == 0)
                {
                    colonies.Remove(_watchColonyUid);
                }
                else
                {
                    var rulesArr = new JArray();
                    for (int i = 0; i < WatchRules.Count; i++) rulesArr.Add(SerializeRule(WatchRules[i]));
                    colonies[_watchColonyUid] = new JObject
                    {
                        ["colony"] = SaveGame.Instance != null ? SaveGame.Instance.BaseName : _watchColonyUid,
                        ["next_id"] = _watchNextId,
                        ["rules"] = rulesArr,
                    };
                }

                string path = WatchFilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, root.ToString(Formatting.Indented));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                WatchFileFailed($"Watch rules could not be saved and will be lost when the game closes ({WatchFilePath}): {ex.Message}");
            }
        }

        private static JObject ReadWatchFile()
        {
            string path = WatchFilePath;
            if (!File.Exists(path)) return new JObject { ["version"] = 1, ["colonies"] = new JObject() };
            string text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return new JObject { ["version"] = 1, ["colonies"] = new JObject() };
            return JObject.Parse(text);
        }

        private static JObject SerializeRule(WatchRule r)
        {
            var obj = new JObject
            {
                ["id"] = r.Id,
                ["kind"] = r.Kind,
                ["metric"] = r.Metric,
                ["op"] = r.Op,
                ["state"] = r.State.ToString().ToLowerInvariant(),
            };
            if (!string.IsNullOrEmpty(r.Label)) obj["label"] = r.Label;
            if (!string.IsNullOrEmpty(r.Target)) obj["target"] = r.Target;
            if (r.WorldId >= 0) obj["world"] = r.WorldId;
            if (r.Kind == "area")
            {
                obj["x"] = r.X;
                obj["y"] = r.Y;
                obj["width"] = r.Width;
                obj["height"] = r.Height;
                obj["agg"] = r.Agg;
            }
            if (!string.IsNullOrEmpty(r.Element)) obj["element"] = r.Element;
            if (r.Kind == "rocket" && r.Metric == "state") obj["value"] = r.StringTarget;
            else if (!IsNumericMetric(r.Kind, r.Metric)) obj["value"] = r.BoolTarget;
            else
            {
                obj["value"] = r.Threshold;
                obj["hysteresis"] = r.Hysteresis;
            }
            return obj;
        }

        private static bool TryDeserializeRule(JObject obj, out WatchRule rule)
        {
            rule = null;
            string id = obj["id"]?.ToString();
            string kind = obj["kind"]?.ToString()?.ToLowerInvariant();
            string metric = obj["metric"]?.ToString()?.ToLowerInvariant();
            string op = obj["op"]?.ToString()?.ToLowerInvariant();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(metric) || string.IsNullOrEmpty(op))
                return false;

            rule = new WatchRule
            {
                Id = id,
                Label = obj["label"]?.ToString(),
                Kind = kind,
                Metric = metric,
                Op = op,
                Target = obj["target"]?.ToString(),
                WorldId = obj["world"]?.Value<int>() ?? -1,
                X = obj["x"]?.Value<int>() ?? 0,
                Y = obj["y"]?.Value<int>() ?? 0,
                Width = Math.Max(1, obj["width"]?.Value<int>() ?? 1),
                Height = Math.Max(1, obj["height"]?.Value<int>() ?? 1),
                Agg = obj["agg"]?.ToString() ?? "avg",
                Element = obj["element"]?.ToString(),
            };

            if (kind == "building" && !int.TryParse(rule.Target, out rule.BuildingId))
                return false;

            if (kind == "rocket" && metric == "state")
            {
                rule.StringTarget = obj["value"]?.ToString();
                if (string.IsNullOrEmpty(rule.StringTarget)) return false;
            }
            else if (!IsNumericMetric(kind, metric))
            {
                rule.BoolTarget = obj["value"]?.Value<bool>() ?? true;
            }
            else
            {
                if (obj["value"] == null) return false;
                rule.Threshold = obj["value"].Value<float>();
                rule.Hysteresis = obj["hysteresis"] != null
                    ? obj["hysteresis"].Value<float>()
                    : DefaultHysteresis(kind, metric, rule.Threshold);
                LimitHysteresis(rule);
            }

            string stateStr = obj["state"]?.ToString()?.ToLowerInvariant();
            if (stateStr == "fired") rule.State = WatchState.Fired;
            else if (stateStr == "unavailable") rule.State = WatchState.Unavailable;
            else rule.State = WatchState.Armed;

            return true;
        }
    }
}
