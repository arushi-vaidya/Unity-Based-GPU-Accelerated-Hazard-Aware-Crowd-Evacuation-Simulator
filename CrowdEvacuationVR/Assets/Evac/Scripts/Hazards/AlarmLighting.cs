// Building alarm state, driven by the simulator: when its fire is on (state frame flag) the alarm starts.
// Room lights dim to emergency level, rotating red beacons by the exits switch on, the alarm post-process
// volume fades in (warmer grade, red vignette) and a procedural two-tone siren plays (no audio assets).
using UnityEngine;
using UnityEngine.Rendering;

namespace Evac
{
    public class AlarmLighting : MonoBehaviour
    {
        public EvacBuildingDriver driver;
        public Light[] roomLights;
        [Range(0, 1)] public float emergencyLevel = 0.78f;
        public Transform[] beacons;          // each holds a spot Light child and an emissive lens
        public Renderer[] beaconLenses;
        public float beaconRpm = 70f;
        public Volume alarmVolume;
        public AudioSource siren;
        [Range(0, 1)] public float sirenVolume = 0.12f;

        public bool AlarmActive { get; private set; }
        float blend; float[] baseIntensity; Light[] beaconLights;
        MaterialPropertyBlock mpb;

        void Start()
        {
            if (!driver) driver = FindFirstObjectByType<EvacBuildingDriver>();
            baseIntensity = new float[roomLights?.Length ?? 0];
            for (int i = 0; i < baseIntensity.Length; i++) if (roomLights[i]) baseIntensity[i] = roomLights[i].intensity;
            beaconLights = new Light[beacons?.Length ?? 0];
            for (int i = 0; i < beaconLights.Length; i++) if (beacons[i]) beaconLights[i] = beacons[i].GetComponentInChildren<Light>(true);
            mpb = new MaterialPropertyBlock();
            if (siren) { siren.loop = true; siren.volume = 0; siren.spatialBlend = 0; if (!siren.GetComponent<SirenGenerator>()) siren.gameObject.AddComponent<SirenGenerator>(); siren.Play(); }
            Apply(0);
        }

        void Update()
        {
            var f = driver ? driver.Frame : null;
            AlarmActive = f != null && f.fireOn;
            blend = Mathf.MoveTowards(blend, AlarmActive ? 1 : 0, Time.deltaTime * 0.7f);
            Apply(blend);
            if (blend > 0 && beacons != null)
                foreach (var b in beacons) if (b) b.Rotate(0, beaconRpm * 6f * Time.deltaTime, 0, Space.Self);
        }

        void Apply(float k)
        {
            float flick = 1f - 0.08f * k * Mathf.PerlinNoise(Time.time * 9f, 0.3f);
            for (int i = 0; i < baseIntensity.Length; i++) if (roomLights[i]) roomLights[i].intensity = baseIntensity[i] * Mathf.Lerp(1f, emergencyLevel, k) * flick;
            for (int i = 0; i < beaconLights.Length; i++) if (beaconLights[i]) { beaconLights[i].enabled = k > 0.01f; beaconLights[i].intensity = 14f * k; }
            if (beaconLenses != null)
                foreach (var r in beaconLenses)
                {
                    if (!r) continue; r.GetPropertyBlock(mpb);
                    float pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 8f);
                    mpb.SetColor("_EmissionColor", new Color(1f, 0.08f, 0.05f) * (0.2f + 5f * k * pulse));
                    r.SetPropertyBlock(mpb);
                }
            if (alarmVolume) alarmVolume.weight = k;
            if (siren) siren.volume = sirenVolume * k;
        }
    }
}
