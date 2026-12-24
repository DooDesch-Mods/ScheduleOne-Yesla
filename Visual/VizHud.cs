using Il2CppScheduleOne.UI;
using UnityEngine.UI;

namespace Yesla.Visual
{
    /// <summary>
    /// Puts the visualisation on screen: a panel at the right above the hotbar, or full screen over a dimmed game. It is one
    /// overlay canvas with the render texture in a RawImage; the texture is drawn elsewhere, this only places it.
    /// </summary>
    internal static class VizHud
    {
        private const float PanelHeight = 0.34f;    // of the screen height
        private const float FullHeight = 0.86f;
        private const float Margin = 24f, Gap = 14f;

        private static GameObject _canvas;
        private static RawImage _image, _backdrop;
        private static VizMode _shown = VizMode.Off;

        /// <summary>How many pixels high the picture is shown in a view; the car's own screen takes what the panel gets.</summary>
        internal static int Pixels(VizMode mode) => Mathf.RoundToInt(Screen.height * (mode == VizMode.Full ? FullHeight : PanelHeight));

        internal static void Show(VizMode mode)
        {
            if (mode != VizMode.Off && !Build()) return;
            if (_canvas == null) return;
            bool on = mode != VizMode.Off && VizScene.Texture != null;
            if (_canvas.activeSelf != on) _canvas.SetActive(on);
            if (!on) { _shown = VizMode.Off; return; }

            _image.texture = VizScene.Texture;
            const float aspect = VizScene.Aspect;
            RectTransform rt = _image.rectTransform;
            if (mode == VizMode.Full)
            {
                float hgt = Pixels(mode);
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = Vector2.zero;
                rt.sizeDelta = new Vector2(Mathf.Round(hgt * aspect), hgt);
            }
            else
            {
                float hgt = Pixels(mode);
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(1f, 0f);
                rt.sizeDelta = new Vector2(Mathf.Round(hgt * aspect), hgt);
                rt.anchoredPosition = new Vector2(-Margin, Above(Screen.width - Margin - hgt * aspect));
            }
            _backdrop.gameObject.SetActive(mode == VizMode.Full);
            if (_shown != mode) Core.Log.Msg("[Viz] on screen: " + mode + ", " + rt.sizeDelta.x.ToString("F0") + "x" + rt.sizeDelta.y.ToString("F0") + " px.");
            _shown = mode;
        }

        private static float _above;
        private static float _aboveUntil;

        /// <summary>The lowest place, in pixels, where the panel covers neither the hotbar, the money nor the game's speed.</summary>
        private static float Above(float left)
        {
            if (Time.unscaledTime < _aboveUntil) return _above;
            _aboveUntil = Time.unscaledTime + 1f;
            float top = 0f;
            if (Singleton<HUD>.InstanceExists)
            {
                HUD hud = Singleton<HUD>.Instance;
                Raise(hud.SlotContainer, left, ref top);
                Raise(hud.cashSlotContainer, left, ref top);
                Raise(DooDesch.Compat.GameCompat.Get<RectTransform>(hud, "onlineBalanceSlotUI", "onlineBalanceContainer"), left, ref top);
                Raise(hud.discardSlot != null ? hud.discardSlot.GetComponent<RectTransform>() : null, left, ref top);
            }
            if (Singleton<VehicleCanvas>.InstanceExists && Singleton<VehicleCanvas>.Instance.SpeedText != null)
                Raise(Singleton<VehicleCanvas>.Instance.SpeedText.rectTransform, left, ref top);
            float above = Mathf.Round(Mathf.Max(Margin, top + Gap));
            if (Mathf.Abs(above - _above) > 1f) Core.Log.Msg("[Viz] panel sits " + above.ToString("F0") + " px above the bottom edge.");
            _above = above;
            return above;
        }

        private static void Raise(RectTransform part, float left, ref float top)
        {
            if (part == null || !part.gameObject.activeInHierarchy) return;
            var corners = new Il2CppStructArray<Vector3>(4);
            part.GetWorldCorners(corners);
            float right = corners[2].x, high = corners[2].y;
            if (right > left && high < Screen.height * 0.4f) top = Mathf.Max(top, high);
        }

        private static bool Build()
        {
            if (_canvas != null) return true;
            _canvas = new GameObject("YeslaViz_Hud");
            UnityEngine.Object.DontDestroyOnLoad(_canvas);
            _canvas.hideFlags = HideFlags.DontSave;
            var canvas = _canvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5;

            _backdrop = Image("Backdrop", new Color(0f, 0f, 0f, 0.55f));
            RectTransform b = _backdrop.rectTransform;
            b.anchorMin = Vector2.zero; b.anchorMax = Vector2.one; b.sizeDelta = Vector2.zero;
            _image = Image("Picture", Color.white);
            _canvas.SetActive(false);
            Core.Log.Msg("[Viz] HUD canvas built.");
            return true;
        }

        private static RawImage Image(string name, Color colour)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_canvas.transform, false);
            var img = go.AddComponent<RawImage>();
            img.color = colour;
            img.raycastTarget = false;
            return img;
        }

        internal static void Destroy()
        {
            if (_canvas != null) UnityEngine.Object.Destroy(_canvas);
            _canvas = null; _image = null; _backdrop = null;
            _shown = VizMode.Off;
        }
    }
}
