using System;
using System.Collections.Generic;

namespace _9_Kings_Mod.Networking
{
    /// <summary>
    /// Minimal transport abstraction used by PvP gameplay systems (Milestone 4+).
    /// Production uses SteamPvPManager; isolated test suites can swap in a local
    /// loopback transport without coupling gameplay or Steam code to test logic.
    /// </summary>
    public interface IPvPTransport
    {
        string TransportName { get; }
        PvPConnectionState State { get; }
        bool IsHost { get; }
        ulong LocalId { get; }
        string LocalName { get; }
        ulong OpponentId { get; }
        string OpponentName { get; }
        int LastPingMs { get; }
        IReadOnlyList<string> RecentLogs { get; }

        event Action<PvPConnectionState> OnStateChanged;
        event Action<ulong, string> OnOpponentJoined;
        event Action<ulong> OnOpponentLeft;
        event Action<PvPPacket> OnPacketReceived;

        bool SendPacket(PvPPacketType type, byte[] payload, bool compress = false);
        bool SendText(PvPPacketType type, string text, bool compress = false);
        bool SendPing();
        void Disconnect();
    }

    /// <summary>
    /// Single indirection point for the active PvP transport.
    /// Defaults to SteamPvPManager.Instance unless a test harness sets an override.
    /// </summary>
    public static class PvPTransportHost
    {
        private static IPvPTransport _override;

        public static IPvPTransport Active => _override ?? SteamPvPManager.Instance;
        public static bool IsOverridden => _override != null;

        public static event Action<IPvPTransport> OnActiveTransportChanged;

        public static void SetOverride(IPvPTransport transport)
        {
            if (ReferenceEquals(_override, transport)) return;
            _override = transport;
            Plugin.Log?.LogInfo($"[PvPTransportHost] Active transport -> {Active.TransportName}");
            OnActiveTransportChanged?.Invoke(Active);
        }

        public static void ClearOverride()
        {
            if (_override == null) return;
            _override = null;
            Plugin.Log?.LogInfo($"[PvPTransportHost] Active transport restored -> {Active.TransportName}");
            OnActiveTransportChanged?.Invoke(Active);
        }
    }
}

