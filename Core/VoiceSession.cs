using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MiniAirwaysVoiceMod.Grammar;

namespace MiniAirwaysVoiceMod.Core
{
    public sealed class VoiceSession
    {
        private const int MaxPendingJobs = 8;

        private enum JobStage
        {
            Recording,
            Local,
            Api,
            Done
        }

        private sealed class JobEntry
        {
            public long Token;
            public JobStage Stage;
            public long EndedTickMs;
            public VoiceCommandResult Result;
            public VoicePhase FinalPhase;
        }

        private readonly AudioRecorder _recorder;
        private readonly Lazy<VoiceApiClient> _apiClient;
        private readonly object _lock = new object();
        private readonly LinkedList<JobEntry> _orderedJobs = new LinkedList<JobEntry>();
        private readonly ConcurrentQueue<(VoiceCommandResult result, VoicePhase phase, int elapsedMs)> _readyToDispatch =
            new ConcurrentQueue<(VoiceCommandResult, VoicePhase, int)>();

        private long _generation = 1;
        private long _sequence = 0;
        private long _activeRecordingToken = 0;

        public VoicePhase CurrentPhase { get; private set; } = VoicePhase.Idle;
        public int ActiveJobCount { get; private set; }
        public long PhaseStartedTickMs { get; private set; } = StopwatchTimestampMs();
        public int LastElapsedMs { get; private set; }
        public string LastErrorDetail { get; private set; } = "";
        public bool IsHoldingPtt { get; private set; }

        public AudioRecorder Recorder => _recorder;
        public VoiceApiClient ApiClient => _apiClient.Value;

        public VoiceSession(AudioRecorder recorder = null, VoiceApiClient apiClient = null)
        {
            _recorder = recorder ?? new AudioRecorder();
            _recorder.StopAfterSilence = false;
            _apiClient = new Lazy<VoiceApiClient>(() => apiClient ?? new VoiceApiClient());
        }

        public void InvalidateAll(bool releaseInput = true)
        {
            lock (_lock)
            {
                _generation++;
                _activeRecordingToken = 0;
                IsHoldingPtt = false;
                _orderedJobs.Clear();
                while (_readyToDispatch.TryDequeue(out _)) { }
                RefreshStatusLocked(VoicePhase.Idle, 0, "");
            }
            _recorder.Stop(deliverResult: false);
            if (releaseInput) _recorder.CloseInput();
            else _recorder.ForgetContext();
        }

        public void SetPushToTalk(bool pressed, Func<MapVocabulary> captureVocabulary, string language)
        {
            if (pressed == IsHoldingPtt)
                return;

            if (pressed) _recorder.FlushTail();
            IsHoldingPtt = pressed;

            if (!pressed)
            {
                // Count the final copy, conditioning and ordered queue wait. The
                // recognition worker may finish after another recording starts.
                lock (_lock)
                {
                    var active = FindNodeLocked(_activeRecordingToken);
                    if (active != null) active.Value.EndedTickMs = StopwatchTimestampMs();
                }
                _recorder.ReleasePtt();
                return;
            }

            var permission = MicrophoneAccess.Check(request: true);
            if (permission != MicPermission.Authorized)
            {
                string message = UI.UiLocalizationHelper.ShapeIfArabic(MicrophoneAccess.Message(permission, UI.UiLocalizationHelper.Locale));
                EnqueueImmediateFailure(VoiceCommandResult.Rejected(message), VoicePhase.Error);
                return;
            }

            if (!VoiceCredentials.TryReadSessionProfile(out var profile))
            {
                EnqueueImmediateFailure(VoiceCommandResult.Rejected(UI.UiLocalizationHelper.L("PhaseConfigNeeded")), VoicePhase.ConfigNeeded);
                return;
            }

            lock (_lock)
            {
                if (_orderedJobs.Count >= MaxPendingJobs)
                {
                    string qFull = UI.UiLocalizationHelper.L("PhaseQueueFull");
                    RefreshStatusLocked(VoicePhase.QueueFull, 0, qFull);
                    _readyToDispatch.Enqueue((VoiceCommandResult.Rejected(qFull), VoicePhase.QueueFull, 0));
                    return;
                }
            }

            MapVocabulary vocab;
            try
            {
                vocab = captureVocabulary();
            }
            catch (Exception ex)
            {
                EnqueueImmediateFailure(VoiceCommandResult.Rejected(UI.UiLocalizationHelper.L("ExecCmdFailed") + ": " + ex.Message), VoicePhase.Error);
                return;
            }

            long gen;
            long token;
            lock (_lock)
            {
                gen = _generation;
                token = ++_sequence;
                _activeRecordingToken = token;
                _orderedJobs.AddLast(new JobEntry
                {
                    Token = token,
                    Stage = JobStage.Recording,
                    EndedTickMs = StopwatchTimestampMs()
                });
                RefreshStatusLocked(VoicePhase.Recording, 0, "");
            }

            bool started = _recorder.StartPttCapture(profile.Protocol == "local",
                (take, err) => OnAudioFinished(gen, token, profile, vocab, language, take, err), out string startErr);
            if (!started)
            {
                lock (_lock)
                {
                    if (_activeRecordingToken == token) _activeRecordingToken = 0;
                    var node = FindNodeLocked(token);
                    if (node != null)
                        CompleteNodeLocked(node, VoiceCommandResult.Rejected(startErr), VoicePhase.Error);
                }
            }
        }

        public void TickMainThread(Action<VoiceCommandResult, VoicePhase, int> onResultReady)
        {
            _recorder.Tick();
            while (_readyToDispatch.TryDequeue(out var item))
            {
                onResultReady?.Invoke(item.result, item.phase, item.elapsedMs);
            }
        }

        private void OnAudioFinished(long gen, long token, VoiceProfile profile, MapVocabulary vocab, string language, AudioRecorder.Take take, string error)
        {
            lock (_lock)
            {
                if (gen != _generation) return;
                var node = FindNodeLocked(token);
                if (node == null || node.Value.Stage != JobStage.Recording) return;

                if (_activeRecordingToken == token)
                {
                    _activeRecordingToken = 0;
                    if (IsHoldingPtt) node.Value.EndedTickMs = StopwatchTimestampMs();
                }

                if (!string.IsNullOrEmpty(error))
                {
                    Plugin.Log?.LogInfo("PTT capture: " + error);
                    CompleteNodeLocked(node, VoiceCommandResult.Rejected(error), VoicePhase.Rejected);
                    return;
                }

                node.Value.Stage = profile.Protocol == "local" ? JobStage.Local : JobStage.Api;
                RefreshStatusLocked(VoicePhase.Processing, 0, "");
            }

            Task.Run(() =>
            {
                lock (_lock) { if (gen != _generation) return; }
                VoiceCommandResult result;
                VoicePhase phase;
                try
                {
                    float[] speech = take.Prepare(out _, out string rejection);
                    lock (_lock) { if (gen != _generation) return; }
                    if (speech == null)
                    {
                        result = VoiceCommandResult.Rejected(rejection);
                    }
                    else
                    {
                        var client = ApiClient;
                        result = client.RecognizePcm(profile, speech, take.Rate, language, vocab);
                        if (result.Accepted) result.RecordedMap = vocab;
                    }
                    phase = result.Accepted ? VoicePhase.Sent : VoicePhase.Rejected;
                }
                catch (VoiceException vex)
                {
                    result = VoiceCommandResult.Rejected(vex.Message);
                    phase = VoicePhase.Error;
                }
                catch
                {
                    result = VoiceCommandResult.Rejected("识别失败 / Recognition failed");
                    phase = VoicePhase.Error;
                }

                lock (_lock)
                {
                    if (gen != _generation) return;
                    var node = FindNodeLocked(token);
                    if (node == null) return;
                    CompleteNodeLocked(node, result, phase);
                }
            });
        }

        private void EnqueueImmediateFailure(VoiceCommandResult res, VoicePhase phase)
        {
            lock (_lock)
            {
                RefreshStatusLocked(phase, 0, res.Message);
            }
            _readyToDispatch.Enqueue((res, phase, 0));
        }

        private LinkedListNode<JobEntry> FindNodeLocked(long token)
        {
            for (var n = _orderedJobs.First; n != null; n = n.Next)
            {
                if (n.Value.Token == token) return n;
            }
            return null;
        }

        private void CompleteNodeLocked(LinkedListNode<JobEntry> node, VoiceCommandResult result, VoicePhase phase)
        {
            node.Value.Stage = JobStage.Done;
            node.Value.Result = result;
            node.Value.FinalPhase = phase;

            VoicePhase lastPhase = VoicePhase.Idle;
            int lastElapsed = 0;
            string detail = "";

            while (_orderedJobs.First != null && _orderedJobs.First.Value.Stage == JobStage.Done)
            {
                var item = _orderedJobs.First.Value;
                _orderedJobs.RemoveFirst();
                int elapsed = (int)Math.Max(0, StopwatchTimestampMs() - item.EndedTickMs);
                lastPhase = item.FinalPhase;
                lastElapsed = elapsed;
                detail = item.FinalPhase == VoicePhase.Error ? item.Result.Message : "";
                _readyToDispatch.Enqueue((item.Result, item.FinalPhase, elapsed));
            }

            RefreshStatusLocked(lastPhase, lastElapsed, detail);
        }

        private void RefreshStatusLocked(VoicePhase fallbackPhase, int elapsedMs, string detail)
        {
            VoicePhase next;
            if (_activeRecordingToken != 0)
            {
                next = VoicePhase.Recording;
            }
            else if (_orderedJobs.Count > 0)
            {
                next = _orderedJobs.First.Value.Stage == JobStage.Local ? VoicePhase.LocalRecognizing : VoicePhase.WaitingApi;
                foreach (var j in _orderedJobs)
                {
                    if (j.Stage != JobStage.Done) continue;
                    next = VoicePhase.WaitingOrder;
                    break;
                }
            }
            else
            {
                next = fallbackPhase;
            }

            if (next != CurrentPhase)
                PhaseStartedTickMs = StopwatchTimestampMs();

            CurrentPhase = next;
            ActiveJobCount = _orderedJobs.Count;
            LastElapsedMs = elapsedMs;
            LastErrorDetail = detail ?? "";
        }

        private static long StopwatchTimestampMs()
        {
            return (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        }
    }
}
