using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Tutorial;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MiniAirwaysVoiceMod.Game;

// A map may schedule its handbook entry before it creates a visible window.
// Let the map own the clock and its completion flag for that whole interval.
internal sealed class OpeningMapTutorials
{
    bool initialized, awaitingLevelIntro, awaitingLondonIntro;
    string baseModTopic;
    CanvasGroup closingWindow;

    internal void WindowShown(TutorialWindow window)
    {
        closingWindow = window.GetComponent<CanvasGroup>();
        if (LevelManager.Instance is Level01Manager && TutorialWindowManager.currentIndex == 0)
            awaitingLondonIntro = false;
    }

    internal bool BlocksFlightReadout()
    {
        var level = LevelManager.Instance;
        if (level == null) return false;
        if (!initialized)
        {
            if (level is Level02Manager map)
            {
                if (map.mapData == null) return true;
                // These are the same keys tested by Level02Manager.S0Coroutine.
                string key = map.mapData.sceneName switch {
                    "Shanghai" => "TutorialRestrictedDone", "Dali" => "TutorialMountainsDone",
                    "Washington" => "TutorialDirectionalRestrictedDone", _ => null
                };
                awaitingLevelIntro = key != null && map.state == Level02Manager.State.S0 && !ES3.Load(key, false);
            }
            if (level is Level01Manager london && MapManager.gameMode != GameMode.SandBox)
                awaitingLondonIntro = london.state == Level01Manager.State.S1Landing ||
                    (london.state == Level01Manager.State.S0 && (!ES3.Load("TutorialDone", false) || ES3.Load("TutorialPlay", false)));
            if (SceneManager.GetActiveScene().name == "MapPlayer" &&
                ModCompatibilityController.HasOpeningTopic(MapManager.mapName))
                baseModTopic = MapManager.mapName;
            initialized = true;
        }

        if (TutorialWindowManager.Instance != null && TutorialWindowManager.Instance.HasShowingTutorial) return true;
        if (closingWindow != null && closingWindow.gameObject.activeInHierarchy && closingWindow.alpha > 0f) return true;
        closingWindow = null;
        if (awaitingLevelIntro && level is Level02Manager level02 && level02.state == Level02Manager.State.S0) return true;
        awaitingLevelIntro = false;
        if (awaitingLondonIntro && level is Level01Manager level01 &&
            (level01.state == Level01Manager.State.S0 || level01.state == Level01Manager.State.S1Landing)) return true;
        awaitingLondonIntro = false;
        if (baseModTopic != null && ModCompatibilityController.OpeningTopicPending(baseModTopic)) return true;
        baseModTopic = null;
        return false;
    }
}

// The native coroutines prepare the map before their first yield. Delay their
// continuation, which can show a tutorial and acquire the game's time-control lock.
[HarmonyPatch]
internal static class DeferNativeOpeningTutorial
{
    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(Level02Manager), "S0Coroutine");
        yield return AccessTools.Method(typeof(Level01Manager), "S1Coroutine");
    }

    static void Postfix(ref IEnumerator __result)
    {
        if (VoiceModController.HoldsMapIntro) __result = AfterVoiceGuide(__result);
    }

    static IEnumerator AfterVoiceGuide(IEnumerator original)
    {
        try
        {
            if (!original.MoveNext()) yield break;
            yield return original.Current;
            while (VoiceModController.HoldsMapIntro) yield return null;
            while (original.MoveNext()) yield return original.Current;
        }
        finally { (original as IDisposable)?.Dispose(); }
    }
}
