using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace MiniAirwaysVoiceMod.UI;

internal sealed class GuideAudio : IDisposable
{
    readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>();
    readonly AudioSource source;
    public GuideAudio(AudioSource source)
    {
        this.source = source;
        source.ignoreListenerPause = true;
        source.spatialBlend = 0;
    }

    public void Play(bool chinese, int index)
    {
        var name = (chinese ? "zh-" : "en-") + index;
        if (!clips.TryGetValue(name, out var clip))
        {
            using var stream = typeof(GuideAudio).Assembly.GetManifestResourceStream("MiniAirwaysVoiceMod.Guide." + name + ".wav");
            using var reader = new BinaryReader(stream);
            // The stock recordings are interleaved stereo PCM16.
            reader.ReadBytes(22);
            int channels = reader.ReadInt16();
            int rate = reader.ReadInt32();
            reader.ReadBytes(8);
            if ((channels != 1 && channels != 2) || Encoding.ASCII.GetString(reader.ReadBytes(4)) != "data") throw new InvalidDataException(name);
            var samples = new float[reader.ReadInt32() / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = reader.ReadInt16() / 32768f;
            clip = AudioClip.Create(name, samples.Length / channels, channels, rate, false);
            clip.SetData(samples, 0);
            clips.Add(name, clip);
        }
        source.Stop();
        source.clip = clip;
        source.Play();
    }

    public void Stop() { if (source != null) source.Stop(); }
    public void Dispose()
    {
        Stop();
        foreach (var clip in clips.Values) UnityEngine.Object.Destroy(clip);
        clips.Clear();
    }
}
