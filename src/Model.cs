using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace EarlyRecovery
{
    // Independent of Unity: deterministic serialization, identity and qualification policy.
    public sealed class Tree
    {
        public string Name;
        public readonly List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
        public readonly List<Tree> Children = new List<Tree>();
        public Tree(string name) { Name = name; }
        public string Get(string key) => Values.FirstOrDefault(v => v.Key == key).Value;
        public void Add(string key, string value) => Values.Add(new KeyValuePair<string, string>(key, value));
    }

    public static class Fingerprint
    {
        public const string Version = "ER1";
        public static string Hash(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }
        private static string Pack(string text) => (text ?? "").Length + ":" + (text ?? "");
        // Values can be reordered; child/module order is significant (KSP supports duplicate modules).
        public static string Canonical(Tree tree)
        {
            return Pack(tree.Name) + string.Concat(tree.Values.OrderBy(v => v.Key, StringComparer.Ordinal)
                .ThenBy(v => v.Value, StringComparer.Ordinal).Select(v => Pack(v.Key) + Pack(v.Value))) + "[" +
                string.Concat(tree.Children.Select(Canonical)) + "]";
        }
        public static string Craft(Tree craft, string environment)
        {
            var parts = craft.Children.Where(n => n.Name == "PART").ToList();
            if (parts.Count == 0) throw new ArgumentException("Craft has no parts.");
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < parts.Count; i++)
            {
                string id = parts[i].Get("part");
                if (string.IsNullOrEmpty(id) || ids.ContainsKey(id)) throw new ArgumentException("Invalid craft part IDs.");
                ids.Add(id, "slot" + i);
            }
            var normalized = new Tree("DESIGN");
            normalized.Add("environment", environment);
            normalized.Add("facility", craft.Get("type") ?? "");
            foreach (var part in parts) normalized.Children.Add(Normalize(HardwareDefinition(part), ids));
            return Version + "-" + Hash(Canonical(normalized));
        }
        private static Tree Normalize(Tree source, IDictionary<string, string> ids)
        {
            var node = new Tree(source.Name);
            foreach (var value in source.Values)
            {
                if (source.Name == "PART" && new[] { "persistentId", "flag", "flagURL", "modCost", "modMass", "modSize" }.Contains(value.Key)) continue;
                string text = value.Value;
                if (source.Name == "PART")
                {
                    if (value.Key == "part")
                    {
                        int split = text.LastIndexOf('_');
                        if (split < 0) throw new ArgumentException("Invalid craft part name.");
                        text = text.Substring(0, split) + "_" + ids[text];
                    }
                    else
                    {
                        // Links and attachment strings contain craft IDs. Longest first prevents prefix collisions.
                        foreach (var id in ids.OrderByDescending(p => p.Key.Length))
                            text = ReplaceReference(text, id.Key, id.Value);
                    }
                }
                node.Add(value.Key, text);
            }
            foreach (var child in source.Children)
                if (!(child.Name == "MODULE" && child.Get("name") == "ModuleRecoveryIdentity"))
                    node.Children.Add(Normalize(child, ids));
            return node;
        }
        public static Tree HardwareDefinition(Tree source)
        {
            if (source.Name == "MODULE" && ConfigurationRules.IsEngineModule(source.Get("name")))
            {
                var engine = new Tree("MODULE"); engine.Add("name", source.Get("name")); return engine;
            }
            bool fuelTank = source.Name == "MODULE" && source.Get("name") == "ModuleFuelTanks";
            var result = new Tree(source.Name);
            foreach (var value in source.Values)
                if (!(source.Name == "PART" && new[] { "modCost", "modMass", "modSize" }.Contains(value.Key)) &&
                    !(fuelTank && (value.Key == "mass" || value.Key == "totalTankArea")) &&
                    !(source.Name == "MODULE" && ConfigurationRules.IsRuntimeField(source.Get("name"), value.Key))) result.Add(value.Key, value.Value);
            foreach (var child in source.Children)
                if (!(source.Name == "PART" && child.Name == "RESOURCE") && !(fuelTank && child.Name == "TANK"))
                    result.Children.Add(HardwareDefinition(child));
            return result;
        }
        private static string ReplaceReference(string text, string id, string slot)
        {
            // KSP attachment references end at comma, underscore (attachment geometry) or end of value.
            int start = 0;
            while ((start = text.IndexOf(id, start, StringComparison.Ordinal)) >= 0)
            {
                int end = start + id.Length;
                bool left = start == 0 || text[start - 1] == ',' || text[start - 1] == ' ';
                bool right = end == text.Length || text[end] == ',' || text[end] == '_' || text[end] == ' ';
                if (left && right) { text = text.Substring(0, start) + slot + text.Substring(end); start += slot.Length; }
                else start = end;
            }
            return text;
        }
    }

    public sealed class LandingRecord
    {
        public string Design, Assembly;
        public readonly HashSet<string> Flights = new HashSet<string>(StringComparer.Ordinal);
    }

    public enum ReturnDirection { Any, Descending, Ascending }

    public static class ReturnConditions
    {
        public static string Check(ReturnDirection direction, double descentAltitude, bool requireCriticalParts,
            double verticalSpeed, double altitudeAboveSurface, bool criticalIntact, bool debug)
        {
            if (debug) return null;
            if (requireCriticalParts && !criticalIntact) return "CriticalMissing";
            switch (direction)
            {
                case ReturnDirection.Any: return null;
                case ReturnDirection.Ascending:
                    return verticalSpeed > 0 && !double.IsInfinity(verticalSpeed) ? null : "AscendingOnly";
                case ReturnDirection.Descending:
                    if (!(verticalSpeed < 0) || double.IsInfinity(verticalSpeed)) return "DescendingOnly";
                    return descentAltitude >= 0 && !double.IsInfinity(descentAltitude) && altitudeAboveSurface >= 0 &&
                        altitudeAboveSurface <= descentAltitude ? null : "DescentAltitudeBlocked";
                default: return "UnknownDirection";
            }
        }
    }

    public static class AssemblyManifest
    {
        public static bool IsLaunchInfrastructure(IEnumerable<string> modules) => modules.Contains("LaunchClamp", StringComparer.Ordinal);

        public static bool ParachuteIntact(string state, bool landed = false, bool observedGroundCut = false, bool cutInFlight = false)
        {
            if (cutInFlight) return false;
            if (state == "CUT") return landed && observedGroundCut;
            return new[] { "NONE", "STOWED", "ACTIVE", "SEMIDEPLOYED", "LOWDEPLOYED", "PREDEPLOYED", "DEPLOYED" }
                .Contains(state, StringComparer.Ordinal);
        }

        public static bool CriticalPresent(string required, IEnumerable<string> present)
        {
            if (string.IsNullOrEmpty(required) || present == null) return false;
            var slots = present.ToList();
            if (slots.Any(string.IsNullOrEmpty) || slots.Distinct(StringComparer.Ordinal).Count() != slots.Count) return false;
            var needed = required.Split(',');
            return needed.Length > 0 && needed.All(s => !string.IsNullOrEmpty(s) && slots.Contains(s, StringComparer.Ordinal));
        }
    }

    public static class ConfigurationRules
    {
        public const int SnapshotVersion = 9;
        public static bool IsRuntimeField(string module, string field)
        {
            if (module == "TestFlightCore") return new[] {
                "operatingTime", "lastMET", "currentFlightData", "initialFlightData", "missionStartTime", "activeConfig"
            }.Contains(field);
            if (module == "TestFlightReliability") return field == "lastCheck";
            if (module == "TestFlightReliability_EngineCycle") return new[] {
                "engineOperatingTime", "currentRunTime", "previousOperatingTime", "lastCheck"
            }.Contains(field);
            if (module != null && module.StartsWith("TestFlightFailure_", StringComparison.Ordinal))
                return new[] { "failed", "numIgnitions", "pendingIgnitionDU", "previousTime" }.Contains(field);
            if (module == "kOSProcessor") return field == "RequiredPower";
            if (module == "ModuleCommand") return field == "hibernation";
            if (module == "Timer") return new[] { "isArmed", "triggerTime", "remainingTime" }.Contains(field);
            if (module == "HardDrive") return field == "hdId";
            return false;
        }
        public static bool IsEngineModule(string module) => new[] {
            "ModuleEngineConfigs", "ModuleEngineConfigsBase", "ModuleHybridEngine", "ModuleBimodalEngineConfigs",
            "ModuleEngines", "ModuleEnginesFX", "ModuleEnginesRF"
        }.Contains(module);
        public static bool IncludeModule(string module, bool checkAll) => checkAll ||
            module == "ModuleAvionics" || module == "ModuleProceduralAvionics" ||
            module == "ModuleParachute" || module == "RealChuteModule" || module == "RealChuteFAR";
        public static readonly string[] SmartTimerFields = {
            "triggerDelaySeconds", "triggerDelayMinutes", "allowStage", "useSeconds",
            "group", "agxGroupType", "agxGroupNum", "autoReset", "stagingEnabled"
        };
        public static bool IsSmartTimer(string assembly, string type) => assembly == "SmartParts" && type == "Lib.Timer";
        public static bool IsAvionics(string assembly, string type) => assembly == "RP0" &&
            (type == "RP0.ModuleAvionics" || type == "RP0.ProceduralAvionics.ModuleProceduralAvionics");
        public static bool IsFuelTank(string assembly, string type) => assembly == "RealFuels" && type == "RealFuels.Tanks.ModuleFuelTanks";
        public static IEnumerable<string> RequiredFields(string assembly, string type)
        {
            if (IsSmartTimer(assembly, type)) return SmartTimerFields;
            if (IsFuelTank(assembly, type)) return new[] { "type", "volume", "utilization", "_numberOfAddedMLILayers" };
            if (!IsAvionics(assembly, type)) return Enumerable.Empty<string>();
            return type == "RP0.ModuleAvionics" ? new[] { "setToDebrisOnStage" } :
                new[] { "setToDebrisOnStage", "controllableMass", "avionicsConfigName", "avionicsTechLevel" };
        }

        public static bool IncludeLiveField(string module, string field, bool declaredEditorVisible, string assembly, string type)
        {
            if ((assembly == "TestFlightCore" || assembly == "TestFlight") && IsRuntimeField(module, field)) return false;
            // Current hibernation is operating state; hibernateOnWarp remains a checked setting.
            if (assembly == "Assembly-CSharp" && type == "ModuleCommand" && field == "hibernation") return false;
            if (IsFuelTank(assembly, type))
            {
                if (field == "mass" || field == "totalTankArea") return false;
                if (RequiredFields(assembly, type).Contains(field)) return true;
            }
            if (IsAvionics(assembly, type))
            {
                if (new[] { "currentWatts", "systemEnabled", "dead" }.Contains(field)) return false;
                if (RequiredFields(assembly, type).Contains(field)) return true;
            }
            if (IsSmartTimer(assembly, type))
            {
                // Timer changes its editor visibility at runtime; visibility is not configuration.
                if (new[] { "isArmed", "triggerTime", "remainingTime" }.Contains(field)) return false;
                if (SmartTimerFields.Contains(field)) return true;
            }
            return declaredEditorVisible && IncludeField(module, field);
        }

        public static bool IncludeField(string module, string field)
        {
            if (IsEngineModule(module)) return false;
            if (new[] { "isEnabled", "isOn", "staged", "deploy", "gearDeployed", "animationState" }.Contains(field)) return false;
            // kOS updates this persistent editor-visible field as the processor executes instructions.
            return module != "kOSProcessor" || field != "RequiredPower";
        }
    }

    public sealed class RecoveryReceipt
    {
        public string Vessel, Design, Assembly, Flight, Slots;
        public bool Matches(IEnumerable<Tree> parts)
        {
            if (new[] { Vessel, Design, Assembly, Flight, Slots }.Any(string.IsNullOrEmpty)) return false;
            var tags = parts.ToList();
            if (tags.Count == 0 || tags.Any(t => t == null || t.Get("Design") != Design || t.Get("Flight") != Flight ||
                t.Get("ConfigurationVersion") != ConfigurationRules.SnapshotVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                !IsFlag(t, "Flown", true) || !IsFlag(t, "Assisted", false) || !IsFlag(t, "DebugFlight", false))) return false;
            var slots = tags.Select(t => t.Get("Slot")).ToList();
            return slots.All(s => !string.IsNullOrEmpty(s)) && slots.Distinct(StringComparer.Ordinal).Count() == slots.Count &&
                slots.All(slot => Slots.Split(',').Contains(slot, StringComparer.Ordinal));
        }
        private static bool IsFlag(Tree node, string name, bool expected) => bool.TryParse(node.Get(name), out bool value) && value == expected;
    }

    public sealed class QualificationBook
    {
        public const string LaunchAssembly = "launch-configuration-v1";
        public readonly List<LandingRecord> Records = new List<LandingRecord>();
        public int TotalCount => Records.SelectMany(record => record.Flights).Distinct(StringComparer.Ordinal).Count();
        public int Count(string design, string assembly) => Records.Where(record => record.Design == design && record.Assembly == assembly)
            .SelectMany(record => record.Flights).Distinct(StringComparer.Ordinal).Count();
        public bool Record(string design, string assembly, string flight, bool natural, bool intact)
        {
            if (!natural || !intact || string.IsNullOrEmpty(design) || string.IsNullOrEmpty(assembly) || string.IsNullOrEmpty(flight)) return false;
            // One real flight supplies at most one demonstration, including bounce, separation and reload.
            if (Records.Any(r => r.Design == design && r.Flights.Contains(flight))) return false;
            var record = Records.FirstOrDefault(r => r.Design == design && r.Assembly == assembly);
            if (record == null) { record = new LandingRecord { Design = design, Assembly = assembly }; Records.Add(record); }
            return record.Flights.Add(flight);
        }
        public string Check(string design, string assembly, int required, bool debug, bool configurationIntact)
        {
            if (debug) return null;
            if (!configurationIntact) return "ConfigurationChanged";
            int count = Count(design, assembly);
            return count >= Math.Max(1, required) ? null : "LandingCount";
        }
    }
}
