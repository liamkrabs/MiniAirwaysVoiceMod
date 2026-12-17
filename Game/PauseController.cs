using UnityEngine;
using UnityEngine.SceneManagement;

namespace MiniAirwaysVoiceMod.Game
{
    /// <summary>
    /// Pauses gameplay timeScale while holding push-to-talk if enabled,
    /// safely preserving existing pauses or pause menu states.
    /// </summary>
    public sealed class PauseController
    {
        private bool _ownsPause;
        public bool OwnsPause => _ownsPause;
        // A stopped flight clock still accepts commands. Only the pause we
        // started for PTT may be released when the player stops talking.
        internal bool AllowsFlightCommands => Time.timeScale > 0f || _ownsPause ||
            (TimeManager.Instance != null && !TimeManager.Instance.Paused &&
             !TimeManager.Instance.IsManualTimeControlBlocked());

        private float _previousTimeScale = 1f;
        private int _ownerSceneHandle = -1;

        public void Tick(bool wantsPause)
        {
            if (!wantsPause && !_ownsPause) return;
            var tm = TimeManager.Instance;
            var lm = LevelManager.Instance;
            int sceneHandle = SceneManager.GetActiveScene().handle;

            if (_ownsPause)
            {
                if (tm == null || lm == null || sceneHandle != _ownerSceneHandle || Time.timeScale > 0.0001f)
                {
                    _ownsPause = false;
                    return;
                }

                if (!wantsPause)
                {
                    if (lm.ShowingPauseMenu || lm.ShowingOptions || tm.IsManualTimeControlBlocked() || TimeManager.BlockManualTimeScaleChange)
                        return;

                    try
                    {
                        tm.SetSpeed(_previousTimeScale);
                    }
                    catch
                    {
                        Time.timeScale = _previousTimeScale;
                    }
                    _ownsPause = false;
                }
            }
            else if (wantsPause && tm != null && lm != null)
            {
                float currentScale = Time.timeScale;
                if (currentScale > 0.0001f &&
                    !lm.ShowingPauseMenu && !lm.ShowingOptions &&
                    !tm.IsManualTimeControlBlocked() &&
                    !TimeManager.BlockManualTimeScaleChange)
                {
                    _ownerSceneHandle = sceneHandle;
                    _previousTimeScale = currentScale;
                    try
                    {
                        tm.Pause(false);
                    }
                    catch
                    {
                        Time.timeScale = 0f;
                    }
                    _ownsPause = true;
                }
            }
        }

        public void Reset()
        {
            _ownsPause = false;
        }
    }
}
