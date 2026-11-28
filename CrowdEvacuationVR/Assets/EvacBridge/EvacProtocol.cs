// Message types for the Node bridge (tools/unity_bridge.mjs). Floor-plan (x, y) -> Unity (x, 0, y).
using System;
using UnityEngine;

namespace Evac
{
    [Serializable] public class TypeOnly { public string type; }

    [Serializable]
    public class ExitMsg { public int id; public string name; public float[] door; public bool open; }

    [Serializable]
    public class SceneMsg
    {
        public string type, id, name, description;
        public float width, height, hazardCell, dt;
        public float[] walls, interior, fireOrigin;
        public ExitMsg[] exits;
        public int hazardW, hazardH, agents;
    }

    [Serializable]
    public class MetricsMsg
    {
        public string type, variant;
        public float time, evacuationTime, lastRouteMs, stepMs;
        public int agents, alive, evacuated, casualties, routeUpdates, burning, unreachable;
        public int[] exitCounts;
        public bool[] exitOpen;
        public bool noRoute, running, capHit;
    }

    [Serializable] public class EventMsg { public string type, text; }

    /// <summary>Decoded binary 'EVS1' state frame.</summary>
    public class StateFrame
    {
        public int n, evacuated, casualties, alive;
        public float time, evacuationTime;
        public bool running, noRoute, fireOn, smokeOn, capHit;
        public uint exitMask;
        public float[] agents;      // x, y, vx, vy per agent
        public byte[] status;       // 1 alive, 0 evacuated, 2 casualty flag
        public byte[] hazard;       // per hazard cell: state, smoke (0-255); null when not included

        public static StateFrame Parse(byte[] b, int hazardCells)
        {
            if (b.Length < 40 || b[0] != 'E' || b[1] != 'V' || b[2] != 'S' || b[3] != '1') return null;
            var f = new StateFrame();
            f.n = (int)BitConverter.ToUInt32(b, 4);
            f.time = BitConverter.ToSingle(b, 8);
            f.evacuated = (int)BitConverter.ToUInt32(b, 12);
            f.casualties = (int)BitConverter.ToUInt32(b, 16);
            uint flags = BitConverter.ToUInt32(b, 20);
            f.running = (flags & 1) != 0; f.noRoute = (flags & 2) != 0; f.fireOn = (flags & 4) != 0; f.smokeOn = (flags & 8) != 0; f.capHit = (flags & 16) != 0;
            f.exitMask = BitConverter.ToUInt32(b, 24);
            bool hasHazard = BitConverter.ToUInt32(b, 28) != 0;
            f.alive = (int)BitConverter.ToUInt32(b, 32);
            f.evacuationTime = BitConverter.ToSingle(b, 36);
            int pad = (f.n + 3) & ~3;
            if (b.Length < 40 + f.n * 16 + pad) return null;
            f.agents = new float[f.n * 4];
            Buffer.BlockCopy(b, 40, f.agents, 0, f.n * 16);
            f.status = new byte[f.n];
            Buffer.BlockCopy(b, 40 + f.n * 16, f.status, 0, f.n);
            if (hasHazard && hazardCells > 0 && b.Length >= 40 + f.n * 16 + pad + hazardCells * 2)
            {
                f.hazard = new byte[hazardCells * 2];
                Buffer.BlockCopy(b, 40 + f.n * 16 + pad, f.hazard, 0, hazardCells * 2);
            }
            return f;
        }
    }

    /// <summary>
    /// Decoded binary 'EVF1' route-field frame: the simulator's navigation field (the same field that steers
    /// every agent) sampled on the hazard grid. Sent whenever routes are rebuilt (exit toggled, fire spread).
    /// Header 20 bytes: 'EVF1', w, h (uint32), cell (float32), flags (uint32); then per cell 4 bytes:
    /// dirX, dirY (int8, x127), cost class (0 free, 1 smoke/danger, 2 fire/blocked), reachable (0/1).
    /// </summary>
    public class FieldFrame
    {
        public int w, h; public float cell; public byte[] data;
        public static FieldFrame Parse(byte[] b)
        {
            if (b.Length < 20) return null;
            var f = new FieldFrame { w = (int)BitConverter.ToUInt32(b, 4), h = (int)BitConverter.ToUInt32(b, 8), cell = BitConverter.ToSingle(b, 12) };
            int n = f.w * f.h;
            if (n <= 0 || b.Length < 20 + n * 4) return null;
            f.data = new byte[n * 4];
            Buffer.BlockCopy(b, 20, f.data, 0, n * 4);
            return f;
        }
        public Vector2 Dir(int c) => new Vector2((sbyte)data[c * 4] / 127f, (sbyte)data[c * 4 + 1] / 127f);
        public int Cost(int c) => data[c * 4 + 2];
        public bool Reachable(int c) => data[c * 4 + 3] != 0;
    }

    public static class Plan
    {
        public static Vector3 ToWorld(float x, float y, float h = 0f) => new Vector3(x, h, y);
    }
}
