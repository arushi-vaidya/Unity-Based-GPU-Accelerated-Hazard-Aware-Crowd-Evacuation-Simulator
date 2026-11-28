// Generates the project's textures and materials procedurally (no imported art needed) and saves them as
// assets under Assets/Evac/Generated. Textures are 512 px with matching normal maps (from height) and are
// tiled in metres by the building's world-space UVs. Re-running overwrites them in place (GUIDs kept).
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Evac.EditorTools
{
    public static class EvacAssetFactory
    {
        public const string Root = "Assets/Evac/Generated";
        const string Tex = Root + "/Textures", Mat = Root + "/Materials", Prof = Root + "/Profiles";

        // ------------------------------------------------------------------ noise
        static float Hash(int x, int y, int s) { unchecked { uint h = (uint)(x * 374761393 + y * 668265263 + s * 982451653); h = (h ^ (h >> 13)) * 1274126177u; return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0xFFFFFF; } }
        static float Value(float x, float y, int s, int period)
        {
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y); float fx = x - x0, fy = y - y0;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            int P(int v) => ((v % period) + period) % period;
            float a = Hash(P(x0), P(y0), s), b = Hash(P(x0 + 1), P(y0), s), c = Hash(P(x0), P(y0 + 1), s), d = Hash(P(x0 + 1), P(y0 + 1), s);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }
        /// <summary>Tileable fBm in [0,1]; u, v in [0,1).</summary>
        static float Fbm(float u, float v, float freq, int oct, int seed)
        {
            float s = 0, amp = 0.5f, norm = 0; int f = Mathf.Max(1, Mathf.RoundToInt(freq));
            for (int o = 0; o < oct; o++) { s += amp * Value(u * f, v * f, seed + o * 31, f); norm += amp; amp *= 0.5f; f *= 2; }
            return s / norm;
        }

        delegate void Pixel(float u, float v, out Color albedo, out float height);

        static (Texture2D albedo, Texture2D normal) Make(string name, int size, Pixel fn, float bumpStrength = 2f, bool normalMap = true)
        {
            Directory.CreateDirectory(Tex);
            var col = new Color[size * size]; var hgt = new float[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) { fn((x + 0.5f) / size, (y + 0.5f) / size, out var c, out var h); col[y * size + x] = c; hgt[y * size + x] = h; }
            string ap = $"{Tex}/{name}_Albedo.png";
            Save(ap, size, col, false);
            Texture2D nrm = null;
            if (normalMap)
            {
                var n = new Color[size * size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        float hl = hgt[y * size + (x + size - 1) % size], hr = hgt[y * size + (x + 1) % size];
                        float hd = hgt[((y + size - 1) % size) * size + x], hu = hgt[((y + 1) % size) * size + x];
                        var v = new Vector3((hl - hr) * bumpStrength, (hd - hu) * bumpStrength, 1).normalized;
                        n[y * size + x] = new Color(v.x * 0.5f + 0.5f, v.y * 0.5f + 0.5f, v.z * 0.5f + 0.5f, 1);
                    }
                string np = $"{Tex}/{name}_Normal.png";
                Save(np, size, n, true);
                nrm = AssetDatabase.LoadAssetAtPath<Texture2D>(np);
            }
            return (AssetDatabase.LoadAssetAtPath<Texture2D>(ap), nrm);
        }

        static void Save(string path, int size, Color[] px, bool normal, bool alpha = false, bool linear = false, TextureWrapMode wrap = TextureWrapMode.Repeat)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, linear || normal);
            t.SetPixels(px); t.Apply();
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.textureType = normal ? TextureImporterType.NormalMap : TextureImporterType.Default;
            imp.sRGBTexture = !(normal || linear);
            imp.alphaSource = alpha ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            imp.alphaIsTransparency = alpha;
            imp.wrapMode = wrap; imp.mipmapEnabled = true; imp.anisoLevel = normal ? 4 : 8;
            imp.maxTextureSize = 512; imp.textureCompression = TextureImporterCompression.Compressed;
            imp.SaveAndReimport();
        }

        // ------------------------------------------------------------------ materials
        public class Set
        {
            public Material terrazzo, stone, carpetBlue, carpetGrey, wood, woodDark, vinyl, concrete, paintWhite, paintAccentTeal, paintAccentSlate, paintWarm,
                ceiling, baseboard, metal, metalDark, glass, deskTop, fabricDark, fabricBlue, fabricRed, plastic, screen, screenOn, plant, pot, emissivePanel,
                exitSign, exitSignClosed, beaconLens, redPaint, doorWood, doorSteelGreen, grass, asphalt, paving, roof, rubber, whiteboard, books, serverLed, crowd,
                hazardOverlay, smokeLayer, heatmap, floorArrow, flame, smoke, ember, markerGreen, markerRed, signPlaque, kitchen, counter, tree, trunk;
            public Texture2D noise, roundedSprite, legend, puff, flameTex, dot;
        }

        static Material Lit(string name, Color c, float smooth, float metal = 0, Texture2D albedo = null, Texture2D normal = null, float tiling = 1, float bump = 1, Color? emission = null)
        {
            Directory.CreateDirectory(Mat);
            string p = $"{Mat}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            var sh = Shader.Find("Universal Render Pipeline/Lit");
            if (!m) { m = new Material(sh); AssetDatabase.CreateAsset(m, p); }
            m.shader = sh;
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth); m.SetFloat("_Metallic", metal);
            m.SetTexture("_BaseMap", albedo); m.SetTextureScale("_BaseMap", Vector2.one * tiling);
            if (normal) { m.SetTexture("_BumpMap", normal); m.SetFloat("_BumpScale", bump); m.EnableKeyword("_NORMALMAP"); m.SetTextureScale("_BumpMap", Vector2.one * tiling); }
            else { m.SetTexture("_BumpMap", null); m.DisableKeyword("_NORMALMAP"); }
            if (emission.HasValue) { m.SetColor("_EmissionColor", emission.Value); m.EnableKeyword("_EMISSION"); m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive; }
            else { m.SetColor("_EmissionColor", Color.black); m.DisableKeyword("_EMISSION"); }
            m.enableInstancing = true;
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material Transparent(Material m, float alpha)
        {
            var c = m.GetColor("_BaseColor"); c.a = alpha; m.SetColor("_BaseColor", c);
            m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0);
            m.SetOverrideTag("RenderType", "Transparent");
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One); m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); m.renderQueue = (int)RenderQueue.Transparent;
            m.SetShaderPassEnabled("DepthOnly", false); m.SetShaderPassEnabled("ShadowCaster", false);
            return m;
        }

        static Material Custom(string name, string shader)
        {
            string p = $"{Mat}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(p);
            var sh = Shader.Find(shader);
            if (!m) { m = new Material(sh); AssetDatabase.CreateAsset(m, p); }
            m.shader = sh; EditorUtility.SetDirty(m); return m;
        }

        public static Set CreateAll()
        {
            Directory.CreateDirectory(Tex); Directory.CreateDirectory(Mat); Directory.CreateDirectory(Prof);
            var s = new Set();
            const int N = 512;

            // ---- floors (texture covers T metres; material tiling = 1/T)
            var terrazzo = Make("Terrazzo", N, (float u, float v, out Color c, out float h) =>
            {
                // 2 x 2 tiles of 0.6 m, warm grey with aggregate chips
                float gu = (u * 2) % 1, gv = (v * 2) % 1; float grout = Mathf.Min(Mathf.Min(gu, 1 - gu), Mathf.Min(gv, 1 - gv));
                float chip = Fbm(u, v, 64, 2, 3); float big = Fbm(u, v, 24, 2, 9);
                c = Color.Lerp(new Color(0.74f, 0.72f, 0.69f), new Color(0.82f, 0.8f, 0.77f), Fbm(u, v, 6, 3, 1));
                if (chip > 0.68f) c = Color.Lerp(c, new Color(0.35f, 0.36f, 0.38f), 0.7f);
                if (big > 0.72f) c = Color.Lerp(c, new Color(0.93f, 0.9f, 0.85f), 0.6f);
                h = 0.5f;
                if (grout < 0.006f) { c *= 0.55f; h = 0; }
            }, 3f);
            s.terrazzo = Lit("Floor_Terrazzo", Color.white, 0.62f, 0, terrazzo.albedo, terrazzo.normal, 1 / 1.2f, 0.5f);

            var stone = Make("Stone", N, (float u, float v, out Color c, out float h) =>
            {
                float gu = u % 1, gv = (v * 2) % 1; float grout = Mathf.Min(Mathf.Min(gu, 1 - gu), Mathf.Min(gv, 1 - gv));
                float vein = Mathf.Abs(Fbm(u, v, 4, 5, 21) - 0.5f);
                c = Color.Lerp(new Color(0.88f, 0.87f, 0.85f), new Color(0.7f, 0.69f, 0.67f), Mathf.Clamp01(0.035f / (vein + 0.02f) - 0.35f));
                c = Color.Lerp(c, new Color(0.9f, 0.89f, 0.87f), Fbm(u, v, 16, 2, 5) * 0.3f);
                h = 0.5f; if (grout < 0.004f) { c *= 0.6f; h = 0; }
            }, 2f);
            s.stone = Lit("Floor_Stone", Color.white, 0.78f, 0, stone.albedo, stone.normal, 1 / 2.4f, 0.4f);

            System.Func<Color, Color, int, Pixel> carpet = (Color a, Color b, int seed) => (float u, float v, out Color c, out float h) =>
            {
                int tx = Mathf.FloorToInt(u * 4), ty = Mathf.FloorToInt(v * 4);
                float tile = Hash(tx, ty, seed); bool rot = ((tx + ty) & 1) == 0;
                float fib = Fbm(rot ? u : v, rot ? v : u, 96, 2, seed + 1);
                float stripe = Mathf.Sin(((rot ? u : v) * 4 * 18) * Mathf.PI * 2) * 0.5f + 0.5f;
                c = Color.Lerp(a, b, fib * 0.6f + tile * 0.25f) * (0.92f + stripe * 0.08f);
                float gu = (u * 4) % 1, gv = (v * 4) % 1; float seam = Mathf.Min(Mathf.Min(gu, 1 - gu), Mathf.Min(gv, 1 - gv));
                h = fib * 0.6f + stripe * 0.2f; if (seam < 0.004f) { c *= 0.85f; h *= 0.5f; }
            };
            var cb = Make("CarpetBlue", N, carpet(new Color(0.16f, 0.21f, 0.3f), new Color(0.3f, 0.36f, 0.46f), 40), 4f);
            s.carpetBlue = Lit("Floor_CarpetBlue", Color.white, 0.12f, 0, cb.albedo, cb.normal, 0.5f, 0.8f);
            var cg = Make("CarpetGrey", N, carpet(new Color(0.27f, 0.27f, 0.28f), new Color(0.42f, 0.41f, 0.4f), 50), 4f);
            s.carpetGrey = Lit("Floor_CarpetGrey", Color.white, 0.12f, 0, cg.albedo, cg.normal, 0.5f, 0.8f);

            System.Func<Color, Color, int, Pixel> woodFn = (Color a, Color b, int seed) => (float u, float v, out Color c, out float h) =>
            {
                int plank = Mathf.FloorToInt(u * 8); float off = Hash(plank, 0, seed);
                float pv = (v + off) % 1; int seg = Mathf.FloorToInt(pv * 2);
                float grain = Mathf.Sin((u * 8 % 1) * 30 + Fbm(u, pv, 8, 3, seed + plank) * 18) * 0.5f + 0.5f;
                float tone = Hash(plank, seg, seed + 7);
                c = Color.Lerp(a, b, grain * 0.45f + tone * 0.4f);
                float edge = Mathf.Min((u * 8) % 1, 1 - (u * 8) % 1); float end = Mathf.Min((pv * 2) % 1, 1 - (pv * 2) % 1);
                h = 0.5f + grain * 0.1f; if (edge < 0.02f || end < 0.004f) { c *= 0.6f; h = 0.2f; }
            };
            var wood = Make("Wood", N, woodFn(new Color(0.42f, 0.27f, 0.16f), new Color(0.62f, 0.44f, 0.28f), 60), 2f);
            s.wood = Lit("Floor_Wood", Color.white, 0.55f, 0, wood.albedo, wood.normal, 1 / 1.6f, 0.4f);
            var deskW = Make("DeskWood", N, woodFn(new Color(0.66f, 0.52f, 0.36f), new Color(0.8f, 0.67f, 0.5f), 70), 1f);
            s.deskTop = Lit("Desk_Oak", Color.white, 0.5f, 0, deskW.albedo, deskW.normal, 0.8f, 0.2f);
            s.woodDark = Lit("Wood_Walnut", new Color(0.55f, 0.42f, 0.34f), 0.55f, 0, wood.albedo, wood.normal, 1f, 0.3f);
            s.doorWood = Lit("Door_Wood", new Color(0.85f, 0.75f, 0.62f), 0.45f, 0, deskW.albedo, deskW.normal, 1f, 0.2f);

            var vinyl = Make("Vinyl", N, (float u, float v, out Color c, out float h) =>
            {
                bool chk = ((Mathf.FloorToInt(u * 4) + Mathf.FloorToInt(v * 4)) & 1) == 0;
                c = chk ? new Color(0.88f, 0.87f, 0.84f) : new Color(0.66f, 0.7f, 0.72f);
                c = Color.Lerp(c, c * 0.85f, Fbm(u, v, 48, 2, 81) * 0.6f);
                h = 0.5f;
            }, 1f);
            s.vinyl = Lit("Floor_Vinyl", Color.white, 0.6f, 0, vinyl.albedo, vinyl.normal, 0.5f, 0.2f);

            var conc = Make("Concrete", N, (float u, float v, out Color c, out float h) =>
            {
                float n = Fbm(u, v, 8, 5, 90), d = Fbm(u, v, 64, 2, 91);
                c = Color.Lerp(new Color(0.5f, 0.5f, 0.49f), new Color(0.66f, 0.65f, 0.63f), n) * (0.94f + d * 0.08f);
                h = n * 0.5f + d * 0.5f;
            }, 2.5f);
            s.concrete = Lit("Concrete", Color.white, 0.28f, 0, conc.albedo, conc.normal, 1 / 3f, 0.6f);
            s.paving = Lit("Exterior_Paving", new Color(0.82f, 0.8f, 0.76f), 0.25f, 0, terrazzo.albedo, terrazzo.normal, 1 / 1.6f, 0.8f);
            s.asphalt = Lit("Exterior_Asphalt", new Color(0.28f, 0.28f, 0.29f), 0.2f, 0, conc.albedo, conc.normal, 1 / 2f, 1f);
            s.roof = Lit("Roof_Membrane", new Color(0.45f, 0.46f, 0.47f), 0.2f, 0, conc.albedo, conc.normal, 1 / 4f, 0.5f);

            var grass = Make("Grass", N, (float u, float v, out Color c, out float h) =>
            {
                float n = Fbm(u, v, 6, 4, 120), b = Fbm(u, v, 96, 2, 121);
                c = Color.Lerp(new Color(0.2f, 0.32f, 0.12f), new Color(0.36f, 0.48f, 0.2f), n * 0.7f + b * 0.3f);
                h = b;
            }, 3f);
            s.grass = Lit("Exterior_Grass", Color.white, 0.12f, 0, grass.albedo, grass.normal, 1 / 4f, 0.3f);

            // ---- walls & ceiling
            var paint = Make("Paint", N, (float u, float v, out Color c, out float h) =>
            {
                float n = Fbm(u, v, 32, 3, 130); c = Color.Lerp(new Color(0.93f, 0.93f, 0.91f), Color.white, n * 0.5f); h = n;
            }, 0.6f);
            s.paintWhite = Lit("Wall_PaintWhite", new Color(0.92f, 0.91f, 0.89f), 0.18f, 0, paint.albedo, paint.normal, 1 / 2f, 0.25f);
            s.paintAccentTeal = Lit("Wall_AccentTeal", new Color(0.2f, 0.42f, 0.44f), 0.18f, 0, paint.albedo, paint.normal, 1 / 2f, 0.25f);
            s.paintAccentSlate = Lit("Wall_AccentSlate", new Color(0.27f, 0.31f, 0.38f), 0.2f, 0, paint.albedo, paint.normal, 1 / 2f, 0.25f);
            s.paintWarm = Lit("Wall_PaintWarm", new Color(0.86f, 0.8f, 0.7f), 0.18f, 0, paint.albedo, paint.normal, 1 / 2f, 0.25f);

            var ceil = Make("CeilingTile", N, (float u, float v, out Color c, out float h) =>
            {
                float gu = (u * 2) % 1, gv = (v * 2) % 1; float grid = Mathf.Min(Mathf.Min(gu, 1 - gu), Mathf.Min(gv, 1 - gv));
                float pores = Fbm(u, v, 128, 1, 140);
                c = new Color(0.9f, 0.9f, 0.89f) * (pores > 0.7f ? 0.88f : 1f); h = pores > 0.7f ? 0.3f : 0.6f;
                if (grid < 0.012f) { c = new Color(0.82f, 0.82f, 0.82f); h = 0.9f; }
            }, 2f);
            s.ceiling = Lit("Ceiling_Tile", Color.white, 0.08f, 0, ceil.albedo, ceil.normal, 1 / 1.2f, 0.6f);

            // ---- metals, fabrics, misc
            var brushed = Make("Brushed", N, (float u, float v, out Color c, out float h) =>
            { float n = Fbm(u * 0.05f, v, 128, 2, 150); c = Color.Lerp(new Color(0.7f, 0.71f, 0.72f), new Color(0.82f, 0.83f, 0.84f), n); h = n; }, 0.8f);
            s.metal = Lit("Metal_Brushed", Color.white, 0.6f, 0.9f, brushed.albedo, brushed.normal, 1, 0.2f);
            s.metalDark = Lit("Metal_Dark", new Color(0.18f, 0.19f, 0.21f), 0.55f, 0.8f, brushed.albedo, brushed.normal, 1, 0.2f);
            s.baseboard = Lit("Trim_Baseboard", new Color(0.22f, 0.23f, 0.25f), 0.35f);
            var fab = Make("Fabric", N, (float u, float v, out Color c, out float h) =>
            {
                float w = (Mathf.Sin(u * 512 * 0.8f) * Mathf.Sin(v * 512 * 0.8f)) * 0.5f + 0.5f; float n = Fbm(u, v, 32, 2, 160);
                c = Color.white * (0.85f + w * 0.1f + n * 0.05f); h = w;
            }, 1.5f);
            s.fabricDark = Lit("Fabric_Charcoal", new Color(0.2f, 0.21f, 0.23f), 0.1f, 0, fab.albedo, fab.normal, 2, 0.5f);
            s.fabricBlue = Lit("Fabric_Blue", new Color(0.2f, 0.33f, 0.52f), 0.1f, 0, fab.albedo, fab.normal, 2, 0.5f);
            s.fabricRed = Lit("Fabric_Terracotta", new Color(0.62f, 0.3f, 0.22f), 0.1f, 0, fab.albedo, fab.normal, 2, 0.5f);
            s.plastic = Lit("Plastic_White", new Color(0.88f, 0.88f, 0.87f), 0.55f);
            s.rubber = Lit("Rubber_Black", new Color(0.05f, 0.05f, 0.055f), 0.3f);
            s.screen = Lit("Screen_Off", new Color(0.03f, 0.035f, 0.04f), 0.92f, 0.1f);
            s.screenOn = Lit("Screen_On", new Color(0.05f, 0.08f, 0.1f), 0.9f, 0, null, null, 1, 1, new Color(0.25f, 0.45f, 0.7f) * 0.9f);
            s.whiteboard = Lit("Whiteboard", new Color(0.97f, 0.97f, 0.97f), 0.85f);
            s.plant = Lit("Plant_Leaves", new Color(0.18f, 0.42f, 0.16f), 0.35f, 0, fab.albedo, fab.normal, 4, 0.4f);
            s.pot = Lit("Plant_Pot", new Color(0.3f, 0.3f, 0.31f), 0.3f, 0, conc.albedo, conc.normal, 2, 0.4f);
            s.tree = Lit("Tree_Foliage", new Color(0.27f, 0.42f, 0.17f), 0.12f, 0, null, null, 1, 0f);
            s.trunk = Lit("Tree_Trunk", new Color(0.33f, 0.25f, 0.18f), 0.2f, 0, null, null, 1, 0f);
            s.redPaint = Lit("Paint_SafetyRed", new Color(0.75f, 0.06f, 0.05f), 0.5f);
            s.doorSteelGreen = Lit("Door_ExitSteel", new Color(0.12f, 0.36f, 0.24f), 0.45f, 0.4f, brushed.albedo, brushed.normal, 1, 0.2f);
            s.kitchen = Lit("Kitchen_Cabinet", new Color(0.86f, 0.86f, 0.84f), 0.55f);
            s.counter = Lit("Kitchen_Counter", new Color(0.2f, 0.2f, 0.21f), 0.7f, 0, stone.albedo, stone.normal, 2, 0.3f);
            s.books = Lit("Books", new Color(0.55f, 0.3f, 0.25f), 0.3f);
            s.signPlaque = Lit("Sign_Plaque", new Color(0.14f, 0.17f, 0.21f), 0.6f, 0.2f);
            s.serverLed = Lit("Server_LED", new Color(0.05f, 0.2f, 0.1f), 0.5f, 0, null, null, 1, 1, new Color(0.1f, 1f, 0.4f) * 2.5f);
            s.emissivePanel = Lit("Light_Panel", new Color(0.95f, 0.95f, 0.92f), 0.3f, 0, null, null, 1, 1, new Color(1f, 0.97f, 0.9f) * 1.25f);
            s.exitSign = Lit("Exit_Sign_Green", new Color(0.03f, 0.45f, 0.18f), 0.5f, 0, null, null, 1, 1, new Color(0.05f, 0.75f, 0.25f) * 1.1f);
            s.exitSignClosed = Lit("Exit_Sign_Red", new Color(0.6f, 0.05f, 0.05f), 0.5f, 0, null, null, 1, 1, new Color(1f, 0.1f, 0.08f) * 2.5f);
            s.beaconLens = Lit("Beacon_Lens", new Color(0.6f, 0.05f, 0.04f), 0.8f, 0, null, null, 1, 1, new Color(1f, 0.08f, 0.05f) * 0.2f);
            s.markerGreen = Lit("Floor_Marker_Green", new Color(0.1f, 0.7f, 0.3f), 0.4f, 0, null, null, 1, 1, new Color(0.1f, 1f, 0.4f) * 1.2f);
            s.markerRed = Lit("Floor_Marker_Red", new Color(0.7f, 0.08f, 0.06f), 0.4f, 0, null, null, 1, 1, new Color(1f, 0.1f, 0.06f) * 1.4f);
            s.glass = Transparent(Lit("Glass", new Color(0.62f, 0.74f, 0.78f), 0.95f, 0.1f), 0.22f);

            // ---- runtime-visualisation materials (custom shaders)
            var noise = MakeNoiseTexture(); s.noise = noise;
            s.crowd = Custom("Crowd_Instanced", "Evac/Crowd");
            s.hazardOverlay = Custom("Hazard_Overlay", "Evac/HazardOverlay"); s.hazardOverlay.SetTexture("_NoiseTex", noise);
            s.smokeLayer = Custom("Smoke_Layer", "Evac/SmokeLayer"); s.smokeLayer.SetTexture("_NoiseTex", noise);
            s.heatmap = Custom("Density_Heatmap", "Evac/Heatmap");
            s.floorArrow = Custom("Route_Arrow", "Evac/FloorArrow");
            s.puff = SpriteTex("Particle_Puff", 128, (u, v) => { float d = Vector2.Distance(new Vector2(u, v), new Vector2(0.5f, 0.5f)) * 2; float n = Fbm(u, v, 6, 3, 200); float a = Mathf.Clamp01((1 - d) * 1.6f) * (0.55f + n * 0.6f); return new Color(1, 1, 1, Mathf.Clamp01(a * a)); });
            s.flameTex = SpriteTex("Particle_Flame", 128, (u, v) => { float x = (u - 0.5f) * 2, y = v; float w = Mathf.Lerp(0.85f, 0.05f, Mathf.Pow(y, 0.8f)); float d = Mathf.Abs(x) / Mathf.Max(0.05f, w); float n = Fbm(u, v * 0.7f, 6, 3, 210); float a = Mathf.Clamp01((1 - d) * 1.5f) * Mathf.Clamp01(y * 6) * Mathf.Clamp01((1 - y) * 1.6f) * (0.6f + 0.6f * n); return new Color(1, 1, 1, Mathf.Clamp01(a)); });
            s.dot = SpriteTex("Particle_Dot", 32, (u, v) => { float d = Vector2.Distance(new Vector2(u, v), new Vector2(0.5f, 0.5f)) * 2; return new Color(1, 1, 1, Mathf.Clamp01(1 - d) * Mathf.Clamp01(1 - d)); });
            s.flame = Particle("Particle_Fire", s.flameTex, true, 2.2f, new Color(1, 1, 1, 1));
            s.smoke = Particle("Particle_Smoke", s.puff, false, 1f, new Color(1, 1, 1, 1));
            s.ember = Particle("Particle_Ember", s.dot, true, 3f, new Color(1, 1, 1, 1));

            s.roundedSprite = RoundedSprite();
            s.legend = LegendTexture();
            AssetDatabase.SaveAssets();
            return s;
        }

        static Material Particle(string name, Texture2D tex, bool additive, float intensity, Color tint)
        {
            var m = Custom(name, "Evac/Particle");
            m.SetTexture("_MainTex", tex); m.SetFloat("_Intensity", intensity); m.SetColor("_Tint", tint);
            m.SetFloat("_SrcBlend", additive ? (float)BlendMode.One : (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", additive ? (float)BlendMode.One : (float)BlendMode.OneMinusSrcAlpha);
            m.renderQueue = additive ? 3100 : 3050;
            return m;
        }

        static Texture2D SpriteTex(string name, int size, System.Func<float, float, Color> fn)
        {
            var px = new Color[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) px[y * size + x] = fn((x + 0.5f) / size, (y + 0.5f) / size);
            string p = $"{Tex}/{name}.png"; Save(p, size, px, false, true, false, TextureWrapMode.Clamp);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
        }

        static Texture2D MakeNoiseTexture()
        {
            int size = 256; var px = new Color[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) { float n = Fbm((x + 0.5f) / size, (y + 0.5f) / size, 4, 5, 300); px[y * size + x] = new Color(n, n, n, 1); }
            string p = $"{Tex}/Noise_Tileable.png"; Save(p, size, px, false, false, true);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
        }

        static Texture2D RoundedSprite()
        {
            int size = 64, r = 14; var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(0, Mathf.Max(r - x - 0.5f, x + 0.5f - (size - r))), dy = Mathf.Max(0, Mathf.Max(r - y - 0.5f, y + 0.5f - (size - r)));
                    float d = Mathf.Sqrt(dx * dx + dy * dy); float a = Mathf.Clamp01(r - d + 0.5f);
                    px[y * size + x] = new Color(1, 1, 1, a);
                }
            string p = $"{Tex}/UI_Rounded.png"; Save(p, size, px, false, true, false, TextureWrapMode.Clamp);
            var imp = (TextureImporter)AssetImporter.GetAtPath(p);
            imp.textureType = TextureImporterType.Sprite; imp.spriteImportMode = SpriteImportMode.Single;
            imp.spriteBorder = new Vector4(r, r, r, r); imp.mipmapEnabled = false; imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
        }

        static Texture2D LegendTexture()
        {
            int w = 256, h = 8; var px = new Color[w * h];
            Color[] k = { new Color(0.1f, 0.28f, 0.95f), new Color(0.05f, 0.78f, 0.62f), new Color(0.35f, 0.88f, 0.22f), new Color(1, 0.88f, 0.12f), new Color(1, 0.48f, 0.06f), new Color(0.92f, 0.08f, 0.1f) };
            for (int x = 0; x < w; x++) { float t = x / (float)(w - 1) * 5; int i = Mathf.Min(4, (int)t); var c = Color.Lerp(k[i], k[i + 1], t - i); for (int y = 0; y < h; y++) px[y * w + x] = c; }
            var t2 = new Texture2D(w, h, TextureFormat.RGBA32, false); t2.SetPixels(px); t2.Apply();
            string p = $"{Tex}/UI_HeatLegend.png"; File.WriteAllBytes(p, t2.EncodeToPNG()); Object.DestroyImmediate(t2);
            AssetDatabase.ImportAsset(p, ImportAssetOptions.ForceSynchronousImport);
            var imp = (TextureImporter)AssetImporter.GetAtPath(p); imp.textureType = TextureImporterType.Sprite; imp.wrapMode = TextureWrapMode.Clamp; imp.mipmapEnabled = false; imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
        }

        public static Sprite RoundedSpriteAsset() => AssetDatabase.LoadAssetAtPath<Sprite>($"{Tex}/UI_Rounded.png");
        public static Sprite LegendSpriteAsset() => AssetDatabase.LoadAssetAtPath<Sprite>($"{Tex}/UI_HeatLegend.png");

        // ------------------------------------------------------------------ post-processing profiles
        public static (VolumeProfile main, VolumeProfile alarm) Profiles()
        {
            Directory.CreateDirectory(Prof);
            VolumeProfile Load(string n)
            {
                string p = $"{Prof}/{n}.asset";
                var v = AssetDatabase.LoadAssetAtPath<VolumeProfile>(p);
                if (!v) { v = ScriptableObject.CreateInstance<VolumeProfile>(); AssetDatabase.CreateAsset(v, p); }
                foreach (var c in new System.Collections.Generic.List<VolumeComponent>(v.components)) { Object.DestroyImmediate(c, true); }
                v.components.Clear();
                return v;
            }
            var main = Load("Evac_PostProcess");
            var tm = Add<Tonemapping>(main); tm.mode.Override(TonemappingMode.ACES);
            var bl = Add<Bloom>(main); bl.threshold.Override(1.15f); bl.intensity.Override(0.32f); bl.scatter.Override(0.55f); bl.highQualityFiltering.Override(false);
            var ca = Add<ColorAdjustments>(main); ca.postExposure.Override(0.12f); ca.contrast.Override(10f); ca.saturation.Override(8f);
            var wb = Add<WhiteBalance>(main); wb.temperature.Override(-4f);
            var vg = Add<Vignette>(main); vg.intensity.Override(0.2f); vg.smoothness.Override(0.45f);
            var lgg = Add<LiftGammaGain>(main); lgg.lift.Override(new Vector4(0.98f, 1f, 1.03f, 0f));
            var alarm = Load("Evac_AlarmPostProcess");
            var ca2 = Add<ColorAdjustments>(alarm); ca2.colorFilter.Override(new Color(1f, 0.91f, 0.86f)); ca2.saturation.Override(-4f); ca2.contrast.Override(12f);
            var vg2 = Add<Vignette>(alarm); vg2.color.Override(new Color(0.5f, 0.03f, 0f)); vg2.intensity.Override(0.28f); vg2.smoothness.Override(0.6f);
            EditorUtility.SetDirty(main); EditorUtility.SetDirty(alarm);
            AssetDatabase.SaveAssets();
            return (main, alarm);
        }

        static T Add<T>(VolumeProfile p) where T : VolumeComponent
        {
            var c = p.Add<T>(true); c.name = typeof(T).Name; AssetDatabase.AddObjectToAsset(c, p); return c;
        }
    }
}
