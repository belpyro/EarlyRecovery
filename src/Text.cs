using System;
using KSP.Localization;

namespace EarlyRecovery
{
    public static class Text
    {
        public static string Get(string key, params string[] arguments) => Localizer.Format("#EarlyRecovery_" + key, arguments);
        public static string Direction(ReturnDirection direction) => Get("Direction" + direction);
        public static ReturnDirection ParseDirectionLabel(string value)
        {
            foreach (ReturnDirection direction in Enum.GetValues(typeof(ReturnDirection)))
                if (value == Direction(direction)) return direction;
            throw new ArgumentException("Unknown localized return direction.", nameof(value));
        }
    }
}
