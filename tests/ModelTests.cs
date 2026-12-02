using System;
using System.Linq;
using EarlyRecovery;

static class ModelTests
{
    private static int checks;
    private static void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    private static Tree Craft(string suffix, string config = "AJ10", string diameter = "1.0", string fuel = "100", string chute = "Nylon", string engineType = "engine")
    {
        var craft = new Tree("ship"); craft.Add("ship", "Name " + suffix); craft.Add("type", "VAB");
        var command = new Tree("PART"); command.Add("part", "pod_" + suffix); command.Add("persistentId", suffix);
        command.Add("link", engineType + "_" + suffix); command.Add("attN", "bottom," + engineType + "_" + suffix + "_0|1|0");
        var realChute = new Tree("MODULE"); realChute.Add("name", "RealChuteModule"); realChute.Add("material", chute); command.Children.Add(realChute);
        var engine = new Tree("PART"); engine.Add("part", engineType + "_" + suffix); engine.Add("parent", "pod_" + suffix);
        var rf = new Tree("MODULE"); rf.Add("name", "ModuleEngineConfigs"); rf.Add("configuration", config); engine.Children.Add(rf);
        var pp = new Tree("MODULE"); pp.Add("name", "ProceduralPart"); pp.Add("diameter", diameter); engine.Children.Add(pp);
        var resource = new Tree("RESOURCE"); resource.Add("name", "Kerosene"); resource.Add("amount", fuel); engine.Children.Add(resource);
        craft.Children.Add(command); craft.Children.Add(engine); return craft;
    }
    public static void Main()
    {
        string hash = Fingerprint.Craft(Craft("123"), "RO1");
        Check(hash == Fingerprint.Craft(Craft("789"), "RO1"), "Craft IDs and vessel name must not change identity.");
        Check(hash == Fingerprint.Craft(Craft("123", config: "RD-107"), "RO1"), "Variants of one engine model must share qualification.");
        Check(hash != Fingerprint.Craft(Craft("123", engineType: "anotherEngine"), "RO1"), "Replacing the engine model must invalidate qualification.");
        Check(hash != Fingerprint.Craft(Craft("123", diameter: "1.1"), "RO1"), "Procedural geometry must invalidate qualification.");
        Check(hash == Fingerprint.Craft(Craft("123", fuel: "99"), "RO1"), "Resource quantities must not change the hardware qualification.");
        Check(hash == Fingerprint.Craft(Craft("123", fuel: "0"), "RO1"), "Empty tanks must retain the same hardware qualification.");
        Check(hash == Fingerprint.Craft(Craft("123", fuel: "200"), "RO1"), "Resource quantities are ignored in both directions.");
        Check(hash != Fingerprint.Craft(Craft("123", chute: "Kevlar"), "RO1"), "Parachute material must invalidate qualification.");
        Check(hash != Fingerprint.Craft(Craft("123"), "RO2"), "Mod/config environment must invalidate qualification.");
        var connection = Craft("123"); connection.Children[0].Values.RemoveAll(p => p.Key == "link");
        Check(hash != Fingerprint.Craft(connection, "RO1"), "Topology must be included.");
        var unknown = Craft("123"); unknown.Children[0].Add("newModSetting", "1");
        Check(hash != Fingerprint.Craft(unknown, "RO1"), "Unknown fields must not be ignored.");
        var book = new QualificationBook();
        Check(AssemblyManifest.IsLaunchInfrastructure(new[] { "LaunchClamp", "ModuleCommand", "RefuelingPump" }),
            "A modular launch stand remains ground infrastructure even when it has a command module.");
        Check(!AssemblyManifest.IsLaunchInfrastructure(new[] { "ModuleCommand", "ModuleProceduralAvionics", "RealChuteModule" }),
            "Recoverable avionics and parachutes must not be classified as launch infrastructure.");
        Check(!ConfigurationRules.IncludeField("kOSProcessor", "RequiredPower"), "Changing kOS processor power is telemetry, not a configuration change.");
        Check(ConfigurationRules.IncludeField("OtherModule", "RequiredPower"), "Do not ignore similarly named fields in unrelated modules.");
        Check(ConfigurationRules.IncludeField("kOSProcessor", "diskSpace") && !ConfigurationRules.IncludeField("ModuleEngineConfigs", "configuration"),
            "Processor hardware remains checked; variants inside one engine are ignored.");
        foreach (string module in new[] { "ModuleAvionics", "ModuleProceduralAvionics", "ModuleParachute", "RealChuteModule", "RealChuteFAR" })
            Check(ConfigurationRules.IncludeModule(module, false), "Default flight comparison must monitor avionics and parachutes: " + module);
        foreach (string module in new[] { "Timer", "kOSProcessor", "ModuleCommand", "ModuleEngineConfigs", "ProceduralPart", "ModuleAblator", "OtherModule" })
        {
            Check(!ConfigurationRules.IncludeModule(module, false), "Default flight comparison must ignore unrelated modules: " + module);
            Check(ConfigurationRules.IncludeModule(module, true), "Full comparison must remain available: " + module);
        }
        foreach (string field in new[] { "triggerDelaySeconds", "triggerDelayMinutes", "allowStage", "useSeconds",
            "group", "agxGroupType", "agxGroupNum", "autoReset", "stagingEnabled" })
        {
            Check(ConfigurationRules.IncludeLiveField("Timer", field, false, "SmartParts", "Lib.Timer"),
                "Hidden Timer configuration must still be compared: " + field);
            Check(ConfigurationRules.IncludeLiveField("Timer", field, true, "SmartParts", "Lib.Timer"),
                "Opening the Timer UI must not change the compared configuration: " + field);
        }
        foreach (string field in new[] { "isArmed", "triggerTime", "remainingTime" })
        {
            Check(!ConfigurationRules.IncludeLiveField("Timer", field, true, "SmartParts", "Lib.Timer"),
                "Firing, countdown and reset are Timer operating state: " + field);
            Check(ConfigurationRules.IncludeLiveField("Timer", field, true, "OtherAssembly", "Lib.Timer") &&
                ConfigurationRules.IncludeLiveField("Timer", field, true, "SmartParts", "Other.Timer"),
                "Timer state exclusions must be scoped to the actual SmartParts type: " + field);
        }
        Check(ConfigurationRules.IncludeLiveField("Timer", "newSetting", true, "SmartParts", "Lib.Timer"),
            "Unknown persistent editor settings must remain protected.");
        Check(!ConfigurationRules.IncludeLiveField("Other", "hiddenTelemetry", false, "OtherAssembly", "Other.Module"),
            "The Timer adapter must not expose hidden telemetry from other modules.");
        foreach (string field in new[] { "controllableMass", "avionicsConfigName", "avionicsTechLevel", "setToDebrisOnStage" })
            Check(ConfigurationRules.IncludeLiveField("ModuleProceduralAvionics", field, false, "RP0", "RP0.ProceduralAvionics.ModuleProceduralAvionics"),
                "Avionics hardware settings must be compared even while hidden: " + field);
        Check(!ConfigurationRules.IncludeLiveField("ModuleCommand", "hibernation", true, "Assembly-CSharp", "ModuleCommand"),
            "Current command hibernation must not invalidate the configuration.");
        Check(ConfigurationRules.IncludeLiveField("ModuleCommand", "hibernateOnWarp", true, "Assembly-CSharp", "ModuleCommand"),
            "The automatic hibernation setting remains configuration.");
        Check(ConfigurationRules.IncludeLiveField("ModuleCommand", "hibernation", true, "OtherAssembly", "ModuleCommand"),
            "Do not ignore similarly named settings from unrelated implementations.");
        foreach (string state in new[] { "NONE", "STOWED", "ACTIVE", "SEMIDEPLOYED", "LOWDEPLOYED", "PREDEPLOYED", "DEPLOYED" })
            Check(AssemblyManifest.ParachuteIntact(state), "An intact chute must not need deployment for recovery: " + state);
        Check(!AssemblyManifest.ParachuteIntact("CUT"), "A cut critical parachute still blocks recovery.");
        Check(AssemblyManifest.ParachuteIntact("CUT", true, true), "An observed post-landing cut must not reject a successful landing.");
        Check(!AssemblyManifest.ParachuteIntact("CUT", false, true), "A ground-cut chute must not qualify after takeoff or a bounce.");
        Check(!AssemblyManifest.ParachuteIntact("CUT", true, false), "An unobserved cut must not be assumed to be a normal ground cut.");
        Check(!AssemblyManifest.ParachuteIntact("CUT", true, true, true), "An airborne cut cannot be laundered by a later ground cut.");
        Check(!AssemblyManifest.ParachuteIntact("STOWED", true, true, true), "Repacking must not erase the flight's recorded chute failure.");
        Check(!AssemblyManifest.ParachuteIntact(null) && !AssemblyManifest.ParachuteIntact("unknown"), "Unknown critical parachute status fails closed.");
        Check(AssemblyManifest.CriticalPresent("0,2", new[] { "0", "1", "2" }), "All required critical slots are present.");
        Check(!AssemblyManifest.CriticalPresent("0,2", new[] { "0", "1" }), "A physically missing critical part blocks return.");
        Check(!AssemblyManifest.CriticalPresent("0,2", new[] { "0", "1", "9" }), "Another same-type part cannot substitute a critical slot.");
        Check(!AssemblyManifest.CriticalPresent("0,2", new[] { "0", "2", "2" }), "Duplicate slots from cloning/docking fail closed.");
        Check(!AssemblyManifest.CriticalPresent("", new[] { "0" }), "An unknown critical manifest fails closed.");
        Check(ReturnConditions.Check(ReturnDirection.Any, 1000, true, 500, 200000, true, false) == null, "Any mode permits ascent at any altitude.");
        Check(ReturnConditions.Check(ReturnDirection.Any, 1000, true, -500, 200000, true, false) == null, "Any mode permits high-altitude descent.");
        Check(ReturnConditions.Check(ReturnDirection.Any, 1000, true, 0, double.NaN, true, false) == null, "Any mode ignores stationary or unavailable trajectory values.");
        Check(ReturnConditions.Check(ReturnDirection.Ascending, 1000, true, 1, 200000, true, false) == null, "Ascent mode ignores the descent altitude limit.");
        Check(ReturnConditions.Check(ReturnDirection.Ascending, 1000, true, -1, 100, true, false) != null, "Ascent mode rejects descent.");
        Check(ReturnConditions.Check(ReturnDirection.Ascending, 1000, true, 0, 100, true, false) != null, "Zero vertical speed is not ascent.");
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, -1, 1000, true, false) == null, "Descent altitude boundary is inclusive.");
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, -1, 999, true, false) == null, "Descent below configured altitude is allowed.");
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, -1, 1001, true, false) != null, "Descent above configured altitude is rejected.");
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, 1, 100, true, false) != null, "Descent mode rejects ascent below the altitude limit.");
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, 0, 100, true, false) != null, "Zero vertical speed is not descent.");
        foreach (double unknownReading in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, unknownReading, 100, true, false) != null, "Descent requires known vertical speed.");
            Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, -1, unknownReading, true, false) != null, "Descent requires known altitude.");
            Check(ReturnConditions.Check(ReturnDirection.Ascending, 1000, true, unknownReading, 100, true, false) != null, "Ascent requires known vertical speed.");
        }
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, -1, -1, true, false) != null, "Unknown negative AGL fails closed.");
        Check(ReturnConditions.Check(ReturnDirection.Any, 1000, true, 1, 100, false, false) != null, "Enabled critical-parts check rejects a lost part.");
        Check(ReturnConditions.Check(ReturnDirection.Any, 1000, false, 1, 100, false, false) == null, "Disabled critical-parts check permits a lost part.");
        Check(ReturnConditions.Check(ReturnDirection.Descending, 1000, true, 1, 200000, false, true) == null, "Debug bypasses direction, altitude and critical parts together.");
        Check(ReturnConditions.Check((ReturnDirection)99, 1000, false, 0, 0, true, false) != null, "Unknown direction fails closed outside debug.");
        Check(ReturnConditions.Check((ReturnDirection)99, double.NaN, true, double.NaN, double.NaN, false, true) == null, "Debug requires no trajectory or integrity data.");
        Check(book.Check(hash, "capsule", 3, false, true) != null, "Unproven craft is blocked.");
        for (int i = 1; i <= 3; i++) Check(book.Record(hash, "capsule", "flight" + i, true, true), "Distinct natural landings count.");
        Check(book.Check(hash, "capsule", 3, false, true) == null, "Threshold unlocks matching return assembly.");
        Check(book.Check(hash, "missing-antenna", 3, false, true) != null, "An unproven return assembly is blocked.");
        Check(book.Check(hash, "capsule", 3, false, false) != null, "Runtime reconfiguration blocks return.");
        Check(book.Check(hash, "capsule", 4, false, true) != null, "Increasing X takes effect immediately.");
        Check(!book.Record(hash, "capsule", "flight1", true, true), "Bounce or quickload cannot count a flight twice.");
        Check(!book.Record(hash, "other-piece", "flight1", true, true), "One flight cannot train several separated pieces.");
        Check(!book.Record(hash, "capsule", "debug", false, true), "Debug / assisted / simulated landings do not count.");
        Check(!book.Record(hash, "capsule", "broken", true, false), "A landing missing a critical part does not count.");
        Check(book.Check("different", "capsule", 3, true, false) == null, "Debug bypasses both qualification requirements.");
        Check(book.Check(null, null, 20, true, false) == null, "Debug allows return without a launch manifest or qualification history.");
        Check(book.Count("different", "capsule") == 0, "A new design does not inherit successes.");
        var flights = new QualificationBook();
        flights.Record(hash, QualificationBook.LaunchAssembly, "recovered-with-engine-loss", true, true);
        var renamed = Craft("789"); renamed.Values.RemoveAll(v => v.Key == "ship"); renamed.Add("ship", "Another name");
        Check(flights.Count(Fingerprint.Craft(renamed, "RO1"), QualificationBook.LaunchAssembly) == 1,
            "Renaming the same launch configuration must retain its successful-recovery history.");
        var impostor = Craft("789", engineType: "anotherEngine"); impostor.Values.RemoveAll(v => v.Key == "ship"); impostor.Add("ship", "Name 123");
        Check(flights.Count(Fingerprint.Craft(impostor, "RO1"), QualificationBook.LaunchAssembly) == 0,
            "Giving another configuration a proven vessel's name must not transfer qualification.");
        Check(book.Records.Single().Flights.Count == 3, "Rejected records leave statistics unchanged.");
        var sameValues = Craft("123"); sameValues.Children[0].Values.Reverse();
        Check(hash == Fingerprint.Craft(sameValues, "RO1"), "Config value order is irrelevant.");
        Console.WriteLine("Qualification and fingerprint tests: " + checks + " passed.");
    }
}
