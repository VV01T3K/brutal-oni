using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace BrutalOni.Bridge
{
    internal static partial class Reads
    {
        private const int MaxListed = 25;

        /// <summary>
        /// One object in full, by its id, or everything at a position. Naming a component dumps its
        /// stored fields. Fields only: reading a property runs game code, which could change something.
        /// </summary>
        private static JToken Inspect(JObject args)
        {
            if (Text(args, "id") == null)
            {
                if (Text(args, "x") == null || Text(args, "y") == null) throw new BridgeException("Give an object's 'id', or 'x' and 'y'.");
                WorldContainer at = FindWorld(args) ?? ClusterManager.Instance.activeWorld;
                int cell = Grid.XYToCell(at.WorldOffset.x + Int(args, "x", 0, 0, at.Width - 1), at.WorldOffset.y + Int(args, "y", 0, 0, at.Height - 1));
                if (!Grid.IsVisible(cell)) throw new BridgeException("That position is unexplored.");
                return InspectCell(cell, at);
            }

            KPrefabID target = KPrefabIDTracker.Get().GetInstance(Int(args, "id", 0, int.MinValue, int.MaxValue));
            if (target == null) throw new BridgeException("No object has that id now. It may have been removed; ids come from the other tools.");
            GameObject go = target.gameObject;
            WorldContainer world = go.GetMyWorld();
            if (world == null || !world.IsDiscovered || !Grid.IsVisible(Grid.PosToCell(go))) throw new BridgeException("That object is not somewhere you can see.");

            string wanted = Text(args, "component");
            if (wanted != null)
            {
                List<Component> matching = go.GetComponents<Component>().Where(c => c != null && string.Equals(c.GetType().Name, wanted, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matching.Count == 0) throw new BridgeException($"It has no component '{wanted}'. It has: {string.Join(", ", ComponentNames(go))}.");
                return new JArray(matching.Select(c => Fields(c, 3)));
            }

            bool detail = Flag(args, "detail");
            JObject item = DescribeObject(go, world);
            if (item["priority"] != null && item["priority"].Type == JTokenType.Integer && (long)item["priority"] == 5)
                item.Remove("priority");
            item["world"] = world.id;
            if (go.TryGetComponent(out PrimaryElement material)) item["mass_kg"] = Num(material.Mass, 2);
            if (go.TryGetComponent(out Klei.AI.Modifiers modifiers))
            {
                if (modifiers.amounts.ModifierList.Count > 0)
                    item["amounts"] = new JObject(modifiers.amounts.ModifierList.Select(a => new JProperty(a.amount.Id,
                        new JObject { ["value"] = Num(a.value, 2), ["max"] = Num(a.GetMax(), 2), ["per_cycle"] = Num(a.GetDelta() * 600f, 2) })));
                if (detail && modifiers.attributes.AttributeTable.Count > 0)
                    item["attributes"] = new JObject(modifiers.attributes.AttributeTable.Select(a => new JProperty(a.Attribute.Id, Num(a.GetTotalValue(), 2))));
            }
            Storage[] storages = go.GetComponents<Storage>();
            if (storages.Length > 0)
            {
                var stArr = new JArray();
                foreach (Storage s in storages)
                {
                    if (s.capacityKg <= 0f && s.items.Count == 0) continue;
                    var stObj = new JObject { ["kg"] = Num(s.MassStored(), 2), ["capacity_kg"] = Num(s.capacityKg, 0) };
                    JArray contents = Contents(s);
                    if (contents.Count > 0) stObj["contents"] = contents;
                    stArr.Add(stObj);
                }
                if (stArr.Count > 0) item["storage"] = stArr;
            }
            if (detail)
            {
                if (target.Tags.Count > 0)
                    item["tags"] = new JArray(target.Tags.Select(t => t.Name).OrderBy(t => t, StringComparer.Ordinal));
                if (go.TryGetComponent(out StateMachineController machines))
                {
                    var states = new JObject();
                    foreach (StateMachine.Instance machine in machines) states[machine.GetType().FullName] = machine.GetCurrentState()?.name;
                    if (states.Count > 0) item["states"] = states;
                }
                item["components"] = new JArray(ComponentNames(go));
            }
            else
            {
                item["hint"] = "Pass detail=true for components, states, attributes and tags (or component=<name> for fields).";
            }
            return item;
        }

        private static JObject InspectCell(int cell, WorldContainer world)
        {
            Element element = Grid.Element[cell];
            var result = new JObject
            {
                ["element"] = element.id.ToString(),
                ["mass_kg"] = Num(Grid.Mass[cell], 3),
                ["temperature_c"] = element.IsVacuum ? JValue.CreateNull() : Celsius(Grid.Temperature[cell]),
            };
            float rad = Grid.Radiation[cell];
            if (rad > 0f) result["radiation"] = Num(rad);
            if (Grid.DiseaseIdx[cell] != byte.MaxValue)
                result["germs"] = new JObject { ["kind"] = Db.Get().Diseases[Grid.DiseaseIdx[cell]].Id, ["count"] = Grid.DiseaseCount[cell] };

            var found = new HashSet<GameObject>();
            for (int layer = 0; layer < (int)ObjectLayer.NumLayers; layer++)
            {
                GameObject go = Grid.Objects[cell, layer];
                if (go != null) found.Add(go);
            }
            // Walk the cell's pickupable linked list directly instead of scanning every pickupable in the colony.
            GameObject pileHead = Grid.Objects[cell, (int)ObjectLayer.Pickupables];
            if (pileHead != null && pileHead.TryGetComponent(out Pickupable first))
            {
                for (ObjectLayerListItem node = first.objectLayerListItem; node != null; node = node.nextItem)
                    if (node.gameObject != null) found.Add(node.gameObject);
            }
            foreach (Brain brain in Components.Brains.GetWorldItems(world.id))
                if (brain != null && Grid.PosToCell(brain) == cell) found.Add(brain.gameObject);

            var rows = new JArray();
            int total = 0;
            foreach (GameObject go in found)
            {
                if (!go.TryGetComponent(out KPrefabID _)) continue;
                total++;
                if (rows.Count < MaxListed) rows.Add(ObjectRow(go, world, false));
            }
            if (rows.Count > 0) result["objects"] = MakeTable(ObjectCols, rows);
            if (total > rows.Count)
            {
                result["objects_total"] = total;
                result["objects_shown"] = rows.Count;
            }
            return result;
        }

        private static IEnumerable<string> ComponentNames(GameObject go) =>
            go.GetComponents<Component>().Where(c => c != null).Select(c => c.GetType().Name).Distinct();

        private static JObject Fields(object target, int depth)
        {
            var result = new JObject { ["type"] = target.GetType().Name };
            for (Type type = target.GetType(); type != null && type != typeof(KMonoBehaviour) && type != typeof(MonoBehaviour) && type != typeof(object); type = type.BaseType)
                foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (typeof(Delegate).IsAssignableFrom(field.FieldType)) continue;
                    string name = field.Name.StartsWith("<", StringComparison.Ordinal) ? field.Name.Substring(1, field.Name.IndexOf('>') - 1) : field.Name;
                    if (result[name] == null) result[name] = FieldValue(field.GetValue(target), depth);
                }
            return result;
        }

        private static JToken FieldValue(object value, int depth)
        {
            switch (value)
            {
                case null: return JValue.CreateNull();
                case string text: return Clean(text);
                case float number: return Num(number, 4);
                case double number: return Num((float)number, 4);
                case bool flag: return flag;
                case Enum choice: return choice.ToString();
                case Tag tag: return tag.Name;
                case UnityEngine.Object unity: return unity == null ? "(destroyed)" : $"({unity.GetType().Name}) {Clean(unity.name)}";
                case Klei.AI.AmountInstance amount: return Num(amount.value, 2);
                case Resource resource: return resource.Id;
            }
            if (value.GetType().IsPrimitive) return JToken.FromObject(value);
            if (value is IDictionary table)
            {
                var pairs = new JArray();
                foreach (DictionaryEntry pair in table)
                {
                    if (pairs.Count == MaxListed) { pairs.Add($"... {table.Count - MaxListed} more"); break; }
                    pairs.Add(new JObject { ["key"] = FieldValue(pair.Key, depth - 1), ["value"] = FieldValue(pair.Value, depth - 1) });
                }
                return pairs;
            }
            if (value is IList)
            {
                var list = new JArray();
                int count = 0;
                foreach (object entry in (IEnumerable)value)
                {
                    if (++count <= MaxListed)
                        list.Add(FieldValue(entry, depth - 1));
                }
                if (count > MaxListed) list.Add($"... {count - MaxListed} more");
                return list;
            }
            return depth <= 0 ? $"({value.GetType().Name})" : (JToken)Fields(value, depth - 1);
        }
    }
}
