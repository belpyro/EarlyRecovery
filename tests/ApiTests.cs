using System;
using System.IO;
using System.Linq;
using Mono.Cecil;

static class ApiTests
{
    private static int checks;
    private static void Check(bool condition, string message) { checks++; if (!condition) throw new Exception(message); }
    public static void Main(string[] args)
    {
        var resolver = new DefaultAssemblyResolver();
        foreach (string directory in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(directory);
        resolver.AddSearchDirectory(args[1]);
        resolver.AddSearchDirectory(Path.Combine(args[2], "GameData/000_Harmony"));
        var plugin = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver });
        var harmonyProviders = Directory.GetFiles(Path.Combine(args[2], "GameData/000_Harmony"), "*.dll")
            .Select(path => AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver })).ToList();
        foreach (var dependency in plugin.CustomAttributes.Where(a => a.AttributeType.Name == "KSPAssemblyDependency"))
        {
            string name = (string)dependency.ConstructorArguments[0].Value;
            var minimum = AttributeVersion(dependency);
            Check(harmonyProviders.Any(provider => SupportsKspDependency(provider, name, minimum)),
                "Unmet KSP loader dependency: " + name + " " + minimum);
        }
        Check(!harmonyProviders.Any(provider => SupportsKspDependency(provider, "0Harmony", new Version(2, 2, 0))),
            "Regression: CLR assembly version must not be used as a KSP loader declaration.");
        foreach (var reference in plugin.MainModule.AssemblyReferences)
            Check(File.Exists(Path.Combine(args[1], reference.Name + ".dll")) || reference.Name == "0Harmony", "Missing player dependency: " + reference.Name);
        foreach (var member in plugin.MainModule.GetMemberReferences())
        {
            if (member is MethodReference method) Check(method.Resolve() != null, "Missing player method: " + method);
            if (member is FieldReference field) Check(field.Resolve() != null, "Missing player field: " + field);
        }
        var eligibility = plugin.MainModule.GetType("EarlyRecovery.FlightWindow").Methods.Single(m => m.Name == "Check");
        var eligibilityMembers = eligibility.Body.Instructions.Select(i => i.Operand).OfType<MemberReference>().ToList();
        foreach (string forbidden in new[] { "MaxAltitude", "MaxSpeed", "srfSpeed",
            "finalThrust", "ChutesReady", "get_mainBody", "get_packed", "packed", "Flown" })
            Check(!eligibilityMembers.Any(m => m.Name == forbidden), "Recovery must not depend on unrequested flight restrictions: " + forbidden);
        Check(eligibilityMembers.Any(m => m.Name == "Check" && m.DeclaringType.Name == "ReturnConditions"), "Configured flight conditions must be evaluated.");
        var settings = plugin.MainModule.GetType("EarlyRecovery.RecoverySettings");
        Check(settings.Fields.Any(f => f.Name == "Direction" && f.FieldType.Name == "ReturnDirection"), "Direction selection is a saved game parameter.");
        Check(settings.Fields.Any(f => f.Name == "DescentAltitude") && settings.Fields.Any(f => f.Name == "RequireCriticalParts"), "Altitude and critical-part requirements are configurable.");
        Check(settings.Methods.Any(m => m.Name == "Enabled" && m.IsVirtual), "Descent altitude must be enabled only for descent mode.");
        Check(!plugin.MainModule.GetType("EarlyRecovery.RecoverySettings").Fields.Any(f => f.Name == "MaxAltitude" || f.Name == "MaxSpeed"),
            "Flight-envelope settings must be removed.");
        Check(plugin.MainModule.GetType("EarlyRecovery.VesselIdentity").Methods.Single(m => m.Name == "Read").Body.Instructions
            .Any(i => i.Operand is MethodReference m && m.Name == "CriticalChutesIntact"), "Critical parachute integrity must remain enforced.");
        var window = plugin.MainModule.GetType("EarlyRecovery.FlightWindow");
        var fixedUpdate = window.Methods.Single(m => m.Name == "FixedUpdate");
        Check(!fixedUpdate.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "Record"),
            "Touchdown and dwell time must not award successful-recovery credit.");
        Check(CallIndex(fixedUpdate, "RealGame") < fixedUpdate.Body.Instructions.ToList().FindIndex(i => i.Operand is FieldReference f && f.Name == "Flown"),
            "Simulation guard must precede recording that this launch flew.");
        Check(!fixedUpdate.Body.Instructions.Any(i => i.Operand is FieldReference f && (f.Name == "heightFromTerrain" || f.Name == "missionTime")),
            "A real flight must not require an arbitrary minimum height or duration.");
        Check(CallIndex(eligibility, "RealGame") < eligibility.Body.Instructions.ToList().FindIndex(i =>
            i.Operand is FieldReference f && f.Name == "DebugBypass"), "Debug must not bypass simulation exclusion.");
        var update = window.Methods.Single(m => m.Name == "Update");
        Check(CallIndex(update, "RealGame") < CallIndex(update, "Read"), "Simulations must be ignored before reading vessel identity.");
        var commit = plugin.MainModule.GetType("EarlyRecovery.Compatibility").Methods.Single(m => m.Name == "Commit");
        Check(CallIndex(commit, "RealGame") < CallIndex(commit, "Invoke"), "Commit must reject simulation before changing contracts.");
        var capture = window.NestedTypes.Single(t => t.Name.Contains("CaptureLaunch")).Methods.Single(m => m.Name == "MoveNext");
        Check(CallIndex(capture, "RealGame") < CallIndex(capture, "Capture"), "Simulations must not capture real launch identities.");
        var recoverIterator = window.NestedTypes.Single(t => t.Name.Contains("Recover") && !t.Name.Contains("Capture")).Methods.Single(m => m.Name == "MoveNext");
        Check(CallIndex(recoverIterator, "SaveGame") < CallIndex(recoverIterator, "Commit"), "A full-game backup must precede contract/recovery side effects.");
        Check(window.Methods.Single(m => m.Name == "Awake").Body.Instructions.Any(i =>
            i.Operand is FieldReference f && f.Name == "onGameStatePostLoad"), "Quickload/revert must reset transient flight state.");
        Check(window.Methods.Single(m => m.Name == "StateLoaded").Body.Instructions.Any(i =>
            i.Operand is FieldReference f && f.Name == "stateEpoch"), "Loading a save must invalidate queued recovery operations.");
        Check(recoverIterator.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "stateEpoch"),
            "Queued recovery must check the save-load generation before mutating the restored game.");
        var scenarioType = plugin.MainModule.GetType("EarlyRecovery.RecoveryScenario");
        var ensure = scenarioType.Methods.Single(m => m.Name == "EnsureLoaded");
        Check(CallIndex(ensure, "RealGame") < CallIndex(ensure, "AddProtoScenarioModule"), "Simulation exclusion must precede history registration.");
        Check(CallIndex(ensure, "AddProtoScenarioModule") < CallIndex(ensure, "Load"), "History must enter the current game's scenario list before loading.");
        Check(!ensure.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "LoadModules"),
            "History bootstrap must not replace ScenarioRunner's complete scenario list.");
        Check(!scenarioType.Methods.Any(m => m.Name == "Awake") && scenarioType.Methods.Any(m => m.Name == "OnAwake" && m.IsVirtual),
            "ScenarioModule.Awake must run: override OnAwake instead of hiding native scenario initialization.");
        var partStart = plugin.MainModule.GetType("EarlyRecovery.ModuleRecoveryIdentity").Methods.Single(m => m.Name == "OnStart");
        Check(CallIndex(partStart, "IsLaunchInfrastructure") >= 0, "Launch stand critical flags must be corrected on part startup.");
        var liveConfiguration = plugin.MainModule.GetType("EarlyRecovery.ConfigurationReader").Methods.Single(m => m.Name == "Live");
        var moduleFields = plugin.MainModule.GetType("EarlyRecovery.ConfigurationReader").Methods.Single(m => m.Name == "ModuleFields");
        Check(CallIndex(liveConfiguration, "ModuleFields") >= 0 && CallIndex(moduleFields, "IncludeLiveField") >= 0,
            "Live snapshots must use the scoped module field policy.");
        Check(CallIndex(moduleFields, "GetCustomAttribute") >= 0 && !moduleFields.Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.Name == "get_guiActiveEditor"),
            "Snapshot selection must read declaration metadata instead of mutable PAW visibility.");
        Check(CallIndex(liveConfiguration, "IncludeModule") < CallIndex(liveConfiguration, "get_Fields"),
            "Ignored modules must be skipped before their mutable fields are accessed.");
        Check(!liveConfiguration.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "get_Resources"),
            "Resource quantities and allocations must not enter live hardware snapshots.");
        var rf = AssemblyDefinition.ReadAssembly(Path.Combine(args[2], "GameData/RealFuels/Plugins/RealFuels.dll"));
        foreach (string name in new[] { "type", "volume", "utilization", "_numberOfAddedMLILayers" })
            Check(rf.MainModule.GetType("RealFuels.Tanks.ModuleFuelTanks").Fields.Single(f => f.Name == name).CustomAttributes.Any(a =>
                a.AttributeType.Name == "KSPField" && a.Fields.Any(v => v.Name == "isPersistant" && (bool)v.Argument.Value)),
                "RealFuels hardware field must remain readable independently of editor visibility: " + name);
        Check(settings.Fields.Single(f => f.Name == "CheckAllPartConfigurations").CustomAttributes.Any(a => a.AttributeType.Name == "CustomParameterUI"),
            "Full configuration checking must be exposed in game settings.");
        var smartParts = AssemblyDefinition.ReadAssembly(Path.Combine(args[2], "GameData/SmartParts/Plugins/SmartParts.dll"));
        Check(smartParts.Name.Name == "SmartParts", "SmartParts assembly identity must match the scoped adapter.");
        var timer = smartParts.MainModule.GetType("Lib.Timer");
        Check(timer != null && timer.BaseType.FullName == "Lib.SmartSensorModuleBase", "Installed Timer type must match the scoped adapter.");
        var timerFields = timer.Fields.Concat(smartParts.MainModule.GetType("Lib.SmartSensorModuleBase").Fields).ToList();
        foreach (string name in new[] { "triggerDelaySeconds", "triggerDelayMinutes", "allowStage", "useSeconds",
            "group", "agxGroupType", "agxGroupNum", "autoReset", "isArmed", "triggerTime", "remainingTime" })
            Check(timerFields.Single(f => f.Name == name).CustomAttributes.Any(a => a.AttributeType.Name == "KSPField" &&
                a.Fields.Any(v => v.Name == "isPersistant" && (bool)v.Argument.Value)), "Installed Timer field must be readable through KSP persistence: " + name);
        Check(scenarioType.Methods.Single(m => m.Name == "OnLoad").Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.DeclaringType.Name == "BookCodec" && m.Name == "Load"), "History must be replaced from the loaded save.");
        Check(scenarioType.Methods.Single(m => m.Name == "OnLoad").Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.DeclaringType.Name == "RecoveryReceiptCodec" && m.Name == "Load"),
            "Normal recovery proofs must be restored from the selected save.");
        foreach (string method in new[] { "OnAwake", "OnDestroy" })
            Check(scenarioType.Methods.Single(m => m.Name == method).Body.Instructions.Any(i =>
                i.Operand is FieldReference f && f.Name == "onVesselRecovered"), "Recovery event subscription must follow scenario lifetime: " + method);
        var completedRecovery = scenarioType.Methods.Single(m => m.Name == "VesselRecovered");
        Check(CallIndex(completedRecovery, "RealGame") < CallIndex(completedRecovery, "Record"), "Completed recovery must reject simulation before credit.");
        Check(CallIndex(completedRecovery, "Matches") < CallIndex(completedRecovery, "Record"), "Recovered part identity must match the persisted proof before credit.");
        Check(!scenarioType.Fields.Any(f => f.IsStatic && f.FieldType.Name == "QualificationBook"), "Launch statistics must not live in a static cross-save cache.");
        var identityType = plugin.MainModule.GetType("EarlyRecovery.ModuleRecoveryIdentity");
        foreach (string fieldName in new[] { "Design", "Flight", "Slot", "Required", "Configuration", "FullConfiguration", "ConfigurationVersion", "Flown", "Assisted", "DebugFlight", "GroundChuteCut", "ChuteCutInFlight" })
            Check(identityType.Fields.Single(f => f.Name == fieldName).CustomAttributes.Any(a => a.AttributeType.Name == "KSPField" &&
                a.Fields.Any(v => v.Name == "isPersistant" && (bool)v.Argument.Value)), "Rollback must restore part identity field: " + fieldName);
        var ksp = AssemblyDefinition.ReadAssembly(Path.Combine(args[1], "Assembly-CSharp.dll"));
        Check(ksp.MainModule.GetType("ModuleParachute").Methods.Any(m => m.Name == "CutParachute" &&
            m.Parameters.Count == 0 && m.ReturnType.FullName == "System.Void"), "Stock parachute cut tracking target.");
        var cutPostfix = plugin.MainModule.GetType("EarlyRecovery.Compatibility").Methods.Single(m => m.Name == "ChuteCutPostfix");
        Check(CallIndex(cutPostfix, "RealGame") < cutPostfix.Body.Instructions.ToList().FindIndex(i => i.Operand is FieldReference f &&
            f.Name == "GroundChuteCut"), "Simulation exclusion must precede persistent chute-cut observations.");
        var driver = ksp.MainModule.GetType("FlightDriver");
        Check(ksp.MainModule.GetType("ScenarioModule").Methods.Single(m => m.Name == "Awake").Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.Name == "ModularSetup"), "Native scenario Awake initializes persistence metadata.");
        var revert = driver.Methods.Single(m => m.Name == "RevertToLaunch");
        Check(revert.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "PostInitState") &&
            revert.Body.Instructions.Any(i => i.Operand is MethodReference m && m.DeclaringType.Name == "Game" && m.Name == ".ctor"),
            "Native launch revert must rebuild Game from the launch snapshot.");
        Check(driver.Methods.Single(m => m.Name == "RevertToPrelaunch").Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.Name == "SaveGame" && m.Parameters[0].ParameterType.Name == "GameBackup"),
            "Native editor revert must use the prelaunch GameBackup.");
        Check(ksp.MainModule.GetType("GameBackup").Methods.Single(m => m.IsConstructor).Body.Instructions.Any(i =>
            i.Operand is MethodReference m && m.Name == "Save" && m.DeclaringType.Name == "Game"), "Native rollback snapshot must include the whole game.");
        var gameSave = ksp.MainModule.GetType("Game").Methods.Single(m => m.Name == "Save");
        Check(gameSave.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "scenarios"), "Whole-game snapshots include scenarios.");
        var retrieval = ksp.MainModule.GetType("VesselRetrieval");
        var request = retrieval.Methods.Single(m => m.Name == "onVesselRecoveryRequested");
        Check(request.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "SaveGame"), "Recovery request must save the vessel.");
        Check(!request.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "get_IsRecoverable"), "Native recovery must accept a qualified airborne request.");
        var recovery = retrieval.Methods.Single(m => m.Name == "recoverVessel");
        Check(recovery.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "onVesselRecovered"), "Native recovery must fire accounting events.");
        Check(CallIndex(retrieval.Methods.Single(m => m.Name == "recoverVessels"), "recoverVessel") <
            CallIndex(retrieval.Methods.Single(m => m.Name == "recoverVessels"), "SaveGame"),
            "Native recovery must save the history after completed-recovery callbacks.");
        var prepareRecovery = scenarioType.Methods.Single(m => m.Name == "PrepareNormalRecovery");
        Check(CallIndex(prepareRecovery, "RealGame") < CallIndex(prepareRecovery, "ReadLaunch"), "Normal recovery proof must exclude simulations before vessel inspection.");
        Check(!prepareRecovery.Body.Instructions.Any(i => i.Operand is FieldReference f &&
            (f.Name == "ConfigurationIntact" || f.Name == "CriticalIntact")),
            "A completed stock recovery must qualify the launch despite landing damage.");

        string rp0 = Path.Combine(args[2], "GameData/RP-1/Plugins/RP0.dll");
        if (File.Exists(rp0))
        {
            var rp1 = AssemblyDefinition.ReadAssembly(rp0);
            var avionics = rp1.MainModule.GetType("RP0.ProceduralAvionics.ModuleProceduralAvionics");
            var avionicsBase = rp1.MainModule.GetType("RP0.ModuleAvionics");
            foreach (string name in new[] { "controllableMass", "avionicsConfigName", "avionicsTechLevel", "setToDebrisOnStage" })
                Check(avionics.Fields.Concat(avionicsBase.Fields).Single(f => f.Name == name).CustomAttributes.Any(a =>
                    a.AttributeType.Name == "KSPField" && a.Fields.Any(v => v.Name == "isPersistant" && (bool)v.Argument.Value)),
                    "Real RP-1 configuration must remain readable: " + name);
            var scm = rp1.MainModule.GetType("RP0.SpaceCenterManagement");
            Check(scm?.Fields.Any(f => f.Name == "IsSimulatedFlight" && f.FieldType.FullName == "System.Boolean") == true, "RP-1 simulation flag.");
            Check(scm.Properties.Any(p => p.Name == "Instance" && p.GetMethod.IsStatic), "RP-1 scenario singleton.");
            var simRestore = rp1.MainModule.GetType("RP0.KCTUtilities").Methods.Single(m => m.Name == "LoadSimulationSave");
            Check(simRestore.Body.Instructions.Any(i => i.Operand is MethodReference m && m.Name == "LoadGame") &&
                simRestore.Body.Instructions.Any(i => i.Operand is string value && value == "KCT_simulation_backup"),
                "RP-1 simulation restore must reload the full pre-simulation career snapshot.");
            var cc = AssemblyDefinition.ReadAssembly(Path.Combine(args[2], "GameData/RP-1/Plugins/CC_RP0.dll"));
            var home = cc.MainModule.GetType("ContractConfigurator.RP0.RP1ReturnHome");
            Check(home.Methods.Any(m => m.Name == "VesselMeetsCondition" && m.Parameters.Count == 1 && m.ReturnType.FullName == "System.Boolean"), "RP-1 return-home Harmony target.");
            Check(home.Properties.Any(p => p.Name == "landAtFacility" && p.PropertyType.FullName == "System.String"), "Facility-specific landings remain separate.");
            var ccBase = AssemblyDefinition.ReadAssembly(Path.Combine(args[2], "GameData/ContractConfigurator/ContractConfigurator.dll"));
            var vessel = ccBase.MainModule.GetType("ContractConfigurator.Parameters.VesselParameter");
            Check(vessel.Methods.Any(m => m.Name == "CheckVessel" && m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == "System.Boolean"), "CC vessel-aware evaluation API.");
            Console.WriteLine("Verified RP-1 " + rp1.Name.Version + " / CC_RP0 " + cc.Name.Version + " recovery adapter API.");
        }
        string rcPath = Path.Combine(args[2], "GameData/RealChute/Plugins/RealChute.dll");
        if (File.Exists(rcPath))
        {
            var rc = AssemblyDefinition.ReadAssembly(rcPath);
            Check(rc.MainModule.GetType("RealChute.RealChuteModule").Fields.Any(f => f.Name == "parachutes"), "RealChute parachute list.");
            Check(rc.MainModule.GetType("RealChute.Parachute").Fields.Any(f => f.Name == "state"), "RealChute deployment state.");
            Check(rc.MainModule.GetType("RealChute.Parachute").Methods.Any(m => m.Name == "Cut" && m.Parameters.Count == 0 &&
                m.ReturnType.FullName == "System.Void"), "RealChute cut tracking target.");
            Check(rc.MainModule.GetType("RealChute.Parachute").Properties.Any(p => p.Name == "Part" && p.GetMethod != null &&
                p.PropertyType.FullName == "Part"), "RealChute cut-to-part association.");
        }
        Console.WriteLine("KSP player and integration API checks: " + checks + " passed.");
    }
    private static int CallIndex(MethodDefinition method, string name)
    {
        int index = method.Body.Instructions.ToList().FindIndex(i => i.Operand is MethodReference member && member.Name == name);
        Check(index >= 0, "Required call missing: " + method.Name + " -> " + name);
        return index;
    }
    private static Version AttributeVersion(CustomAttribute attribute) => new Version(
        (int)attribute.ConstructorArguments[1].Value, (int)attribute.ConstructorArguments[2].Value,
        attribute.ConstructorArguments.Count > 3 ? (int)attribute.ConstructorArguments[3].Value : 0);
    private static bool SupportsKspDependency(AssemblyDefinition provider, string name, Version minimum)
    {
        var declaration = provider.CustomAttributes.FirstOrDefault(a => a.AttributeType.Name == "KSPAssembly");
        string loaderName = declaration == null ? provider.Name.Name : (string)declaration.ConstructorArguments[0].Value;
        var loaderVersion = declaration == null ? new Version(0, 0, 0) : AttributeVersion(declaration);
        return loaderName == name && loaderVersion >= minimum;
    }
}
