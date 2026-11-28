// Accumulates boxes / cylinders / ellipsoids per material and commits them as one combined mesh per material
// (static, saved as assets), so a whole room of walls, trims and furniture costs a handful of draw calls.
// UVs are planar world-space metres per face, so tiling textures line up across wall segments and floors.
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Evac.EditorTools
{
    public class EvacMeshBuilder
    {
        class Part { public readonly List<Vector3> v = new List<Vector3>(); public readonly List<Vector3> n = new List<Vector3>(); public readonly List<Vector4> t = new List<Vector4>(); public readonly List<Vector2> uv = new List<Vector2>(); public readonly List<int> tri = new List<int>(); }
        readonly Dictionary<Material, Part> parts = new Dictionary<Material, Part>();
        public const string MeshDir = EvacAssetFactory.Root + "/Meshes";

        Part P(Material m) { if (!parts.TryGetValue(m, out var p)) parts[m] = p = new Part(); return p; }

        /// <summary>Axis-aligned (optionally yaw-rotated about its centre) box. center = box centre.</summary>
        public void Box(Material m, Vector3 center, Vector3 size, float yaw = 0, bool skipBottom = false, bool skipTop = false)
        {
            var p = P(m); var q = Quaternion.Euler(0, yaw, 0); var h = size * 0.5f;
            void Face(Vector3 nrm, Vector3 u, Vector3 v, float su, float sv)
            {
                Vector3 wn = q * nrm, wu = q * u, wv = q * v;
                Vector3 c = center + wn * Vector3.Dot(h, Abs(nrm));
                int b = p.v.Count;
                Vector3[] corners = { c - wu * su - wv * sv, c + wu * su - wv * sv, c + wu * su + wv * sv, c - wu * su + wv * sv };
                // planar world-space UVs (metres): project on the face's tangent axes
                Vector3 tu = PlanarU(wn), tv = Vector3.Cross(wn, tu);
                foreach (var k in corners) { p.v.Add(k); p.n.Add(wn); p.t.Add(new Vector4(tu.x, tu.y, tu.z, -1)); p.uv.Add(new Vector2(Vector3.Dot(k, tu), Vector3.Dot(k, tv))); }
                p.tri.Add(b); p.tri.Add(b + 2); p.tri.Add(b + 1); p.tri.Add(b); p.tri.Add(b + 3); p.tri.Add(b + 2);
            }
            Face(Vector3.right, Vector3.forward, Vector3.up, h.z, h.y);
            Face(Vector3.left, Vector3.back, Vector3.up, h.z, h.y);
            if (!skipTop) Face(Vector3.up, Vector3.right, Vector3.forward, h.x, h.z);
            if (!skipBottom) Face(Vector3.down, Vector3.right, Vector3.back, h.x, h.z);
            Face(Vector3.forward, Vector3.left, Vector3.up, h.x, h.y);
            Face(Vector3.back, Vector3.right, Vector3.up, h.x, h.y);
        }

        static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));
        static Vector3 PlanarU(Vector3 n)
        {
            if (Mathf.Abs(n.y) > 0.7f) return Vector3.right;            // floors / ceilings: u = world x, v = world z
            return Vector3.Cross(Vector3.up, n).normalized;               // walls: u along the wall, v = height
        }

        /// <summary>Box from min / max corners (axis aligned).</summary>
        public void BoxMinMax(Material m, Vector3 min, Vector3 max) => Box(m, (min + max) * 0.5f, max - min);

        /// <summary>Vertical cylinder; base centre at `bottom`.</summary>
        public void Cylinder(Material m, Vector3 bottom, float radius, float height, int segs = 12, bool caps = true, float topRadius = -1)
        {
            var p = P(m); if (topRadius < 0) topRadius = radius;
            int b = p.v.Count; float circ = 2 * Mathf.PI * radius;
            for (int i = 0; i <= segs; i++)
            {
                float a = 2 * Mathf.PI * i / segs; var d = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
                var nrm = new Vector3(d.x, (radius - topRadius) / Mathf.Max(0.001f, height), d.z).normalized;
                var tg = new Vector4(-d.z, 0, d.x, -1);
                p.v.Add(bottom + d * radius); p.n.Add(nrm); p.t.Add(tg); p.uv.Add(new Vector2(circ * i / segs, bottom.y));
                p.v.Add(bottom + d * topRadius + Vector3.up * height); p.n.Add(nrm); p.t.Add(tg); p.uv.Add(new Vector2(circ * i / segs, bottom.y + height));
            }
            for (int i = 0; i < segs; i++) { int k = b + i * 2; p.tri.Add(k); p.tri.Add(k + 1); p.tri.Add(k + 2); p.tri.Add(k + 2); p.tri.Add(k + 1); p.tri.Add(k + 3); }
            if (!caps) return;
            foreach (bool top in new[] { false, true })
            {
                int c = p.v.Count; var y = top ? Vector3.up * height : Vector3.zero; float r = top ? topRadius : radius; var nrm = top ? Vector3.up : Vector3.down;
                p.v.Add(bottom + y); p.n.Add(nrm); p.t.Add(new Vector4(1, 0, 0, -1)); p.uv.Add(new Vector2(bottom.x, bottom.z));
                for (int i = 0; i <= segs; i++) { float a = 2 * Mathf.PI * i / segs; var pt = bottom + y + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * r; p.v.Add(pt); p.n.Add(nrm); p.t.Add(new Vector4(1, 0, 0, -1)); p.uv.Add(new Vector2(pt.x, pt.z)); }
                for (int i = 0; i < segs; i++) { if (top) { p.tri.Add(c); p.tri.Add(c + i + 2); p.tri.Add(c + i + 1); } else { p.tri.Add(c); p.tri.Add(c + i + 1); p.tri.Add(c + i + 2); } }
            }
        }

        public void Ellipsoid(Material m, Vector3 center, Vector3 radii, int segs = 10, int rings = 6)
        {
            var p = P(m); int start = p.v.Count;
            for (int i = 0; i <= rings; i++)
            {
                float th = Mathf.PI * i / rings, sy = Mathf.Cos(th), sr = Mathf.Sin(th);
                for (int j = 0; j <= segs; j++)
                {
                    float ph = 2 * Mathf.PI * j / segs; var d = new Vector3(Mathf.Cos(ph) * sr, sy, Mathf.Sin(ph) * sr);
                    p.v.Add(center + Vector3.Scale(d, radii)); p.n.Add(new Vector3(d.x / radii.x, d.y / radii.y, d.z / radii.z).normalized);
                    p.t.Add(new Vector4(-Mathf.Sin(ph), 0, Mathf.Cos(ph), -1)); p.uv.Add(new Vector2(j / (float)segs * 2, i / (float)rings));
                }
            }
            for (int i = 0; i < rings; i++)
                for (int j = 0; j < segs; j++)
                {
                    int a = start + i * (segs + 1) + j, b = a + segs + 1;
                    p.tri.Add(a); p.tri.Add(a + 1); p.tri.Add(b); p.tri.Add(a + 1); p.tri.Add(b + 1); p.tri.Add(b);
                }
        }

        /// <summary>Thin horizontal quad (e.g. floor markings) at height y.</summary>
        public void FloorQuad(Material m, Vector3 center, Vector2 size, float yaw = 0) => Box(m, center, new Vector3(size.x, 0.004f, size.y), yaw, true);

        public bool Empty => parts.Count == 0;

        // asset names used in the current scene build; a repeated name gets a numeric suffix (deterministic per build)
        static readonly Dictionary<string, int> used = new Dictionary<string, int>();
        public static void BeginSession() => used.Clear();
        static string Unique(string n) { used.TryGetValue(n, out int k); used[n] = k + 1; return k == 0 ? n : n + "_" + (k + 1); }

        /// <summary>Creates one child GameObject per material under `parent`, meshes saved to Generated/Meshes/{name}_{material}.asset.</summary>
        public GameObject Commit(Transform parent, string name, bool shadows = true, int layer = 0, bool isStatic = true, bool receiveShadows = true)
        {
            Directory.CreateDirectory(MeshDir);
            var root = new GameObject(name); root.transform.SetParent(parent, false); root.layer = layer;
            string baseName = Unique(name);
            // geometry was accumulated in world space: express it in the new object's local space
            var w2l = root.transform.worldToLocalMatrix;
            foreach (var kv in parts)
            {
                var part = kv.Value; if (part.v.Count == 0) continue;
                for (int i = 0; i < part.v.Count; i++)
                {
                    part.v[i] = w2l.MultiplyPoint3x4(part.v[i]); part.n[i] = w2l.MultiplyVector(part.n[i]).normalized;
                    var tg = w2l.MultiplyVector(new Vector3(part.t[i].x, part.t[i].y, part.t[i].z)).normalized; part.t[i] = new Vector4(tg.x, tg.y, tg.z, part.t[i].w);
                }
                var mesh = new Mesh { name = $"{baseName}_{kv.Key.name}", indexFormat = part.v.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(part.v); mesh.SetNormals(part.n); mesh.SetTangents(part.t); mesh.SetUVs(0, part.uv); mesh.SetTriangles(part.tri, 0);
                mesh.RecalculateBounds();
                string path = $"{MeshDir}/{Sanitize(mesh.name)}.asset";
                var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                if (existing) { existing.Clear(); EditorUtility.CopySerialized(mesh, existing); Object.DestroyImmediate(mesh); mesh = existing; }
                else AssetDatabase.CreateAsset(mesh, path);
                var go = new GameObject(kv.Key.name); go.transform.SetParent(root.transform, false); go.layer = layer;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = kv.Key;
                r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off; r.receiveShadows = receiveShadows;
                if (isStatic) GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.BatchingStatic | StaticEditorFlags.OccluderStatic | StaticEditorFlags.OccludeeStatic | StaticEditorFlags.ReflectionProbeStatic | (layer == 0 ? StaticEditorFlags.ContributeGI : 0));
            }
            parts.Clear();
            return root;
        }

        static string Sanitize(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s.Replace(' ', '_'); }
    }
}
