using System;
using System.Collections.Generic;
using System.Linq;

namespace EarlyRecovery
{
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.SPACECENTER, GameScenes.FLIGHT,
        GameScenes.TRACKSTATION, GameScenes.EDITOR)]
    public sealed class RecoveryScenario : ScenarioModule
    {
        public static readonly GameScenes[] Scenes = { GameScenes.SPACECENTER, GameScenes.FLIGHT, GameScenes.TRACKSTATION, GameScenes.EDITOR };
        public static RecoveryScenario Instance { get; private set; }
        public QualificationBook Book { get; private set; } = new QualificationBook();
        public Dictionary<Guid, RecoveryReceipt> RecoveryReceipts { get; private set; } = new Dictionary<Guid, RecoveryReceipt>();
        public static bool EnsureLoaded()
        {
            if (!Compatibility.RealGame()) return false;
            var game = HighLogic.CurrentGame;
            var runner = ScenarioRunner.Instance;
            if (game == null || runner == null) return false;
            var proto = game.scenarios.FirstOrDefault(p => p.moduleName == nameof(RecoveryScenario));
            if (proto == null)
            {
                proto = game.AddProtoScenarioModule(typeof(RecoveryScenario), Scenes);
                UnityEngine.Debug.Log("[EarlyRecovery] Registered recovery history in the current save.");
            }
            if (proto == null) return false;
            // Load only this scenario; ScenarioRunner.LoadModules would replace its full scenario list.
            if (proto.moduleRef == null) proto.Load(runner);
            Instance = proto.moduleRef as RecoveryScenario;
            return Instance != null;
        }
        public override void OnAwake()
        {
            base.OnAwake();
            Instance = this;
            GameEvents.onVesselRecovered.Add(VesselRecovered);
            UnityEngine.Debug.Log("[EarlyRecovery] Save-local recovery scenario initialized.");
        }
        public void OnDestroy()
        {
            GameEvents.onVesselRecovered.Remove(VesselRecovered);
            if (Instance == this) Instance = null;
        }
        public override void OnLoad(ConfigNode node)
        {
            base.OnLoad(node);
            Instance = this;
            Book = BookCodec.Load(node);
            RecoveryReceipts = RecoveryReceiptCodec.Load(node);
            UnityEngine.Debug.Log("[EarlyRecovery] Loaded save-local recovery history; profiles=" + Book.Records.Count);
        }
        public override void OnSave(ConfigNode node)
        {
            base.OnSave(node);
            BookCodec.Save(Book, node);
            RecoveryReceiptCodec.Save(RecoveryReceipts, node);
            UnityEngine.Debug.Log("[EarlyRecovery] Saved save-local recovery history; profiles=" + Book.Records.Count +
                "; flights=" + Book.TotalCount);
        }
        public void PrepareNormalRecovery(Vessel vessel)
        {
            if (!Compatibility.RealGame() || vessel == null) return;
            RecoveryReceipts.Remove(vessel.id);
            var settings = RecoverySettings.Current;
            if (settings == null || settings.DebugBypass ||
                !vessel.LandedOrSplashed || vessel.situation == Vessel.Situations.PRELAUNCH) return;
            var tags = (vessel.loaded ? VesselIdentity.LiveLaunchTags(vessel) : VesselIdentity.StoredLaunchTags(vessel.protoVessel)).ToList();
            var identity = VesselIdentity.ReadLaunch(tags);
            if (!identity.SnapshotKnown || identity.LegacySnapshot || !identity.Flown || identity.Assisted || identity.DebugFlight) return;
            RecoveryReceipts[vessel.id] = new RecoveryReceipt {
                Vessel = vessel.id.ToString("N"), Design = identity.Design, Assembly = identity.Assembly, Flight = identity.Flight,
                Slots = string.Join(",", tags.Select(tag => tag.Get("Slot")).OrderBy(s => s, StringComparer.Ordinal))
            };
            UnityEngine.Debug.Log("[EarlyRecovery] Prepared normal recovery proof: vessel=" + vessel.id + "; flight=" + identity.Flight);
        }
        private void VesselRecovered(ProtoVessel vessel, bool quick)
        {
            if (!Compatibility.RealGame() || vessel == null) return;
            try
            {
                if (!RecoveryReceipts.TryGetValue(vessel.vesselID, out RecoveryReceipt receipt)) return;
                RecoveryReceipts.Remove(vessel.vesselID);
                var settings = RecoverySettings.Current;
                if (settings == null || settings.DebugBypass || !(vessel.landed || vessel.splashed) ||
                    vessel.situation == Vessel.Situations.PRELAUNCH) return;
                var tags = VesselIdentity.StoredLaunchTags(vessel);
                if (!receipt.Matches(tags))
                {
                    UnityEngine.Debug.LogWarning("[EarlyRecovery] Normal recovery proof rejected: vessel=" + vessel.vesselID);
                    return;
                }
                bool added = Book.Record(receipt.Design, receipt.Assembly, receipt.Flight, true, true);
                UnityEngine.Debug.Log("[EarlyRecovery] Completed normal recovery: vessel=" + vessel.vesselID +
                    "; credited=" + added + "; count=" + Book.Count(receipt.Design, receipt.Assembly) + "; design=" + receipt.Design);
                if (added) ScreenMessages.PostScreenMessage(Text.Get("LandingRecorded", Book.Count(receipt.Design, receipt.Assembly).ToString(),
                    settings.RequiredLandings.ToString()), 6f, ScreenMessageStyle.UPPER_CENTER);
            }
            catch (Exception error) { UnityEngine.Debug.LogError("[EarlyRecovery] Normal recovery credit failed: " + error); }
        }
    }

    public static class RecoveryReceiptCodec
    {
        public static Dictionary<Guid, RecoveryReceipt> Load(ConfigNode node)
        {
            var result = new Dictionary<Guid, RecoveryReceipt>();
            if (node.GetValue("schema") != Fingerprint.Version) return result;
            foreach (var saved in node.GetNodes("PENDING_RECOVERY"))
            {
                if (saved.GetValue("snapshotVersion") != ConfigurationRules.SnapshotVersion.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                    !Guid.TryParse(saved.GetValue("vessel"), out Guid vessel)) continue;
                var receipt = new RecoveryReceipt { Vessel = vessel.ToString("N"), Design = saved.GetValue("design"),
                    Assembly = saved.GetValue("assembly"), Flight = saved.GetValue("flight"), Slots = saved.GetValue("slots") };
                if (new[] { receipt.Design, receipt.Assembly, receipt.Flight, receipt.Slots }.Any(string.IsNullOrEmpty)) continue;
                result[vessel] = receipt;
            }
            return result;
        }
        public static void Save(Dictionary<Guid, RecoveryReceipt> receipts, ConfigNode node)
        {
            node.RemoveNodes("PENDING_RECOVERY");
            foreach (var pair in receipts.OrderBy(p => p.Key))
            {
                var receipt = pair.Value;
                var saved = node.AddNode("PENDING_RECOVERY");
                saved.AddValue("snapshotVersion", ConfigurationRules.SnapshotVersion);
                saved.AddValue("vessel", pair.Key.ToString("N")); saved.AddValue("design", receipt.Design);
                saved.AddValue("assembly", receipt.Assembly); saved.AddValue("flight", receipt.Flight); saved.AddValue("slots", receipt.Slots);
            }
        }
    }

    [KSPAddon(KSPAddon.Startup.SpaceCentre, false)]
    public sealed class RecoveryHistoryLoader : UnityEngine.MonoBehaviour
    {
        public System.Collections.IEnumerator Start()
        {
            for (int frame = 0; frame < 120; frame++)
            {
                if (RecoveryScenario.EnsureLoaded()) yield break;
                yield return null;
            }
            UnityEngine.Debug.LogWarning("[EarlyRecovery] Recovery history is not available; registration will retry in flight.");
        }
    }

    public static class BookCodec
    {
        public static QualificationBook Load(ConfigNode node)
        {
            var book = new QualificationBook();
            if (node.GetValue("schema") != Fingerprint.Version) return book;
            foreach (var saved in node.GetNodes("LANDING"))
                foreach (string flight in saved.GetValues("flight"))
                    book.Record(saved.GetValue("design"), saved.GetValue("assembly"), flight, true, true);
            return book;
        }
        public static void Save(QualificationBook book, ConfigNode node)
        {
            node.SetValue("schema", Fingerprint.Version, true);
            node.RemoveNodes("LANDING");
            foreach (var record in book.Records)
            {
                var saved = node.AddNode("LANDING");
                saved.AddValue("design", record.Design);
                saved.AddValue("assembly", record.Assembly);
                foreach (string flight in record.Flights.OrderBy(f => f, StringComparer.Ordinal)) saved.AddValue("flight", flight);
            }
        }
    }
}
