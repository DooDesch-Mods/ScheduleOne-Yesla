using System;
using System.Collections.Generic;
using UnityEngine.Rendering;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    /// <summary>
    /// Draws the visualisation: one command buffer with a list of meshes, straight into a texture. No second camera, no
    /// lights and no objects in the world, so the game neither culls nor sorts anything for it, and its fog, rain and
    /// outlines never touch the picture.
    ///
    /// Everything uses URP/Unlit. Cars, people and buildings carry their shading in their UVs: U is how much a face
    /// looks at the light, V its height, and a small grey texture turns the two into brightness.
    /// </summary>
    internal static class VizPaint
    {
        private static Shader _unlit;
        private static CommandBuffer _cb;
        private static readonly List<UnityEngine.Object> Owned = new List<UnityEngine.Object>();
        private static readonly string[] Keywords = { "FOG_LINEAR", "FOG_EXP", "FOG_EXP2", "_SCREEN_SPACE_OCCLUSION" };
        private static readonly bool[] WasOn = new bool[Keywords.Length];
        private static readonly int ScreenParams = Shader.PropertyToID("_ScreenParams");

        internal static int Draws { get; private set; }

        internal static bool Init()
        {
            _unlit = Shader.Find("Universal Render Pipeline/Unlit");
            if (_unlit == null) { Core.Log.Error("[Viz] the URP/Unlit shader is missing - no visualisation."); return false; }
            _cb = new CommandBuffer { name = "YeslaViz" };
            return true;
        }

        // ---- one picture -------------------------------------------------------------------------------------------

        internal static void Begin(RenderTexture into, Color background, Matrix4x4 view, Matrix4x4 projection)
        {
            Draws = 0;
            _cb.Clear();
            _cb.SetRenderTarget(new RenderTargetIdentifier(into));
            _cb.ClearRenderTarget(true, true, background);
            // The game's fog and ambient occlusion are global shader switches; End puts them back.
            for (int i = 0; i < Keywords.Length; i++)
            {
                WasOn[i] = Shader.IsKeywordEnabled(Keywords[i]);
                if (WasOn[i]) _cb.DisableShaderKeyword(Keywords[i]);
            }
            // TextMeshPro sizes its soft edge by the target's pixels.
            _cb.SetGlobalVector(ScreenParams, new Vector4(into.width, into.height, 1f + 1f / into.width, 1f + 1f / into.height));
            _cb.SetViewProjectionMatrices(view, projection);
        }

        /// <summary>From here on things are drawn flat over the picture, in the given half-size.</summary>
        internal static void Flat(float halfWidth, float halfHeight)
        {
            _cb.ClearRenderTarget(true, false, Color.black);
            _cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(-halfWidth, halfWidth, -halfHeight, halfHeight, -1f, 1f));
        }

        internal static void Draw(Mesh mesh, Matrix4x4 at, Material mat, int part = 0)
        {
            _cb.DrawMesh(mesh, at, mat, part, 0);
            Draws++;
        }

        internal static void End()
        {
            for (int i = 0; i < Keywords.Length; i++)
                if (WasOn[i]) _cb.EnableShaderKeyword(Keywords[i]);
            RenderTexture active = RenderTexture.active;
            Graphics.ExecuteCommandBuffer(_cb);
            RenderTexture.active = active;
        }

        // ---- materials ---------------------------------------------------------------------------------------------

        internal static Color Hex(int rgb, float alpha = 1f) => new Color((rgb >> 16 & 255) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, alpha);

        /// <summary>A plain colour that does not write depth: ground and panel layers cover each other in drawing order.</summary>
        internal static Material Layer(Color c, Texture2D tex = null)
        {
            Material m = Make(c, tex);
            if (tex != null || c.a < 1f) Vehicle.GlbModel.MakeTransparent(m);
            // The texture's own alpha stays 1: the panel on screen is drawn with it, and the game would show through.
            m.SetFloat("_SrcBlendAlpha", 0f);
            m.SetFloat("_DstBlendAlpha", 1f);
            m.SetFloat("_ZWrite", 0f);
            return m;
        }

        /// <summary>A solid body with depth, its brightness from <paramref name="shade"/>.</summary>
        internal static Material Solid(Color c, Texture2D shade) => Make(c, shade);

        private static Material Make(Color c, Texture2D tex)
        {
            var m = new Material(_unlit) { hideFlags = HideFlags.DontSave };
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Cull", 0f);
            if (tex != null) m.SetTexture("_BaseMap", tex);
            Owned.Add(m);
            return m;
        }

        // ---- textures ----------------------------------------------------------------------------------------------

        /// <summary>A texture from a function of U and V, both 0 to 1, that gives red, green, blue and alpha.</summary>
        internal static Texture2D Texture(string name, int w, int h, Func<float, float, (float r, float g, float b, float a)> at)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8, hideFlags = HideFlags.DontSave };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var c = at((x + 0.5f) / w, (y + 0.5f) / h);
                    ref Color32 p = ref px[y * w + x];
                    p.r = Byte(c.r); p.g = Byte(c.g); p.b = Byte(c.b); p.a = Byte(c.a);
                }
            t.SetPixels32(px);
            t.Apply(true, true);
            Owned.Add(t);
            return t;
        }

        private static byte Byte(float v) => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f);

        /// <summary>Brightness by light (U) and height (V); <paramref name="foot"/> is how dark the lowest edge gets.</summary>
        internal static Texture2D Shade(string name, float dark, float foot) => Texture(name, 32, 32, (u, v) =>
        {
            float k = (dark + (1f - dark) * u) * (foot + (1f - foot) * Math.Clamp(v * 2f, 0f, 1f));
            return (k, k, k, 1f);
        });

        internal static Texture2D Blob() => Texture("YeslaViz_Blob", 64, 64, (u, v) =>
        {
            float x = u * 2f - 1f, y = v * 2f - 1f, k = Math.Clamp(1f - MathF.Sqrt(x * x + y * y), 0f, 1f);
            return (1f, 1f, 1f, k * k * (3f - 2f * k));
        });

        /// <summary>A traffic light's face: a round-cornered housing with one of three lamps lit, -1 for none.</summary>
        internal static Texture2D Lamps(int lit) => Texture("YeslaViz_Lamps" + lit, 96, 232, (u, v) =>
        {
            float x = u * 96f, y = (1f - v) * 232f;
            float qx = MathF.Abs(x - 48f) - 20f, qy = MathF.Abs(y - 116f) - 88f;
            float d = MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f)) + MathF.Min(MathF.Max(qx, qy), 0f) - 26f;
            P3 c = new P3(0.05f, 0.067f, 0.094f);
            c = P3.Lerp(c, new P3(0.302f, 0.353f, 0.439f), Math.Clamp(d + 6f, 0f, 1f));
            for (int i = 0; i < 3; i++)
            {
                float r = MathF.Sqrt((x - 48f) * (x - 48f) + (y - 48f - i * 68f) * (y - 48f - i * 68f));
                P3 lamp = i != lit ? new P3(0.18f, 0.21f, 0.27f) : i == 0 ? new P3(1f, 0.267f, 0.22f) : i == 1 ? new P3(1f, 0.769f, 0f) : new P3(0.145f, 0.827f, 0.4f);
                c = P3.Lerp(c, lamp, Math.Clamp(25.5f - r, 0f, 1f));
            }
            return (c.X, c.Y, c.Z, Math.Clamp(0.5f - d, 0f, 1f));
        });

        // ---- meshes ------------------------------------------------------------------------------------------------

        internal static Mesh Own(Mesh m)
        {
            m.hideFlags = HideFlags.DontSave;
            Owned.Add(m);
            return m;
        }

        internal static Mesh Empty(string name) => Own(new Mesh { name = "YeslaViz_" + name });

        internal static Mesh From(string name, Sheet s)
        {
            Mesh m = Empty(name);
            s.To(m);
            return m;
        }

        /// <summary>A 1 x 1 sheet, lying on the ground or standing up, with UVs.</summary>
        internal static Mesh Square(bool standing)
        {
            var s = new Sheet();
            P3 At(float x, float y) => standing ? new P3(x, y, 0f) : new P3(x, 0f, y);
            s.Four(At(-0.5f, -0.5f), At(0.5f, -0.5f), At(-0.5f, 0.5f), At(0.5f, 0.5f));
            s.Uv.Add(new P2(0f, 0f)); s.Uv.Add(new P2(1f, 0f)); s.Uv.Add(new P2(0f, 1f)); s.Uv.Add(new P2(1f, 1f));
            return From(standing ? "Standing" : "Lying", s);
        }

        /// <summary>A ring of radius 1 on the ground.</summary>
        internal static Mesh Ring(float inner)
        {
            var s = new Sheet();
            const int n = 48;
            for (int i = 0; i < n; i++)
            {
                float a = i * MathF.PI * 2f / n, b = (i + 1) * MathF.PI * 2f / n;
                P3 pa = new P3(MathF.Cos(a), 0f, MathF.Sin(a)), pb = new P3(MathF.Cos(b), 0f, MathF.Sin(b));
                s.Four(pa * inner, pa, pb * inner, pb);
            }
            return From("Ring", s);
        }

        /// <summary>
        /// A person as a playing piece: a round head over a body that narrows to the ground, 1.83 m tall, feet at zero.
        /// It reads as a person at 20 pixels.
        /// </summary>
        internal static Mesh Figure()
        {
            var s = new Sheet();
            Lathe(s, new[] { new P2(0.001f, 0f), new P2(0.13f, 0f), new P2(0.17f, 0.5f), new P2(0.27f, 1.15f), new P2(0.27f, 1.32f), new P2(0.16f, 1.43f), new P2(0.001f, 1.45f) });
            var head = new P2[9];
            for (int i = 0; i < head.Length; i++) { float a = -MathF.PI * 0.5f + MathF.PI * i / (head.Length - 1); head[i] = new P2(MathF.Max(0.001f, 0.17f * MathF.Cos(a)), 1.66f + 0.17f * MathF.Sin(a)); }
            Lathe(s, head);
            return From("Figure", s);
        }

        private static void Lathe(Sheet s, P2[] profile)
        {
            const int n = 16;
            int start = s.V.Count;
            for (int i = 0; i < profile.Length; i++)
            {
                P2 t = profile[Math.Min(i + 1, profile.Length - 1)] - profile[Math.Max(i - 1, 0)];
                P2 o = P2.Normalize(new P2(t.Y, -t.X));
                for (int k = 0; k <= n; k++)
                {
                    float a = k * MathF.PI * 2f / n, c = MathF.Cos(a), z = MathF.Sin(a);
                    s.V.Add(new P3(profile[i].X * c, profile[i].Y, profile[i].X * z));
                    s.Uv.Add(Lit(new P3(o.X * c, o.Y, o.X * z), profile[i].Y / 1.83f));
                }
            }
            for (int i = 0; i + 1 < profile.Length; i++)
                for (int k = 0; k < n; k++)
                {
                    int a = start + i * (n + 1) + k, b = a + n + 1;
                    s.T.Add(a); s.T.Add(b); s.T.Add(a + 1);
                    s.T.Add(a + 1); s.T.Add(b); s.T.Add(b + 1);
                }
        }

        /// <summary>From above, the left and behind: the side of a car the picture shows most is the bright one.</summary>
        private static readonly P3 Light = P3.Normalize(new P3(-0.45f, 0.85f, -0.55f));

        /// <summary>The UV of a point with this normal at this share of the body's height.</summary>
        internal static P2 Lit(P3 normal, float height) => new P2(Math.Clamp(0.5f + 0.5f * P3.Dot(normal, Light), 0.02f, 0.98f), Math.Clamp(height, 0.02f, 0.98f));

        internal static void Destroy()
        {
            foreach (UnityEngine.Object o in Owned) if (o != null) UnityEngine.Object.Destroy(o);
            Owned.Clear();
            if (_cb != null) { _cb.Release(); _cb = null; }
        }
    }
}
