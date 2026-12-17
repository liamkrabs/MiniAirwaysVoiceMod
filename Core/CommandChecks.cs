using System;

namespace MiniAirwaysVoiceMod.Core
{
    internal static class CommandChecks
    {
        internal static bool SameDeparture(object recorded, object current, bool occupied) =>
            occupied && recorded != null && ReferenceEquals(recorded, current);

        internal static bool TurnSupported(float current, float target, string direction)
        {
            if (string.IsNullOrEmpty(direction)) return true;
            float delta = ((target - current) % 360f + 540f) % 360f - 180f;
            if (Math.Abs(delta) >= 179.99f) return false;
            return direction == "L" ? delta <= 0.01f : direction == "R" && delta >= -0.01f;
        }
    }
}
