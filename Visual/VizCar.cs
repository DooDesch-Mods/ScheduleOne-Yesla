using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using Yesla.Vehicle;
using P2 = System.Numerics.Vector2;
using P3 = System.Numerics.Vector3;

namespace Yesla.Visual
{
    /// <summary>
    /// A car as the visualisation draws it: the meshes of the real one, with tuning parts, sorted into a few materials
    /// and merged into one mesh in car space. The wheels stay apart, so they turn and steer with the real ones.
    /// </summary>
    internal sealed class VizCar
    {
        /// <summary>The submeshes of <see cref="Body"/> and of every wheel.</summary>
        internal const int Paint = 0, Dark = 1, Metal = 2, Tail = 3, Left = 4, Right = 5, Head = 6, Kinds = 7;
        /// <summary>Submeshes from here on are lamps: they keep the UVs of their own texture instead of the shading.</summary>
        private const int FirstLamp = Tail;
        private const int Skip = -1;

        internal Mesh Body;
        internal Bounds Bounds;
        internal readonly List<(Mesh Mesh, Transform At)> Wheels = new List<(Mesh, Transform)>();
        /// <summary>The lamps' own picture, where the lit part is drawn on; null without one.</summary>
        internal Texture LampMap;
        /// <summary>Which meshes went in; another number means that the car looks different now.</summary>
        internal int Look;

        private static readonly string[] Black = { "Glass", "Trim_Black", "Tyre_Rubber", "Underbody", "Reflector_Red" };
        private static readonly string[] Bright = { "Chrome", "Mirror", "Rim_Alloy", "Brake_Disc", "Licence_Plate", "Caliper" };

        /// <summary>The real car close up, with its wheels. Null when it has no readable body.</summary>
        internal static VizCar Real(LandVehicle car)
        {
            var c = new VizCar();
            var parts = Lists();
            Matrix4x4 toCar = car.transform.worldToLocalMatrix;
            foreach (MeshRenderer r in Shown(car)) c.Add(parts, r, toCar);
            c.Body = Merge("Own", parts, true, out c.Bounds);
            if (c.Body == null) return null;
            foreach (Wheel w in car.GetComponentsInChildren<Wheel>(true))
            {
                if (w == null || w.wheelModel == null) continue;
                var wheel = Lists();
                Matrix4x4 toWheel = w.wheelModel.worldToLocalMatrix;
                foreach (MeshRenderer r in w.wheelModel.GetComponentsInChildren<MeshRenderer>(false))
                    if (r.enabled && !Under(r.transform, w.wheelModel, "LOD1")) c.Add(wheel, r, toWheel);
                Mesh m = Merge("Wheel", wheel, false, out Bounds b);
                if (m == null) continue;
                c.Wheels.Add((m, w.wheelModel));
                Matrix4x4 at = toCar * w.wheelModel.localToWorldMatrix;
                c.Bounds.Encapsulate(new Bounds(at.MultiplyPoint3x4(b.center), Vector3.one * MathF.Max(b.size.y, b.size.z) * w.wheelModel.lossyScale.y));
            }
            c.Look = LookOf(car);
            Core.Log.Msg("[Viz] own car: " + c.Body.vertexCount + " vertices, " + c.Wheels.Count + " wheel(s), size " + c.Bounds.size.ToString("F2") + ", lamps " + (c.LampMap != null ? "with" : "without") + " their picture.");
            return c;
        }

        /// <summary>The plainer body for everybody else, wheels included: the one the world shows from further away.</summary>
        internal static VizCar Far(LandVehicle car)
        {
            Transform model = VizScene.FindDeep(car.transform, VizScene.ModelName), lod = model != null ? VizScene.FindDeep(model, "Body_LOD1") : null;
            if (lod == null) { Core.Log.Error("[Viz] the Yesla has no Body_LOD1 - no visualisation."); return null; }
            var c = new VizCar();
            var parts = Lists();
            Matrix4x4 toCar = car.transform.worldToLocalMatrix;
            foreach (MeshRenderer r in lod.GetComponentsInChildren<MeshRenderer>(true)) c.Add(parts, r, toCar);
            foreach (Wheel w in car.GetComponentsInChildren<Wheel>(true))
            {
                Transform far = w != null && w.wheelModel != null ? VizScene.FindDeep(w.wheelModel, "LOD1") : null;
                if (far == null) continue;
                // Straight ahead, whichever way the own wheels point at this moment.
                Matrix4x4 at = Matrix4x4.TRS(car.transform.InverseTransformPoint(far.position), Quaternion.identity, far.lossyScale);
                foreach (MeshRenderer r in far.GetComponentsInChildren<MeshRenderer>(true)) c.Add(parts, r, at * far.worldToLocalMatrix);
            }
            c.Body = Merge("Far", parts, true, out c.Bounds);
            if (c.Body != null) Core.Log.Msg("[Viz] other cars: " + c.Body.vertexCount + " vertices, size " + c.Bounds.size.ToString("F2") + ".");
            return c.Body != null ? c : null;
        }

        /// <summary>A number for the parts the car wears now and how far its lids are open.</summary>
        internal static int LookOf(LandVehicle car)
        {
            int look = 17;
            foreach (MeshRenderer r in Shown(car))
            {
                MeshFilter f = r.GetComponent<MeshFilter>();
                if (f == null || f.sharedMesh == null) continue;
                look = look * 31 + f.sharedMesh.GetInstanceID();
                Transform pivot = r.transform.parent;
                if (pivot != null && pivot.name.StartsWith(MovingParts.PivotPrefix, StringComparison.Ordinal))
                    look = look * 31 + (int)MathF.Round(Quaternion.Angle(pivot.localRotation, Quaternion.identity) / 10f);
            }
            return look;
        }

        internal void Destroy()
        {
            if (Body != null) UnityEngine.Object.Destroy(Body);
            foreach (var w in Wheels) if (w.Mesh != null) UnityEngine.Object.Destroy(w.Mesh);
            Wheels.Clear();
            Body = null;
        }

        /// <summary>What the world shows of the car close up, without cabin and wheels.</summary>
        private static List<MeshRenderer> Shown(LandVehicle car)
        {
            var found = new List<MeshRenderer>();
            foreach (MeshRenderer r in car.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (r == null || !r.enabled) continue;
                bool ours = false, out_ = false;
                for (Transform t = r.transform; t != null && t.Pointer != car.transform.Pointer && !out_; t = t.parent)
                {
                    string n = t.name;
                    ours |= n == VizScene.ModelName || n.StartsWith(TunePrefix, StringComparison.Ordinal);
                    out_ = n == "Body_LOD1" || n == "Body_LOD2" || n == Cabin.LowName || n == Cabin.HighName || n == "YeslaWheel" || n.StartsWith(TunePrefix + "neon", StringComparison.Ordinal);
                }
                if (ours && !out_) found.Add(r);
            }
            return found;
        }

        private const string TunePrefix = "Chassis_Tune_";

        private static bool Under(Transform t, Transform top, string name)
        {
            for (; t != null && t.Pointer != top.Pointer; t = t.parent) if (t.name == name) return true;
            return false;
        }

        private static List<CombineInstance>[] Lists()
        {
            var lists = new List<CombineInstance>[Kinds];
            for (int i = 0; i < Kinds; i++) lists[i] = new List<CombineInstance>();
            return lists;
        }

        private void Add(List<CombineInstance>[] parts, MeshRenderer r, Matrix4x4 to)
        {
            MeshFilter f = r.GetComponent<MeshFilter>();
            Mesh m = f != null ? f.sharedMesh : null;
            if (m == null) return;
            int kind = KindOf(r);
            if (kind == Skip) return;
            if (!m.isReadable) { Core.Log.Warning("[Viz] the mesh " + m.name + " cannot be read - the car is drawn without it."); return; }
            if (kind == Tail && LampMap == null && r.sharedMaterial != null && r.sharedMaterial.HasProperty("_BaseMap")) LampMap = r.sharedMaterial.GetTexture("_BaseMap");
            for (int s = 0; s < m.subMeshCount; s++)
                parts[kind].Add(new CombineInstance { mesh = m, subMeshIndex = s, transform = to * r.transform.localToWorldMatrix });
        }

        private static int KindOf(MeshRenderer r)
        {
            // The object is named after the material of the model file and keeps that name when the car is repainted.
            string n = r.gameObject.name;
            if (GlbModel.InGroup(n, "Paint")) return Paint;
            if (GlbModel.InGroup(n, "Light_Brake")) return Tail;
            if (GlbModel.InGroup(n, "Light_IndicatorL")) return Left;
            if (GlbModel.InGroup(n, "Light_IndicatorR")) return Right;
            if (GlbModel.InGroup(n, "Light_Head") || GlbModel.InGroup(n, "Light_Reverse")) return Head;
            foreach (string b in Black) if (GlbModel.InGroup(n, b)) return Dark;
            foreach (string b in Bright) if (GlbModel.InGroup(n, b)) return Metal;
            // The smoked lens would hide the lamps under it.
            if (GlbModel.InGroup(n, "Light_Cover")) return Skip;
            for (Transform t = r.transform; t != null; t = t.parent)
            {
                if (!t.name.StartsWith(TunePrefix, StringComparison.Ordinal)) continue;
                Material m = r.sharedMaterial;
                Color c = m != null && m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.black;
                return c.maxColorComponent < 0.15f ? Dark : Metal;
            }
            return Skip;
        }

        private static Mesh Merge(string name, List<CombineInstance>[] parts, bool body, out Bounds bounds)
        {
            bounds = default;
            if (parts[Dark].Count == 0 || (body && parts[Paint].Count == 0)) { Core.Log.Error("[Viz] the car's " + name + " mesh has " + parts[Paint].Count + " painted and " + parts[Dark].Count + " dark part(s) - it cannot be drawn."); return null; }
            var each = new Il2CppStructArray<CombineInstance>(Kinds);
            var one = new Mesh[Kinds];
            int shaded = 0;
            for (int k = 0; k < Kinds; k++)
            {
                one[k] = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                if (parts[k].Count > 0)
                {
                    var from = new Il2CppStructArray<CombineInstance>(parts[k].Count);
                    for (int i = 0; i < parts[k].Count; i++) from[i] = parts[k][i];
                    one[k].CombineMeshes(from, true, true);
                }
                if (k < FirstLamp) shaded += one[k].vertexCount;
                each[k] = new CombineInstance { mesh = one[k], subMeshIndex = 0, transform = Matrix4x4.identity };
            }
            var mesh = new Mesh { name = "YeslaViz_" + name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, hideFlags = HideFlags.DontSave };
            mesh.CombineMeshes(each, false, true);
            int glassFrom = one[Paint].vertexCount, glassTo = glassFrom + one[Dark].vertexCount;
            foreach (Mesh m in one) UnityEngine.Object.Destroy(m);
            mesh.RecalculateBounds();
            bounds = mesh.bounds;
            Light(mesh, bounds, shaded, glassFrom, glassTo);
            return mesh;
        }

        /// <summary>
        /// Writes each corner's shading into the UVs; see <see cref="VizPaint.Lit"/>. Glass and black trim are shaded by
        /// height alone: they lie so close together that the picture would show patches of both.
        /// </summary>
        private static void Light(Mesh mesh, Bounds bounds, int shaded, int glassFrom, int glassTo)
        {
            Il2CppStructArray<Vector3> v = mesh.vertices, n = mesh.normals;
            Il2CppStructArray<Vector2> had = mesh.uv;
            int count = v.Length;
            var uv = new Il2CppStructArray<Vector2>(count);
            float low = bounds.min.y, high = MathF.Max(0.1f, bounds.size.y);
            bool lit = n.Length == count, kept = had.Length == count;
            if (!lit) Core.Log.Warning("[Viz] " + mesh.name + " has " + n.Length + " normals for " + count + " vertices - it is drawn without shading.");
            for (int i = 0; i < count; i++)
            {
                if (i >= shaded) { uv[i] = kept ? had[i] : new Vector2(0.5f, 0.5f); continue; }
                float height = (v[i].y - low) / high;
                Vector3 up = lit ? n[i] : Vector3.up;
                P2 k = i >= glassFrom && i < glassTo ? VizPaint.Lit(P3.UnitY, height) : VizPaint.Lit(new P3(up.x, up.y, up.z), height);
                uv[i] = new Vector2(k.X, k.Y);
            }
            mesh.uv = uv;
        }
    }
}
