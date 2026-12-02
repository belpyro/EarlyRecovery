using System;
using System.IO;
using System.Linq;
using EarlyRecovery;

static class CraftTests
{
    public static void Main(string[] args)
    {
        var settings = new RecoverySettings();
        if (settings.Direction != ReturnDirection.Any || !settings.RequireCriticalParts || settings.DebugBypass)
            throw new Exception("Defaults must allow any flight phase and require critical parts outside debug.");
        if (settings.CheckAllPartConfigurations) throw new Exception("Default configuration scope must be avionics and parachutes only.");
        settings.CheckAllPartConfigurations = true;
        foreach (string module in new[] { "ModuleAvionics", "ModuleProceduralAvionics", "ModuleParachute", "RealChuteModule", "RealChuteFAR" })
            if (!ModuleRecoveryIdentity.IsCriticalModule(module)) throw new Exception("Avionics and parachutes must be selected by default: " + module);
        foreach (string module in new[] { "ModuleCommand", "ModuleAblator", "Timer", "kOSProcessor" })
            if (ModuleRecoveryIdentity.IsCriticalModule(module)) throw new Exception("Other parts must require an explicit VAB selection: " + module);
        var altitudeField = typeof(RecoverySettings).GetField("DescentAltitude");
        if (settings.Enabled(altitudeField, null)) throw new Exception("Descent altitude must be inactive in Any mode.");
        settings.Direction = ReturnDirection.Ascending;
        if (settings.Enabled(altitudeField, null)) throw new Exception("Descent altitude must be inactive in Ascent mode.");
        settings.Direction = ReturnDirection.Descending;
        if (!settings.Enabled(altitudeField, null)) throw new Exception("Descent altitude must be editable in Descent mode.");
        settings.DebugBypass = true;
        foreach (string field in new[] { "RequiredLandings", "Direction", "DescentAltitude", "RequireCriticalParts", "CheckAllPartConfigurations" })
            if (settings.Enabled(typeof(RecoverySettings).GetField(field), null)) throw new Exception("Ignored requirement must be disabled in Debug: " + field);
        if (!settings.Enabled(typeof(RecoverySettings).GetField("DebugBypass"), null)) throw new Exception("Debug toggle must stay editable.");
        var savedSettings = new ConfigNode("RecoverySettings");
        settings.Save(savedSettings);
        if (savedSettings.GetValue("Direction") != "Descending" || savedSettings.HasValue("DirectionSelection"))
            throw new Exception("Settings must store the English enum without localized UI labels.");
        var restoredSettings = new RecoverySettings();
        restoredSettings.Load(savedSettings);
        if (restoredSettings.Direction != ReturnDirection.Descending || !restoredSettings.DebugBypass || !restoredSettings.CheckAllPartConfigurations)
            throw new Exception("Stable direction and debug settings did not survive serialization.");
        Console.WriteLine("Real KSP settings API: Any default, conditional descent height and Debug field availability passed.");
        var original = new QualificationBook();
        original.Record("design", "assembly", "flight1", true, true);
        original.Record("design", "assembly", "flight2", true, true);
        var saved = new ConfigNode("SCENARIO");
        BookCodec.Save(original, saved);
        BookCodec.Save(original, saved);
        if (saved.GetNodes("LANDING").Length != 1) throw new Exception("Repeated save duplicated records.");
        // Parse returns the document root; KSP passes the inner SCENARIO to OnLoad.
        var restored = BookCodec.Load(ConfigNode.Parse(saved.ToString()).GetNode("SCENARIO"));
        if (restored.Count("design", "assembly") != 2) throw new Exception("Qualification did not survive a ConfigNode round trip.");
        if (restored.Record("design", "assembly", "flight2", true, true)) throw new Exception("A restored flight was counted twice.");
        var older = new ConfigNode("SCENARIO");
        original.Record("design", "assembly", "flight3", true, true);
        if (BookCodec.Load(older).Count("design", "assembly") != 0 || restored.Count("design", "assembly") != 2)
            throw new Exception("A quickload/revert snapshot retained newer successes.");
        saved.SetValue("schema", "future", true);
        if (BookCodec.Load(saved).Records.Count != 0) throw new Exception("Unknown schema must fail closed.");
        Console.WriteLine("Real KSP ConfigNode persistence, repeated-save, duplicate-flight and rollback checks: passed.");
        CheckRollbackSnapshots();
        CheckScenarioRegistration();
        CheckAvionicsSnapshots();
        CheckTankSnapshots();
        CheckRecoveryReceipts();
        CheckLaunchConfigurationChanges(Path.Combine(args[0], "saves"));
        int count = 0;
        string saves = Path.Combine(args[0], "saves");
        foreach (string file in Directory.EnumerateFiles(saves, "*.craft", SearchOption.AllDirectories).Take(100))
        {
            var node = ConfigNode.Load(file);
            if (node == null || node.GetNodes("PART").Length == 0) continue;
            string hash = Fingerprint.Craft(ConfigurationReader.Read(node), "test-environment");
            node.SetValue("ship", "Renamed craft", true);
            if (hash != Fingerprint.Craft(ConfigurationReader.Read(node), "test-environment")) throw new Exception("Rename changed identity: " + file);
            if (hash != Fingerprint.Craft(ConfigurationReader.Read(ConfigNode.Load(file)), "test-environment")) throw new Exception("Fingerprint is nondeterministic: " + file);
            count++;
        }
        if (count == 0) Console.WriteLine("No saved craft files found; real-craft fixture check skipped.");
        else Console.WriteLine("Read-only fingerprint checks on real KSP craft files: " + count + " passed.");
    }

    private static void CheckLaunchConfigurationChanges(string saves)
    {
        var original = Directory.EnumerateFiles(saves, "*.craft", SearchOption.AllDirectories)
            .OrderBy(file => Path.GetFileName(file) == "temp.craft" ? 0 : 1)
            .Select(file => ConfigNode.Load(file)).FirstOrDefault(node => node != null &&
                new[] { "ModuleROTank", "ModuleProceduralAvionics", "ModuleEngineConfigs" }.All(name =>
                    node.GetNodes("PART").Any(part => part.GetNodes("MODULE").Any(module => module.GetValue("name") == name))) &&
                node.GetNodes("PART").Any(part => part.GetNodes("RESOURCE").Any(resource => resource.GetValue("name") == "SoundingPayload")));
        if (original == null) throw new Exception("A real RO tank / avionics / engine / SoundingPayload craft is required for configuration mutation tests.");
        Func<Tree, string> fingerprint = craft => Fingerprint.Craft(craft, "unchanged-installed-environment");
        string baseline = fingerprint(ConfigurationReader.Read(original));
        var history = new QualificationBook(); history.Record(baseline, QualificationBook.LaunchAssembly, "proven-launch", true, true);
        var cases = new[] {
            new[] { "ModuleROTank", "currentDiameter" }, new[] { "ModuleROTank", "currentLength" },
            new[] { "ModuleROTank", "currentVScale" }, new[] { "ModuleROTank", "currentCore" },
            new[] { "ModuleFuelTanks", "volume" }, new[] { "ModuleFuelTanks", "type" },
            new[] { "ModuleFuelTanks", "utilization" },
            new[] { "ProceduralShapeCylinder", "diameter" }, new[] { "ProceduralShapeCylinder", "length" },
            new[] { "ModuleProceduralAvionics", "avionicsConfigName" }, new[] { "ModuleProceduralAvionics", "avionicsTechLevel" },
            new[] { "ModuleProceduralAvionics", "controllableMass" },
            new[] { "ModuleEngineConfigs", "configuration" }, new[] { "ModuleEngineConfigs", "techLevel" }
        };
        int checks = 0;
        foreach (var change in cases)
        {
            var craft = ConfigurationReader.Read(original);
            var parts = craft.Children.Where(part => part.Name == "PART");
            if (change[0] == "ProceduralShapeCylinder") parts = parts.Where(part => part.Children.Any(module =>
                module.Name == "MODULE" && module.Get("name") == "ModuleProceduralAvionics"));
            if (change[0] == "ModuleFuelTanks") parts = parts.Where(part => part.Children.Any(module =>
                module.Name == "MODULE" && module.Get("name") == "ModuleROTank"));
            var target = parts.SelectMany(part => part.Children).First(module => module.Name == "MODULE" &&
                module.Get("name") == change[0] && module.Get(change[1]) != null);
            string old = target.Get(change[1]);
            string replacement = double.TryParse(old, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double number)
                ? (number + 0.125).ToString("R", System.Globalization.CultureInfo.InvariantCulture) : old + "-different-setting";
            target.Values.RemoveAll(value => value.Key == change[1]); target.Add(change[1], replacement);
            string changed = fingerprint(craft);
            if (change[0] == "ModuleEngineConfigs")
            {
                if (changed != baseline || history.Count(changed, QualificationBook.LaunchAssembly) != 1)
                    throw new Exception("Changing a variant of one engine model invalidated qualification: " + change[1]);
            }
            else
            {
                if (changed == baseline || history.Count(changed, QualificationBook.LaunchAssembly) != 0)
                    throw new Exception("Changed hardware inherited an existing qualification: " + change[0] + "." + change[1]);
                checks++;
            }
        }
        foreach (string field in new[] { "operatingTime", "lastMET", "currentFlightData", "initialFlightData", "missionStartTime", "activeConfig" })
        {
            var craft = ConfigurationReader.Read(original);
            var module = craft.Children.Where(part => part.Name == "PART").SelectMany(part => part.Children)
                .First(node => node.Name == "MODULE" && node.Get("name") == "TestFlightCore");
            module.Values.RemoveAll(value => value.Key == field); module.Add(field, "987654");
            if (fingerprint(craft) != baseline || history.Count(fingerprint(craft), QualificationBook.LaunchAssembly) != 1)
                throw new Exception("TestFlight operating data invalidated a proven configuration: " + field);
        }
        var changedCosts = ConfigurationReader.Read(original);
        var costPart = changedCosts.Children.First(part => part.Name == "PART");
        foreach (string field in new[] { "modCost", "modMass", "modSize" })
        {
            costPart.Values.RemoveAll(value => value.Key == field); costPart.Add(field, "12345");
        }
        if (fingerprint(changedCosts) != baseline) throw new Exception("Derived part cost or mass invalidated the hardware identity.");
        foreach (string field in new[] { "amount", "maxAmount" })
        {
            var craft = ConfigurationReader.Read(original);
            var tank = craft.Children.First(part => part.Name == "PART" &&
                part.Children.Any(module => module.Name == "MODULE" && module.Get("name") == "ModuleROTank") &&
                part.Children.Any(resource => resource.Name == "RESOURCE" && resource.Get(field) != null));
            var resourceNode = tank.Children.First(resource => resource.Name == "RESOURCE" && resource.Get(field) != null);
            double value = double.Parse(resourceNode.Get(field), System.Globalization.CultureInfo.InvariantCulture);
            resourceNode.Values.RemoveAll(item => item.Key == field);
            resourceNode.Add(field, (value + 1).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            if (fingerprint(craft) != baseline || history.Count(fingerprint(craft), QualificationBook.LaunchAssembly) != 1)
                throw new Exception("Resource amount or allocation invalidated unchanged tank hardware: " + field);
        }
        var noPayload = ConfigurationReader.Read(original);
        var payloadPart = noPayload.Children.First(part => part.Name == "PART" &&
            part.Children.Any(resource => resource.Name == "RESOURCE" && resource.Get("name") == "SoundingPayload"));
        payloadPart.Children.RemoveAll(resource => resource.Name == "RESOURCE" && resource.Get("name") == "SoundingPayload");
        foreach (var tankModule in payloadPart.Children.Where(module => module.Name == "MODULE" && module.Get("name") == "ModuleFuelTanks"))
        {
            tankModule.Children.RemoveAll(tank => tank.Name == "TANK" && tank.Get("name") == "SoundingPayload");
            tankModule.Values.RemoveAll(value => value.Key == "mass"); tankModule.Add("mass", "0.1");
        }
        if (fingerprint(noPayload) != baseline || history.Count(fingerprint(noPayload), QualificationBook.LaunchAssembly) != 1)
            throw new Exception("Removing SoundingPayload and its RealFuels allocation changed the tank hardware qualification.");
        if (Fingerprint.Canonical(Fingerprint.HardwareDefinition(noPayload)) !=
            Fingerprint.Canonical(Fingerprint.HardwareDefinition(ConfigurationReader.Read(original))))
            throw new Exception("Resource data leaked into the part-definition environment fingerprint.");
        var empty = ConfigurationReader.Read(original);
        foreach (var part in empty.Children.Where(part => part.Name == "PART"))
        {
            part.Children.RemoveAll(resource => resource.Name == "RESOURCE");
            foreach (var module in part.Children.Where(module => module.Name == "MODULE" && module.Get("name") == "ModuleFuelTanks"))
                module.Children.RemoveAll(tank => tank.Name == "TANK");
        }
        if (fingerprint(empty) != baseline) throw new Exception("Removing all resources changed the hardware fingerprint.");
        var emptyHistory = new QualificationBook(); emptyHistory.Record(fingerprint(empty), QualificationBook.LaunchAssembly, "empty-return", true, true);
        if (emptyHistory.Count(baseline, QualificationBook.LaunchAssembly) != 1)
            throw new Exception("Filling a previously empty tank must not require another hardware qualification.");
        var engineSwap = ConfigurationReader.Read(original);
        var enginePart = engineSwap.Children.First(part => part.Name == "PART" &&
            part.Children.Any(module => module.Name == "MODULE" && module.Get("name") == "ModuleEngineConfigs"));
        string oldId = enginePart.Get("part"), newId = "differentEngine" + oldId.Substring(oldId.LastIndexOf('_'));
        foreach (var part in engineSwap.Children.Where(part => part.Name == "PART"))
            for (int i = 0; i < part.Values.Count; i++)
                part.Values[i] = new System.Collections.Generic.KeyValuePair<string, string>(part.Values[i].Key, part.Values[i].Value.Replace(oldId, newId));
        if (fingerprint(engineSwap) == baseline || history.Count(fingerprint(engineSwap), QualificationBook.LaunchAssembly) != 0)
            throw new Exception("Replacing an engine model inherited qualification even after attachment references were updated.");
        checks++;
        Console.WriteLine("Real-craft hardware mutation checks: " + checks + " passed; resource amounts/capacities, removed SoundingPayload, empty and refilled tanks retain qualification.");
    }

    private sealed class AvionicsFixture
    {
        [KSPField(isPersistant = true, guiActiveEditor = true)] public float controllableMass = 1;
        [KSPField(isPersistant = true, guiActiveEditor = true)] public string avionicsConfigName = "Science-Core";
        [KSPField(isPersistant = true)] public string avionicsTechLevel = "postWarAvionics";
        [KSPField(isPersistant = true, guiActiveEditor = true)] public bool setToDebrisOnStage = false;
        [KSPField(isPersistant = true)] public float currentWatts = 50;
        [KSPField(isPersistant = true)] public bool systemEnabled = true;
        [KSPField(isPersistant = true)] public bool dead = false;
        [KSPField(isPersistant = true, guiActiveEditor = true)] public int unknownSetting = 0;
    }

    private sealed class FuelTankFixture
    {
        [KSPField(isPersistant = true)] public string type = "Tank-Sep-Al";
        [KSPField(isPersistant = true)] public double volume = 1000;
        [KSPField(isPersistant = true, guiActiveEditor = true)] public float utilization = 87;
        [KSPField(isPersistant = true, guiActiveEditor = true)] public int _numberOfAddedMLILayers = 0;
        [KSPField(isPersistant = true)] public float mass = 1;
        [KSPField(isPersistant = true)] public double totalTankArea = 10;
    }
    private static void CheckTankSnapshots()
    {
        var host = new FuelTankFixture();
        var fields = NativeFields(host);
        Func<string> snapshot = () => Fingerprint.Canonical(ConfigurationReader.ModuleFields(
            "ModuleFuelTanks", "RealFuels", "RealFuels.Tanks.ModuleFuelTanks", fields, host));
        string baseline = snapshot();
        host.mass = 0.2f; host.totalTankArea = 20;
        foreach (var field in fields) field.guiActiveEditor = false;
        if (snapshot() != baseline) throw new Exception("Derived tank mass and resource-dependent bookkeeping must not change hardware identity.");
        foreach (var change in new[] {
            new System.Collections.Generic.KeyValuePair<string, object>("type", "Tank-Sep-Al-HP"),
            new System.Collections.Generic.KeyValuePair<string, object>("volume", 1500d),
            new System.Collections.Generic.KeyValuePair<string, object>("utilization", 90f),
            new System.Collections.Generic.KeyValuePair<string, object>("_numberOfAddedMLILayers", 1) })
        {
            var field = host.GetType().GetField(change.Key);
            object original = field.GetValue(host); field.SetValue(host, change.Value);
            if (snapshot() == baseline) throw new Exception("A real hidden tank hardware setting was ignored: " + change.Key);
            field.SetValue(host, original);
        }
        bool rejected = false;
        try { ConfigurationReader.ModuleFields("ModuleFuelTanks", "RealFuels", "RealFuels.Tanks.ModuleFuelTanks",
            fields.Where(field => field.name != "volume"), host); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("Missing physical tank volume must fail closed.");
        Console.WriteLine("Native RealFuels hardware snapshots: hidden type/volume, utilization and insulation protected; derived resource bookkeeping ignored.");
    }

    private static void CheckRecoveryReceipts()
    {
        var id = Guid.NewGuid();
        var receipt = new RecoveryReceipt { Vessel = id.ToString("N"), Design = "design", Assembly = QualificationBook.LaunchAssembly, Flight = "normal-flight", Slots = "0,4,9" };
        var tags = new[] { "0", "4", "9" }.Select(slot => {
            var node = new ConfigNode("MODULE"); node.AddValue("name", "ModuleRecoveryIdentity");
            node.AddValue("Design", receipt.Design); node.AddValue("Flight", receipt.Flight); node.AddValue("Slot", slot);
            node.AddValue("Required", "0,4");
            node.AddValue("ConfigurationVersion", ConfigurationRules.SnapshotVersion);
            node.AddValue("Flown", true); node.AddValue("Assisted", false); node.AddValue("DebugFlight", false);
            return new ProtoPartModuleSnapshot(node);
        }).ToArray();
        Func<bool> matches = () => receipt.Matches(tags.Select(tag => ConfigurationReader.Read(tag.moduleValues)));
        if (!matches()) throw new Exception("Recovered native part snapshots must match their normal-recovery proof.");
        foreach (string flag in new[] { "Assisted", "DebugFlight" })
        {
            tags[0].moduleValues.SetValue(flag, true, true);
            if (matches()) throw new Exception("Normal recovery must reject disqualified flights: " + flag);
            tags[0].moduleValues.SetValue(flag, false, true);
        }
        if (!receipt.Matches(tags.Take(2).Select(tag => ConfigurationReader.Read(tag.moduleValues))))
            throw new Exception("Loss of an engine must not invalidate a completed normal recovery.");
        var intact = VesselIdentity.ReadLaunch(tags.Select(tag => ConfigurationReader.Read(tag.moduleValues)));
        var engineLost = VesselIdentity.ReadLaunch(tags.Take(2).Select(tag => ConfigurationReader.Read(tag.moduleValues)));
        if (!engineLost.SnapshotKnown || !engineLost.CriticalIntact || intact.Design != engineLost.Design || intact.Assembly != engineLost.Assembly)
            throw new Exception("Landing with an unmarked engine missing must certify the same initial launch configuration.");
        var unloaded = (ProtoVessel)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(ProtoVessel));
        unloaded.protoPartSnapshots = tags.Take(2).Select(tag => {
            var part = (ProtoPartSnapshot)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(ProtoPartSnapshot));
            part.modules = new System.Collections.Generic.List<ProtoPartModuleSnapshot> { tag };
            return part;
        }).ToList();
        var unloadedLaunch = VesselIdentity.ReadLaunch(VesselIdentity.StoredLaunchTags(unloaded));
        if (!unloadedLaunch.SnapshotKnown || !unloadedLaunch.Flown || unloadedLaunch.Design != intact.Design || unloadedLaunch.Assembly != intact.Assembly)
            throw new Exception("Normal recovery from tracking station must identify the initial launch from native proto-part snapshots.");
        var chuteLost = VesselIdentity.ReadLaunch(tags.Take(1).Select(tag => ConfigurationReader.Read(tag.moduleValues)));
        if (!chuteLost.SnapshotKnown || chuteLost.CriticalIntact || chuteLost.Design != intact.Design || chuteLost.Assembly != intact.Assembly)
            throw new Exception("Normal recovery may identify the launch after chute loss; early recovery must still see a missing critical part.");
        tags[0].moduleValues.SetValue("Slot", "99", true);
        if (matches()) throw new Exception("New parts must not be introduced during recovery processing.");
        tags[0].moduleValues.SetValue("Slot", "0", true);
        tags[0].moduleValues.SetValue("Flight", "different-flight", true);
        if (matches()) throw new Exception("Another flight must not reuse a normal recovery proof.");
        tags[0].moduleValues.SetValue("Flight", receipt.Flight, true);

        var book = new QualificationBook();
        var receipts = new System.Collections.Generic.Dictionary<Guid, RecoveryReceipt>();
        var saved = new ConfigNode("SCENARIO"); BookCodec.Save(book, saved); RecoveryReceiptCodec.Save(receipts, saved);
        var beforeRequest = new ProtoScenarioModule(saved);
        receipts[id] = receipt;
        RecoveryReceiptCodec.Save(receipts, saved); RecoveryReceiptCodec.Save(receipts, saved);
        if (saved.GetNodes("PENDING_RECOVERY").Length != 1) throw new Exception("Repeated save duplicated normal recovery proofs.");
        var beforeCompletion = new ProtoScenarioModule(saved);
        var loaded = RecoveryReceiptCodec.Load(beforeCompletion.GetData());
        if (loaded.Count != 1 || !loaded[id].Matches(tags.Select(tag => ConfigurationReader.Read(tag.moduleValues))))
            throw new Exception("Normal recovery proof did not survive the native scene-transition snapshot.");
        if (!book.Record(receipt.Design, receipt.Assembly, receipt.Flight, true, true)) throw new Exception("Completed normal recovery did not earn credit.");
        if (book.Count(intact.Design, intact.Assembly) != 1 || book.Count(engineLost.Design, engineLost.Assembly) != 1)
            throw new Exception("A recovered launch with landing damage must qualify the next intact launch of that same configuration.");
        if (book.Record(receipt.Design, receipt.Assembly, receipt.Flight, true, true)) throw new Exception("Landing and normal recovery counted the same flight twice.");
        receipts.Remove(id); BookCodec.Save(book, saved); RecoveryReceiptCodec.Save(receipts, saved);
        var afterCompletion = new ProtoScenarioModule(saved);
        if (BookCodec.Load(afterCompletion.GetData()).Count("design", QualificationBook.LaunchAssembly) != 1 || RecoveryReceiptCodec.Load(afterCompletion.GetData()).Count != 0)
            throw new Exception("Completed recovery must persist its credit and consume its proof.");
        if (BookCodec.Load(beforeRequest.GetData()).Records.Count != 0 || RecoveryReceiptCodec.Load(beforeRequest.GetData()).Count != 0 ||
            BookCodec.Load(beforeCompletion.GetData()).Records.Count != 0 || RecoveryReceiptCodec.Load(beforeCompletion.GetData()).Count != 1)
            throw new Exception("Quickload/revert did not restore the corresponding recovery transaction state.");
        saved.SetValue("schema", "future", true);
        if (RecoveryReceiptCodec.Load(saved).Count != 0) throw new Exception("Unknown history schema must not supply recovery proofs.");
        Console.WriteLine("Native normal-recovery proofs: scene-transition persistence, matching parts/flight, assisted/debug rejection, single credit, consumed proof and rollback passed.");
    }
    private sealed class CommandFixture
    {
        [KSPField(isPersistant = true, guiActiveEditor = true)] public bool hibernation = false;
        [KSPField(isPersistant = true, guiActiveEditor = true)] public bool hibernateOnWarp = false;
    }
    private static BaseField[] NativeFields(object host) => host.GetType().GetFields().Select(field =>
        new BaseField((KSPField)Attribute.GetCustomAttribute(field, typeof(KSPField)), field, host)).ToArray();

    private static void CheckAvionicsSnapshots()
    {
        const string type = "RP0.ProceduralAvionics.ModuleProceduralAvionics";
        var host = new AvionicsFixture();
        var fields = NativeFields(host);
        Func<string> snapshot = () => Fingerprint.Hash(Fingerprint.Canonical(
            ConfigurationReader.ModuleFields("ModuleProceduralAvionics", "RP0", type, fields, host)));
        string baseline = snapshot();
        foreach (bool visible in new[] { false, true })
        {
            foreach (var field in fields) { field.guiActiveEditor = visible; field.Attribute.guiActiveEditor = visible; }
            host.currentWatts = visible ? 100 : 0;
            host.systemEnabled = visible;
            if (snapshot() != baseline) throw new Exception("PAW visibility and runtime power changed the avionics snapshot.");
        }
        foreach (var change in new[] {
            new System.Collections.Generic.KeyValuePair<string, object>("controllableMass", 2f),
            new System.Collections.Generic.KeyValuePair<string, object>("avionicsConfigName", "Near-Earth"),
            new System.Collections.Generic.KeyValuePair<string, object>("avionicsTechLevel", "basicAvionics"),
            new System.Collections.Generic.KeyValuePair<string, object>("setToDebrisOnStage", true),
            new System.Collections.Generic.KeyValuePair<string, object>("unknownSetting", 1) })
        {
            var field = host.GetType().GetField(change.Key);
            object original = field.GetValue(host);
            field.SetValue(host, change.Value);
            foreach (var native in fields) native.guiActiveEditor = false;
            if (snapshot() == baseline) throw new Exception("Real avionics configuration change was ignored: " + change.Key);
            field.SetValue(host, original);
            if (snapshot() != baseline) throw new Exception("Restoring the real avionics setting did not restore its snapshot.");
        }
        bool rejected = false;
        try { ConfigurationReader.ModuleFields("ModuleProceduralAvionics", "RP0", type,
            fields.Where(f => f.name != "avionicsTechLevel"), host); }
        catch (InvalidOperationException) { rejected = true; }
        if (!rejected) throw new Exception("Missing avionics tech level must fail closed.");
        var command = new CommandFixture();
        var commandFields = NativeFields(command);
        Func<string> commandSnapshot = () => Fingerprint.Canonical(ConfigurationReader.ModuleFields(
            "ModuleCommand", "Assembly-CSharp", "ModuleCommand", commandFields, command));
        string commandBaseline = commandSnapshot();
        command.hibernation = true;
        foreach (var field in commandFields) field.guiActiveEditor = false;
        if (commandSnapshot() != commandBaseline) throw new Exception("Entering hibernation must not change the hardware snapshot.");
        command.hibernateOnWarp = true;
        if (commandSnapshot() == commandBaseline) throw new Exception("Changing automatic hibernation must remain detectable.");
        Console.WriteLine("Native KSP BaseField snapshots: PAW visibility and runtime power/hibernation ignored; hardware settings, hidden tech level and unknown editor settings protected.");
    }

    private static void CheckRollbackSnapshots()
    {
        var career = new QualificationBook();
        career.Record("design", "capsule", "launch1", true, true);
        career.Record("design", "capsule", "launch2", true, true);
        var scenario = new ConfigNode("SCENARIO");
        scenario.AddValue("name", "EarlyRecovery.RecoveryScenario");
        scenario.AddValue("scene", "5,6,7,8");
        BookCodec.Save(career, scenario);
        // Use KSP's actual snapshot constructor, the same type stored in Game.scenarios.
        var beforeLanding = new ProtoScenarioModule(scenario);
        career.Record("design", "capsule", "launch3", true, true);
        BookCodec.Save(career, scenario);
        if (BookCodec.Load(beforeLanding.GetData()).Count("design", "capsule") != 2)
            throw new Exception("Live landing credit mutated an older native scenario snapshot.");
        var rolledBack = BookCodec.Load(beforeLanding.GetData());
        if (!rolledBack.Record("design", "capsule", "launch3", true, true) ||
            rolledBack.Record("design", "capsule", "launch3", true, true) || rolledBack.Count("design", "capsule") != 3)
            throw new Exception("Re-flying after rollback must earn exactly one replacement landing credit.");

        var beforeSimulation = new ProtoScenarioModule(scenario);
        var simulationBook = BookCodec.Load(beforeSimulation.GetData());
        // Deliberately contaminate the disposable copy: restoring the career must still isolate it.
        simulationBook.Record("design", "capsule", "simulation-only", true, true);
        var restoredCareer = BookCodec.Load(beforeSimulation.GetData());
        if (restoredCareer.Count("design", "capsule") != 3 ||
            restoredCareer.Records.Single().Flights.Contains("simulation-only"))
            throw new Exception("Simulation-only state leaked into the restored career.");
        var differentCareer = new ConfigNode("SCENARIO");
        BookCodec.Save(new QualificationBook(), differentCareer);
        if (BookCodec.Load(new ProtoScenarioModule(differentCareer).GetData()).Records.Count != 0)
            throw new Exception("Launch history leaked between save games.");

        var module = new ConfigNode("MODULE");
        module.AddValue("name", "ModuleRecoveryIdentity");
        module.AddValue("Design", "design"); module.AddValue("Flight", "launch3");
        module.AddValue("Slot", "0"); module.AddValue("Required", "0");
        module.AddValue("Configuration", "configuration"); module.AddValue("Flown", true);
        module.AddValue("Assisted", false); module.AddValue("DebugFlight", false);
        module.AddValue("GroundChuteCut", false); module.AddValue("ChuteCutInFlight", false);
        var beforeRecovery = new ProtoPartModuleSnapshot(module);
        module.SetValue("Assisted", true, true); module.SetValue("DebugFlight", true, true);
        module.SetValue("GroundChuteCut", true, true); module.SetValue("ChuteCutInFlight", true, true);
        var restoredModule = new ProtoPartModuleSnapshot(beforeRecovery.moduleValues);
        if (restoredModule.moduleValues.GetValue("Flight") != "launch3" ||
            bool.Parse(restoredModule.moduleValues.GetValue("Assisted")) ||
            bool.Parse(restoredModule.moduleValues.GetValue("DebugFlight")) ||
            bool.Parse(restoredModule.moduleValues.GetValue("GroundChuteCut")) ||
            bool.Parse(restoredModule.moduleValues.GetValue("ChuteCutInFlight")))
            throw new Exception("Native part snapshots did not roll back recovery/debug flags with the launch identity.");
        var landedBook = new QualificationBook();
        if (!landedBook.Record("same-design", "capsule", "natural-landing", true,
            AssemblyManifest.ParachuteIntact("CUT", true, true))) throw new Exception("Normal RealChute ground cut rejected landing credit.");
        var landedSave = new ConfigNode("SCENARIO"); BookCodec.Save(landedBook, landedSave);
        var loadedLanding = BookCodec.Load(new ProtoScenarioModule(landedSave).GetData());
        if (loadedLanding.Count("same-design", "capsule") != 1 ||
            loadedLanding.Record("same-design", "capsule", "natural-landing", true, true))
            throw new Exception("Landing credit did not survive native persistence or was duplicated after loading.");
        if (AssemblyManifest.ParachuteIntact("CUT", false, true, true))
            throw new Exception("Early recovery must still reject a critical chute cut in flight.");
        Console.WriteLine("Native KSP scenario/part snapshots: rollback, re-flight deduplication, simulation isolation, save-game separation and flag restore passed.");
    }
    private static void CheckScenarioRegistration()
    {
        var other = new ConfigNode("SCENARIO");
        other.AddValue("name", "OtherScenario"); other.AddValue("scene", "5,7"); other.AddValue("keep", "unchanged");
        var unrelated = new ProtoScenarioModule(other);
        var scenarios = new System.Collections.Generic.List<ProtoScenarioModule> { unrelated };
        var added = Game.AddProtoScenarioModule(scenarios, false, true, typeof(RecoveryScenario), RecoveryScenario.Scenes);
        if (added == null || added.moduleName != nameof(RecoveryScenario) || scenarios.Count != 2 || scenarios[0] != unrelated)
            throw new Exception("Missing history must be registered without replacing other scenarios.");
        var book = new QualificationBook(); book.Record("design", "capsule", "launch", true, true);
        BookCodec.Save(book, added.GetData());
        var existing = Game.AddProtoScenarioModule(scenarios, false, true, typeof(RecoveryScenario), RecoveryScenario.Scenes);
        if (existing != added || scenarios.Count != 2 || BookCodec.Load(existing.GetData()).Count("design", "capsule") != 1)
            throw new Exception("Repeated scenario registration must preserve existing history and avoid duplicates.");
        if (unrelated.GetData().GetValue("keep") != "unchanged") throw new Exception("Unrelated scenario was modified.");
        Console.WriteLine("Native scenario registration: missing history added, existing history retained, no duplicate or unrelated-scenario changes.");
    }
}
