using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace EarlyRecovery
{
    // RP-1 is optional; unknown versions fail closed instead of treating unknown simulation state as false.
    public static class Compatibility
    {
        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static Type scm, returnHome;
        private static PropertyInfo scmInstance, landAtFacility;
        private static FieldInfo simulated;
        private static MethodInfo checkVessel;
        private static bool initialized, supported;
        private static Guid committing = Guid.Empty;
        private static string statusKey = "CheckingRP1", rp1Version = "";
        public static string Status => Text.Get(statusKey, rp1Version);
        public static object Member(object target, string name)
        {
            if (target == null) return null;
            var type = target.GetType();
            return type.GetField(name, Flags)?.GetValue(target) ?? type.GetProperty(name, Flags)?.GetValue(target, null);
        }
        public static void Initialize()
        {
            if (initialized) return;
            initialized = true;
            try { InitializeChuteTracking(); }
            catch (Exception error) { Debug.LogError("[EarlyRecovery] Parachute cut tracking unavailable: " + error); }
            try
            {
                new Harmony("EarlyRecovery.NormalRecovery").Patch(AccessTools.Method(typeof(VesselRetrieval), "onVesselRecoveryRequested", new[] { typeof(Vessel) }),
                    prefix: new HarmonyMethod(typeof(Compatibility), nameof(NormalRecoveryPrefix)));
                Debug.Log("[EarlyRecovery] Normal recovery tracking initialized.");
            }
            catch (Exception error) { Debug.LogError("[EarlyRecovery] Normal recovery tracking unavailable: " + error); }
            var rp1 = AssemblyLoader.loadedAssemblies.FirstOrDefault(a => a.assembly.GetName().Name == "RP0");
            if (rp1 == null) { supported = true; statusKey = "StockRecovery"; return; }
            try
            {
                scm = rp1.assembly.GetType("RP0.SpaceCenterManagement", true);
                scmInstance = scm.GetProperty("Instance", Flags);
                simulated = scm.GetField("IsSimulatedFlight", Flags);
                returnHome = AssemblyLoader.loadedAssemblies.Select(a => a.assembly.GetType("ContractConfigurator.RP0.RP1ReturnHome"))
                    .FirstOrDefault(t => t != null);
                landAtFacility = returnHome?.GetProperty("landAtFacility", Flags);
                checkVessel = AccessTools.Method(returnHome?.BaseType, "CheckVessel", new[] { typeof(Vessel), typeof(bool) });
                var condition = AccessTools.Method(returnHome, "VesselMeetsCondition", new[] { typeof(Vessel) });
                if (scmInstance == null || simulated?.FieldType != typeof(bool) || landAtFacility == null || checkVessel == null || condition == null)
                    throw new InvalidOperationException("Unknown RP-1 recovery API.");
                new Harmony("EarlyRecovery.RP1").Patch(condition,
                    postfix: new HarmonyMethod(typeof(Compatibility), nameof(ReturnHomePostfix)));
                supported = true;
                rp1Version = rp1.assembly.GetName().Version.ToString(); statusKey = "RP1AdapterEnabled";
                Debug.Log("[EarlyRecovery] RP-1 recovery adapter initialized.");
            }
            catch (Exception error) { statusKey = "UnsupportedRP1"; Debug.LogError("[EarlyRecovery] " + error); }
        }
        public static bool RealGame()
        {
            Initialize();
            if (!supported || HighLogic.CurrentGame == null || HighLogic.CurrentGame.IsMissionMode) return false;
            if (scm == null) return true;
            try
            {
                object instance = scmInstance.GetValue(null, null);
                return instance != null && simulated.GetValue(instance) is bool value && !value;
            }
            catch (Exception) { return false; }
        }
        public static void NormalRecoveryPrefix(Vessel __0)
        {
            if (!RealGame()) return;
            try
            {
                if (RecoveryScenario.EnsureLoaded()) RecoveryScenario.Instance.PrepareNormalRecovery(__0);
            }
            catch (Exception error) { Debug.LogError("[EarlyRecovery] Cannot prepare normal recovery proof: " + error); }
        }
        public static bool CriticalChutesIntact(Vessel vessel)
        {
            foreach (Part part in vessel.parts)
            {
                var tag = ConfigurationReader.Tag(part);
                if (tag?.Critical != true) continue;
                foreach (PartModule module in part.Modules)
                {
                    if (module is ModuleParachute stock)
                    {
                        if (!AssemblyManifest.ParachuteIntact(stock.deploymentState.ToString(), vessel.LandedOrSplashed,
                            tag.GroundChuteCut, tag.ChuteCutInFlight)) return false;
                    }
                    if (module.moduleName != "RealChuteModule") continue;
                    var chutes = Member(module, "parachutes") as IEnumerable;
                    if (chutes == null) return false;
                    foreach (object chute in chutes)
                    {
                        string state = Member(chute, "state")?.ToString();
                        if (!AssemblyManifest.ParachuteIntact(state, vessel.LandedOrSplashed,
                            tag.GroundChuteCut, tag.ChuteCutInFlight)) return false;
                    }
                }
            }
            return true;
        }
        private static void InitializeChuteTracking()
        {
            var harmony = new Harmony("EarlyRecovery.Parachutes");
            var prefix = new HarmonyMethod(typeof(Compatibility), nameof(ChuteCutPrefix));
            var postfix = new HarmonyMethod(typeof(Compatibility), nameof(ChuteCutPostfix));
            harmony.Patch(AccessTools.Method(typeof(ModuleParachute), "CutParachute", Type.EmptyTypes), prefix, postfix);
            var realChute = AssemblyLoader.loadedAssemblies.Select(a => a.assembly.GetType("RealChute.Parachute")).FirstOrDefault(t => t != null);
            if (realChute != null) harmony.Patch(AccessTools.Method(realChute, "Cut", Type.EmptyTypes), prefix, postfix);
            Debug.Log("[EarlyRecovery] Parachute cut tracking initialized.");
        }
        private static string ChuteState(object chute) => chute is ModuleParachute stock ? stock.deploymentState.ToString() : Member(chute, "state")?.ToString();
        public static void ChuteCutPrefix(object __instance, out bool __state)
        {
            __state = AssemblyManifest.ParachuteIntact(ChuteState(__instance));
        }
        public static void ChuteCutPostfix(object __instance, bool __state)
        {
            if (!__state || ChuteState(__instance) != "CUT" || !RealGame()) return;
            var part = __instance is ModuleParachute stock ? stock.part : Member(__instance, "Part") as Part;
            var tag = part == null ? null : ConfigurationReader.Tag(part);
            var vessel = part?.vessel;
            if (tag == null || vessel == null || string.IsNullOrEmpty(tag.Flight)) return;
            bool ground = vessel.LandedOrSplashed && vessel.situation != Vessel.Situations.PRELAUNCH && tag.Flown;
            tag.GroundChuteCut |= ground;
            tag.ChuteCutInFlight |= !ground;
            Debug.Log("[EarlyRecovery] Observed parachute cut: vessel=" + vessel.id + "; slot=" + tag.Slot +
                "; ground=" + ground + "; cutInFlight=" + tag.ChuteCutInFlight);
        }
        // Only the generic return-home condition is substituted during an accepted recovery.
        // Facility-specific landings, mission prerequisites and vessel association keep their own checks.
        public static void ReturnHomePostfix(object __instance, Vessel __0, ref bool __result)
        {
            if (__0 != null && __0.id == committing &&
                string.IsNullOrEmpty(landAtFacility.GetValue(__instance, null) as string)) __result = true;
        }
        public static void Commit(Vessel vessel)
        {
            if (!RealGame()) throw new InvalidOperationException("Early recovery is unavailable in RP-1 simulations or an unknown game state.");
            committing = vessel.id;
            try
            {
                if (returnHome != null && Contracts.ContractSystem.Instance != null)
                {
                    var parameters = Contracts.ContractSystem.Instance.Contracts
                        .Where(c => c.ContractState == Contracts.Contract.State.Active)
                        .SelectMany(c => c.AllParameters).Where(p => p.Enabled && p.State == Contracts.ParameterState.Incomplete &&
                            returnHome.IsInstanceOfType(p) && string.IsNullOrEmpty(landAtFacility.GetValue(p, null) as string)).ToList();
                    foreach (var parameter in parameters) checkVessel.Invoke(parameter, new object[] { vessel, true });
                }
                // Same event used by the stock flight recovery button and RP-1's normal recovery.
                // VesselRetrieval saves the current vessel and runs recovery in the space center.
                GameEvents.OnVesselRecoveryRequested.Fire(vessel);
            }
            finally { committing = Guid.Empty; }
        }
    }
}
