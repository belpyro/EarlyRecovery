using System;
using System.Collections;
using System.Linq;
using System.Reflection;

namespace EarlyRecovery
{
    public sealed class RecoverySettings : GameParameters.CustomParameterNode
    {
        [GameParameters.CustomParameterUI("#EarlyRecovery_Enabled")]
        public bool ModEnabled = true;
        [GameParameters.CustomIntParameterUI("#EarlyRecovery_RequiredLandings", minValue = 1, maxValue = 20, stepSize = 1)]
        public int RequiredLandings = 3;
        [GameParameters.CustomParameterUI("#EarlyRecovery_CheckAllConfigurations", toolTip = "#EarlyRecovery_ConfigurationScopeTooltip")]
        public bool CheckAllPartConfigurations = false;
        // Persist the enum using stable English names; show a localized selection separately.
        [GameParameters.CustomParameterUI("#EarlyRecovery_Direction")]
        public ReturnDirection Direction = ReturnDirection.Any;
        [GameParameters.CustomParameterUI("#EarlyRecovery_Direction", autoPersistance = false)]
        public string DirectionSelection { get => Text.Direction(Direction); set => Direction = Text.ParseDirectionLabel(value); }
        [GameParameters.CustomIntParameterUI("#EarlyRecovery_DescentAltitude",
            minValue = 0, maxValue = 1000000, stepSize = 100)]
        public int DescentAltitude = 1000;
        [GameParameters.CustomParameterUI("#EarlyRecovery_RequireCriticalParts")]
        public bool RequireCriticalParts = true;
        [GameParameters.CustomParameterUI("#EarlyRecovery_DebugBypass", toolTip = "#EarlyRecovery_DebugTooltip")]
        public bool DebugBypass = false;
        public override string Title => Text.Get("SettingsTitle");
        public override string DisplaySection => "Early Recovery";
        public override string Section => "EarlyRecovery";
        public override int SectionOrder => 0;
        public override GameParameters.GameMode GameMode => GameParameters.GameMode.ANY;
        public override bool HasPresets => false;
        public override bool Enabled(MemberInfo member, GameParameters parameters)
        {
            if (member.Name == nameof(ModEnabled) || member.Name == nameof(DebugBypass)) return true;
            if (member.Name == nameof(Direction)) return false;
            if (DebugBypass) return false;
            return member.Name != nameof(DescentAltitude) || Direction == ReturnDirection.Descending;
        }
        public override IList ValidValues(MemberInfo member) => member.Name == nameof(DirectionSelection)
            ? Enum.GetValues(typeof(ReturnDirection)).Cast<ReturnDirection>().Select(Text.Direction).ToList() : null;
        public static RecoverySettings Current => HighLogic.CurrentGame?.Parameters.CustomParams<RecoverySettings>();
    }
}
