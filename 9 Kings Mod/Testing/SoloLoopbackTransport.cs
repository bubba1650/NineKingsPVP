#if ENABLE_SOLO_TEST_SUITE
using System;
using System.Collections.Generic;
using System.Text;
using _9_Kings_Mod.Networking;

namespace _9_Kings_Mod.Testing
{
    /// <summary>
    /// Isolated local loopback IPvPTransport that runs every packet through the REAL
    /// PvPPacketCodec (GZip + 48KB chunk framing) and PvPPacketReassembler with
    /// configurable one-way latency so solo debugging matches live Steam P2P behavior.
    /// </summary>
    public sealed class SoloLoopbackTransport : IPvPTransport
    {
        private readonly struct InFlightFrame
        {
            public readonly DateTime DeliverAtUtc;
            public readonly bool ToBot;
            public readonly ulong SenderId;
            public readonly byte[] Frame;

            public InFlightFrame(DateTime deliverAtUtc, bool toBot, ulong senderId, byte[] frame)
            {
                DeliverAtUtc = deliverAtUtc;
                ToBot = toBot;
                SenderId = senderId;
                Frame = frame;
            }
        }

        public SoloTestConfig Config { get; }
        public SoloBotOpponent Bot { get; }

        public string TransportName => "Solo Loopback (Mock)";
        public PvPConnectionState State { get; private set; } = PvPConnectionState.Disconnected;
        public bool IsHost => Config.LocalIsHost;
        public ulong LocalId => SteamPvPManager.Instance.LocalSteamId != 0
            ? SteamPvPManager.Instance.LocalSteamId
            : 90000000000000000UL;
        public string LocalName => !string.IsNullOrEmpty(SteamPvPManager.Instance.LocalName)
            ? SteamPvPManager.Instance.LocalName
            : "LocalPlayer";
        public ulong OpponentId => State == PvPConnectionState.Connected ? Config.BotSteamId : 0UL;
        public string OpponentName => State == PvPConnectionState.Connected ? Config.BotName : string.Empty;
        public int LastPingMs { get; private set; } = -1;
        public IReadOnlyList<string> RecentLogs => _logs;

        // Wire telemetry for debugging
        public int TotalPacketsSent { get; private set; }
        public int TotalPacketsReceived { get; private set; }
        public int LastOutboundRawBytes { get; private set; }
        public int LastOutboundWireBytes { get; private set; }
        public int LastOutboundChunks { get; private set; }

        public event Action<PvPConnectionState> OnStateChanged;
        public event Action<ulong, string> OnOpponentJoined;
        public event Action<ulong> OnOpponentLeft;
        public event Action<PvPPacket> OnPacketReceived;

        private readonly PvPPacketReassembler _localReassembler = new();
        private readonly PvPPacketReassembler _botReassembler = new();
        private readonly List<InFlightFrame> _inFlight = new();
        private readonly List<string> _logs = new();
        private uint _localSeq = 1;
        private uint _botSeq = 1;

        public SoloLoopbackTransport(SoloTestConfig config = null)
        {
            Config = config ?? new SoloTestConfig();
            Bot = new SoloBotOpponent(this, Config);
        }

        public void StartSimulation()
        {
            if (State == PvPConnectionState.Connected) return;

            _inFlight.Clear();
            _localReassembler.Clear();
            _botReassembler.Clear();
            Bot.Reset();
            LastPingMs = -1;

            SetState(PvPConnectionState.InLobbyWaitingForOpponent);
            AddLog($"Solo match lobby started as {(IsHost ? "Host" : "Guest")}. Connecting {Config.BotName}...");

            SetState(PvPConnectionState.Connected);
            AddLog($"Connected to {Config.BotName} (latency={Config.SimulatedLatencyMs}ms one-way, strategy={Config.SnapshotStrategy}).");

            OnOpponentJoined?.Invoke(Config.BotSteamId, Config.BotName);

            // Mirror SteamPvPManager's real connection sequence: Mod GUID + Version Handshake + Ping
            SendText(PvPPacketType.Handshake, $"{MyPluginInfo.PLUGIN_GUID}|{MyPluginInfo.PLUGIN_VERSION}|{LocalName}");
            SendPing();
        }

        public void Disconnect()
        {
            if (State == PvPConnectionState.Disconnected) return;

            ulong prevOpp = OpponentId;
            _inFlight.Clear();
            _localReassembler.Clear();
            _botReassembler.Clear();
            Bot.Reset();
            LastPingMs = -1;

            SetState(PvPConnectionState.Disconnected);
            AddLog("Solo simulation stopped.");

            if (prevOpp != 0)
                OnOpponentLeft?.Invoke(prevOpp);
        }

        public void SimulateOpponentDisconnect()
        {
            if (State != PvPConnectionState.Connected) return;
            AddLog($"Simulating {Config.BotName} abrupt disconnect...");
            SendFromBot(PvPPacketType.Disconnect, Array.Empty<byte>());
        }

        public void Update()
        {
            if (State == PvPConnectionState.Disconnected) return;

            var now = DateTime.UtcNow;

            // Deliver due wire frames in order
            for (int i = 0; i < _inFlight.Count;)
            {
                var item = _inFlight[i];
                if (item.DeliverAtUtc <= now)
                {
                    _inFlight.RemoveAt(i);
                    DeliverFrame(item);
                }
                else
                {
                    i++;
                }
            }

            Bot.Update();
        }

        public bool SendPacket(PvPPacketType type, byte[] payload, bool compress = false)
        {
            if (State != PvPConnectionState.Connected)
            {
                AddLog($"Cannot send {type}: Solo simulation is not connected.");
                return false;
            }

            payload ??= Array.Empty<byte>();
            uint seq = _localSeq++;
            var frames = PvPPacketCodec.Encode(type, seq, payload, compress);

            int wireBytes = 0;
            DateTime deliverAt = DateTime.UtcNow.AddMilliseconds(Math.Max(0, Config.SimulatedLatencyMs));
            for (int i = 0; i < frames.Count; i++)
            {
                wireBytes += frames[i].Length;
                _inFlight.Add(new InFlightFrame(deliverAt, toBot: true, LocalId, frames[i]));
            }

            TotalPacketsSent++;
            LastOutboundRawBytes = payload.Length;
            LastOutboundWireBytes = wireBytes;
            LastOutboundChunks = frames.Count;

            if (type != PvPPacketType.Ping && type != PvPPacketType.Pong)
            {
                AddLog($"TX {type}: raw={payload.Length}B -> wire={wireBytes}B ({frames.Count} chunk(s), seq={seq})");
            }

            return true;
        }

        public bool SendText(PvPPacketType type, string text, bool compress = false)
        {
            return SendPacket(type, Encoding.UTF8.GetBytes(text ?? string.Empty), compress);
        }

        public bool SendPing()
        {
            return SendPacket(PvPPacketType.Ping, BitConverter.GetBytes(DateTime.UtcNow.Ticks));
        }

        /// <summary>Called by SoloBotOpponent to transmit a reply over the exact same wire codec.</summary>
        internal void SendFromBot(PvPPacketType type, byte[] payload, bool compress = false)
        {
            if (State != PvPConnectionState.Connected) return;

            payload ??= Array.Empty<byte>();
            uint seq = _botSeq++;
            var frames = PvPPacketCodec.Encode(type, seq, payload, compress);

            int wireBytes = 0;
            DateTime deliverAt = DateTime.UtcNow.AddMilliseconds(Math.Max(0, Config.SimulatedLatencyMs));
            for (int i = 0; i < frames.Count; i++)
            {
                wireBytes += frames[i].Length;
                _inFlight.Add(new InFlightFrame(deliverAt, toBot: false, Config.BotSteamId, frames[i]));
            }

            if (type != PvPPacketType.Ping && type != PvPPacketType.Pong)
            {
                AddLog($"BOT TX {type}: raw={payload.Length}B -> wire={wireBytes}B ({frames.Count} chunk(s))");
            }
        }

        internal void SendTextFromBot(PvPPacketType type, string text, bool compress = false)
        {
            SendFromBot(type, Encoding.UTF8.GetBytes(text ?? string.Empty), compress);
        }

        internal void AddLog(string message)
        {
            string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
            Plugin.Log?.LogInfo($"[SoloTest] {message}");
            _logs.Add(entry);
            if (_logs.Count > 30)
                _logs.RemoveAt(0);
        }

        private void DeliverFrame(InFlightFrame item)
        {
            if (item.ToBot)
            {
                if (_botReassembler.TryAcceptFrame(item.SenderId, item.Frame, item.Frame.Length, out var packet))
                {
                    Bot.HandleIncomingFromLocal(packet);
                }
            }
            else
            {
                if (_localReassembler.TryAcceptFrame(item.SenderId, item.Frame, item.Frame.Length, out var packet))
                {
                    HandleIncomingFromBot(packet);
                }
            }
        }

        private void HandleIncomingFromBot(PvPPacket packet)
        {
            TotalPacketsReceived++;

            switch (packet.Type)
            {
                case PvPPacketType.Ping:
                    SendPacket(PvPPacketType.Pong, packet.Payload);
                    break;

                case PvPPacketType.Pong:
                    if (packet.Payload.Length >= 8)
                    {
                        long sentTicks = BitConverter.ToInt64(packet.Payload, 0);
                        LastPingMs = Math.Max(0, (int)TimeSpan.FromTicks(DateTime.UtcNow.Ticks - sentTicks).TotalMilliseconds);
                        AddLog($"Pong from {Config.BotName}: {LastPingMs} ms RTT");
                    }
                    break;

                case PvPPacketType.Handshake:
                    AddLog($"Handshake OK with {Config.BotName}: {packet.GetPayloadAsUtf8()}");
                    break;

                case PvPPacketType.ChatMessage:
                    AddLog($"[{Config.BotName}] {packet.GetPayloadAsUtf8()}");
                    break;

                case PvPPacketType.ReadyState:
                    AddLog($"[{Config.BotName}] ReadyState: {packet.GetPayloadAsUtf8()}");
                    break;

                case PvPPacketType.KingdomSnapshot:
                    VerifyReceivedSnapshotForLog(packet);
                    break;

                case PvPPacketType.Disconnect:
                    AddLog($"{Config.BotName} disconnected.");
                    Disconnect();
                    break;
            }

            try
            {
                OnPacketReceived?.Invoke(packet);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[SoloLoopbackTransport] OnPacketReceived listener threw: {ex}");
            }
        }

        private void VerifyReceivedSnapshotForLog(PvPPacket packet)
        {
            string json = packet.GetPayloadAsUtf8();
            if (SnapshotSerializer.TryDeserializeAndValidate(json, out var snap, out string err))
            {
                AddLog($"RX Snapshot VALID ({packet.Payload.Length}B): {SnapshotSerializer.DescribeSnapshot(snap)}");
            }
            else
            {
                AddLog($"RX Snapshot ({packet.Payload.Length}B) validation note: {err}");
            }
        }

        private void SetState(PvPConnectionState state)
        {
            if (State == state) return;
            State = state;
            OnStateChanged?.Invoke(state);
        }
    }
}
#endif

