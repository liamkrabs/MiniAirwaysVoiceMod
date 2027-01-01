namespace MiniAirwaysVoiceMod.Core
{
    internal static class CommandChecks
    {
        internal static bool SameDeparture(object recorded, object current, bool occupied) =>
            occupied && recorded != null && ReferenceEquals(recorded, current);

        internal static bool IsStep(VoiceCommandKind kind) =>
            kind is VoiceCommandKind.Climb or VoiceCommandKind.Descend or VoiceCommandKind.SpeedUp or VoiceCommandKind.SlowDown;

        // The pointer accepts every bearing. Aircraft.SetFlyHeading and the
        // takeoff preset both snap the arrow to the nearest five-degree mark.
        internal static bool IsAllowedHeading(int degrees) => degrees >= 0 && degrees <= 360;

        // Never repair a missing or homophonic digit and then round the guess.
        internal static bool IsExactHeading(int degrees) => IsAllowedHeading(degrees) && degrees % 5 == 0;

        // Coordinates at north can read back as 0 or 360. Use 360 on the radio.
        internal static int PointerHeading(int degrees)
        {
            int rounded = (degrees + 2) / 5 * 5;
            return rounded == 0 ? 360 : rounded;
        }
    }
}
