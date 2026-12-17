using System;
using UnityEngine;

namespace MiniAirwaysVoiceMod.Core
{
    internal enum MicPermission { Undetermined, Restricted, Denied, Authorized, Waiting, MissingPurpose, Unavailable }

    internal static class MicrophoneAccess
    {
        static MicPermission? last;
        internal static MicPermission Check(bool request = false)
        {
            if (Application.platform != RuntimePlatform.OSXPlayer) return MicPermission.Authorized;
            MicPermission state;
            try { state = MacMicrophoneNative.Read(request); }
            catch (Exception ex)
            {
                if (last != MicPermission.Unavailable) Debug.LogWarning("[Voice Mod] macOS microphone bridge: " + ex.Message);
                state = MicPermission.Unavailable;
            }
            if (last != state)
            {
                Debug.Log("[Voice Mod] macOS microphone authorization: " + state);
                last = state;
            }
            return state;
        }

        internal static string Message(MicPermission state, bool zh) => Message(state, zh ? "zh-Hans" : "en");

        internal static string Message(MicPermission state, string locale)
        {
            switch (state)
            {
                case MicPermission.Authorized: return "";
                case MicPermission.Waiting:
                    return UI.VoiceModLocalization.Get("MicWaiting", locale);
                case MicPermission.Denied:
                    return UI.VoiceModLocalization.Get("MicDenied", locale);
                case MicPermission.Restricted:
                    return UI.VoiceModLocalization.Get("MicRestricted", locale);
                case MicPermission.MissingPurpose:
                    return UI.VoiceModLocalization.Get("MicMissingPurpose", locale);
                case MicPermission.Undetermined:
                    return UI.VoiceModLocalization.Get("MicUndetermined", locale);
                default:
                    return UI.VoiceModLocalization.Get("MicUnavailable", locale);
            }
        }
    }
}
