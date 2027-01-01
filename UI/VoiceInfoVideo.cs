using System;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Video;

namespace MiniAirwaysVoiceMod.UI;

// The info page stays usable while a local movie is absent, loading or undecodable.
internal sealed class VoiceInfoVideo : MonoBehaviour
{
    TMP_Text introduction, description;
    string fullText = "", firstParagraph = "", remainingText = "";
    VideoPlayer player;
    Image frameBackground;
    RawImage picture;
    Vector2 slotSize;
    bool preferChineseVideo = true;
    string activeVideoPath;

    internal void Initialize(TMP_Text intro, TMP_Text text, Vector2 manualVideoSize)
    {
        introduction = intro;
        description = text;
        slotSize = manualVideoSize;
        Layout(0);
        if (isActiveAndEnabled) Open();
    }

    internal void SetText(string text)
    {
        fullText = text.Trim();
        int split = fullText.IndexOf('\n');
        firstParagraph = split < 0 ? fullText : fullText.Substring(0, split).TrimEnd();
        remainingText = split < 0 ? "" : fullText.Substring(split).TrimStart();
        ApplyText(picture != null && picture.enabled);
    }

    void ApplyText(bool hasVideo)
    {
        introduction.gameObject.SetActive(hasVideo);
        introduction.text = firstParagraph;
        description.text = hasVideo ? remainingText : fullText;
    }

    void OnEnable()
    {
        if (description != null) Open();
    }

    internal void SetLocale(bool chineseUi)
    {
        if (preferChineseVideo == chineseUi) return;
        preferChineseVideo = chineseUi;
        if (isActiveAndEnabled && description != null && (player == null || activeVideoPath != ResolveVideoPath()))
            Open();
    }

    string ResolveVideoPath()
    {
        string mediaDir = Path.Combine(Plugin.PluginDirectory, "MiniAirwaysVoiceMod_Media");
        if (!preferChineseVideo)
        {
            string english = Path.Combine(mediaDir, "voice-control-demo-en.mp4");
            if (File.Exists(english)) return english;
        }
        return Path.Combine(mediaDir, "voice-control-demo.mp4");
    }

    void Open()
    {
        Layout(0);
        string path = ResolveVideoPath();
        if (!File.Exists(path)) return;
        if (player != null && activeVideoPath == path && (player.isPrepared || player.isPlaying))
            return;
        if (player == null)
        {
            frameBackground = new GameObject("ManualVideoFrame", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            frameBackground.rectTransform.SetParent(transform, false);
            frameBackground.color = Color.clear;
            frameBackground.raycastTarget = false;
            frameBackground.enabled = false;
            var surface = new GameObject("VoiceControlDemo", typeof(RectTransform), typeof(RawImage), typeof(AudioSource), typeof(VideoPlayer));
            surface.transform.SetParent(frameBackground.transform, false);
            picture = surface.GetComponent<RawImage>();
            picture.raycastTarget = false;
            picture.enabled = false;
            var audio = surface.GetComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.ignoreListenerPause = true;
            audio.spatialBlend = 0;
            player = surface.GetComponent<VideoPlayer>();
            player.playOnAwake = false;
            player.source = VideoSource.Url;
            player.renderMode = VideoRenderMode.APIOnly;
            player.isLooping = true;
            if (player.canSetTimeUpdateMode) player.timeUpdateMode = VideoTimeUpdateMode.UnscaledGameTime;
            player.audioOutputMode = VideoAudioOutputMode.AudioSource;
            player.controlledAudioTrackCount = 1;
            player.SetTargetAudioSource(0, audio);
            player.prepareCompleted += PlayPrepared;
            player.frameReady += FirstFrame;
            player.errorReceived += PlaybackFailed;
        }
        else
        {
            StopMovie();
        }
        activeVideoPath = path;
        // On both macOS and Windows, Unity can pass the literal "%20" from
        // a file URI through to the native player for "Mini Airways".
        player.url = Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.OSXPlayer
            ? Path.GetFullPath(path).Replace('\\', '/') : new Uri(path).AbsoluteUri;
        player.sendFrameReadyEvents = true;
        player.Prepare();
    }

    void PlayPrepared(VideoPlayer source)
    {
        if (isActiveAndEnabled) source.Play();
    }

    void FirstFrame(VideoPlayer source, long frame)
    {
        if (!isActiveAndEnabled || source.texture == null || source.texture.height == 0) return;
        source.sendFrameReadyEvents = false;
        float aspect = (float)source.texture.width / source.texture.height;
        if (source.pixelAspectRatioNumerator > 0 && source.pixelAspectRatioDenominator > 0)
            aspect *= (float)source.pixelAspectRatioNumerator / source.pixelAspectRatioDenominator;
        Layout(aspect);
        picture.texture = source.texture;
        frameBackground.enabled = true;
        picture.enabled = true;
    }

    void PlaybackFailed(VideoPlayer source, string message)
    {
        StopMovie();
        if (isActiveAndEnabled) Layout(0);
        Plugin.Log.LogWarning("Voice guide demo playback: " + message);
    }

    void Layout(float aspect)
    {
        var page = ((RectTransform)transform).rect;
        var text = description.rectTransform;
        text.anchorMin = text.anchorMax = text.pivot = new Vector2(.5f, .5f);
        ApplyText(aspect > 0);
        if (aspect <= 0)
        {
            text.anchoredPosition = new Vector2(0, -page.height * .055f);
            text.sizeDelta = new Vector2(page.width * .66f, page.height * .72f);
            return;
        }
        float halfVideo = slotSize.y * .5f;
        float widthForText = page.width * .74f;
        var lead = introduction.rectTransform;
        lead.anchorMin = lead.anchorMax = lead.pivot = new Vector2(.5f, .5f);
        float upper = page.height * .5f - 94;
        float lower = -page.height * .5f + 32;
        const float gap = 20;
        lead.sizeDelta = new Vector2(widthForText, upper - halfVideo - gap);
        lead.anchoredPosition = new Vector2(0, (upper + halfVideo + gap) * .5f);
        text.sizeDelta = new Vector2(widthForText, -halfVideo - gap - lower);
        text.anchoredPosition = new Vector2(0, (lower - halfVideo - gap) * .5f);
        Vector2 videoSize = new Vector2(slotSize.y * aspect, slotSize.y);
        var frame = frameBackground.rectTransform;
        frame.anchorMin = frame.anchorMax = frame.pivot = new Vector2(.5f, .5f);
        frame.anchoredPosition = Vector2.zero;
        frame.sizeDelta = videoSize;
        var rect = picture.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = videoSize;
    }

    void StopMovie()
    {
        if (player == null) return;
        player.sendFrameReadyEvents = false;
        player.Stop();
        frameBackground.enabled = false;
        picture.enabled = false;
        picture.texture = null;
    }

    void OnDisable() => StopMovie();

    void OnDestroy()
    {
        if (player == null) return;
        player.prepareCompleted -= PlayPrepared;
        player.frameReady -= FirstFrame;
        player.errorReceived -= PlaybackFailed;
    }
}
