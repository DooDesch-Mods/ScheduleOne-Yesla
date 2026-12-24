using System;
using System.Collections.Generic;
using DooDesch.Localization;
using Il2CppScheduleOne.DevUtilities;
using Il2CppTMPro;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    /// <summary>
    /// The text on the visualisation: speed and the speed limit sign top left, the next turn top right, and one line at
    /// the bottom - what the car says, or else where it goes, with the way that is left beside it. Positions are pixels
    /// of a 470 x 366 panel, the size on a 1080p screen.
    /// </summary>
    internal static class VizOverlay
    {
        /// <summary>The game's own speedometer shows the speed times this (VehicleCanvas.UpdateSpeedText), and so do the
        /// speed and the limit here, so both read like the number at the bottom right.</summary>
        internal const float ShownSpeed = 1.4f;

        private const float High = 366f, Wide = High * VizScene.Aspect;
        private const float Pad = 18f;
        private const float FootRoom = 320f;   // what is left of the bottom line beside the distance

        /// <summary>Below this many metres the next step reads "now" instead of a distance.</summary>
        private const float Now = 10f;

        private static readonly Color Blue = VizPaint.Hex(0x5AA2FF), Grey = VizPaint.Hex(0xA9B3C4), Orange = VizPaint.Hex(0xFFC46B), Dark = VizPaint.Hex(0x090B10);

        private static TextMeshPro _speed, _unit, _limit, _limitTitle, _distance, _what, _say, _detail;
        private static readonly List<TextMeshPro> All = new List<TextMeshPro>();
        private static readonly Dictionary<IntPtr, string> Written = new Dictionary<IntPtr, string>();
        private static Mesh _square, _sign, _signInner, _left, _right, _pin, _star, _arrow;
        private static Material _topMat, _bottomMat, _white, _black, _blue, _gold;
        private static float _signX, _arrowX, _starsY;
        private static bool _stars;
        private static TMP_FontAsset _font;

        internal static void Build(Transform root)
        {
            _font = FindFont();
            All.Clear();
            Written.Clear();
            _square = VizPaint.Square(true);
            _sign = Rounded("Sign", 34f, 42f, 5f);
            _signInner = Rounded("SignInner", 32f, 40f, 4f);
            // The arrows are drawn on a 30 px grid, Y down, with a round 4 px pen.
            _left = Pen("Left", 1f);
            _right = Pen("Right", -1f);
            _pin = Pin();
            _star = Star();
            _topMat = VizPaint.Layer(Dark, VizPaint.Texture("YeslaViz_Top", 4, 128, (u, v) => (1f, 1f, 1f, Ease((v - 0.2f) / 0.62f))));
            _bottomMat = VizPaint.Layer(Dark, VizPaint.Texture("YeslaViz_Bottom", 4, 64, (u, v) => (1f, 1f, 1f, Ease((1f - v) / 0.6f))));
            _white = VizPaint.Layer(Color.white);
            _black = VizPaint.Layer(VizPaint.Hex(0x111111));
            _blue = VizPaint.Layer(Blue);
            _gold = VizPaint.Layer(VizPaint.Hex(0xFFC833));

            _speed = Panel("Speed", root, 46f, TextAlignmentOptions.TopLeft, Color.white, 120f, 60f);
            _unit = Panel("Unit", root, 11.5f, TextAlignmentOptions.TopLeft, Grey, 80f, 18f);
            _limitTitle = Panel("LimitTitle", root, 6.4f, TextAlignmentOptions.Top, Color.black, 32f, 18f);
            _limitTitle.lineSpacing = -30f;
            _limit = Panel("Limit", root, 18f, TextAlignmentOptions.Top, Color.black, 32f, 26f);
            _distance = Panel("NextDistance", root, 17f, TextAlignmentOptions.TopLeft, Color.white, 200f, 24f);
            _what = Panel("NextWhat", root, 12.5f, TextAlignmentOptions.TopLeft, Grey, 200f, 18f);
            _say = Panel("Say", root, 14f, TextAlignmentOptions.BottomLeft, Color.white, FootRoom, 44f);
            _detail = Panel("Detail", root, 13f, TextAlignmentOptions.BottomRight, Grey, 140f, 44f);
            _what.overflowMode = TextOverflowModes.Ellipsis;
            Core.Log.Msg("[Viz] overlay text " + (_font != null ? "in " + _font.name : "in TextMeshPro's default font") + ".");
        }

        private static float Ease(float k) { k = Math.Clamp(k, 0f, 1f); return k * k * (3f - 2f * k); }

        /// <summary>A text whose mesh is drawn by <see cref="VizPaint"/>; its own renderer is off. A font size of 10 is one unit high.</summary>
        internal static TextMeshPro Text(string name, Transform root, float size, TextAlignmentOptions align, Color colour)
        {
            var go = new GameObject("YeslaViz_" + name) { layer = VizScene.Layer };
            go.transform.SetParent(root, false);
            var t = go.AddComponent<TextMeshPro>();
            if (_font == null) _font = FindFont();
            if (_font != null) t.font = _font;
            t.fontSize = size;
            t.alignment = align;
            t.color = colour;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;
            t.renderer.enabled = false;
            return t;
        }

        private static TextMeshPro Panel(string name, Transform root, float px, TextAlignmentOptions align, Color colour, float w, float h)
        {
            TextMeshPro t = Text(name, root, px * 10f, align, colour);
            t.rectTransform.pivot = new Vector2(0f, 1f);
            t.rectTransform.sizeDelta = new Vector2(w, h);
            All.Add(t);
            return t;
        }

        /// <summary>Lays a text out again only when it reads differently: that is the dear part of a text.</summary>
        private static bool Write(TextMeshPro t, string text)
        {
            text ??= string.Empty;
            if (Written.TryGetValue(t.Pointer, out string had) && had == text) return false;
            Written[t.Pointer] = text;
            t.text = text;
            t.ForceMeshUpdate(true, true);
            // Letters the font lacks sit in a second mesh, whose renderer comes on by itself.
            foreach (TMP_SubMesh sub in t.GetComponentsInChildren<TMP_SubMesh>(true)) if (sub != null && sub.renderer != null) sub.renderer.enabled = false;
            t.renderer.enabled = false;
            return true;
        }

        internal static void Update(VizInfo info)
        {
            if (_speed == null) return;
            bool imperial = Imperial();
            float scale = ShownSpeed * (imperial ? 0.621371f : 1f);
            string speed = MathF.Round(info.SpeedKmh * scale).ToString("F0");
            if (Write(_speed, speed)) _signX = Pad + 14f + 26.5f * Math.Max(2, speed.Length);
            Write(_unit, imperial ? "mph" : "km/h");
            Write(_limit, MathF.Round(info.LimitKmh * scale).ToString("F0"));
            Write(_limitTitle, L10n.T("SPEED\nLIMIT"));

            _arrow = null;
            string distance = string.Empty, what = string.Empty;
            switch (info.Next)
            {
                case NextStep.Left: _arrow = _left; what = L10n.T("Turn left"); break;
                case NextStep.Right: _arrow = _right; what = L10n.T("Turn right"); break;
                case NextStep.Arrive: _arrow = _pin; what = L10n.T("Arrive"); break;
            }
            // Distances round to 10 m, so the last few metres would read "0 m".
            if (_arrow != null) distance = info.NextMetres < Now ? L10n.T("Now") : Distance(info.NextMetres, imperial);
            // Without a turn ahead the corner says what the car is doing.
            else what = info.State ?? string.Empty;
            bool changed = Write(_distance, distance);
            changed |= Write(_what, what);
            _what.color = _arrow == null && info.Driving ? Blue : Grey;
            if (changed)
            {
                float wide = Math.Clamp(MathF.Max(_distance.preferredWidth, _what.preferredWidth), 1f, 200f);
                _arrowX = Wide - Pad - wide;
            }

            bool says = Driving.Banter.Showing;
            _stars = says && Driving.Banter.Stars;
            string line = says ? Driving.Banter.Text : info.Destination ?? string.Empty;
            string detail = string.IsNullOrEmpty(info.Destination) ? string.Empty
                : info.RouteMetres > 1f ? Distance(info.RouteMetres, imperial) + "   " + Minutes(info) + " min" : L10n.T("Ready");
            if (Written.GetValueOrDefault(_say.Pointer) != line)
            {
                // A long line takes the whole width and a second row; the distance steps aside for it.
                bool wide = says && _say.GetPreferredValues(line, 10000f, 100f).x > FootRoom;
                _say.enableWordWrapping = wide;
                _say.overflowMode = says ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
                _say.rectTransform.sizeDelta = new Vector2(wide ? Wide - Pad * 2f : FootRoom, 44f);
                _detailHidden = wide;
                Write(_say, line);
                _starsY = High - 11f - (wide ? MathF.Min(_say.preferredHeight, 40f) : 19f) - 14f;
            }
            _say.color = says ? Orange : Color.white;
            Write(_detail, _detailHidden ? string.Empty : detail);
        }

        private static bool _detailHidden;

        /// <summary>Adds the panel's flat layers to the picture.</summary>
        internal static void Draw()
        {
            if (_speed == null) return;
            VizPaint.Flat(Wide * 0.5f, High * 0.5f);
            VizPaint.Draw(_square, Box(0f, 0f, Wide, 150f), _topMat);
            VizPaint.Draw(_square, Box(0f, High - 78f, Wide, 78f), _bottomMat);

            VizPaint.Draw(_sign, At(_signX + 16f, 44f), _black);
            VizPaint.Draw(_signInner, At(_signX + 16f, 44f), _white);
            if (_arrow != null) VizPaint.Draw(_arrow, At(_arrowX - 26f, 43f), _blue);
            for (int i = 0; _stars && i < 5; i++) VizPaint.Draw(_star, At(Pad + 9f + i * 21f, _starsY), _gold);

            Place(_speed, Pad - 2f, 5f);
            Place(_unit, Pad, 58f);
            Place(_limitTitle, _signX, 28f);
            Place(_limit, _signX, 40f);
            Place(_distance, _arrowX, 21f);
            Place(_what, _arrowX, _arrow != null ? 44f : 24f);
            Place(_say, Pad, High - 11f - 44f);
            Place(_detail, Wide - Pad - 140f, High - 11f - 44f);
        }

        /// <summary>Panel pixels, from the top left corner, to the picture's own space with its middle at zero.</summary>
        private static Matrix4x4 At(float x, float y) => Matrix4x4.Translate(new Vector3(x - Wide * 0.5f, High * 0.5f - y, 0f));

        private static Matrix4x4 Box(float x, float y, float w, float h) =>
            Matrix4x4.TRS(new Vector3(x + w * 0.5f - Wide * 0.5f, High * 0.5f - y - h * 0.5f, 0f), Quaternion.identity, new Vector3(w, h, 1f));

        private static void Place(TextMeshPro t, float x, float y) => DrawText(t, At(x, y));

        internal static void DrawText(TextMeshPro t, Matrix4x4 at)
        {
            if (string.IsNullOrEmpty(t.text)) return;
            VizPaint.Draw(t.mesh, at, t.fontSharedMaterial);
            if (t.transform.childCount == 0) return;
            foreach (TMP_SubMesh sub in t.GetComponentsInChildren<TMP_SubMesh>(false))
                if (sub != null && sub.mesh != null && sub.mesh.vertexCount > 0 && sub.sharedMaterial != null) VizPaint.Draw(sub.mesh, at, sub.sharedMaterial);
        }

#if DEBUG
        /// <summary>Whether a line of the car fits the foot of the panel: two rows at most.</summary>
        internal static bool LineFits(string text, bool stars)
        {
            if (_say == null) { Core.Log.Warning("[Viz] no overlay yet - open the visualisation before measuring."); return false; }
            bool wrap = _say.enableWordWrapping;
            _say.enableWordWrapping = true;
            float h = _say.GetPreferredValues(text, Wide - Pad * 2f, 1000f).y;
            _say.enableWordWrapping = wrap;
            return h <= 44f;
        }
#endif

        /// <summary>Minutes left at three quarters of the speed limit, the road AI's usual pace through town.</summary>
        private static int Minutes(VizInfo info)
        {
            float kmh = MathF.Max(info.LimitKmh * 0.75f, 15f);
            return Math.Max(1, (int)MathF.Ceiling(info.RouteMetres / (kmh / 3.6f) / 60f));
        }

        internal static string Distance(float metres, bool imperial)
        {
            if (imperial)
            {
                float feet = metres * 3.28084f;
                return feet < 1000f ? (MathF.Round(feet / 10f) * 10f).ToString("F0") + " ft" : (metres / 1609.34f).ToString("F1") + " mi";
            }
            return metres < 1000f ? (MathF.Round(metres / 10f) * 10f).ToString("F0") + " m" : (metres / 1000f).ToString("F1") + " km";
        }

        private static bool Imperial() =>
            Singleton<Settings>.InstanceExists && Singleton<Settings>.Instance.UnitType == Settings.EUnitType.Imperial;

        // ---- shapes, in panel pixels -------------------------------------------------------------------------------

        private static Mesh Fan(string name, List<P2> rim)
        {
            var s = new Sheet();
            s.V.Add(P3.Zero);
            foreach (P2 p in rim) s.V.Add(new P3(p.X, p.Y, 0f));
            for (int i = 0; i < rim.Count; i++) { s.T.Add(0); s.T.Add(1 + (i + 1) % rim.Count); s.T.Add(1 + i); }
            return VizPaint.From(name, s);
        }

        private static Mesh Rounded(string name, float w, float h, float r)
        {
            var rim = new List<P2>();
            for (int c = 0; c < 4; c++)
            {
                float cx = (c == 0 || c == 3 ? 1f : -1f) * (w * 0.5f - r), cy = (c < 2 ? 1f : -1f) * (h * 0.5f - r);
                for (int i = 0; i <= 6; i++) { float a = (c + i / 6f) * MathF.PI * 0.5f; rim.Add(new P2(cx + MathF.Cos(a) * r, cy + MathF.Sin(a) * r)); }
            }
            return Fan(name, rim);
        }

        private static Mesh Star()
        {
            var rim = new List<P2>();
            for (int k = 0; k < 10; k++)
            {
                float a = MathF.PI * 0.5f + k * MathF.PI / 5f, r = (k & 1) == 0 ? 9.5f : 4.1f;
                rim.Add(new P2(MathF.Cos(a) * r, MathF.Sin(a) * r));
            }
            return Fan("Star", rim);
        }

        /// <summary>A turn arrow: up, round a corner and out to the left, or mirrored.</summary>
        private static Mesh Pen(string name, float mirror)
        {
            var path = new List<P2> { new P2(21f, 26f), new P2(21f, 15f) };
            for (int i = 1; i <= 6; i++) { float a = i / 6f * MathF.PI * 0.5f; path.Add(new P2(17f + 4f * MathF.Cos(a), 15f - 4f * MathF.Sin(a))); }
            path.Add(new P2(6f, 11f));
            var s = new Sheet();
            Stroke(s, path, mirror);
            Stroke(s, new List<P2> { new P2(11f, 5.5f), new P2(5.5f, 11f), new P2(11f, 16.5f) }, mirror);
            return VizPaint.From(name, s);
        }

        private static void Stroke(Sheet s, List<P2> path, float mirror)
        {
            const float r = 2f;
            P3 To(P2 p) => new P3((p.X - 15f) * mirror, 15f - p.Y, 0f);
            for (int i = 0; i < path.Count; i++)
            {
                P3 a = To(path[i]);
                int c = s.V.Count;
                s.V.Add(a);
                for (int k = 0; k < 14; k++) { float w = k * MathF.PI * 2f / 14f; s.V.Add(a + new P3(MathF.Cos(w) * r, MathF.Sin(w) * r, 0f)); }
                for (int k = 0; k < 14; k++) { s.T.Add(c); s.T.Add(c + 1 + (k + 1) % 14); s.T.Add(c + 1 + k); }
                if (i + 1 == path.Count) break;
                P3 b = To(path[i + 1]), d = P3.Normalize(b - a), n = new P3(-d.Y, d.X, 0f) * r;
                s.Four(a - n, a + n, b - n, b + n);
            }
        }

        /// <summary>A map pin: a round head over a point.</summary>
        private static Mesh Pin()
        {
            var rim = new List<P2>();
            for (int k = 0; k <= 20; k++) { float a = (-35f + 250f * k / 20f) * MathF.PI / 180f; rim.Add(new P2(MathF.Cos(a) * 8f, 4f + MathF.Sin(a) * 8f)); }
            rim.Add(new P2(0f, -13f));
            return Fan("Pin", rim);
        }

        /// <summary>The game's own Open Sans, bold where it has it; null falls back to TextMeshPro's default.</summary>
        internal static TMP_FontAsset FindFont()
        {
            TMP_FontAsset best = null;
            int bestScore = -1;
            foreach (TMP_FontAsset f in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (f == null) continue;
                string n = f.name.ToLowerInvariant();
                int score = n.Contains("opensans") || n.Contains("open sans") ? 2 : 0;
                if (n.Contains("semibold") || n.Contains("bold")) score += 1;
                if (n.Contains("italic")) score -= 2;
                if (score > bestScore) { best = f; bestScore = score; }
            }
            return best;
        }

        internal static void Reset()
        {
            _speed = _unit = _limit = _limitTitle = _distance = _what = _say = _detail = null;
            All.Clear();
            Written.Clear();
            _arrow = null;
        }
    }
}
