// WebSocket client for the simulation bridge. Network I/O runs on a background task; messages are
// queued and handled on the Unity main thread in Update().
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Evac
{
    public class EvacBridgeClient : MonoBehaviour
    {
        public string url = "ws://localhost:8790";
        public bool Connected => socket != null && socket.State == WebSocketState.Open;
        public string Status { get; private set; } = "not connected";

        public event Action<SceneMsg> OnScene;
        public event Action<StateFrame> OnState;
        public event Action<MetricsMsg> OnMetrics;
        public event Action<string> OnEvent;
        public event Action<FieldFrame> OnField;

        public int HazardCells { get; set; }
        public int FramesReceived { get; private set; }

        ClientWebSocket socket;
        CancellationTokenSource cts;
        readonly ConcurrentQueue<(bool binary, byte[] data)> inbox = new ConcurrentQueue<(bool, byte[])>();
        float retryAt;

        void Start() { Connect(); } // Start, not OnEnable: the controller sets url right after AddComponent
        void OnDisable() { Close(); }
        void OnApplicationQuit() { Close(); }

        public void Connect()
        {
            Close();
            cts = new CancellationTokenSource();
            socket = new ClientWebSocket();
            Status = "connecting to " + url;
            var token = cts.Token;
            var s = socket;
            Task.Run(async () =>
            {
                try
                {
                    await s.ConnectAsync(new Uri(url), token);
                    Status = "connected to " + url;
                    await SendRaw(s, "{\"type\":\"hello\",\"client\":\"unity " + Application.unityVersion + "\"}", token);
                    var buffer = new byte[1 << 16];
                    var ms = new MemoryStream();
                    while (s.State == WebSocketState.Open && !token.IsCancellationRequested)
                    {
                        var r = await s.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                        if (r.MessageType == WebSocketMessageType.Close) break;
                        ms.Write(buffer, 0, r.Count);
                        if (!r.EndOfMessage) continue;
                        inbox.Enqueue((r.MessageType == WebSocketMessageType.Binary, ms.ToArray()));
                        ms.SetLength(0);
                    }
                    Status = "disconnected";
                }
                catch (Exception e) { if (!token.IsCancellationRequested) Status = "bridge unavailable (" + e.GetType().Name + ")"; }
            });
        }

        void Close()
        {
            try { cts?.Cancel(); } catch { }
            try { socket?.Abort(); socket?.Dispose(); } catch { }
            socket = null;
        }

        void Update()
        {
            // reconnect every 2 s while the bridge is down
            if (!Connected && socket != null && socket.State != WebSocketState.Connecting && Time.unscaledTime > retryAt)
            {
                retryAt = Time.unscaledTime + 2f;
                Connect();
            }
            int budget = 64;
            while (budget-- > 0 && inbox.TryDequeue(out var m))
            {
                if (m.binary)
                {
                    if (m.data.Length >= 4 && m.data[0] == 'E' && m.data[1] == 'V' && m.data[2] == 'F' && m.data[3] == '1')
                    {
                        var ff = FieldFrame.Parse(m.data);
                        if (ff != null) OnField?.Invoke(ff);
                        continue;
                    }
                    var f = StateFrame.Parse(m.data, HazardCells);
                    if (f != null) { FramesReceived++; OnState?.Invoke(f); }
                    continue;
                }
                string json = Encoding.UTF8.GetString(m.data);
                string type = JsonUtility.FromJson<TypeOnly>(json)?.type;
                switch (type)
                {
                    case "scene": OnScene?.Invoke(JsonUtility.FromJson<SceneMsg>(json)); break;
                    case "metrics": OnMetrics?.Invoke(JsonUtility.FromJson<MetricsMsg>(json)); break;
                    case "event": OnEvent?.Invoke(JsonUtility.FromJson<EventMsg>(json).text); break;
                }
            }
        }

        public void Send(string json)
        {
            var s = socket;
            if (s == null || s.State != WebSocketState.Open) return;
            var token = cts.Token;
            Task.Run(() => SendRaw(s, json, token));
        }

        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        async Task SendRaw(ClientWebSocket s, string json, CancellationToken token)
        {
            await sendLock.WaitAsync(token);
            try { await s.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(json)), WebSocketMessageType.Text, true, token); }
            catch { }
            finally { sendLock.Release(); }
        }

        // convenience commands
        public void Run() => Send("{\"type\":\"run\"}");
        public void Pause() => Send("{\"type\":\"pause\"}");
        public void ResetSim() => Send("{\"type\":\"reset\"}");
        public void ToggleExit(int id) => Send("{\"type\":\"toggleExit\",\"id\":" + id + "}");
        public void SetExit(int id, bool open) => Send("{\"type\":\"setExit\",\"id\":" + id + ",\"open\":" + (open ? "true" : "false") + "}");
        public void SetSpeed(float speed) => Send("{\"type\":\"speed\",\"value\":" + F(speed) + "}");
        public void SetFire(bool on) => Send("{\"type\":\"fire\",\"on\":" + (on ? "true" : "false") + "}");
        public void SetSmoke(bool on) => Send("{\"type\":\"smoke\",\"on\":" + (on ? "true" : "false") + "}");
        // note: an interpolated "{y:F3}}}" makes the closing braces part of the format string, so build these by concatenation
        static string F(float v) => v.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        public void Ignite(float x, float y) => Send("{\"type\":\"ignite\",\"x\":" + F(x) + ",\"y\":" + F(y) + "}");
        public void SetUser(float x, float y) => Send("{\"type\":\"user\",\"x\":" + F(x) + ",\"y\":" + F(y) + "}");
        public void ClearUser() => Send("{\"type\":\"user\",\"clear\":true}");
        public void Configure(string scene, int agents) => Send("{\"type\":\"config\",\"scene\":\"" + scene + "\",\"agents\":" + agents + "}");
    }
}
