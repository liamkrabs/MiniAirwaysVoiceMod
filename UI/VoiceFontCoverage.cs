using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace MiniAirwaysVoiceMod.UI;

// TMP's shipped atlases contain only a subset of each face. When a voice label
// introduces new characters, add them from that face before TMP falls back.
[DisallowMultipleComponent]
internal sealed class VoiceFontCoverage : MonoBehaviour
{
    static readonly Dictionary<TMP_FontAsset, TMP_FontAsset> extended = new Dictionary<TMP_FontAsset, TMP_FontAsset>();
    static readonly Dictionary<(TMP_FontAsset, string), TMP_FontAsset> paired = new Dictionary<(TMP_FontAsset, string), TMP_FontAsset>();
    static readonly Dictionary<TMP_FontAsset, TMP_FontAsset> originals = new Dictionary<TMP_FontAsset, TMP_FontAsset>();
    static readonly bool audit = Environment.GetCommandLineArgs().Contains("--voice-check-fonts");
    TMP_Text label;
    TMP_FontAsset lastFont;
    string lastText, lastLocale;
    bool updating;
    string lastAudit;

    internal static void Attach(GameObject root, bool settings = false)
    {
        foreach (var text in root.GetComponentsInChildren<TMP_Text>(true))
        {
            if (SharedHost.WatchText != null)
            {
                bool bold = (text.fontStyle & FontStyles.Bold) != 0 || (int)text.fontWeight >= (int)FontWeight.Bold ||
                    (text.font != null && text.font.name.IndexOf("Bold", StringComparison.OrdinalIgnoreCase) >= 0);
                if (settings)
                    bold = text.name != "Note" && text.name != "TestResult" && text.name != "FieldError";
                SharedHost.WatchText(text, bold);
                if (audit && text.GetComponent<VoiceFontCoverage>() == null)
                    text.gameObject.AddComponent<VoiceFontCoverage>();
            }
            else if (text.GetComponent<VoiceFontCoverage>() == null)
                text.gameObject.AddComponent<VoiceFontCoverage>();
        }
    }

    void OnEnable()
    {
        label = GetComponent<TMP_Text>();
        if (audit) label.OnPreRenderText += AuditRenderedFaces;
        if (SharedHost.WatchText != null) return; // Optional diagnostics only.
        label.RegisterDirtyVerticesCallback(EnsureCoverage);
        EnsureCoverage();
    }

    void OnDisable()
    {
        if (label == null) return;
        if (SharedHost.WatchText == null) label.UnregisterDirtyVerticesCallback(EnsureCoverage);
        if (audit) label.OnPreRenderText -= AuditRenderedFaces;
    }

    void AuditRenderedFaces(TMP_TextInfo info)
    {
        var missing = info.characterInfo.Take(info.characterCount)
            .Where(c => c.isVisible && c.index < label.text.Length && !char.IsSurrogate(label.text[c.index]) &&
                c.textElement != null && c.textElement.unicode == (TMP_Settings.missingGlyphCharacter == 0 ? 0x25a1 : TMP_Settings.missingGlyphCharacter) &&
                label.text[c.index] != c.textElement.unicode)
            .Select(c => "U+" + ((int)label.text[c.index]).ToString("X4")).Distinct().ToArray();
        string result = (missing.Length == 0 ? "PASS" : "FAIL " + string.Join(", ", missing)) +
            " | " + label.name + " | " + UiLocalizationHelper.Locale;
        if (result == lastAudit) return;
        lastAudit = result;
        Plugin.Log.LogInfo("Voice glyph audit " + result);
    }

    void EnsureCoverage()
    {
        var font = label.font;
        var text = label.text;
        if (updating || font == null || string.IsNullOrEmpty(text) || (lastFont == font && lastText == text && lastLocale == UiLocalizationHelper.Locale)) return;
        updating = true;
        try
        {
            lastText = text;
            lastLocale = UiLocalizationHelper.Locale;
            lastFont = font;
            if (label.richText && text.IndexOf('<') >= 0) text = Regex.Replace(text, "<[^>]+>", "");
            string chars = text.Any(char.IsControl) ? string.Concat(text.Where(c => !char.IsControl(c))) : text;
            // Addressables can unload a previous locale while the private
            // companion object is still alive. Never dereference a retired face.
            if (originals.TryGetValue(font, out var original)) font = original;
            if (font == null || font.material == null)
            {
                font = TMP_Settings.defaultFontAsset;
                if (font == null || font.material == null) return;
            }
            if (label.isRightToLeftText) label.isRightToLeftText = false;
            string locale = VoiceModLocalization.NormalizeLocale(UiLocalizationHelper.Locale);
            bool needsUnderline = font.name.IndexOf("Arabic", StringComparison.OrdinalIgnoreCase) >= 0 &&
                !font.HasCharacter('_', false, false);
            bool complete = font.HasCharacters(chars, out uint[] missing, false, false);
            if (complete && !needsUnderline)
            {
                if (label.font != font) Assign(font);
                return;
            }
            // Private pairs preserve the original face, weights and stock fallback chain.
            // Game resources include full Korean and Arabic faces even when the active UI atlas is Latin.
            if (!paired.TryGetValue((font, locale), out var pair) || pair == null)
            {
                pair = Instantiate(font);
                pair.atlasPopulationMode = AtlasPopulationMode.Static;
                pair.name = "Voice." + font.name + "." + locale;
                pair.hideFlags = HideFlags.HideAndDontSave;
                if (needsUnderline) PrepareArabicUnderline(pair);
                var chain = new List<TMP_FontAsset>();
                var own = Extend(font);
                if (own != null) chain.Add(own);

                pair.fallbackFontAssetTable = chain;
                paired[(font, locale)] = pair;
                originals[pair] = font;
            }
            if (complete)
            {
                Assign(pair);
                return;
            }
            bool bold = font.faceInfo.styleName.IndexOf("bold", StringComparison.OrdinalIgnoreCase) >= 0;
            string cjk = locale == "zh-Hant" ? (bold ? "SourceHanSansTC-Bold" : "SourceHanSansTC-Regular")
                : locale == "ja" ? (bold ? "SourceHanSansJP-Bold" : "NotoSansJP-Regular")
                : (bold ? "SourceHanSansSC-Bold-2" : "SourceHanSansSC-Regular");
            var chainFaces = new List<string>();
            if (missing.Any(c => c >= 0xAC00 && c <= 0xD7FF || c >= 0x1100 && c <= 0x11FF || c >= 0x3130 && c <= 0x318F))
                chainFaces.Add(bold ? "NotoSansKR-Bold" : "NotoSansKR-Regular");
            if (missing.Any(c => c >= 0x0600 && c <= 0x06FF || c >= 0xFB50 && c <= 0xFEFF))
                chainFaces.Add(bold ? "NotoSansArabic-Bold" : "NotoSansArabic-Regular");
            chainFaces.Add(cjk);
            chainFaces.Add(bold ? "LiberationSans-Bold" : "LiberationSans");
            string pending = string.Concat(missing.Select(c => char.ConvertFromUtf32((int)c)));
            foreach (var fallback in pair.fallbackFontAssetTable)
            {
                if (owned.Contains(fallback)) AddMissingCharacters(fallback, pending);
                pending = string.Concat(pending.Where(c => !fallback.HasCharacter(c)));
                if (pending.Length == 0) break;
            }
            foreach (string face in chainFaces)
            {
                if (pending.Length == 0) break;
                var fallback = ScriptFace(face, font);
                if (fallback == null) continue;
                AddMissingCharacters(fallback, pending);
                if (!pair.fallbackFontAssetTable.Contains(fallback)) pair.fallbackFontAssetTable.Add(fallback);
                pending = string.Concat(pending.Where(c => !fallback.HasCharacter(c)));
            }
            // Native fallbacks are read-only. A private atlas may pack new glyphs without
            // mutating a shared atlas while the game is unloading its previous locale.
            if (font.fallbackFontAssetTable != null)
                foreach (var native in font.fallbackFontAssetTable)
                    if (native != null && !pair.fallbackFontAssetTable.Contains(native)) pair.fallbackFontAssetTable.Add(native);
            Assign(pair);
        }
        finally { updating = false; }
    }

    static readonly HashSet<TMP_FontAsset> owned = new HashSet<TMP_FontAsset>();
    static readonly Dictionary<string, TMP_FontAsset> scripts = new Dictionary<string, TMP_FontAsset>();
    internal static TMP_FontAsset RegularFace(TMP_FontAsset template)
    {
        if (SharedHost.GetFace != null)
        {
            var shared = SharedHost.GetFace(template, false, "");
            if (shared != null) return shared;
        }
        if (template == null) template = TMP_Settings.defaultFontAsset;
        if (template == null) return null;
        string locale = VoiceModLocalization.NormalizeLocale(UiLocalizationHelper.Locale);
        string face = locale == "zh-Hans" ? "SourceHanSansSC-Regular" : locale == "zh-Hant" ? "SourceHanSansTC-Regular"
            : locale == "ja" ? "NotoSansJP-Regular" : locale == "ko" ? "NotoSansKR-Regular"
            : locale == "ar" ? "NotoSansArabic-Regular" : "Helvetica";
        return ScriptFace(face, template) ?? template;
    }

    static TMP_FontAsset ScriptFace(string face, TMP_FontAsset template)
    {
        if (scripts.TryGetValue(face, out var found) && found != null) return found;
        var source = FindSource(face);
        if (source == null) return null;
        return scripts[face] = CreateExtension(template, face, source);
    }

    static void AddMissingCharacters(TMP_FontAsset font, string chars)
    {
        if (font == null || font.atlasPopulationMode != AtlasPopulationMode.Dynamic || font.sourceFontFile == null) return;
        var textures = font.atlasTextures;
        int index = font.atlasTextureCount - 1;
        if (textures == null || index < 0 || index >= textures.Length ||
            textures[index] == null || !textures[index].isReadable) return;
        // TMP's per-character path checks the loaded face and initializes the atlas
        // before packing. Its bulk packer can crash on a locale or scene change.
        font.HasCharacters(chars, out uint[] _, searchFallbacks: false, tryAddCharacter: true);
    }

    void Assign(TMP_FontAsset font)
    {
        if (label.font != font) label.font = font;
        if (label.fontSharedMaterial != font.material) label.fontSharedMaterial = font.material;
        lastFont = font;
    }

    static TMP_FontAsset Extend(TMP_FontAsset font)
    {
        if (!extended.TryGetValue(font, out var runtime) || runtime == null)
        {
            string sourceName = font.name.EndsWith(" SDF", StringComparison.OrdinalIgnoreCase)
                ? font.name.Substring(0, font.name.Length - 4) : font.name;
            var source = font.sourceFontFile;
            runtime = CreateExtension(font, sourceName, source != null ? source : FindSource(sourceName));
            if (runtime == null) return null;
            runtime.fallbackFontAssetTable = new List<TMP_FontAsset>();
            extended[font] = runtime;
        }
        return runtime;
    }

    static Font FindSource(string name) => Resources.Load<Font>("fonts & materials/fonts/" + name)
        ?? Resources.Load<Font>("Font/" + name) ?? Resources.FindObjectsOfTypeAll<Font>().FirstOrDefault(f => f.name == name);

    static TMP_FontAsset CreateExtension(TMP_FontAsset template, string sourceName, Font source)
    {
        if (source == null) return null;
        // Static game atlases can use expensive oversampling. Runtime glyphs
        // are rasterized on the main thread, including the first guide frame.
        var runtime = TMP_FontAsset.CreateFontAsset(source, Mathf.Clamp((int)template.faceInfo.pointSize, 16, 90),
            Mathf.Clamp(template.atlasPadding, 1, 9), GlyphRenderMode.SDFAA, 2048, 2048);
        if (runtime == null) return null;
        runtime.name = "Voice." + sourceName;
        runtime.hideFlags = HideFlags.HideAndDontSave;
        owned.Add(runtime);
        if (sourceName.IndexOf("Arabic", StringComparison.OrdinalIgnoreCase) >= 0)
            PrepareArabicUnderline(runtime);
        runtime.normalStyle = template.normalStyle;
        runtime.boldStyle = template.boldStyle;
        return runtime;
    }

    // TMP also looks up U+005F on plain labels. Use the face's joining
    // stroke for that lookup only on the private voice atlas we just created.
    static void PrepareArabicUnderline(TMP_FontAsset runtime)
    {
        const char stroke = '\u0640';
        bool allowPacking = runtime.atlasPopulationMode == AtlasPopulationMode.Dynamic;
        if (runtime.HasCharacter('_', false, allowPacking) || !runtime.HasCharacter(stroke, false, allowPacking) ||
            !runtime.characterLookupTable.TryGetValue(stroke, out var glyph) || glyph.glyph == null) return;
        var underline = new TMP_Character('_', runtime, glyph.glyph);
        runtime.characterTable.Add(underline);
        runtime.characterLookupTable['_'] = underline;
    }
}
