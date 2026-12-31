using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    /// <summary>
    /// Every method here only reads. Positions are relative to the planetoid: x from its left edge,
    /// y from its bottom. Anything the player cannot see yet is left out or marked as unexplored.
    /// </summary>
    internal static partial class Reads
    {
        private static readonly Dictionary<string, Func<JObject, JToken>> Methods = new Dictionary<string, Func<JObject, JToken>>
        {
            ["worlds"] = Worlds,
            ["resources"] = Resources,
            ["dupes"] = Dupes,
            ["alerts"] = Alerts,
            ["research"] = ResearchState,
            ["rockets"] = Rockets,
            ["starmap"] = Starmap,
            ["area"] = Area,
            ["buildings"] = Buildings,
            ["power"] = Power,
            ["geysers"] = Geysers,
            ["production"] = Production,
            ["life"] = Life,
            ["inspect"] = Inspect,
            ["lookup"] = Lookup,
            ["codex"] = Codex,
        };

        internal static JToken Run(string method, JObject args)
        {
            if (method == "status") return Status();
            if (method == "log") return GameLog.Read(Flag(args, "errors_only"), Text(args, "query"), Int(args, "limit", 30, 1, 200));
            if (method == null || !Methods.TryGetValue(method, out Func<JObject, JToken> read))
                throw new BridgeException($"Unknown method '{method}'. Known: status, log, {string.Join(", ", Methods.Keys)}.");
            if (!ColonyReady) throw new BridgeException("No colony is loaded.");
            return read(args);
        }

        private static bool ColonyReady => Game.Instance != null && GameClock.Instance != null && ClusterManager.Instance != null
            && ClusterManager.Instance.activeWorld != null && SaveGame.Instance != null && SpeedControlScreen.Instance != null;

        private static JToken Status()
        {
            var status = new JObject { ["game_build"] = KleiVersion.ChangeList, ["colony_loaded"] = ColonyReady };
            if (!ColonyReady) return status;
            status["colony"] = SaveGame.Instance.BaseName;
            status["cycle"] = GameClock.Instance.GetCycle() + 1;
            status["cycle_percent"] = Num(GameClock.Instance.GetCurrentCycleAsPercentage() * 100f, 0);
            status["paused"] = SpeedControlScreen.Instance.IsPaused;
            status["speed_setting"] = SpeedControlScreen.Instance.GetSpeed() + 1;
            status["spaced_out"] = DlcManager.IsExpansion1Active();
            status["dlcs"] = new JArray(DlcManager.GetActiveDLCIds());
            status["sandbox"] = SaveGame.Instance.sandboxEnabled;
            status["player_is_viewing"] = WorldName(ClusterManager.Instance.activeWorld);
            status["dupes"] = Components.LiveMinionIdentities.Count;
            return status;
        }

        // ---- Shared helpers ----

        private static readonly Regex RichText = new Regex(@"</?(link|color|b|i|u|size|style|sprite|sub|sup|smallcaps|indent|alpha)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static string Clean(string text) => text == null ? null : RichText.Replace(text, "").Trim();

        private static string TagName(Tag tag) => Clean(tag.ProperName());

        /// <summary>JSON has no infinity or NaN, so those become null.</summary>
        private static JToken Num(float value, int digits = 1) =>
            float.IsNaN(value) || float.IsInfinity(value) ? JValue.CreateNull() : new JValue(Math.Round((double)value, digits));

        private static JToken Celsius(float kelvin) => Num(kelvin - 273.15f);

        private static JToken Cycles(float seconds) => Num(seconds / 600f, 2);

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

        private static bool Has(string text, string query) => text != null && text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        private static string WorldName(WorldContainer world) => Clean(world.GetProperName());

        private static List<WorldContainer> KnownWorlds() =>
            ClusterManager.Instance.WorldContainers.Where(w => w != null && w.IsDiscovered).OrderBy(w => w.id).ToList();

        /// <summary>The planetoid named by the 'world' argument (id or name), or null if there is none.</summary>
        private static WorldContainer FindWorld(JObject args)
        {
            string wanted = Text(args, "world");
            if (wanted == null) return null;
            List<WorldContainer> known = KnownWorlds();
            List<WorldContainer> found = int.TryParse(wanted, out int id)
                ? known.Where(w => w.id == id).ToList()
                : known.Where(w => string.Equals(WorldName(w), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count == 1) return found[0];
            string choices = string.Join(", ", known.Select(w => $"{w.id} = {WorldName(w)}"));
            throw new BridgeException($"{(found.Count == 0 ? "No" : "More than one")} known world matches '{wanted}'. Worlds: {choices}.");
        }

        private static List<WorldContainer> WantedWorlds(JObject args)
        {
            WorldContainer world = FindWorld(args);
            return world == null ? KnownWorlds() : new List<WorldContainer> { world };
        }

        private static void PutPosition(JObject into, WorldContainer world, int cell)
        {
            Grid.CellToXY(cell, out int x, out int y);
            into["x"] = x - world.WorldOffset.x;
            into["y"] = y - world.WorldOffset.y;
        }

        private static JArray StatusItems(GameObject go)
        {
            var names = new JArray();
            StatusItemGroup group = go.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
            if (group == null) return names;
            foreach (StatusItemGroup.Entry entry in group) names.Add(Clean(entry.GetName()));
            return names;
        }

        private static bool HasProblem(GameObject go)
        {
            StatusItemGroup group = go.TryGetComponent(out KSelectable selectable) ? selectable.GetStatusItemGroup() : null;
            if (group == null) return false;
            foreach (StatusItemGroup.Entry entry in group)
                if (entry.item.notificationType == NotificationType.Bad || entry.item.notificationType == NotificationType.BadMinor
                    || entry.item.notificationType == NotificationType.DuplicantThreatening) return true;
            return false;
        }
    }
}
