// Builds the low-poly human meshes used by the instanced crowd (three LODs).
// Vertex colour R = material region (0 skin, .25 shirt, .5 trousers, .75 shoes, 1 hair);
// TEXCOORD1 = (bone, swing pivot height, knee height). Bones: 0 body, 1/2 left/right leg, 3/4 left/right arm.
// Height about 1.75 m, facing +z, feet at y = 0. Read by Evac/Crowd (EvacCrowdCommon.hlsl).
using System.Collections.Generic;
using UnityEngine;

namespace Evac
{
    public static class HumanMeshFactory
    {
        const float Skin = 0f, Shirt = 0.25f, Pants = 0.5f, Shoes = 0.75f, Hair = 1f;
        const float Hip = 0.93f, Knee = 0.5f, Shoulder = 1.42f;

        class Builder
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<Vector3> n = new List<Vector3>();
            public readonly List<Color> c = new List<Color>();
            public readonly List<Vector4> u = new List<Vector4>();
            public readonly List<int> t = new List<int>();
            public int segs = 8, rings = 5;

            void Push(Vector3 p, Vector3 nn, float region, Vector4 bone) { v.Add(p); n.Add(nn.normalized); c.Add(new Color(region, 0, 0, 1)); u.Add(bone); }

            public void Ellipsoid(Vector3 ctr, Vector3 r, float region, Vector4 bone)
            {
                int start = v.Count;
                for (int i = 0; i <= rings; i++)
                {
                    float th = Mathf.PI * i / rings, sy = Mathf.Cos(th), sr = Mathf.Sin(th);
                    for (int j = 0; j <= segs; j++)
                    {
                        float ph = 2 * Mathf.PI * j / segs;
                        var d = new Vector3(Mathf.Cos(ph) * sr, sy, Mathf.Sin(ph) * sr);
                        Push(ctr + Vector3.Scale(d, r), new Vector3(d.x / r.x, d.y / r.y, d.z / r.z), region, bone);
                    }
                }
                for (int i = 0; i < rings; i++)
                    for (int j = 0; j < segs; j++)
                    {
                        int a = start + i * (segs + 1) + j, b = a + segs + 1;
                        t.Add(a); t.Add(a + 1); t.Add(b);
                        t.Add(a + 1); t.Add(b + 1); t.Add(b);
                    }
            }

            /// <summary>Tapered tube from a to b (no caps: joints are covered by spheres).</summary>
            public void Tube(Vector3 a, Vector3 b, float ra, float rb, float region, Vector4 bone, float squashZ = 1f)
            {
                int start = v.Count;
                Vector3 axis = (b - a).normalized;
                Vector3 side = Vector3.Cross(axis, Vector3.forward); if (side.sqrMagnitude < 1e-4f) side = Vector3.Cross(axis, Vector3.right);
                side.Normalize(); Vector3 fwd = Vector3.Cross(side, axis);
                for (int k = 0; k <= 1; k++)
                {
                    Vector3 o = k == 0 ? a : b; float r = k == 0 ? ra : rb;
                    for (int j = 0; j <= segs; j++)
                    {
                        float ph = 2 * Mathf.PI * j / segs;
                        Vector3 d = side * Mathf.Cos(ph) + fwd * Mathf.Sin(ph) * squashZ;
                        Push(o + d * r, d, region, bone);
                    }
                }
                for (int j = 0; j < segs; j++)
                {
                    int p0 = start + j, p1 = p0 + 1, q0 = p0 + segs + 1, q1 = q0 + 1;
                    t.Add(p0); t.Add(q0); t.Add(p1);
                    t.Add(p1); t.Add(q0); t.Add(q1);
                }
            }

            public Mesh Build(string name)
            {
                var m = new Mesh { name = name };
                m.SetVertices(v); m.SetNormals(n); m.SetColors(c); m.SetUVs(1, u); m.SetTriangles(t, 0);
                m.RecalculateBounds();
                return m;
            }
        }

        static Vector4 B(int bone, float pivot = 0, float knee = -1) => new Vector4(bone, pivot, knee, 0);

        /// <summary>lod 0 = detailed (~1k tris), 1 = medium (~300), 2 = far silhouette (~80).</summary>
        public static Mesh Create(int lod)
        {
            var b = new Builder();
            if (lod == 2)
            {
                b.segs = 6; b.rings = 3;
                b.Ellipsoid(new Vector3(0, 0.45f, 0), new Vector3(0.17f, 0.47f, 0.12f), Pants, B(0));
                b.Ellipsoid(new Vector3(0, 1.22f, 0), new Vector3(0.22f, 0.32f, 0.13f), Shirt, B(0));
                b.Ellipsoid(new Vector3(0, 1.64f, 0.01f), new Vector3(0.09f, 0.11f, 0.1f), Skin, B(0));
                return b.Build("Human_LOD2");
            }
            bool hi = lod == 0;
            b.segs = hi ? 8 : 5; b.rings = hi ? 5 : 3;
            for (int s = -1; s <= 1; s += 2)
            {
                int leg = s < 0 ? 1 : 2, arm = s < 0 ? 3 : 4;
                float x = 0.1f * s;
                var lb = B(leg, Hip, Knee);
                b.Ellipsoid(new Vector3(x, 0.045f, 0.045f), new Vector3(0.052f, 0.045f, 0.125f), Shoes, lb);
                b.Tube(new Vector3(x, 0.07f, 0), new Vector3(x, Knee, 0), 0.048f, 0.062f, Pants, lb);
                if (hi) b.Ellipsoid(new Vector3(x, Knee, 0), new Vector3(0.063f, 0.063f, 0.063f), Pants, lb);
                b.Tube(new Vector3(x, Knee, 0), new Vector3(x * 0.95f, Hip, 0), 0.062f, 0.085f, Pants, lb);

                var ab = B(arm, Shoulder);
                float ax = 0.215f * s;
                b.Ellipsoid(new Vector3(ax, Shoulder, 0), new Vector3(0.062f, 0.062f, 0.062f), Shirt, ab);
                b.Tube(new Vector3(ax, Shoulder, 0), new Vector3(ax + 0.02f * s, 1.15f, 0), 0.052f, 0.045f, Shirt, ab);
                if (hi) b.Ellipsoid(new Vector3(ax + 0.02f * s, 1.15f, 0), new Vector3(0.044f, 0.044f, 0.044f), Shirt, ab);
                b.Tube(new Vector3(ax + 0.02f * s, 1.15f, 0), new Vector3(ax + 0.03f * s, 0.88f, 0.01f), 0.04f, 0.033f, Skin, ab);
                if (hi) b.Ellipsoid(new Vector3(ax + 0.03f * s, 0.83f, 0.01f), new Vector3(0.028f, 0.05f, 0.04f), Skin, ab);
            }
            var body = B(0);
            b.Ellipsoid(new Vector3(0, 0.96f, 0), new Vector3(0.17f, 0.11f, 0.115f), Pants, body);
            b.Ellipsoid(new Vector3(0, 1.16f, 0), new Vector3(0.175f, 0.22f, 0.115f), Shirt, body);
            b.Ellipsoid(new Vector3(0, 1.33f, 0.005f), new Vector3(0.205f, 0.15f, 0.125f), Shirt, body);
            if (hi) b.Tube(new Vector3(0, 1.44f, 0), new Vector3(0, 1.56f, 0.005f), 0.048f, 0.044f, Skin, body);
            b.Ellipsoid(new Vector3(0, 1.645f, 0.012f), new Vector3(0.083f, 0.108f, 0.098f), Skin, body);
            b.Ellipsoid(new Vector3(0, 1.685f, -0.012f), new Vector3(0.088f, 0.082f, 0.099f), Hair, body);
            return b.Build(hi ? "Human_LOD0" : "Human_LOD1");
        }
    }
}
