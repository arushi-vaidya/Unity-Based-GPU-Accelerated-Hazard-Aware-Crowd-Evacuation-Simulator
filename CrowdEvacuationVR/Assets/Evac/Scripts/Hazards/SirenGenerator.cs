// Procedural fire-alarm tone for AlarmLighting (no audio assets).
using UnityEngine;

namespace Evac
{
    /// <summary>Procedural two-tone fire alarm (sine sweep 650/900 Hz) generated on the audio thread.</summary>
    [RequireComponent(typeof(AudioSource))]
    public class SirenGenerator : MonoBehaviour
    {
        double phase, t; int rate;
        void Awake() { rate = AudioSettings.outputSampleRate; }
        void OnAudioFilterRead(float[] data, int channels)
        {
            double dt = 1.0 / rate;
            for (int i = 0; i < data.Length; i += channels)
            {
                t += dt;
                double f = (t % 1.0) < 0.5 ? 650 : 900;
                phase += 2 * System.Math.PI * f * dt;
                float s = (float)(System.Math.Sin(phase) * 0.6 + System.Math.Sin(phase * 3) * 0.12);
                for (int c = 0; c < channels; c++) data[i + c] = s;
            }
        }
    }
}
