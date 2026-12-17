using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace MiniAirwaysVoiceMod.UI;

// Only authored geometry and UI data are restored. Game scripts/events are
// deliberately bound by the adapter, never deserialized into executable types.
internal sealed class OfficialVoiceUi : IDisposable
{
    readonly JObject manifest;
    internal static Stream OpenAsset(string file)
    {
        var packed = typeof(OfficialVoiceUi).Assembly.GetManifestResourceStream("MiniAirwaysVoiceMod.VoiceUi." + file.Replace('/', '.'));
        return packed ?? File.OpenRead(Path.Combine(Plugin.PluginDirectory, "official-voice-ui", file));
    }
    internal static byte[] AssetBytes(string name)
    {
        using var input = OpenAsset(name);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }
    readonly Dictionary<string, JObject> nodes;
    readonly Dictionary<string, Object> objects = new Dictionary<string, Object>();
    readonly Dictionary<string, JObject> scripts = new Dictionary<string, JObject>();
    readonly List<GameObject> roots = new List<GameObject>();
    readonly List<Object> ownedAssets = new List<Object>();
    readonly TMP_FontAsset[] fonts;
    public readonly List<string> UnresolvedFields = new List<string>();
    static readonly Dictionary<string, Type> UiTypes = new Dictionary<string, Type>
    {
        ["UnityEngine.UI.Image"]=typeof(Image), ["UnityEngine.UI.Button"]=typeof(Button),
        ["TMPro.TextMeshProUGUI"]=typeof(TextMeshProUGUI),
        ["UnityEngine.UI.Mask"]=typeof(Mask), ["UnityEngine.UI.VerticalLayoutGroup"]=typeof(VerticalLayoutGroup),
        ["UnityEngine.UI.ContentSizeFitter"]=typeof(ContentSizeFitter),
        ["CanvasRenderer"]=typeof(CanvasRenderer), ["CanvasGroup"]=typeof(CanvasGroup),
        ["AudioSource"]=typeof(AudioSource)
    };
    public OfficialVoiceUi()
    {
        using var reader = new StreamReader(OpenAsset("voice-ui.json"));
        manifest=JObject.Parse(reader.ReadToEnd());
        if ((int)manifest["format"]!=1) throw new InvalidDataException("Unsupported voice UI manifest.");
        nodes=((JArray)manifest["nodes"]).Cast<JObject>().ToDictionary(n=>(string)n["id"]);
        fonts=Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        foreach(var n in nodes.Values) foreach(JObject c in n["components"])
            scripts[(string)c["id"]]=c;
    }
    public string RootId(string name)=>(string)manifest["roots"][name];
    public JObject Script(string kind)=>scripts.Values.Single(c=>(string)c["type"]==kind)["values"] as JObject;
    public IEnumerable<JObject> Scripts(string kind)=>scripts.Values.Where(c=>(string)c["type"]==kind).Select(c=>(JObject)c["values"]);
    public JObject Values(JToken reference)=>scripts[(string)reference["ref"]]["values"] as JObject;
    public T Get<T>(JToken reference) where T:Object => reference?.Type==JTokenType.Object ? Resolve((string)reference["ref"],typeof(T)) as T : null;
    public T Field<T>(JObject script,string field) where T:Object => Get<T>(script[field]);
    internal void UseText(JObject fields, string key, TMP_Text replacement)
    {
        string id = (string)fields[key]["ref"];
        var original = (TMP_Text)objects[id];
        objects[id] = replacement;
        replacement.text = original.text;
        original.gameObject.SetActive(false);
        Object.Destroy(original.gameObject);
    }

    // Rebind the authored event targets to the manual button and its localized label.
    internal void UseButton(JObject fields, string key, Button replacement)
    {
        string id = (string)fields[key]["ref"];
        var original = (Button)objects[id];
        var oldLabel = original.GetComponentInChildren<TMP_Text>(true);
        var newLabel = replacement.GetComponentInChildren<TMP_Text>(true);
        string labelId = objects.First(pair => pair.Value == oldLabel).Key;
        objects[id] = replacement;
        objects[labelId] = newLabel;
        newLabel.text = oldLabel.text;
        replacement.interactable = original.interactable;
        original.gameObject.SetActive(false);
        Object.Destroy(original.gameObject);
    }

    public string Localized(string key,string locale)
    {
        string builtIn = VoiceModLocalization.Get(key, locale);
        if (builtIn != null) return UiLocalizationHelper.ShapeIfArabic(builtIn, locale);
        var id=(string)manifest["voiceKeys"]?[key];
        string norm = VoiceModLocalization.NormalizeLocale(locale);
        string raw = id==null?key:((string)manifest["localization"]?[norm]?[id]??(string)manifest["localization"]?[locale]?[id]??(string)manifest["localization"]?["en"]?[id]??key);
        return UiLocalizationHelper.ShapeIfArabic(raw, locale);
    }
    public void ApplyLocalization(string locale)
    {
        string norm = VoiceModLocalization.NormalizeLocale(locale);
        foreach(var script in Scripts("UnityEngine.Localization.Components.LocalizeStringEvent"))
        {
            string id=script["m_StringReference"]["m_TableEntryReference"]["m_KeyId"].ToString();
            string text = VoiceModLocalization.KeyIdToKey.TryGetValue(id, out var voiceKey)
                ? VoiceModLocalization.Get(voiceKey, norm)
                : null;
            if(text==null)
                text=(string)manifest["localization"]?[norm]?[id]??(string)manifest["localization"]?[locale]?[id]??(string)manifest["localization"]?["en"]?[id];
            if(text==null)continue;
            text = UiLocalizationHelper.ShapeIfArabic(text, norm);
            foreach(var call in script["m_UpdateString"]["m_PersistentCalls"]["m_Calls"])
                if((string)call["m_MethodName"]=="set_text") {var target=Get<TMP_Text>(call["m_Target"]);if(target!=null)target.text=text;}
        }
    }
    public GameObject Build(string rootName, Transform parent)
    {
        string id=RootId(rootName);var pending=new List<JObject>();
        GameObject Make(string nodeId,Transform p)
        {
            JObject n=nodes[nodeId];
            bool rect=n["components"].Any(c=>(string)c["type"]=="RectTransform");
            var go=rect ? new GameObject((string)n["name"],typeof(RectTransform)) : new GameObject((string)n["name"]);
            if (nodeId == id) roots.Add(go);
            go.SetActive(false);go.layer=(int)n["layer"];go.transform.SetParent(p,false);objects[nodeId]=go;
            foreach(JObject c in n["components"])
            {
                string kind=(string)c["type"];Object component=null;
                if(kind=="Transform"||kind=="RectTransform")component=go.transform;
                else if(UiTypes.TryGetValue(kind,out var type)) component=go.GetComponent(type)??go.AddComponent(type);
                if(component!=null)objects[(string)c["id"]]=component;
            }
            pending.Add(n);
            foreach(JToken child in n["children"])Make((string)child,go.transform);
            return go;
        }
        var root=Make(id,parent);
        foreach(var n in pending)foreach(JObject c in n["components"])
        {
            if(!objects.TryGetValue((string)c["id"],out var component))continue;
            Apply(component,(JObject)c["values"]);
        }
        foreach(var n in pending)
        {
            var go=(GameObject)objects[(string)n["id"]];
            foreach(var text in go.GetComponents<TMP_Text>())
            {
                if(text.font==null)text.font=UiLocalizationHelper.FindStockFont() ?? TMP_Settings.defaultFontAsset;
                if(text.font!=null)text.fontSharedMaterial=text.font.material;
                text.SetAllDirty();
            }
            if(go!=root)go.SetActive((bool)n["active"]);
        }
        return root; // Caller activates only after all listeners are bound.
    }
    void Apply(Object component,JObject values)
    {
        if(component is Transform t)
        {
            t.localPosition=Read<Vector3>(values["m_LocalPosition"]);
            t.localRotation=Read<Quaternion>(values["m_LocalRotation"]);
            t.localScale=Read<Vector3>(values["m_LocalScale"]);
            if(t is RectTransform r)
            {
                r.anchorMin=Read<Vector2>(values["m_AnchorMin"]);r.anchorMax=Read<Vector2>(values["m_AnchorMax"]);
                r.pivot=Read<Vector2>(values["m_Pivot"]);r.sizeDelta=Read<Vector2>(values["m_SizeDelta"]);
                r.anchoredPosition=Read<Vector2>(values["m_AnchoredPosition"]);
            }
            return;
        }
        if(component is CanvasGroup cg)
        {
            cg.alpha=(float)values["m_Alpha"];cg.interactable=(bool)values["m_Interactable"];
            cg.blocksRaycasts=(bool)values["m_BlocksRaycasts"];cg.ignoreParentGroups=(bool)values["m_IgnoreParentGroups"];return;
        }
        if(component is AudioSource audio){audio.playOnAwake=false;return;}
        if(component is CanvasRenderer)return;
        foreach(var p in values.Properties())
        {
            if(p.Name=="m_Name"||p.Name=="m_Enabled"||p.Name=="m_OnClick"||p.Name=="m_OnCullStateChanged")continue;
            var field=FindField(component.GetType(),p.Name);
            if(field==null){UnresolvedFields.Add(component.GetType().Name+"."+p.Name);continue;}
            field.SetValue(component,Convert(p.Value,field.FieldType));
        }
        if(component is Graphic graphic)graphic.SetAllDirty();
        if(component is Behaviour b)b.enabled=values["m_Enabled"]==null||(int)values["m_Enabled"]!=0;
    }
    static FieldInfo FindField(Type type,string name)
    {
        for(var t=type;t!=null;t=t.BaseType){var f=t.GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly);if(f!=null)return f;}
        return null;
    }
    static T Read<T>(JToken token)=>token.ToObject<T>();
    object Convert(JToken token,Type type)
    {
        if(token==null||token.Type==JTokenType.Null)return type.IsValueType?Activator.CreateInstance(type):null;
        if(typeof(Object).IsAssignableFrom(type))return Resolve((string)token["ref"],type);
        // Serialized TMP color packs all four bytes into an unsigned word.
        // Unity 2022 Mono uses a signed backing field for the same layout.
        if(type==typeof(Color32) && token["rgba"] != null)
        {
            uint rgba = (uint)token["rgba"];
            return new Color32((byte)rgba, (byte)(rgba >> 8), (byte)(rgba >> 16), (byte)(rgba >> 24));
        }
        if(type.IsEnum)return Enum.ToObject(type,(int)token);
        if(type==typeof(bool))return token.Type==JTokenType.Boolean?(bool)token:(int)token!=0;
        if(type==typeof(RectOffset))return new RectOffset((int)token["m_Left"],(int)token["m_Right"],(int)token["m_Top"],(int)token["m_Bottom"]);
        if(type.IsPrimitive||type==typeof(string))return token.ToObject(type);
        if(type.IsArray){var a=(JArray)token;var result=Array.CreateInstance(type.GetElementType(),a.Count);for(int i=0;i<a.Count;i++)result.SetValue(Convert(a[i],type.GetElementType()),i);return result;}
        var value=Activator.CreateInstance(type);
        foreach(var p in ((JObject)token).Properties()){var f=FindField(type,p.Name);if(f!=null)f.SetValue(value,Convert(p.Value,f.FieldType));}
        return value;
    }
    Object Resolve(string id,Type type)
    {
        if(id==null)return null;
        if(objects.TryGetValue(id,out var found))return type.IsInstanceOfType(found)?found:null;
        var r=manifest["resources"][id];if(r==null)return null;
        Object value=null;
        if(type==typeof(Sprite)&& (string)r["type"]=="Sprite")
        {
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,false);ownedAssets.Add(texture);
            if(!ImageConversion.LoadImage(texture,AssetBytes((string)r["file"])))throw new InvalidDataException("Invalid UI sprite");
            value=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),Read<Vector2>(r["pivot"]),(float)r["pixelsPerUnit"],0,SpriteMeshType.FullRect,Read<Vector4>(r["border"]));ownedAssets.Add(value);
        }
        else if(type==typeof(TMP_FontAsset))value=fonts.FirstOrDefault(f=>f.name==(string)r["name"]);
        if(value!=null)objects[id]=value;
        return value;
    }
    public void Dispose(){foreach(var root in roots)if(root!=null)Object.Destroy(root);foreach(var asset in ownedAssets)if(asset!=null)Object.Destroy(asset);roots.Clear();ownedAssets.Clear();objects.Clear();}
}
