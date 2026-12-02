using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EarlyRecovery
{
    public sealed class VesselIdentity
    {
        public string Design, Flight, Assembly;
        public bool CriticalIntact, ConfigurationIntact, Flown, Assisted, DebugFlight;
        public bool SnapshotKnown, LegacySnapshot;
        public string MissingCriticalSlots = "", ChangedParts = "";
        public int Parts, CriticalParts;
        public static VesselIdentity Read(Vessel vessel)
        {
            if (vessel == null || !vessel.loaded || vessel.parts.Count == 0) return new VesselIdentity();
            var result = ReadLaunch(LiveLaunchTags(vessel));
            if (!result.SnapshotKnown) return result;
            var tags = vessel.parts.Select(ConfigurationReader.Tag).ToList();
            string[] required = tags[0].Required.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            result.CriticalIntact &= Compatibility.CriticalChutesIntact(vessel);
            bool checkAll = RecoverySettings.Current?.CheckAllPartConfigurations == true;
            // The launch manifest freezes VAB selections, including manually marked non-avionics parts.
            var changed = tags.Where(t => (checkAll ? t.FullConfiguration : t.Configuration) !=
                ConfigurationReader.Live(t.part, checkAll || required.Contains(t.Slot))).ToList();
            result.ChangedParts = string.Join(", ", changed.Select(t => t.part.partInfo.title).Distinct().Take(3));
            result.ConfigurationIntact = !result.LegacySnapshot && changed.Count == 0;
            return result;
        }

        public static IEnumerable<Tree> LiveLaunchTags(Vessel vessel) => vessel.parts.Select(part => {
            var tag = ConfigurationReader.Tag(part);
            if (tag == null) return null;
            var node = new Tree("MODULE");
            node.Add("Design", tag.Design); node.Add("Flight", tag.Flight); node.Add("Slot", tag.Slot); node.Add("Required", tag.Required);
            node.Add("ConfigurationVersion", tag.ConfigurationVersion.ToString(CultureInfo.InvariantCulture));
            node.Add("Flown", tag.Flown.ToString()); node.Add("Assisted", tag.Assisted.ToString()); node.Add("DebugFlight", tag.DebugFlight.ToString());
            return node;
        });
        public static IEnumerable<Tree> StoredLaunchTags(ProtoVessel vessel) => vessel.protoPartSnapshots.Select(part => {
            var tag = part.modules.SingleOrDefault(m => m.moduleName == nameof(ModuleRecoveryIdentity));
            return tag == null ? null : ConfigurationReader.Read(tag.moduleValues);
        });
        public static VesselIdentity ReadLaunch(IEnumerable<Tree> source)
        {
            var result = new VesselIdentity();
            var tags = source.ToList();
            if (tags.Count == 0 || tags.Any(t => t == null || new[] { "Design", "Flight", "Slot" }.Any(key => string.IsNullOrEmpty(t.Get(key))) ||
                new[] { "Flown", "Assisted", "DebugFlight" }.Any(key => !bool.TryParse(t.Get(key), out bool value)))) return result;
            var first = tags[0];
            if (tags.Any(t => t.Get("Design") != first.Get("Design") || t.Get("Flight") != first.Get("Flight") ||
                t.Get("Required") != first.Get("Required"))) return result;
            var slots = new HashSet<string>(tags.Select(t => t.Get("Slot")), StringComparer.Ordinal);
            if (slots.Count != tags.Count) return result;
            string requiredText = first.Get("Required") ?? "";
            var required = requiredText.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            result.SnapshotKnown = true;
            result.LegacySnapshot = tags.Any(t => t.Get("ConfigurationVersion") != ConfigurationRules.SnapshotVersion.ToString(CultureInfo.InvariantCulture));
            result.Design = first.Get("Design"); result.Flight = first.Get("Flight");
            // Qualification belongs to the initial launch design, not the set of surviving parts.
            result.Assembly = QualificationBook.LaunchAssembly;
            result.Parts = tags.Count; result.CriticalParts = required.Length;
            result.CriticalIntact = AssemblyManifest.CriticalPresent(requiredText, slots);
            result.MissingCriticalSlots = string.Join(", ", required.Where(slot => !slots.Contains(slot)));
            result.Flown = tags.All(t => bool.Parse(t.Get("Flown")));
            result.Assisted = tags.Any(t => bool.Parse(t.Get("Assisted")));
            result.DebugFlight = tags.Any(t => bool.Parse(t.Get("DebugFlight")));
            return result;
        }

        public static bool Capture(Vessel vessel)
        {
            var craft = ShipConstruction.ShipConfig;
            if (craft == null || vessel.situation != Vessel.Situations.PRELAUNCH || vessel.missionTime > 1) return false;
            var nodes = craft.GetNodes("PART");
            if (nodes.Length != vessel.parts.Count) return false;
            var byId = new Dictionary<uint, int>();
            for (int i = 0; i < nodes.Length; i++)
            {
                string partName = nodes[i].GetValue("part");
                int split = partName?.LastIndexOf('_') ?? -1;
                uint id;
                if (split < 0 || !uint.TryParse(partName.Substring(split + 1), out id) || byId.ContainsKey(id)) return false;
                byId.Add(id, i);
            }
            if (vessel.parts.Any(p => !byId.ContainsKey(p.craftID) || ConfigurationReader.Tag(p) == null ||
                nodes[byId[p.craftID]].GetValue("part") != p.partInfo.name + "_" + p.craftID)) return false;
            var tags = vessel.parts.Select(ConfigurationReader.Tag).ToList();
            string required = string.Join(",", vessel.parts.Where(p => ConfigurationReader.Tag(p).Critical)
                .Select(p => byId[p.craftID].ToString(CultureInfo.InvariantCulture)).OrderBy(s => s, StringComparer.Ordinal));
            string environment = string.Join(";", AssemblyLoader.loadedAssemblies
                .Select(a => a.assembly == typeof(ModuleRecoveryIdentity).Assembly ? "EarlyRecoverySnapshot=" + ConfigurationRules.SnapshotVersion :
                    a.assembly.GetName().Name + "=" + a.assembly.GetName().Version).OrderBy(s => s, StringComparer.Ordinal));
            // Part definitions after ModuleManager include RO / procedural / fuel / parachute setup.
            environment += string.Concat(vessel.parts.Select(p => p.partInfo).Distinct().OrderBy(p => p.name, StringComparer.Ordinal)
                .Select(p => Fingerprint.Canonical(Fingerprint.HardwareDefinition(ConfigurationReader.Read(p.partConfig)))));
            string live = string.Join(";", vessel.parts.OrderBy(p => byId[p.craftID])
                .Select(p => ConfigurationReader.Live(p, ConfigurationReader.Tag(p).Critical)));
            var source = ConfigurationReader.Read(craft);
            string design = Fingerprint.Craft(source, environment + "|critical=" + required + "|live=" + live);
            string flight = Guid.NewGuid().ToString("N");
            bool checkAll = RecoverySettings.Current?.CheckAllPartConfigurations == true;
            foreach (var tag in tags)
            {
                tag.Design = design; tag.Flight = flight;
                tag.Slot = byId[tag.part.craftID].ToString(CultureInfo.InvariantCulture);
                tag.Required = required; tag.Configuration = ConfigurationReader.Live(tag.part, tag.Critical);
                tag.FullConfiguration = checkAll ? ConfigurationReader.Live(tag.part, true) : "";
                tag.ConfigurationVersion = ConfigurationRules.SnapshotVersion;
                tag.Flown = tag.Assisted = tag.DebugFlight = false;
                tag.GroundChuteCut = tag.ChuteCutInFlight = false;
            }
            return true;
        }
    }
}
