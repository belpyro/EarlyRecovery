using System;
using System.Collections;
using KSP.UI.Screens;
using UnityEngine;

namespace EarlyRecovery
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public sealed class FlightWindow : MonoBehaviour
    {
        private const string LockName = "EarlyRecovery.Window";
        private ApplicationLauncherButton button;
        private Texture2D icon;
        private Rect window = new Rect(260, 160, 460, 330);
        private bool visible, hidden, busy, confirm;
        private string reason = "WaitingForVessel", error;
        private VesselIdentity identity;
        private Guid sampledVessel;
        private float nextSample;
        private int stateEpoch;
        private string lastDiagnostic;

        public void Awake()
        {
            GameEvents.onFlightReady.Add(FlightReady);
            GameEvents.onGameStatePostLoad.Add(StateLoaded);
            GameEvents.onGUIApplicationLauncherReady.Add(CreateButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            GameEvents.onHideUI.Add(Hide);
            GameEvents.onShowUI.Add(Show);
        }
        public void Start()
        {
            Debug.Log("[EarlyRecovery] Flight addon started, version " + GetType().Assembly.GetName().Version);
            Compatibility.Initialize(); CreateButton();
            RecoveryScenario.EnsureLoaded();
        }
        private void FlightReady() { StartCoroutine(CaptureLaunch()); }
        private IEnumerator CaptureLaunch()
        {
            // Wait for PartModule.OnStart and KCT's flight initialization.
            yield return null; yield return null; yield return null;
            var vessel = FlightGlobals.ActiveVessel;
            if (vessel == null || !Compatibility.RealGame()) yield break;
            try
            {
                RecoveryScenario.EnsureLoaded();
                if (VesselIdentity.Capture(vessel)) Debug.Log("[EarlyRecovery] Captured launch " + vessel.id +
                    "; design=" + ConfigurationReader.Tag(vessel.rootPart).Design + "; flight=" + ConfigurationReader.Tag(vessel.rootPart).Flight);
            }
            catch (Exception ex) { Fail(ex); }
        }
        public void FixedUpdate()
        {
            var vessel = FlightGlobals.ActiveVessel;
            var settings = RecoverySettings.Current;
            if (vessel == null || settings == null || vessel.packed || !Compatibility.RealGame()) return;
            foreach (var tag in vessel.FindPartModulesImplementing<ModuleRecoveryIdentity>())
            {
                if (settings.DebugBypass) tag.DebugFlight = true;
                if (vessel.situation != Vessel.Situations.PRELAUNCH && !vessel.LandedOrSplashed)
                    tag.Flown = true;
            }
        }
        public void Update()
        {
            var mouse = Input.mousePosition;
            if (visible && !hidden && window.Contains(new Vector2(mouse.x, Screen.height - mouse.y)))
                InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS, LockName);
            else InputLockManager.RemoveControlLock(LockName);
            if (Time.unscaledTime < nextSample) return;
            nextSample = Time.unscaledTime + 0.5f;
            try
            {
                var vessel = FlightGlobals.ActiveVessel;
                if (vessel == null || vessel.id != sampledVessel) { confirm = false; sampledVessel = vessel == null ? Guid.Empty : vessel.id; }
                if (!Compatibility.RealGame())
                {
                    identity = null; reason = Check(vessel, null); error = null;
                    return;
                }
                // Debug bypass must work even without a launch manifest or readable configuration.
                bool debug = RecoverySettings.Current?.DebugBypass == true;
                if (debug && vessel != null)
                    foreach (var tag in vessel.FindPartModulesImplementing<ModuleRecoveryIdentity>()) tag.DebugFlight = true;
                identity = debug ? null : VesselIdentity.Read(vessel);
                reason = Check(vessel, identity);
                string diagnostic = "vessel=" + (vessel == null ? "none" : vessel.id.ToString()) +
                    "; history=" + (RecoveryScenario.Instance != null) + "; snapshot=" + (identity?.SnapshotKnown == true) +
                    "; critical=" + (identity?.CriticalIntact == true) + "; configuration=" + (identity?.ConfigurationIntact == true) +
                    "; missingSlots=" + identity?.MissingCriticalSlots + "; changedParts=" + identity?.ChangedParts + "; blocked=" + (reason ?? "none");
                if (diagnostic != lastDiagnostic)
                {
                    Debug.Log("[EarlyRecovery] Eligibility: " + diagnostic);
                    lastDiagnostic = diagnostic;
                }
                error = null;
            }
            catch (Exception ex) { Fail(ex); }
        }
        private string Check(Vessel vessel, VesselIdentity current)
        {
            var settings = RecoverySettings.Current;
            if (settings == null || !settings.ModEnabled) return "Disabled";
            if (!Compatibility.RealGame()) return "SimulationBlocked";
            if (vessel == null || vessel != FlightGlobals.ActiveVessel || !vessel.loaded || vessel.isEVA)
                return "ActiveVesselRequired";
            if (vessel.LandedOrSplashed || vessel.situation == Vessel.Situations.PRELAUNCH)
                return "FlightRequired";
            if (settings.DebugBypass) return null;
            if (RecoveryScenario.Instance == null) return "HistoryUnavailable";
            if (current == null || !current.SnapshotKnown) return "LaunchSnapshotMissing";
            if (current.LegacySnapshot) return "LegacySnapshot";
            string conditions = ReturnConditions.Check(settings.Direction, settings.DescentAltitude, settings.RequireCriticalParts,
                vessel.verticalSpeed, vessel.heightFromTerrain, current?.CriticalIntact == true, false);
            if (conditions != null) return conditions;
            string qualification = RecoveryScenario.Instance.Book.Check(current.Design, current.Assembly,
                settings.RequiredLandings, false, current.ConfigurationIntact);
            if (qualification != null) return qualification;
            return null;
        }
        private IEnumerator Recover(Vessel target)
        {
            int requestedEpoch = stateEpoch;
            busy = true;
            yield return null; // Scene changes must not happen inside IMGUI or physics callbacks.
            try
            {
                string blocked = requestedEpoch != stateEpoch ? "StateChanged" :
                    Check(target, RecoverySettings.Current?.DebugBypass == true ? null : VesselIdentity.Read(target));
                if (blocked != null) reason = blocked;
                else
                {
                    GamePersistence.SaveGame("EarlyRecovery-backup", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                    foreach (var tag in target.FindPartModulesImplementing<ModuleRecoveryIdentity>()) tag.Assisted = true;
                    target.BackupVessel();
                    Compatibility.Commit(target);
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally { busy = false; confirm = false; }
        }
        private void Fail(Exception ex)
        {
            identity = null;
            error = reason = "ReadError";
            Debug.LogError("[EarlyRecovery] " + ex);
        }
        private void StateLoaded(ConfigNode node)
        {
            // Quickload, native Revert and RP-1's simulation restore may reuse vessel IDs.
            // Rebuild eligibility and landing dwell time from the restored save, never the previous scene.
            confirm = false;
            stateEpoch++;
            identity = null;
            sampledVessel = Guid.Empty;
            lastDiagnostic = null;
            nextSample = 0;
            error = null;
            reason = "CheckingRestoredFlight";
            InputLockManager.RemoveControlLock(LockName);
        }
        private void CreateButton()
        {
            if (button != null || ApplicationLauncher.Instance == null || !ApplicationLauncher.Ready) return;
            icon = new Texture2D(38, 38, TextureFormat.RGBA32, false);
            var pixels = new Color[38 * 38];
            for (int y = 0; y < 38; y++) for (int x = 0; x < 38; x++)
            {
                bool canopy = y >= 20 && y <= 30 && Math.Abs(x - 19) <= 15 - Math.Abs(y - 23);
                bool strings = y > 10 && y < 21 && (Math.Abs(x - 19) == (y - 8) / 2 || x == 19);
                bool capsule = y >= 6 && y <= 10 && x >= 14 && x <= 24;
                pixels[y * 38 + x] = canopy || strings || capsule ? new Color(.56f, .86f, .64f) : Color.clear;
            }
            icon.SetPixels(pixels); icon.Apply();
            button = ApplicationLauncher.Instance.AddModApplication(() => visible = true, () => { visible = false; confirm = false; },
                null, null, null, null, ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW, icon);
        }
        private void RemoveButton()
        {
            if (button != null && ApplicationLauncher.Instance != null) ApplicationLauncher.Instance.RemoveModApplication(button);
            button = null;
            if (icon != null) Destroy(icon);
            icon = null;
        }
        private void Hide() { hidden = true; InputLockManager.RemoveControlLock(LockName); }
        private void Show() { hidden = false; }
        public void OnGUI()
        {
            if (!visible || hidden) return;
            var skin = GUI.skin;
            try { GUI.skin = HighLogic.Skin; window = GUILayout.Window(GetInstanceID(), window, Draw, Text.Get("WindowTitle")); }
            finally { GUI.skin = skin; }
        }
        private void Draw(int id)
        {
            var vessel = FlightGlobals.ActiveVessel;
            var settings = RecoverySettings.Current;
            var wrap = new GUIStyle(GUI.skin.label) { wordWrap = true };
            GUILayout.Label(vessel?.vesselName ?? Text.Get("NoVessel"));
            GUILayout.Label(Compatibility.Status, wrap);
            GUILayout.Label(Text.Get("HistoryTotal", (RecoveryScenario.Instance?.Book.TotalCount ?? 0).ToString()), wrap);
            if (identity != null && settings != null)
            {
                int count = RecoveryScenario.Instance?.Book.Count(identity.Design, identity.Assembly) ?? 0;
                GUILayout.Label(Text.Get("LandingCount", count.ToString(), settings.RequiredLandings.ToString()));
                GUILayout.Label(Text.Get("CriticalStatus", Text.Get(!identity.SnapshotKnown ? "NotRecorded" : identity.CriticalIntact ? "Intact" : "MissingUnknown")));
                GUILayout.Label(Text.Get("ConfigurationStatus", Text.Get(!identity.SnapshotKnown ? "NotRecorded" : identity.LegacySnapshot ? "LegacySnapshotShort" : identity.ConfigurationIntact ? "Matching" : "ChangedUnknown")));
                if (!string.IsNullOrEmpty(identity.MissingCriticalSlots)) GUILayout.Label(Text.Get("MissingCriticalSlots", identity.MissingCriticalSlots), wrap);
                if (!identity.LegacySnapshot && !string.IsNullOrEmpty(identity.ChangedParts)) GUILayout.Label(Text.Get("ChangedParts", identity.ChangedParts), wrap);
            }
            if (settings != null)
            {
                GUILayout.Label(Text.Get(settings.CheckAllPartConfigurations ? "ConfigurationScopeAll" : "ConfigurationScopeDefault"), wrap);
                GUILayout.Label(Text.Get("DirectionStatus", Text.Direction(settings.Direction)), wrap);
                if (settings.Direction == ReturnDirection.Descending) GUILayout.Label(Text.Get("DescentAltitudeStatus", settings.DescentAltitude.ToString()), wrap);
                if (!settings.RequireCriticalParts) GUILayout.Label(Text.Get("CriticalCheckDisabled"), wrap);
                if (settings.DebugBypass) GUILayout.Label(Text.Get("DebugStatus"), wrap);
            }
            GUILayout.Space(8);
            GUILayout.Label(Text.Get(error ?? reason ?? "Available",
                (identity == null ? 0 : RecoveryScenario.Instance?.Book.Count(identity.Design, identity.Assembly) ?? 0).ToString(),
                (settings?.RequiredLandings ?? 0).ToString()), wrap);
            if (confirm)
            {
                GUILayout.Label(Text.Get("ConfirmRecovery"), wrap);
                GUILayout.BeginHorizontal();
                GUI.enabled = reason == null && !busy;
                if (GUILayout.Button(Text.Get("Recover"))) StartCoroutine(Recover(vessel));
                GUI.enabled = true;
                if (GUILayout.Button(Text.Get("Cancel"))) confirm = false;
                GUILayout.EndHorizontal();
            }
            else
            {
                GUI.enabled = reason == null && !busy;
                if (GUILayout.Button(Text.Get("EarlyRecovery"))) confirm = true;
                GUI.enabled = true;
            }
            GUILayout.Label(Text.Get("SettingsPath"), wrap);
            if (GUILayout.Button(Text.Get("Close"))) { visible = false; confirm = false; if (button != null) button.SetFalse(false); }
            GUI.DragWindow();
        }
        public void OnDestroy()
        {
            GameEvents.onFlightReady.Remove(FlightReady);
            GameEvents.onGameStatePostLoad.Remove(StateLoaded);
            GameEvents.onGUIApplicationLauncherReady.Remove(CreateButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(RemoveButton);
            GameEvents.onHideUI.Remove(Hide);
            GameEvents.onShowUI.Remove(Show);
            InputLockManager.RemoveControlLock(LockName);
            RemoveButton();
        }
    }
}
