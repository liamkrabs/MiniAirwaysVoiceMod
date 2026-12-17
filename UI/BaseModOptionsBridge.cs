using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace MiniAirwaysVoiceMod.UI
{
    /// <summary>
    /// Zero-hard-dependency reflection bridge to MiniAirwaysBaseMod.ModUi.ModOptionsCoordinator.
    /// Allows VoiceMod to register its settings tab cleanly without colliding with General options.
    /// </summary>
    internal static class BaseModOptionsBridge
    {
        internal static string UiPrefix { get; private set; } = "BaseMod_";
        private static bool _resolved;
        private static Type _coordinatorType;
        private static PropertyInfo _isAvailableProp;
        private static MethodInfo _registerTabMethod;
        private static MethodInfo _selectTabMethod;
        private static MethodInfo _requestRefreshMethod;
        private static Func<RectTransform, ScrollRect> createScroll;
        private static Action<Button, bool> paintButton;
        private static Func<bool, Color> fieldFace;
        private static Type tabFrameType;

        internal sealed class TabFrame
        {
            internal readonly ScrollRect Scroll;
            internal readonly Action<string> AddHeader;
            internal readonly Action<TMP_Text, string> RegisterText;
            internal readonly Action RefreshStyle;

            internal TabFrame(ScrollRect scroll, Component frame)
            {
                Scroll = scroll;
                AddHeader = (Action<string>)Delegate.CreateDelegate(typeof(Action<string>), frame, "AddHeader");
                RegisterText = (Action<TMP_Text,string>)Delegate.CreateDelegate(typeof(Action<TMP_Text,string>), frame, "RegisterText");
                RefreshStyle = (Action)Delegate.CreateDelegate(typeof(Action), frame, "RefreshStyle");
            }
        }

        internal static TabFrame CreateFrame(RectTransform parent)
        {
            EnsureResolved();
            if (createScroll == null || tabFrameType == null) return null;
            var scroll = createScroll(parent);
            return scroll == null ? null : new TabFrame(scroll, scroll.GetComponent(tabFrameType));
        }

        internal static bool PaintButton(Button button, bool enabled)
        {
            if (paintButton == null) return false;
            paintButton(button, enabled);
            return true;
        }

        internal static Color FieldFace(bool dark) => fieldFace != null ? fieldFace(dark)
            : dark ? new Color(.24f,.24f,.24f) : new Color(.88f,.88f,.88f);

        internal static bool IsAvailable
        {
            get
            {
                EnsureResolved();
                if (_isAvailableProp == null) return false;
                try { return _isAvailableProp.GetValue(null) is bool b && b; }
                catch { return false; }
            }
        }

        private static void EnsureResolved()
        {
            if (_resolved && _coordinatorType != null) return;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                string hostName = asm.GetName().Name;
                if (!BaseModIdentity.Matches(hostName))
                    continue;
                UiPrefix = BaseModIdentity.UiPrefix(hostName);
                _coordinatorType = asm.GetType(hostName + ".ModUi.ModOptionsCoordinator", throwOnError: false);
                if (_coordinatorType != null)
                {
                    _isAvailableProp = AccessTools.Property(_coordinatorType, "IsAvailable");
                    _registerTabMethod = AccessTools.Method(_coordinatorType, "RegisterTab",
                        new[] { typeof(string), typeof(int), typeof(Func<string>), typeof(Action<RectTransform>), typeof(Action<bool>) });
                    _selectTabMethod = AccessTools.Method(_coordinatorType, "SelectTab", new[] { typeof(string) });
                    _requestRefreshMethod = AccessTools.Method(_coordinatorType, "RequestRefresh", Type.EmptyTypes);
                    var create = _coordinatorType.GetMethod("CreateTabScroll", new[] { typeof(RectTransform) });
                    tabFrameType = asm.GetType(hostName + ".ModUi.ModOptionsTabFrame");
                    if (create != null && tabFrameType != null)
                        createScroll = (Func<RectTransform,ScrollRect>)Delegate.CreateDelegate(typeof(Func<RectTransform,ScrollRect>), create);
                    var palette = asm.GetType(hostName + ".ModUi.OptionsAppearance");
                    if (palette != null)
                    {
                        paintButton = (Action<Button,bool>)Delegate.CreateDelegate(typeof(Action<Button,bool>), palette.GetMethod("PaintButton"));
                        fieldFace = (Func<bool,Color>)Delegate.CreateDelegate(typeof(Func<bool,Color>), palette.GetMethod("FieldFace"));
                    }
                    _resolved = true;
                }
                break;
            }
        }

        internal static bool TryRegisterTab(
            string tabId,
            int order,
            Func<string> titleProvider,
            Action<RectTransform> mountPage,
            Action<bool> onTabSelected = null)
        {
            EnsureResolved();
            if (_registerTabMethod == null) return false;
            try
            {
                _registerTabMethod.Invoke(null, new object[] { tabId, order, titleProvider, mountPage, onTabSelected });
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning("BaseMod RegisterTab failed: " + ex.Message);
                return false;
            }
        }

        internal static bool TrySelectTab(string tabId)
        {
            EnsureResolved();
            if (_selectTabMethod == null) return false;
            try
            {
                _selectTabMethod.Invoke(null, new object[] { tabId });
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static void RequestRefresh()
        {
            EnsureResolved();
            try { _requestRefreshMethod?.Invoke(null, null); } catch { }
        }
    }
}
