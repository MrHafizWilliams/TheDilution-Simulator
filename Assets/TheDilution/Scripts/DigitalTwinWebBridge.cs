using System;
using System.Collections;
using System.Globalization;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Networking;
#if !UNITY_WEBGL || UNITY_EDITOR
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#endif

namespace TheDilution
{
    /// <summary>
    /// Real-time bidirectional bridge connecting the FastAPI Web Dashboard to the
    /// Unity 6.6 WebGL Digital Twin (via JS SendMessage / TheDilutionBridge.jslib)
    /// and Unity Editor Play Mode (via native WebSocket /ws/teleop + UDP port 8888
    /// auto-discovery beacon + HTTP /api/status fallback).
    /// GameObject name MUST be "DigitalTwinBridge".
    /// </summary>
    public class DigitalTwinWebBridge : MonoBehaviour
    {
        [Header("Scene Controllers")]
        public MyCobot280PiController robotArm;
        public TowerLightController towerLight;
        public TheDilutionMachineController machine;
        public OrbitCameraController orbitCamera;
        public AutonomousDilutionController localSequencer;

        [Header("Real-Time Dashboard Remote Control Sync (Editor / Standalone)")]
        [Tooltip("Connect automatically to the Web Dashboard /ws/teleop WebSocket for real-time keyboard remote control.")]
        public bool enableLiveDashboardSync = true;
        public string dashboardHost = "127.0.0.1";
        public int dashboardPort = 8000;
        public bool enableUdpAutoDiscovery = true;
        public int udpBeaconPort = 8888;
        public float liveRemoteJointSmoothSpeed = 20f;
        public float liveRemoteGripperSmoothSpeed = 16f;

        [Header("Legacy / HTTP Fallback Polling")]
        public bool pollLocalDashboardInEditor = true;
        public string localStatusUrl = "http://localhost:8000/api/status";
        public float editorPollIntervalSec = 0.25f;

        public bool IsDashboardWebSocketConnected
        {
            get
            {
#if !UNITY_WEBGL || UNITY_EDITOR
                return _wsConnected;
#else
                return true;
#endif
            }
        }

        public bool IsRemoteControlActive => Time.time < _rcLiveUntilTime;

        private float _lastTcpEmitTime;
        private Vector3 _lastTcpSent = new Vector3(9999f, 9999f, 9999f);
        private float _defaultJointSmoothSpeed = 12f;
        private float _defaultGripperSmoothSpeed = 10f;
        private float _rcLiveUntilTime = -10f;
        private bool _hasSyncedFromDashboard;
        private readonly float[] _lastDashboardAngles = { 0f, 0f, 0f, 0f, 0f, -129f };
        private float _lastDashboardGripper = 100f;

#if !UNITY_WEBGL || UNITY_EDITOR
        private readonly ConcurrentQueue<string> _incomingWsMessages = new ConcurrentQueue<string>();
        private CancellationTokenSource _netCts;
        private volatile bool _wsConnected;
        private volatile string _activeHost;
        private volatile int _activePort;
        private volatile bool _hostChangedPendingReconnect;
        private ClientWebSocket _activeWs;
        private UdpClient _udpListener;
#endif

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void TheDilution_NotifyReady();

        [DllImport("__Internal")]
        private static extern void TheDilution_NotifyEvent(string eventType, string payload);
#endif

#pragma warning disable 0649
        [Serializable]
        private class TraySlotDto
        {
            public int id;
            public string status;
            public string medicine;
            public bool led;
        }

        [Serializable]
        private class PreparedSlotDto
        {
            public int id;
            public bool occupied;
            public string barcode;
            public string formula;
            public string patient_id;
            public float weight_g;
            public string color;
        }

        [Serializable]
        private class HatchDto
        {
            public bool occupied;
            public bool door_open;
            public string barcode;
            public string formula;
            public string patient_id;
            public float weight_g;
            public string color;
        }

        [Serializable]
        private class CompoundingDto
        {
            public string state;
            public string station;
            public string step_title;
            public string step_detail;
            public bool running;
            public bool paused;
            public int batch_counter;
            public bool staff_ready_for_pickup;
            public int empty_bottles_count = 24;
            public string active_route;
            public string bottle_location;
            public float bottle_fill;
            public string bottle_color;
            public bool bottle_labeled;
            public string bottle_barcode;
            public bool nest_clamped;
            public float carousel_angle_deg;
            public bool dispensing_stream;
            public string active_reagent_name;
            public float scale_weight_g;
            public float scale_target_g;
            public bool scale_verified;
            public bool orbital_mixing;
            public float mix_progress;
            public bool labeling_active;
            public float label_progress;
            public PreparedSlotDto[] prepared_slots;
            public HatchDto compartment_hatch;
        }

        [Serializable]
        private class DeliveryDto
        {
            public string status;
            public string current_step_text;
            public bool running;
        }

        [Serializable]
        private class DashboardStateDto
        {
            public string type;
            public bool rc_live;
            public bool snap;
            public bool connected;
            public bool simulation_mode;
            public float[] angles;
            public float gripper_value = 100f;
            public string roof_interlock = "CLOSED";
            public string tower_light = "auto";
            public bool estop_active;
            public TraySlotDto[] tray;
            public DeliveryDto delivery;
            public CompoundingDto compounding;
        }

        [Serializable]
        private class AnglesPayloadDto
        {
            public float[] angles;
        }
#pragma warning restore 0649

        private void Awake()
        {
            if (robotArm == null) robotArm = FindAnyObjectByType<MyCobot280PiController>();
            if (machine == null) machine = FindAnyObjectByType<TheDilutionMachineController>();
            if (towerLight == null) towerLight = FindAnyObjectByType<TowerLightController>();
            if (localSequencer == null) localSequencer = FindAnyObjectByType<AutonomousDilutionController>();

#if UNITY_WEBGL && !UNITY_EDITOR
            // Embedded Dashboard Digital Twin leaves keyboard capture to HTML Dashboard teleop
            WebGLInput.captureAllKeyboardInput = false;
            Application.targetFrameRate = -1;
#endif

            if (robotArm != null)
            {
                _defaultJointSmoothSpeed = Mathf.Max(6f, robotArm.jointSmoothSpeed);
                _defaultGripperSmoothSpeed = Mathf.Max(6f, robotArm.gripperSmoothSpeed);
            }
        }

        private void Start()
        {
            if (orbitCamera != null)
            {
                orbitCamera.OnInteractiveObjectClicked += Handle3DClick;
            }

#if UNITY_WEBGL && !UNITY_EDITOR
            try
            {
                TheDilution_NotifyReady();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DigitalTwinWebBridge] JS ready notification skipped: " + ex.Message);
            }
#else
            if (enableLiveDashboardSync)
            {
                StartRealtimeDashboardNetworking();
            }
            if (enableLiveDashboardSync || pollLocalDashboardInEditor)
            {
                StartCoroutine(PollLocalDashboardRoutine());
            }
#endif
        }

        private void Update()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            int processed = 0;
            string latestTelemetryJson = null;
            while (processed < 32 && _incomingWsMessages.TryDequeue(out string msg))
            {
                processed++;
                latestTelemetryJson = msg;
            }
            if (!string.IsNullOrEmpty(latestTelemetryJson))
            {
                ApplyDashboardState(latestTelemetryJson);
            }
#endif

            if (robotArm != null)
            {
                bool liveRc = Time.time < _rcLiveUntilTime;
                robotArm.jointSmoothSpeed = liveRc ? liveRemoteJointSmoothSpeed : _defaultJointSmoothSpeed;
                robotArm.gripperSmoothSpeed = liveRc ? liveRemoteGripperSmoothSpeed : _defaultGripperSmoothSpeed;
            }

            if (robotArm != null && Time.time - _lastTcpEmitTime >= 0.10f)
            {
                Vector3 tcp = robotArm.GetTcpPositionMm();
                if ((tcp - _lastTcpSent).sqrMagnitude > 0.25f)
                {
                    _lastTcpSent = tcp;
                    _lastTcpEmitTime = Time.time;
                    string payload = string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F1},{1:F1},{2:F1}",
                        tcp.x, tcp.y, tcp.z
                    );
                    DispatchJsEvent("tcp", payload);
                }
            }
        }

        private void OnDestroy()
        {
            if (orbitCamera != null)
            {
                orbitCamera.OnInteractiveObjectClicked -= Handle3DClick;
            }
#if !UNITY_WEBGL || UNITY_EDITOR
            StopRealtimeDashboardNetworking();
#endif
        }

        private void OnApplicationQuit()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            StopRealtimeDashboardNetworking();
#endif
        }

#if !UNITY_WEBGL || UNITY_EDITOR
        private void StartRealtimeDashboardNetworking()
        {
            StopRealtimeDashboardNetworking();

            _activeHost = string.IsNullOrWhiteSpace(dashboardHost) ? "127.0.0.1" : dashboardHost.Trim();
            _activePort = dashboardPort > 0 ? dashboardPort : 8000;
            _netCts = new CancellationTokenSource();
            CancellationToken token = _netCts.Token;

            if (enableUdpAutoDiscovery)
            {
                Task.Run(() => UdpBeaconDiscoveryLoop(token), token);
            }
            Task.Run(() => WebSocketReceiveLoop(token), token);
        }

        private void StopRealtimeDashboardNetworking()
        {
            _wsConnected = false;
            try { _netCts?.Cancel(); } catch { }
            try { _activeWs?.Abort(); } catch { }
            try { _activeWs?.Dispose(); } catch { }
            _activeWs = null;
            try { _udpListener?.Close(); } catch { }
            try { _udpListener?.Dispose(); } catch { }
            _udpListener = null;
            try { _netCts?.Dispose(); } catch { }
            _netCts = null;
        }

        private async Task UdpBeaconDiscoveryLoop(CancellationToken token)
        {
            try
            {
                var udp = new UdpClient();
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, udpBeaconPort));
                _udpListener = udp;

                while (!token.IsCancellationRequested)
                {
                    var recvTask = udp.ReceiveAsync();
                    var done = await Task.WhenAny(recvTask, Task.Delay(Timeout.Infinite, token));
                    if (token.IsCancellationRequested || done != recvTask) break;

                    UdpReceiveResult res = recvTask.Result;
                    string text = Encoding.UTF8.GetString(res.Buffer).Trim();
                    const string prefix = "THEDILUTION_BEACON:";
                    if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                    string urlStr = text.Substring(prefix.Length).Trim();
                    if (Uri.TryCreate(urlStr, UriKind.Absolute, out Uri beaconUri) && !string.IsNullOrEmpty(beaconUri.Host))
                    {
                        string discoveredHost = beaconUri.Host;
                        int discoveredPort = beaconUri.Port > 0 ? beaconUri.Port : 8000;
                        bool isLocalDefault = _activeHost == "127.0.0.1" || _activeHost == "localhost";
                        bool shouldSwitch = !_wsConnected && (!string.Equals(_activeHost, discoveredHost, StringComparison.OrdinalIgnoreCase) || _activePort != discoveredPort);
                        if (isLocalDefault && _wsConnected) shouldSwitch = false;

                        if (shouldSwitch)
                        {
                            _activeHost = discoveredHost;
                            _activePort = discoveredPort;
                            _hostChangedPendingReconnect = true;
                            try { _activeWs?.Abort(); } catch { }
                        }
                    }
                }
            }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
            catch { }
        }

        private async Task WebSocketReceiveLoop(CancellationToken token)
        {
            byte[] buffer = new byte[16384];
            var sb = new StringBuilder(4096);

            while (!token.IsCancellationRequested)
            {
                ClientWebSocket ws = null;
                try
                {
                    _hostChangedPendingReconnect = false;
                    string host = string.IsNullOrWhiteSpace(_activeHost) ? "127.0.0.1" : _activeHost;
                    int port = _activePort > 0 ? _activePort : 8000;
                    var uri = new Uri($"ws://{host}:{port}/ws/teleop");

                    ws = new ClientWebSocket();
                    ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
                    _activeWs = ws;

                    using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        connectCts.CancelAfter(TimeSpan.FromSeconds(3));
                        await ws.ConnectAsync(uri, connectCts.Token);
                    }

                    _wsConnected = true;
                    byte[] helloBytes = Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"client\":\"unity_dtwin\"}");
                    await ws.SendAsync(new ArraySegment<byte>(helloBytes), WebSocketMessageType.Text, true, token);

                    while (ws.State == WebSocketState.Open && !token.IsCancellationRequested && !_hostChangedPendingReconnect)
                    {
                        sb.Clear();
                        WebSocketReceiveResult result;
                        do
                        {
                            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                            if (result.MessageType == WebSocketMessageType.Close) break;
                            if (result.Count > 0) sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                        } while (!result.EndOfMessage && !token.IsCancellationRequested);

                        if (result.MessageType == WebSocketMessageType.Close) break;

                        if (sb.Length > 0)
                        {
                            while (_incomingWsMessages.Count >= 8) _incomingWsMessages.TryDequeue(out _);
                            _incomingWsMessages.Enqueue(sb.ToString());
                        }
                    }
                }
                catch (OperationCanceledException) { break; }
                catch { }
                finally
                {
                    _wsConnected = false;
                    if (ws != null) { try { ws.Dispose(); } catch { } }
                    if (_activeWs == ws) _activeWs = null;
                }

                if (!token.IsCancellationRequested)
                {
                    try { await Task.Delay(1500, token); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
#endif

        private static Color ParseHex(string hex, Color fallback)
        {
            if (!string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out Color parsed))
            {
                parsed.a = 0.86f;
                return parsed;
            }
            return fallback;
        }

        private bool DetectPoseChanged(float[] angles, float gripperVal)
        {
            bool changed = Mathf.Abs(gripperVal - _lastDashboardGripper) > 0.5f;
            if (angles != null && angles.Length >= 6)
            {
                for (int i = 0; i < 6; i++)
                {
                    if (Mathf.Abs(angles[i] - _lastDashboardAngles[i]) > 0.05f)
                    {
                        changed = true;
                        break;
                    }
                }
            }
            return changed;
        }

        private void RecordDashboardPose(float[] angles, float gripperVal)
        {
            if (angles != null && angles.Length >= 6)
            {
                for (int i = 0; i < 6; i++) _lastDashboardAngles[i] = angles[i];
            }
            _lastDashboardGripper = gripperVal;
        }

        public void ApplyDashboardState(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return;

            try
            {
                var dto = JsonUtility.FromJson<DashboardStateDto>(json);
                if (dto == null)
                    return;

                if (!string.IsNullOrEmpty(dto.type) &&
                    !string.Equals(dto.type, "telemetry", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                bool hasAngles = dto.angles != null && dto.angles.Length >= 6;
                bool compRunning = dto.compounding != null && dto.compounding.running;
                bool deliveryRunning = dto.delivery != null && dto.delivery.running;
                bool poseChanged = _hasSyncedFromDashboard && hasAngles && DetectPoseChanged(dto.angles, dto.gripper_value);

                if (localSequencer != null)
                {
                    localSequencer.externalDashboardOverride = true;
                }

                if (dto.rc_live || (poseChanged && !compRunning && !deliveryRunning))
                {
                    _rcLiveUntilTime = Time.time + 2.5f;
                }

                if (robotArm != null)
                {
                    if (hasAngles) robotArm.SetTargetAngles(dto.angles);
                    robotArm.SetGripperValue(dto.gripper_value);
                }

                if (hasAngles) RecordDashboardPose(dto.angles, dto.gripper_value);
                _hasSyncedFromDashboard = true;

                bool roofOpen = string.Equals(dto.roof_interlock, "OPEN", StringComparison.OrdinalIgnoreCase);
                string deliveryStatus = dto.delivery != null ? dto.delivery.status : "IDLE";
                bool isRunning = deliveryRunning || compRunning;
                bool estop = dto.estop_active || string.Equals(deliveryStatus, "ERROR", StringComparison.OrdinalIgnoreCase);
                bool showingLiveRemoteBanner = (dto.rc_live || Time.time < _rcLiveUntilTime) && !compRunning && !estop && hasAngles;

                if (machine != null)
                {
                    machine.SetRoofInterlock(roofOpen);
                    machine.SetEmergencyStop(estop);

                    var c = dto.compounding;
                    if (c != null)
                    {
                        Color fluidCol = ParseHex(c.bottle_color, new Color(0.22f, 0.74f, 0.97f, 0.86f));
                        float labelExt = c.labeling_active ? Mathf.Sin(Mathf.Clamp01(c.label_progress) * Mathf.PI) : 0f;

                        machine.SetEmptyBottleCount(c.empty_bottles_count);
                        machine.SetActiveRoute(c.active_route);
                        machine.SetMicrodosingState(
                            c.carousel_angle_deg,
                            c.nest_clamped,
                            c.dispensing_stream,
                            fluidCol,
                            c.orbital_mixing,
                            c.labeling_active,
                            labelExt
                        );
                        machine.SetBottleState(c.bottle_location, c.bottle_fill, fluidCol, c.bottle_labeled);

                        string lcdTag = "TARE READY";
                        if (c.orbital_mixing) lcdTag = $"MIX {Mathf.RoundToInt(c.mix_progress * 100f)}%";
                        else if (c.labeling_active) lcdTag = "LABELING";
                        else if (c.dispensing_stream) lcdTag = "DOSING";
                        else if (c.scale_verified) lcdTag = "VERIFIED OK";
                        else if (c.nest_clamped) lcdTag = "CLAMPED";
                        machine.UpdateScaleLcd(c.scale_weight_g, c.scale_target_g > 0 ? c.scale_target_g : 15f, lcdTag);

                        if (showingLiveRemoteBanner)
                        {
                            string gripLabel = dto.gripper_value >= 75f ? "OPEN" : "GRIP";
                            machine.UpdateHepaBanner(
                                "DASHBOARD REMOTE CONTROL • LIVE",
                                string.Format(
                                    CultureInfo.InvariantCulture,
                                    "J1:{0:F0}° J2:{1:F0}° J3:{2:F0}° J4:{3:F0}° J5:{4:F0}° J6:{5:F0}° | {6}",
                                    dto.angles[0], dto.angles[1], dto.angles[2],
                                    dto.angles[3], dto.angles[4], dto.angles[5], gripLabel
                                )
                            );
                        }
                        else
                        {
                            machine.UpdateHepaBanner(c.step_title, c.step_detail);
                        }

                        if (c.prepared_slots != null)
                        {
                            for (int i = 0; i < c.prepared_slots.Length; i++)
                            {
                                var ps = c.prepared_slots[i];
                                if (ps == null) continue;
                                Color scol = ParseHex(ps.color, new Color(0.08f, 0.72f, 0.65f, 0.86f));
                                machine.UpdatePreparedSlot(ps.id, ps.occupied, ps.barcode, ps.formula, ps.weight_g, scol);
                            }
                        }

                        if (c.compartment_hatch != null)
                        {
                            Color hcol = ParseHex(c.compartment_hatch.color, new Color(0.08f, 0.72f, 0.65f, 0.86f));
                            machine.SetHatchState(c.compartment_hatch.occupied, c.compartment_hatch.door_open, hcol);
                        }
                    }
                    else if (dto.tray != null)
                    {
                        for (int i = 0; i < dto.tray.Length; i++)
                        {
                            var s = dto.tray[i];
                            if (s == null) continue;
                            bool occ = string.Equals(s.status, "READY", StringComparison.OrdinalIgnoreCase);
                            machine.UpdateSlot(s.id, occ, s.led, s.medicine);
                        }
                    }
                }

                if (towerLight != null)
                {
                    if (!string.IsNullOrEmpty(dto.tower_light))
                    {
                        towerLight.SetModeFromString(dto.tower_light);
                    }
                    towerLight.UpdateAutomaticState(
                        estop,
                        roofOpen,
                        isRunning || showingLiveRemoteBanner,
                        deliveryStatus,
                        dto.connected || dto.simulation_mode || showingLiveRemoteBanner
                    );
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DigitalTwinWebBridge] Failed to parse dashboard state: " + ex.Message);
            }
        }

        public void SetJointAngles(string payload)
        {
            if (robotArm == null || string.IsNullOrWhiteSpace(payload))
                return;

            if (localSequencer != null) localSequencer.externalDashboardOverride = true;
            _rcLiveUntilTime = Time.time + 2.0f;

            string trimmed = payload.Trim();
            if (trimmed.StartsWith("{"))
            {
                try
                {
                    var dto = JsonUtility.FromJson<AnglesPayloadDto>(trimmed);
                    if (dto != null && dto.angles != null && dto.angles.Length >= 6)
                    {
                        robotArm.SetTargetAngles(dto.angles);
                        RecordDashboardPose(dto.angles, _lastDashboardGripper);
                    }
                    return;
                }
                catch { }
            }

            trimmed = trimmed.Trim('[', ']');
            string[] parts = trimmed.Split(',');
            if (parts.Length >= 6)
            {
                float[] parsed = new float[6];
                for (int i = 0; i < 6; i++)
                {
                    float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed[i]);
                }
                robotArm.SetTargetAngles(parsed);
                RecordDashboardPose(parsed, _lastDashboardGripper);
            }
        }

        public void SetGripper(string valueStr)
        {
            if (robotArm == null) return;
            if (localSequencer != null) localSequencer.externalDashboardOverride = true;
            if (float.TryParse(valueStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
            {
                _rcLiveUntilTime = Time.time + 2.0f;
                robotArm.SetGripperValue(val);
                _lastDashboardGripper = val;
            }
        }

        public void SetTowerLight(string modeStr)
        {
            if (towerLight != null) towerLight.SetModeFromString(modeStr);
        }

        public void SetRoofInterlock(string stateStr)
        {
            if (machine != null) machine.SetRoofInterlock(string.Equals(stateStr, "OPEN", StringComparison.OrdinalIgnoreCase));
        }

        public void SetEmergencyStop(string activeStr)
        {
            bool active = string.Equals(activeStr, "true", StringComparison.OrdinalIgnoreCase) || activeStr == "1";
            if (machine != null) machine.SetEmergencyStop(active);
            if (towerLight != null && active) towerLight.SetModeFromString("red_blink");
        }

        public void SetCameraPreset(string presetName)
        {
            if (orbitCamera != null) orbitCamera.SetPreset(presetName);
        }

        public void SetTheme(string themeName)
        {
            if (orbitCamera != null) orbitCamera.ApplyTheme(themeName);
        }

        private void Handle3DClick(string actionId)
        {
            if (string.IsNullOrEmpty(actionId)) return;

            if (actionId == "estop")
            {
                if (machine != null) machine.SetEmergencyStop(true);
                if (towerLight != null) towerLight.SetModeFromString("red_blink");
                DispatchJsEvent("estop", "1");
            }
            else if (actionId.StartsWith("retrieve_slot:"))
            {
                DispatchJsEvent("retrieve_slot", actionId.Substring("retrieve_slot:".Length));
            }
            else if (actionId.StartsWith("slot:"))
            {
                DispatchJsEvent("retrieve_slot", actionId.Substring("slot:".Length));
            }
            else if (actionId == "collect_hatch")
            {
                DispatchJsEvent("collect_hatch", "1");
            }
            else if (actionId == "tower_cycle")
            {
                CycleTowerLightLocally();
                DispatchJsEvent("tower_light", towerLight != null ? towerLight.CurrentMode.ToString().ToLowerInvariant() : "auto");
            }
        }

        private void CycleTowerLightLocally()
        {
            if (towerLight == null) return;
            switch (towerLight.CurrentMode)
            {
                case TowerLightController.SignalMode.GreenSolid: towerLight.SetModeFromString("amber"); break;
                case TowerLightController.SignalMode.AmberSolid:
                case TowerLightController.SignalMode.AmberBlink: towerLight.SetModeFromString("red_blink"); break;
                case TowerLightController.SignalMode.RedSolid:
                case TowerLightController.SignalMode.RedBlink: towerLight.SetModeFromString("auto"); break;
                default: towerLight.SetModeFromString("green"); break;
            }
        }

        private void DispatchJsEvent(string eventType, string payload)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            try
            {
                TheDilution_NotifyEvent(eventType, payload ?? string.Empty);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DigitalTwinWebBridge] JS event dispatch failed: " + ex.Message);
            }
#else
            if (eventType != "tcp")
                Debug.Log($"[DigitalTwinWebBridge] 3D Event -> {eventType}: {payload}");
#endif
        }

        private IEnumerator PollLocalDashboardRoutine()
        {
            var wait = new WaitForSeconds(Mathf.Max(0.15f, editorPollIntervalSec));
            while (true)
            {
#if !UNITY_WEBGL || UNITY_EDITOR
                if (_wsConnected)
                {
                    yield return wait;
                    continue;
                }
                string statusUrl = !string.IsNullOrWhiteSpace(_activeHost)
                    ? $"http://{_activeHost}:{(_activePort > 0 ? _activePort : 8000)}/api/status"
                    : localStatusUrl;
#else
                string statusUrl = localStatusUrl;
#endif
                using (UnityWebRequest req = UnityWebRequest.Get(statusUrl))
                {
                    req.timeout = 1;
                    yield return req.SendWebRequest();
                    if (req.result == UnityWebRequest.Result.Success)
                    {
                        ApplyDashboardState(req.downloadHandler.text);
                    }
                }
                yield return wait;
            }
        }
    }
}
