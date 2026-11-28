// Fire, smoke and embers driven by the simulator's hazard grid (EvacBuildingDriver.Hazard).
// Instead of one effect per cell, three pooled particle systems emit at randomly chosen burning cells each
// frame within a fixed budget, so cost stays flat however far the fire spreads:
//   flames (additive, HDR -> bloom), embers, rising smoke from burning cells, and a slow smoke layer drifting
//   under the ceiling wherever the simulator reports smoke. Up to maxLights pooled point lights sit on the
//   largest burning clusters and flicker. When the viewer's head is inside smoke, scene fog thickens.
using System.Collections.Generic;
using UnityEngine;

namespace Evac
{
    public class FireVisualizer : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public HazardOverlay overlay;
        public Material flameMaterial, smokeMaterial, emberMaterial;
        public ParticleSystem flames, smoke, embers;
        [Header("Budgets")]
        public float flamesPerCellPerSecond = 9f;
        public int maxFlamesPerSecond = 1400;
        public int maxSmokePerSecond = 90;
        public int maxLights = 6;
        public float lightIntensity = 6f;
        public float ceilingHeight = 3f;
        [Header("Smoke fog when the viewer is inside smoke")]
        public bool smokeFog = true;
        public Color smokeFogColor = new Color(0.12f, 0.11f, 0.105f);
        public float smokeFogDensity = 0.22f;

        public int BurningCount => burning.Count;
        public int ActiveLights { get; private set; }

        readonly List<int> burning = new List<int>();
        readonly List<int> smoky = new List<int>();
        readonly Dictionary<int, Vector3> buckets = new Dictionary<int, Vector3>();
        readonly List<KeyValuePair<int, Vector3>> bucketList = new List<KeyValuePair<int, Vector3>>();
        Light[] lights; float[] lightBase; Vector3[] lightTarget;
        int seenVersion = -1; float flameAcc, smokeAcc, layerAcc, emberAcc;
        float baseFogDensity; Color baseFogColor; bool baseFog; float fogBlend;
        System.Random rng = new System.Random(7);

        void Awake()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            if (!overlay) overlay = FindFirstObjectByType<HazardOverlay>();
            EnsureSystems();
            lights = new Light[maxLights]; lightBase = new float[maxLights]; lightTarget = new Vector3[maxLights];
            for (int i = 0; i < maxLights; i++)
            {
                var go = new GameObject("FireLight_" + i); go.transform.SetParent(transform, false);
                var l = go.AddComponent<Light>(); l.type = LightType.Point; l.color = new Color(1f, 0.52f, 0.2f);
                l.range = 9f; l.intensity = 0; l.shadows = LightShadows.None; l.enabled = false;
                lights[i] = l;
            }
            baseFog = RenderSettings.fog; baseFogDensity = RenderSettings.fogDensity; baseFogColor = RenderSettings.fogColor;
        }

        void OnDisable() { RenderSettings.fog = baseFog; RenderSettings.fogDensity = baseFogDensity; RenderSettings.fogColor = baseFogColor; }

        /// <summary>Creates and configures the three particle systems (called by the scene builder in the Editor, and at runtime if missing).</summary>
        public void EnsureSystems()
        {
            if (!flames) flames = MakeSystem("Flames", flameMaterial, 3500);
            if (!smoke) smoke = MakeSystem("Smoke", smokeMaterial, 1400);
            if (!embers) embers = MakeSystem("Embers", emberMaterial, 600);
            ConfigureFlames(flames); ConfigureSmoke(smoke); ConfigureEmbers(embers);
        }

        ParticleSystem MakeSystem(string name, Material mat, int max)
        {
            var go = new GameObject(name); go.transform.SetParent(transform, false);
            go.AddComponent<EvacNonBlocking>();
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = ps.main; main.maxParticles = max; main.playOnAwake = true; main.loop = true; main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = ps.emission; em.enabled = true; em.rateOverTime = 0;
            var sh = ps.shape; sh.enabled = false;
            var r = go.GetComponent<ParticleSystemRenderer>(); r.sharedMaterial = mat; r.renderMode = ParticleSystemRenderMode.Billboard;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; r.sortMode = ParticleSystemSortMode.None;
            return ps;
        }

        static ParticleSystem.MinMaxGradient Grad(params (float t, Color c)[] keys)
        {
            var g = new Gradient();
            var ck = new GradientColorKey[keys.Length]; var ak = new GradientAlphaKey[keys.Length];
            for (int i = 0; i < keys.Length; i++) { ck[i] = new GradientColorKey(keys[i].c, keys[i].t); ak[i] = new GradientAlphaKey(keys[i].c.a, keys[i].t); }
            g.SetKeys(ck, ak); return new ParticleSystem.MinMaxGradient(g);
        }

        void ConfigureFlames(ParticleSystem ps)
        {
            var main = ps.main; main.startLifetime = new ParticleSystem.MinMaxCurve(0.55f, 1.05f); main.startSpeed = 0;
            main.startSize = new ParticleSystem.MinMaxCurve(0.45f, 1.0f); main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            main.gravityModifier = -0.15f;
            var col = ps.colorOverLifetime; col.enabled = true;
            col.color = Grad((0f, new Color(1f, 0.9f, 0.5f, 0f)), (0.12f, new Color(1f, 0.75f, 0.3f, 1f)), (0.5f, new Color(1f, 0.35f, 0.06f, 0.85f)), (1f, new Color(0.4f, 0.05f, 0.02f, 0f)));
            var size = ps.sizeOverLifetime; size.enabled = true;
            size.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0, 0.55f), new Keyframe(0.35f, 1f), new Keyframe(1, 0.25f)));
            var rot = ps.rotationOverLifetime; rot.enabled = true; rot.z = new ParticleSystem.MinMaxCurve(-1.5f, 1.5f);
            var noise = ps.noise; noise.enabled = true; noise.strength = 0.6f; noise.frequency = 1.2f; noise.scrollSpeed = 1.5f; noise.quality = ParticleSystemNoiseQuality.Medium;
        }

        void ConfigureSmoke(ParticleSystem ps)
        {
            var main = ps.main; main.startLifetime = new ParticleSystem.MinMaxCurve(5f, 8f); main.startSpeed = 0;
            main.startSize = new ParticleSystem.MinMaxCurve(1.0f, 1.8f); main.startRotation = new ParticleSystem.MinMaxCurve(-Mathf.PI, Mathf.PI);
            var col = ps.colorOverLifetime; col.enabled = true;
            col.color = Grad((0f, new Color(0.25f, 0.24f, 0.23f, 0f)), (0.15f, new Color(0.2f, 0.19f, 0.19f, 0.55f)), (0.7f, new Color(0.16f, 0.16f, 0.17f, 0.4f)), (1f, new Color(0.14f, 0.14f, 0.15f, 0f)));
            var size = ps.sizeOverLifetime; size.enabled = true; size.size = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0, 0.6f, 1, 2.4f));
            var rot = ps.rotationOverLifetime; rot.enabled = true; rot.z = new ParticleSystem.MinMaxCurve(-0.3f, 0.3f);
            var lim = ps.limitVelocityOverLifetime; lim.enabled = true; lim.limit = 0.6f; lim.dampen = 0.08f;
            var noise = ps.noise; noise.enabled = true; noise.strength = 0.25f; noise.frequency = 0.3f; noise.scrollSpeed = 0.2f; noise.quality = ParticleSystemNoiseQuality.Low;
            var r = ps.GetComponent<ParticleSystemRenderer>(); r.sortMode = ParticleSystemSortMode.OldestInFront;
        }

        void ConfigureEmbers(ParticleSystem ps)
        {
            var main = ps.main; main.startLifetime = new ParticleSystem.MinMaxCurve(0.8f, 1.8f); main.startSpeed = 0;
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.06f); main.gravityModifier = -0.05f;
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.6f, 0.2f) * 3f, new Color(1f, 0.85f, 0.4f) * 4f);
            var col = ps.colorOverLifetime; col.enabled = true; col.color = Grad((0f, new Color(1, 1, 1, 1)), (0.7f, new Color(1, 0.6f, 0.3f, 1)), (1f, new Color(1, 0.3f, 0.1f, 0)));
            var noise = ps.noise; noise.enabled = true; noise.strength = 1.2f; noise.frequency = 1.5f; noise.quality = ParticleSystemNoiseQuality.Low;
        }

        void Update()
        {
            if (!driver || driver.Scene == null) { SetLights(0); return; }
            var s = driver.Scene;
            if (driver.HazardVersion != seenVersion) { seenVersion = driver.HazardVersion; Rebuild(s); }
            float dt = Time.deltaTime; float cell = s.hazardCell;
            if (burning.Count > 0)
            {
                flameAcc += Mathf.Min(burning.Count * flamesPerCellPerSecond, maxFlamesPerSecond) * dt;
                emberAcc += Mathf.Min(burning.Count * 1.2f, 160) * dt;
                smokeAcc += Mathf.Min(burning.Count * 1.5f, maxSmokePerSecond * 0.6f) * dt;
                var ep = new ParticleSystem.EmitParams();
                while (flameAcc >= 1) { flameAcc -= 1; ep.position = CellPoint(burning[rng.Next(burning.Count)], cell, 0.05f); ep.velocity = new Vector3(R(-0.15f, 0.15f), R(0.7f, 1.7f), R(-0.15f, 0.15f)); flames.Emit(ep, 1); }
                while (emberAcc >= 1) { emberAcc -= 1; ep.position = CellPoint(burning[rng.Next(burning.Count)], cell, 0.4f); ep.velocity = new Vector3(R(-0.5f, 0.5f), R(1f, 2.6f), R(-0.5f, 0.5f)); embers.Emit(ep, 1); }
                while (smokeAcc >= 1) { smokeAcc -= 1; ep.position = CellPoint(burning[rng.Next(burning.Count)], cell, 1.2f); ep.velocity = new Vector3(R(-0.1f, 0.1f), R(0.5f, 0.9f), R(-0.1f, 0.1f)); smoke.Emit(ep, 1); }
            }
            else flameAcc = emberAcc = smokeAcc = 0;
            if (smoky.Count > 0)
            {
                layerAcc += Mathf.Min(smoky.Count * 0.05f, maxSmokePerSecond * 0.4f) * dt;
                var ep = new ParticleSystem.EmitParams();
                while (layerAcc >= 1) { layerAcc -= 1; var p = CellPoint(smoky[rng.Next(smoky.Count)], cell, 0); p.y = driver.floorY + ceilingHeight - R(0.35f, 0.9f); ep.position = p; ep.velocity = new Vector3(R(-0.12f, 0.12f), 0, R(-0.12f, 0.12f)); ep.startSize = R(1.8f, 3f); smoke.Emit(ep, 1); }
            }
            FlickerLights(dt);
            UpdateFog(dt);
        }

        float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);
        Vector3 CellPoint(int c, float cell, float y)
        {
            int w = driver.Scene.hazardW;
            return driver.PlanToWorld((c % w + (float)rng.NextDouble()) * cell, (c / w + (float)rng.NextDouble()) * cell) + Vector3.up * y;
        }

        void Rebuild(SceneMsg s)
        {
            burning.Clear(); smoky.Clear(); buckets.Clear();
            var hz = driver.Hazard; if (hz == null) { SetLights(0); return; }
            int w = s.hazardW, n = s.hazardW * s.hazardH; float cell = s.hazardCell; int bs = Mathf.Max(1, Mathf.RoundToInt(3f / cell));
            for (int c = 0; c < n; c++)
            {
                if (hz[c * 2] == 1)
                {
                    burning.Add(c);
                    int key = (c / w / bs) * 1000 + (c % w / bs);
                    buckets.TryGetValue(key, out var acc); acc += new Vector3((c % w + 0.5f) * cell, 1, (c / w + 0.5f) * cell); buckets[key] = acc; // x, count, y
                }
                else if (hz[c * 2 + 1] > 70) smoky.Add(c);
            }
            // lights on the biggest clusters
            bucketList.Clear(); bucketList.AddRange(buckets);
            bucketList.Sort((a, b) => b.Value.y.CompareTo(a.Value.y));
            int k = Mathf.Min(maxLights, bucketList.Count);
            for (int i = 0; i < maxLights; i++)
            {
                if (i < k)
                {
                    var v = bucketList[i].Value; float cnt = v.y;
                    lightTarget[i] = driver.PlanToWorld(v.x / cnt, v.z / cnt) + Vector3.up * 0.9f;
                    lightBase[i] = lightIntensity * Mathf.Clamp(0.5f + cnt / 12f, 0.5f, 1.6f);
                    lights[i].range = Mathf.Clamp(6f + cnt * 0.15f, 6f, 12f);
                    if (!lights[i].enabled) { lights[i].transform.position = lightTarget[i]; lights[i].enabled = true; }
                }
                else { lights[i].enabled = false; lights[i].intensity = 0; }
            }
            ActiveLights = k;
        }

        void SetLights(int k) { if (lights == null) return; for (int i = k; i < lights.Length; i++) if (lights[i]) lights[i].enabled = false; ActiveLights = k; }

        void FlickerLights(float dt)
        {
            float t = Time.time;
            for (int i = 0; i < lights.Length; i++)
            {
                var l = lights[i]; if (!l.enabled) continue;
                l.transform.position = Vector3.Lerp(l.transform.position, lightTarget[i], 2f * dt);
                float f = Mathf.PerlinNoise(t * 7f + i * 13.1f, i) * 0.6f + Mathf.PerlinNoise(t * 17f, i * 3.3f) * 0.4f;
                l.intensity = lightBase[i] * (0.65f + 0.7f * f);
            }
        }

        void UpdateFog(float dt)
        {
            if (!smokeFog) return;
            var cam = Camera.main; float target = 0;
            if (cam && overlay) target = Mathf.Clamp01(overlay.SmokeAt(cam.transform.position) * 1.4f);
            fogBlend = Mathf.MoveTowards(fogBlend, target, dt * 0.8f);
            if (fogBlend <= 0.001f) { RenderSettings.fog = baseFog; RenderSettings.fogDensity = baseFogDensity; RenderSettings.fogColor = baseFogColor; return; }
            RenderSettings.fog = true; RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = Mathf.Lerp(baseFog ? baseFogDensity : 0f, smokeFogDensity, fogBlend);
            RenderSettings.fogColor = Color.Lerp(baseFogColor, smokeFogColor, fogBlend);
        }
    }
}
