// Frame-time statistics for the dashboard: FPS, mean / p95 frame time and dropped frames over a rolling
// window of the last windowFrames frames (no allocations; percentiles recomputed twice a second).
// A frame counts as dropped when it takes longer than 1.5x the target frame time (display refresh, or the
// XR headset's refresh rate when XR is active).
using UnityEngine;
using UnityEngine.XR;

namespace Evac
{
    [DefaultExecutionOrder(-200)]
    public class PerformanceMonitor : MonoBehaviour
    {
        public int windowFrames = 600;
        public static PerformanceMonitor Instance { get; private set; }

        public float Fps { get; private set; }
        public float MeanMs { get; private set; }
        public float P95Ms { get; private set; }
        public float WorstMs { get; private set; }
        public float TargetMs { get; private set; } = 16.67f;
        public int DroppedTotal { get; private set; }
        public float DroppedFraction { get; private set; }
        public long FramesTotal { get; private set; }

        float[] ring, sorted; int head, count; float nextStats; int droppedInWindow;

        void Awake() { Instance = this; ring = new float[windowFrames]; sorted = new float[windowFrames]; }

        void Update()
        {
            float ms = Time.unscaledDeltaTime * 1000f;
            if (FramesTotal > 5) // skip load hitches
            {
                if (count == windowFrames && ring[head] > TargetMs * 1.5f) droppedInWindow--;
                ring[head] = ms; head = (head + 1) % windowFrames; if (count < windowFrames) count++;
                if (ms > TargetMs * 1.5f) { droppedInWindow++; DroppedTotal++; }
            }
            FramesTotal++;
            if (Time.unscaledTime < nextStats || count == 0) return;
            nextStats = Time.unscaledTime + 0.5f;
            float hz = XRSettings.isDeviceActive && XRDevice.refreshRate > 1 ? XRDevice.refreshRate : (float)Screen.currentResolution.refreshRateRatio.value;
            if (hz < 30 || float.IsNaN(hz)) hz = 60;
            TargetMs = 1000f / hz;
            System.Array.Copy(ring, sorted, count); System.Array.Sort(sorted, 0, count);
            float sum = 0; for (int i = 0; i < count; i++) sum += sorted[i];
            MeanMs = sum / count; P95Ms = sorted[Mathf.Min(count - 1, (int)(count * 0.95f))]; WorstMs = sorted[count - 1];
            Fps = 1000f / Mathf.Max(0.01f, MeanMs);
            DroppedFraction = droppedInWindow / (float)count;
        }

        public void ResetStats() { count = 0; head = 0; droppedInWindow = 0; DroppedTotal = 0; }
    }
}
