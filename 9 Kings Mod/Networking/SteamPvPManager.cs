using System;
using System.Collections.Generic;
using System.Text;

namespace _9_Kings_Mod.Networking
{
    public enum PvPConnectionState
    {
        Disconnected,
        CreatingLobby,
        JoiningLobby,
        InLobbyWaitingForOpponent,
        Connected
    }

    public sealed class FriendLobbyInfo
    {
        public ulong FriendSteamId { get; init; }
        public string FriendName { get; init; } = string.Empty;
        public ulong LobbyId { get; init; }
        public string ModVersion { get; init; } = string.Empty;
    }

    /// <summary>
    /// Manages a Steam 1v1 Lobby (Host / Invite / Join Friend) and reliable P2P packet exchange,
    /// enforcing strict Nine Kings 1v1 PvP mod GUID + version verification on join and handshake.
    /// </summary>
    public sealed class SteamPvPManager : IPvPTransport
    {
        public static SteamPvPManager Instance { get; } = new SteamPvPManager();

        private const int P2PChannel = 0;
        private const string LobbyTagKey = "ninekings_pvp";
        private const string LobbyTagValue = "1";
        private const string LobbyModGuidKey = "mod_guid";
        private const string LobbyVersionKey = "mod_version";
        private const string LobbyHostNameKey = "host_name";
        private const double HandshakeTimeoutSeconds = 10.0;

        public string TransportName => "Steam P2P";
        public PvPConnectionState State { get; private set; } = PvPConnectionState.Disconnected;
        public ulong LocalSteamId { get; private set; }
        public ulong LocalId => LocalSteamId;
        public string LocalName { get; private set; } = string.Empty;
        public ulong CurrentLobbyId { get; private set; }
        public ulong OpponentSteamId { get; private set; }
        public ulong OpponentId => OpponentSteamId;
        public string OpponentName { get; private set; } = string.Empty;
        public string OpponentVersion { get; private set; } = string.Empty;
        public bool IsHost => CurrentLobbyId != 0 && LocalSteamId != 0 && SteamNative.GetLobbyOwner(CurrentLobbyId) == LocalSteamId;
        public bool HandshakeComplete { get; private set; }
        public bool IsVersionVerified => State == PvPConnectionState.Connected && HandshakeComplete && string.IsNullOrEmpty(LastRejectReason);
        public string LastRejectReason { get; private set; } = string.Empty;
        public int LastPingMs { get; private set; } = -1;

        public void ClearRejectReason() => LastRejectReason = string.Empty;
        public void Disconnect() => LeaveLobby();

        public IReadOnlyList<string> RecentLogs => _recentLogs;
        public IReadOnlyList<FriendLobbyInfo> FriendLobbies => _friendLobbies;

        // Events for Milestone 4 gameplay integration
        public event Action<PvPConnectionState> OnStateChanged;
        public event Action<ulong, string> OnOpponentJoined;
        public event Action<ulong> OnOpponentLeft;
        public event Action<PvPPacket> OnPacketReceived;

        private readonly PvPPacketReassembler _reassembler = new();
        private readonly List<string> _recentLogs = new();
        private readonly List<FriendLobbyInfo> _friendLobbies = new();

        private bool _initialized;
        private uint _nextSequenceId = 1;
        private byte[] _recvBuffer = new byte[64 * 1024];
        private DateTime _lastPruneUtc = DateTime.UtcNow;
        private DateTime _handshakeSentUtc = DateTime.MinValue;

        private SteamPvPManager() { }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            SteamNative.RegisterCallback<SteamNative.GameLobbyJoinRequested_t>(
                SteamNative.k_iCallback_GameLobbyJoinRequested,
                OnGameLobbyJoinRequested);

            SteamNative.RegisterCallback<SteamNative.LobbyChatUpdate_t>(
                SteamNative.k_iCallback_LobbyChatUpdate,
                OnLobbyChatUpdate);

            SteamNative.RegisterCallback<SteamNative.LobbyDataUpdate_t>(
                SteamNative.k_iCallback_LobbyDataUpdate,
                OnLobbyDataUpdate);

            SteamNative.RegisterCallback<SteamNative.P2PSessionRequest_t>(
                SteamNative.k_iCallback_P2PSessionRequest,
                OnP2PSessionRequest);

            SteamNative.RegisterCallback<SteamNative.P2PSessionConnectFail_t>(
                SteamNative.k_iCallback_P2PSessionConnectFail,
                OnP2PSessionConnectFail);

            AddLog("SteamPvPManager initialized. Waiting for Steam API...");
        }

        public void Update()
        {
            if (!_initialized) return;

            if (LocalSteamId == 0 && SteamNative.IsSteamReady)
            {
                LocalSteamId = SteamNative.GetLocalSteamId();
                LocalName = SteamNative.GetLocalPersonaName();
                SteamNative.AllowP2PPacketRelay(true);
                AddLog($"Steam ready: {LocalName} ({LocalSteamId})");
            }

            if (LocalSteamId == 0) return;

            PollIncomingPackets();

            var now = DateTime.UtcNow;
            if ((now - _lastPruneUtc).TotalSeconds >= 10)
            {
                _lastPruneUtc = now;
                _reassembler.PruneStale(TimeSpan.FromSeconds(30));
            }

            // Enforce handshake timeout if a peer joined without Nine Kings 1v1 PvP or failed to verify
            if (State == PvPConnectionState.Connected &&
                !HandshakeComplete &&
                _handshakeSentUtc != DateTime.MinValue &&
                (now - _handshakeSentUtc).TotalSeconds >= HandshakeTimeoutSeconds)
            {
                string reason = $"{OpponentName} did not verify Nine Kings 1v1 PvP v{MyPluginInfo.PLUGIN_VERSION} (mod missing or outdated).";
                AddLog($"VERIFICATION TIMEOUT: {reason}");
                _handshakeSentUtc = DateTime.MinValue;
                if (IsHost)
                {
                    LastRejectReason = reason;
                    HandleOpponentRemoved(OpponentSteamId);
                }
                else
                {
                    RejectAndLeaveLobby(reason);
                }
            }
        }

        // ---- Lobby Lifecycle ----

        public void HostLobby(bool friendsOnly = true)
        {
            if (!EnsureSteamReady()) return;

            LastRejectReason = string.Empty;

            if (CurrentLobbyId != 0)
                LeaveLobby();

            SetState(PvPConnectionState.CreatingLobby);
            int lobbyType = friendsOnly ? SteamNative.k_ELobbyTypeFriendsOnly : SteamNative.k_ELobbyTypePublic;
            ulong callHandle = SteamNative.CreateLobby(lobbyType, 2);

            if (callHandle == 0)
            {
                AddLog("CreateLobby failed immediately (handle == 0).");
                SetState(PvPConnectionState.Disconnected);
                return;
            }

            AddLog("Creating 1v1 Steam lobby...");
            SteamNative.RegisterCallResult<SteamNative.LobbyCreated_t>(
                callHandle,
                SteamNative.k_iCallback_LobbyCreated,
                OnLobbyCreated);
        }

        public void JoinLobby(ulong lobbyId)
        {
            if (!EnsureSteamReady()) return;
            if (lobbyId == 0)
            {
                AddLog("Cannot join invalid lobby ID 0.");
                return;
            }

            LastRejectReason = string.Empty;

            if (CurrentLobbyId != 0)
                LeaveLobby();

            SetState(PvPConnectionState.JoiningLobby);
            ulong callHandle = SteamNative.JoinLobby(lobbyId);
            if (callHandle == 0)
            {
                AddLog($"JoinLobby({lobbyId}) failed immediately.");
                SetState(PvPConnectionState.Disconnected);
                return;
            }

            AddLog($"Joining lobby {lobbyId}...");
            SteamNative.RegisterCallResult<SteamNative.LobbyEnter_t>(
                callHandle,
                SteamNative.k_iCallback_LobbyEnter,
                OnLobbyEntered);
        }

        public void OpenInviteOverlay()
        {
            if (CurrentLobbyId == 0)
            {
                AddLog("Host or join a lobby before inviting a friend.");
                return;
            }

            SteamNative.OpenInviteOverlay(CurrentLobbyId);
            AddLog("Opened Steam Friend Invite overlay.");
        }

        public void RefreshFriendLobbies()
        {
            _friendLobbies.Clear();
            if (!EnsureSteamReady()) return;

            int count = SteamNative.GetFriendCount(SteamNative.k_EFriendFlagImmediate);
            for (int i = 0; i < count; i++)
            {
                ulong friendId = SteamNative.GetFriendByIndex(i, SteamNative.k_EFriendFlagImmediate);
                if (friendId == 0) continue;

                if (SteamNative.GetFriendGamePlayed(friendId, out var gameInfo) && gameInfo.m_steamIDLobby != 0)
                {
                    string cachedVer = SteamNative.GetLobbyData(gameInfo.m_steamIDLobby, LobbyVersionKey) ?? string.Empty;
                    _friendLobbies.Add(new FriendLobbyInfo
                    {
                        FriendSteamId = friendId,
                        FriendName = SteamNative.GetFriendPersonaName(friendId),
                        LobbyId = gameInfo.m_steamIDLobby,
                        ModVersion = cachedVer
                    });
                }
            }

            AddLog($"Found {_friendLobbies.Count} friend(s) in a Steam lobby.");
        }

        public void LeaveLobby()
        {
            if (OpponentSteamId != 0)
            {
                SendPacket(PvPPacketType.Disconnect, Array.Empty<byte>());
                SteamNative.CloseP2PSessionWithUser(OpponentSteamId);
            }

            if (CurrentLobbyId != 0)
            {
                AddLog($"Leaving lobby {CurrentLobbyId}.");
                SteamNative.LeaveLobby(CurrentLobbyId);
            }

            ulong prevOpponent = OpponentSteamId;
            CurrentLobbyId = 0;
            OpponentSteamId = 0;
            OpponentName = string.Empty;
            OpponentVersion = string.Empty;
            HandshakeComplete = false;
            _handshakeSentUtc = DateTime.MinValue;
            LastPingMs = -1;
            _reassembler.Clear();

            SetState(PvPConnectionState.Disconnected);
            if (prevOpponent != 0)
                OnOpponentLeft?.Invoke(prevOpponent);
        }

        // ---- P2P Packet Sending & Receiving ----

        public bool SendPacket(PvPPacketType type, byte[] payload, bool compress = false)
        {
            if (OpponentSteamId == 0)
            {
                AddLog($"Cannot send {type}: no opponent connected.");
                return false;
            }

            uint seq = _nextSequenceId++;
            var frames = PvPPacketCodec.Encode(type, seq, payload, compress);
            for (int i = 0; i < frames.Count; i++)
            {
                bool ok = SteamNative.SendP2PPacket(
                    OpponentSteamId,
                    frames[i],
                    frames[i].Length,
                    SteamNative.k_EP2PSendReliable,
                    P2PChannel);

                if (!ok)
                {
                    AddLog($"SendP2PPacket failed for {type} chunk {i + 1}/{frames.Count}.");
                    return false;
                }
            }

            return true;
        }

        public bool SendText(PvPPacketType type, string text, bool compress = false)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            return SendPacket(type, bytes, compress);
        }

        public bool SendPing()
        {
            long ticks = DateTime.UtcNow.Ticks;
            return SendPacket(PvPPacketType.Ping, BitConverter.GetBytes(ticks));
        }

        private void SendHandshake()
        {
            _handshakeSentUtc = DateTime.UtcNow;
            string info = $"{MyPluginInfo.PLUGIN_GUID}|{MyPluginInfo.PLUGIN_VERSION}|{LocalName}";
            SendText(PvPPacketType.Handshake, info);
        }

        private void PollIncomingPackets()
        {
            int processedThisFrame = 0;
            while (processedThisFrame < 64 && SteamNative.IsP2PPacketAvailable(out uint msgSize, P2PChannel))
            {
                processedThisFrame++;
                if (msgSize == 0) break;

                if (msgSize > PvPPacketCodec.MaxWireFrameBytes)
                {
                    // Drain and discard oversized frame without growing _recvBuffer unboundedly
                    byte[] discard = new byte[Math.Min(msgSize, 65536U)];
                    SteamNative.ReadP2PPacket(discard, out _, out ulong badSender, P2PChannel);
                    AddLog($"Dropped oversized P2P frame ({msgSize} bytes) from {badSender}.");
                    continue;
                }

                if (_recvBuffer.Length < msgSize)
                    _recvBuffer = new byte[Math.Min(PvPPacketCodec.MaxWireFrameBytes, (int)Math.Max(msgSize, (uint)_recvBuffer.Length * 2))];

                if (!SteamNative.ReadP2PPacket(_recvBuffer, out uint bytesRead, out ulong senderId, P2PChannel))
                    break;

                if (OpponentSteamId == 0 || senderId != OpponentSteamId)
                {
                    AddLog($"Ignored P2P packet from non-opponent {senderId}.");
                    continue;
                }

                if (_reassembler.TryAcceptFrame(senderId, _recvBuffer, (int)bytesRead, out var packet))
                {
                    HandleCompletedPacket(packet);
                }
            }
        }

        private void HandleCompletedPacket(PvPPacket packet)
        {
            // Strict pre-verification gate: reject all gameplay/chat packets until Handshake verifies mod GUID + version
            bool isPreAuthAllowed =
                packet.Type == PvPPacketType.Handshake ||
                packet.Type == PvPPacketType.Ping ||
                packet.Type == PvPPacketType.Pong ||
                packet.Type == PvPPacketType.Disconnect;

            if (!isPreAuthAllowed && !IsVersionVerified)
            {
                AddLog($"Dropped unverified {packet.Type} packet before version handshake completed.");
                return;
            }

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
                        AddLog($"Pong received: {LastPingMs} ms RTT");
                    }
                    break;

                case PvPPacketType.Handshake:
                    HandleHandshakeVerification(packet.GetPayloadAsUtf8());
                    return; // Handshake is handled internally; don't forward unverified handshake payloads

                case PvPPacketType.ChatMessage:
                    string chat = packet.GetPayloadAsUtf8().Replace('\r', ' ').Replace('\n', ' ');
                    if (chat.Length > 200) chat = chat.Substring(0, 200);
                    AddLog($"[Opponent] {chat}");
                    break;

                case PvPPacketType.KingdomSnapshot:
                    AddLog($"Received KingdomSnapshot packet ({packet.Payload.Length} bytes, seq={packet.SequenceId})");
                    break;

                case PvPPacketType.Disconnect:
                    AddLog($"{OpponentName} sent Disconnect.");
                    HandleOpponentRemoved(OpponentSteamId);
                    break;
            }

            try
            {
                OnPacketReceived?.Invoke(packet);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[SteamPvPManager] OnPacketReceived listener threw: {ex}");
            }
        }

        // ---- Steam Callbacks ----

        private void OnLobbyCreated(SteamNative.LobbyCreated_t data, bool ioFailure)
        {
            if (ioFailure || data.m_eResult != 1 || data.m_ulSteamIDLobby == 0)
            {
                AddLog($"CreateLobby failed (ioFailure={ioFailure}, result={data.m_eResult}).");
                SetState(PvPConnectionState.Disconnected);
                return;
            }

            CurrentLobbyId = data.m_ulSteamIDLobby;
            SteamNative.SetLobbyData(CurrentLobbyId, LobbyTagKey, LobbyTagValue);
            SteamNative.SetLobbyData(CurrentLobbyId, LobbyModGuidKey, MyPluginInfo.PLUGIN_GUID);
            SteamNative.SetLobbyData(CurrentLobbyId, LobbyVersionKey, MyPluginInfo.PLUGIN_VERSION);
            SteamNative.SetLobbyData(CurrentLobbyId, LobbyHostNameKey, LocalName);
            SteamNative.SetLobbyJoinable(CurrentLobbyId, true);

            SetState(PvPConnectionState.InLobbyWaitingForOpponent);
            AddLog($"Hosted 1v1 lobby: {CurrentLobbyId} (v{MyPluginInfo.PLUGIN_VERSION}, waiting for friend)");
        }

        private void OnLobbyEntered(SteamNative.LobbyEnter_t data, bool ioFailure)
        {
            if (ioFailure || data.m_EChatRoomEnterResponse != SteamNative.k_EChatRoomEnterResponseSuccess || data.m_ulSteamIDLobby == 0)
            {
                AddLog($"JoinLobby failed (ioFailure={ioFailure}, response={data.m_EChatRoomEnterResponse}).");
                SetState(PvPConnectionState.Disconnected);
                return;
            }

            CurrentLobbyId = data.m_ulSteamIDLobby;
            AddLog($"Joined lobby {CurrentLobbyId}. Verifying mod & version...");

            // Immediate pre-check against lobby metadata (rejects mismatched versions before P2P setup)
            if (!VerifyJoinedLobbyMetadata(CurrentLobbyId, strictMissingCheck: false))
                return;

            RefreshLobbyMembers();
        }

        private void OnGameLobbyJoinRequested(SteamNative.GameLobbyJoinRequested_t data)
        {
            string friendName = SteamNative.GetFriendPersonaName(data.m_steamIDFriend);
            AddLog($"Steam invite accepted from {friendName} -> joining lobby {data.m_steamIDLobby}");
            JoinLobby(data.m_steamIDLobby);
        }

        private void OnLobbyChatUpdate(SteamNative.LobbyChatUpdate_t data)
        {
            if (data.m_ulSteamIDLobby != CurrentLobbyId) return;

            uint change = data.m_rgfChatMemberStateChange;
            if ((change & SteamNative.k_EChatMemberStateChangeEntered) != 0)
            {
                AddLog($"Player joined lobby: {SteamNative.GetFriendPersonaName(data.m_ulSteamIDUserChanged)}");
                RefreshLobbyMembers();
            }
            else if ((change & (SteamNative.k_EChatMemberStateChangeLeft |
                                SteamNative.k_EChatMemberStateChangeDisconnected |
                                SteamNative.k_EChatMemberStateChangeKicked |
                                SteamNative.k_EChatMemberStateChangeBanned)) != 0)
            {
                if (data.m_ulSteamIDUserChanged == OpponentSteamId)
                {
                    AddLog($"Opponent left lobby ({OpponentName}).");
                    HandleOpponentRemoved(OpponentSteamId);
                }
            }
        }

        private void OnLobbyDataUpdate(SteamNative.LobbyDataUpdate_t data)
        {
            if (data.m_ulSteamIDLobby != CurrentLobbyId || data.m_bSuccess == 0) return;
            VerifyJoinedLobbyMetadata(CurrentLobbyId, strictMissingCheck: true);
        }

        /// <summary>
        /// Verifies that a joined Steam lobby belongs to Nine Kings 1v1 PvP (matching mod GUID)
        /// and is running the exact same plugin version. Rejects and leaves immediately on mismatch.
        /// </summary>
        private bool VerifyJoinedLobbyMetadata(ulong lobbyId, bool strictMissingCheck)
        {
            if (lobbyId == 0 || IsHost) return true;

            string tag = SteamNative.GetLobbyData(lobbyId, LobbyTagKey) ?? string.Empty;
            string modGuid = SteamNative.GetLobbyData(lobbyId, LobbyModGuidKey) ?? string.Empty;
            string modVersion = SteamNative.GetLobbyData(lobbyId, LobbyVersionKey) ?? string.Empty;

            if (strictMissingCheck && !string.Equals(tag, LobbyTagValue, StringComparison.Ordinal))
            {
                RejectAndLeaveLobby("Incompatible lobby: host is not running Nine Kings 1v1 PvP.");
                return false;
            }

            if (!string.IsNullOrEmpty(tag) && !string.Equals(tag, LobbyTagValue, StringComparison.Ordinal))
            {
                RejectAndLeaveLobby("Incompatible lobby: host is not running Nine Kings 1v1 PvP.");
                return false;
            }

            if (!string.IsNullOrEmpty(modGuid) && !string.Equals(modGuid, MyPluginInfo.PLUGIN_GUID, StringComparison.Ordinal))
            {
                RejectAndLeaveLobby("Incompatible lobby: different mod detected.");
                return false;
            }

            if (!string.IsNullOrEmpty(modVersion) && !string.Equals(modVersion, MyPluginInfo.PLUGIN_VERSION, StringComparison.Ordinal))
            {
                RejectAndLeaveLobby($"Version mismatch! Host has v{modVersion}, you have v{MyPluginInfo.PLUGIN_VERSION}. Both players must match.");
                return false;
            }

            return true;
        }

        private void HandleHandshakeVerification(string payload)
        {
            string raw = payload ?? string.Empty;
            string[] parts = raw.Split('|');

            string remoteGuid = string.Empty;
            string remoteVersion = string.Empty;

            if (parts.Length >= 3)
            {
                remoteGuid = parts[0].Trim();
                remoteVersion = parts[1].Trim();
            }
            else if (parts.Length == 2)
            {
                // Legacy pre-0.2.0 format ("version|name") without mod GUID
                remoteVersion = parts[0].Trim();
            }

            bool guidMatches = string.Equals(remoteGuid, MyPluginInfo.PLUGIN_GUID, StringComparison.Ordinal);
            bool versionMatches = string.Equals(remoteVersion, MyPluginInfo.PLUGIN_VERSION, StringComparison.Ordinal);

            if (!guidMatches || !versionMatches)
            {
                string reason;
                if (!string.IsNullOrEmpty(remoteVersion) && !versionMatches)
                {
                    reason = $"Version mismatch! {OpponentName} has v{remoteVersion}, you have v{MyPluginInfo.PLUGIN_VERSION}. Both players must match.";
                }
                else if (string.IsNullOrEmpty(remoteGuid) && !string.IsNullOrEmpty(remoteVersion))
                {
                    reason = $"Version mismatch! {OpponentName} has older v{remoteVersion}, you have v{MyPluginInfo.PLUGIN_VERSION}.";
                }
                else
                {
                    reason = $"Incompatible mod! {OpponentName} is not running Nine Kings 1v1 PvP v{MyPluginInfo.PLUGIN_VERSION}.";
                }

                AddLog($"HANDSHAKE REJECTED: {reason} (raw='{raw}')");
                if (IsHost)
                {
                    LastRejectReason = reason;
                    HandleOpponentRemoved(OpponentSteamId);
                }
                else
                {
                    RejectAndLeaveLobby(reason);
                }
                return;
            }

            OpponentVersion = remoteVersion;
            HandshakeComplete = true;
            _handshakeSentUtc = DateTime.MinValue;
            LastRejectReason = string.Empty;
            AddLog($"Verified {OpponentName} on Nine Kings 1v1 PvP v{remoteVersion}!");

            // Notify listeners cleanly now that the peer is verified (e.g. Host pushes MatchConfig)
            OnOpponentJoined?.Invoke(OpponentSteamId, OpponentName);
        }

        private void RejectAndLeaveLobby(string reason)
        {
            AddLog($"REJECTED: {reason}");
            LastRejectReason = reason;
            LeaveLobby();
        }

        private void OnP2PSessionRequest(SteamNative.P2PSessionRequest_t data)
        {
            // Only accept P2P sessions from our active 1v1 lobby opponent
            if (CurrentLobbyId != 0 && IsMemberOfCurrentLobby(data.m_steamIDRemote))
            {
                SteamNative.AcceptP2PSessionWithUser(data.m_steamIDRemote);
                AddLog($"Accepted P2P session with {SteamNative.GetFriendPersonaName(data.m_steamIDRemote)}");

                if (OpponentSteamId == 0)
                    SetOpponent(data.m_steamIDRemote);
            }
            else
            {
                AddLog($"Rejected unsolicited P2P session from {data.m_steamIDRemote}");
            }
        }

        private void OnP2PSessionConnectFail(SteamNative.P2PSessionConnectFail_t data)
        {
            AddLog($"P2P session error with {data.m_steamIDRemote}: code={data.m_eP2PSessionError}");
        }

        // ---- Internal Helpers ----

        private void RefreshLobbyMembers()
        {
            if (CurrentLobbyId == 0) return;

            int count = SteamNative.GetNumLobbyMembers(CurrentLobbyId);
            ulong foundOpponent = 0;

            for (int i = 0; i < count; i++)
            {
                ulong memberId = SteamNative.GetLobbyMemberByIndex(CurrentLobbyId, i);
                if (memberId != 0 && memberId != LocalSteamId)
                {
                    foundOpponent = memberId;
                    break;
                }
            }

            if (foundOpponent != 0)
            {
                SetOpponent(foundOpponent);
            }
            else
            {
                SetState(PvPConnectionState.InLobbyWaitingForOpponent);
            }
        }

        private void SetOpponent(ulong opponentId)
        {
            if (OpponentSteamId == opponentId && State == PvPConnectionState.Connected)
                return;

            OpponentSteamId = opponentId;
            OpponentName = SteamNative.GetFriendPersonaName(opponentId);
            OpponentVersion = string.Empty;
            HandshakeComplete = false;
            LastPingMs = -1;

            SteamNative.AcceptP2PSessionWithUser(opponentId);
            SetState(PvPConnectionState.Connected);

            AddLog($"Connected to opponent: {OpponentName} ({OpponentSteamId}) - verifying version...");
            SendHandshake();
            SendPing();
        }

        private void HandleOpponentRemoved(ulong opponentId)
        {
            if (opponentId != 0)
                SteamNative.CloseP2PSessionWithUser(opponentId);

            OpponentSteamId = 0;
            OpponentName = string.Empty;
            OpponentVersion = string.Empty;
            HandshakeComplete = false;
            _handshakeSentUtc = DateTime.MinValue;
            LastPingMs = -1;
            _reassembler.Clear();

            SetState(CurrentLobbyId != 0 ? PvPConnectionState.InLobbyWaitingForOpponent : PvPConnectionState.Disconnected);
            OnOpponentLeft?.Invoke(opponentId);
        }

        private bool IsMemberOfCurrentLobby(ulong steamId)
        {
            if (CurrentLobbyId == 0 || steamId == 0 || steamId == LocalSteamId) return false;
            int count = SteamNative.GetNumLobbyMembers(CurrentLobbyId);
            for (int i = 0; i < count; i++)
            {
                if (SteamNative.GetLobbyMemberByIndex(CurrentLobbyId, i) == steamId)
                    return true;
            }
            return false;
        }

        private bool EnsureSteamReady()
        {
            if (SteamNative.IsSteamReady)
            {
                if (LocalSteamId == 0)
                {
                    LocalSteamId = SteamNative.GetLocalSteamId();
                    LocalName = SteamNative.GetLocalPersonaName();
                }
                return LocalSteamId != 0;
            }

            AddLog("Steam is not initialized yet. Wait until the game finishes loading.");
            return false;
        }

        private void SetState(PvPConnectionState newState)
        {
            if (State == newState) return;
            State = newState;
            OnStateChanged?.Invoke(newState);
        }

        private void AddLog(string message)
        {
            string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
            Plugin.Log?.LogInfo($"[PvP] {message}");
            _recentLogs.Add(entry);
            if (_recentLogs.Count > 25)
                _recentLogs.RemoveAt(0);
        }
    }
}
