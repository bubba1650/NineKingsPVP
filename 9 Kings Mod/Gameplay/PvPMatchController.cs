using System;
using System.Collections.Generic;
using Core;
using Core.Entities;
using Core.Kingdoms;
using Gameplay;
using GameplayInterface;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingSelectionUI;
using MultiplayerSystems;
using StalemateSystem;
using _9_Kings_Mod.Networking;

namespace _9_Kings_Mod.Gameplay
{
    public enum PvPTurnPhase
    {
        Idle,
        PvEBuilding,
        PvEInBattle,
        ClashWaitingForOpponent,
        ClashReadyToStart,
        ClashInBattle,
        MatchOver
    }

    public enum PvPMatchOutcome
    {
        None,
        Victory,
        Defeat,
        Draw
    }

    public readonly struct ClashHistoryEntry
    {
        public int Wave { get; }
        public bool LocalWon { get; }
        public bool OpponentWon { get; }
        public float LocalDuration { get; }
        public float OpponentDuration { get; }
        public int LocalHeartsAfter { get; }
        public int OpponentHeartsAfter { get; }
        public string Summary { get; }

        public ClashHistoryEntry(
            int wave,
            bool localWon,
            bool opponentWon,
            float localDuration,
            float opponentDuration,
            int localHeartsAfter,
            int opponentHeartsAfter,
            string summary)
        {
            Wave = wave;
            LocalWon = localWon;
            OpponentWon = opponentWon;
            LocalDuration = localDuration;
            OpponentDuration = opponentDuration;
            LocalHeartsAfter = localHeartsAfter;
            OpponentHeartsAfter = opponentHeartsAfter;
            Summary = summary;
        }
    }

    /// <summary>
    /// Core 1v1 PvP match coordinator over PvPTransportHost.Active.
    /// Owns match state, Host-authoritative rules sync, wave-keyed packet routing, pre-match
    /// buffering, Round Arbiter, and Match Over / Rematch lifecycle, delegating specialized
    /// gameplay mechanics to focused subsystems:
    /// - ClashBoardManager (board rebuild, despawn, visibility, leftover PvE cleanup)
    /// - ClashCastleAutoAim (1.5s hold, Smart Cluster+Lead targeting, CastleBase.Instance guard)
    /// - ClashCombatGuards (duplicate StartCombat guard, stalemate gate, diagnostics)
    /// - PvEShopPenaltyController (1-card / no-reroll shop penalty on PvE defeat)
    /// - ClashControlOverrides (symmetric Auto-Attack & Clash Auto-1x Speed)
    /// </summary>
    public sealed class PvPMatchController
    {
        public static PvPMatchController Instance { get; } = new PvPMatchController();

        public const int SyntheticOpponentPlayerId = 9001;

        private static readonly string[] FallbackDifficultyNames =
        {
            "Peasant", "Squire", "Knight", "Lord", "Baron", "Count", "Duke", "Prince", "King"
        };

        // Focused gameplay subsystems
        private readonly ClashCastleAutoAim _castleAutoAim = new();
        private readonly ClashCombatGuards _combatGuards = new();
        private readonly PvEShopPenaltyController _shopPenalty = new();
        private readonly PvPKingPoolManager _kingPool = new();
        private readonly ClashControlOverrides _controlOverrides = new();
        private readonly ClashBoardManager _boardManager;

        public PvPMatchRules Rules { get; } = new PvPMatchRules();
        public bool IsPvPModeArmed { get; private set; }

        /// <summary>Local QoL preference: automatic speed during PvP Clashes (1x / 2x / OFF).</summary>
        public ClashAutoSpeedMode ClashAutoSpeedMode
        {
            get => _controlOverrides.AutoSpeedMode;
            set => _controlOverrides.AutoSpeedMode = value;
        }
        public string ClashAutoSpeedLabel => _controlOverrides.AutoSpeedDisplayLabel;
        public void CycleClashAutoSpeedMode() => _controlOverrides.CycleAutoSpeedMode();

        public bool IsMatchActive { get; private set; }
        public PvPTurnPhase TurnPhase { get; private set; } = PvPTurnPhase.Idle;
        public PvPMatchOutcome MatchOutcome { get; private set; } = PvPMatchOutcome.None;

        public int SharedSeed => Rules.SharedSeed;
        public int CurrentWaveNumber { get; private set; }
        public bool IsCurrentWaveClash => IsMatchActive && Rules.IsClashWave(CurrentWaveNumber);

        public int LocalHearts { get; private set; } = 5;
        public int OpponentHearts { get; private set; } = 5;
        public int ClashesCompleted { get; private set; }
        public string LastClashSummary { get; private set; } = string.Empty;
        public string MatchOverReason { get; private set; } = string.Empty;
        public bool OpponentWantsRematch { get; private set; }
        public bool LocalRequestedRematch { get; private set; }
        public IReadOnlyList<ClashHistoryEntry> ClashHistory => _clashHistory;
        private readonly List<ClashHistoryEntry> _clashHistory = new();

        public bool LocalReady { get; private set; }
        public bool OpponentReady => _opponentReadyWaves.Contains(CurrentWaveNumber);
        public bool HasOpponentSnapshotForTurn => _opponentSnapshotsByWave.ContainsKey(CurrentWaveNumber);
        public string LatestOpponentSnapshotSummary { get; private set; } = string.Empty;
        public string StatusBanner { get; private set; } = string.Empty;

        // Prominent non-blocking Clash Result Toast
        public string ClashToastTitle { get; private set; } = string.Empty;
        public string ClashToastSubtitle { get; private set; } = string.Empty;
        /// <summary>1 = Win (green), -1 = Loss (red), 2 = Draw/Neutral (gold), 0 = Waiting (blue/amber)</summary>
        public int ClashToastTone { get; private set; }
        public bool HasActiveClashToast => IsMatchActive && !string.IsNullOrEmpty(ClashToastTitle) && DateTime.UtcNow < _clashToastExpiresUtc;
        private DateTime _clashToastExpiresUtc = DateTime.MinValue;

        internal MultiplayerRunData SyntheticOpponentRun => _syntheticOpponentRun;
        internal MultiplayerGameSnapshots SyntheticOpponentSnapshots => _syntheticOpponentSnapshots;
        internal GameSnapshot ActiveOpponentSnapshot =>
            _activeClashSnapshot ?? (_opponentSnapshotsByWave.TryGetValue(CurrentWaveNumber, out var s) ? s : null);
        internal bool BypassTurnGateOnce { get; set; }
        internal bool SuppressPvELifeChange { get; private set; }

        /// <summary>
        /// True whenever a modded 1v1 PvP match is active, our synthetic session is still loaded,
        /// or we are within the 15-second post-match safety cooldown.
        /// </summary>
        public bool ShouldBlockOfficialServers
        {
            get
            {
                if (IsMatchActive) return true;
                if (DateTime.UtcNow < _serverShieldCooldownUntilUtc) return true;

                try
                {
                    var session = MultiplayerManager.Session;
                    if (session != null && session.TryGetDataByPlayerId(SyntheticOpponentPlayerId, out _))
                        return true;
                }
                catch
                {
                    // Ignore during domain/scene teardown
                }

                return false;
            }
        }

        private DateTime _serverShieldCooldownUntilUtc = DateTime.MinValue;
        private bool _savedDisableSubmitRun;
        private bool _hasSavedDisableSubmitRun;
        private float _savedStalemateStartMultiplayer;
        private bool _hasSavedStalemateStart;

        private IPvPTransport _boundTransport;
        private MultiplayerRunData _syntheticOpponentRun;
        private MultiplayerGameSnapshots _syntheticOpponentSnapshots;
        private GameSnapshot _activeClashSnapshot;

        // Wave-keyed sync & arbiter state (supports mismatched build speeds and long battles)
        private readonly Dictionary<int, GameSnapshot> _opponentSnapshotsByWave = new();
        private readonly HashSet<int> _opponentReadyWaves = new();
        private readonly Dictionary<int, PvPBattleReport> _localClashReportsByWave = new();
        private readonly Dictionary<int, PvPBattleReport> _opponentClashReportsByWave = new();
        private readonly HashSet<int> _resolvedClashWaves = new();

        // Pre-match buffer for 2-player launch / Rematch timing skew
        private string _pendingPreMatchOpponentKing;
        private readonly HashSet<int> _pendingPreMatchReadyWaves = new();
        private readonly List<string> _pendingPreMatchSnapshotJsons = new();

        private bool _resumeViaStartBattleButton;
        private bool _hasEnteredGameplayScene;
        private PvPBattleReport? _capturedClashReportForEndWave;
        private bool _capturedPvELossForEndWave;

        private readonly HashSet<string> _loggedExceptionTraces = new();
        private UnityEngine.Application.LogCallback _unityExceptionCallback;
        private bool _initialized;

        private PvPMatchController()
        {
            _boardManager = new ClashBoardManager(_castleAutoAim, _controlOverrides, _combatGuards);
            Rules.SharedSeed = new System.Random().Next(100000, 999999999);
        }

        public void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                UnityEngine.Application.SetStackTraceLogType(UnityEngine.LogType.Exception, UnityEngine.StackTraceLogType.ScriptOnly);
                _unityExceptionCallback = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<UnityEngine.Application.LogCallback>(
                    new Action<string, string, UnityEngine.LogType>(OnUnityLogReceived));
                UnityEngine.Application.add_logMessageReceived(_unityExceptionCallback);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] Exception trace hook warning: {ex.Message}");
            }

            PvPTransportHost.OnActiveTransportChanged += RebindTransport;
            RebindTransport(PvPTransportHost.Active);
            Plugin.Log?.LogInfo($"[PvPMatch] Initialized ({Rules.ModeDisplayName}, SharedSeed={Rules.SharedSeed}, Hearts={Rules.StartingHearts}).");
        }

        private void OnUnityLogReceived(string condition, string stackTrace, UnityEngine.LogType type)
        {
            if (type != UnityEngine.LogType.Exception && type != UnityEngine.LogType.Error)
                return;
            if (!IsMatchActive) return;

            string key = $"{condition}|{stackTrace}";
            if (_loggedExceptionTraces.Add(key))
            {
                Plugin.Log?.LogError($"[PvP-Diag] Unity Exception #{_loggedExceptionTraces.Count} (Wave {CurrentWaveNumber}, Phase={TurnPhase}): {condition}\n{stackTrace}");
            }
        }

        public void Update()
        {
            if (!_initialized) return;

            if (IsMatchActive)
            {
                if (Wave.Instance != null)
                {
                    _hasEnteredGameplayScene = true;
                    _castleAutoAim.EnsureLocalPlayerCastleInstanceIntact("Update");
                }
                else if (_hasEnteredGameplayScene)
                {
                    bool leftGameplayScene = Wave.Data == null;
                    if (!leftGameplayScene)
                    {
                        try
                        {
                            string activeScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
                            if (!string.IsNullOrEmpty(activeScene) &&
                                !string.Equals(activeScene, "Gameplay", StringComparison.OrdinalIgnoreCase))
                            {
                                leftGameplayScene = true;
                            }
                        }
                        catch { }
                    }

                    if (leftGameplayScene)
                    {
                        EndMatch("Returned to menu.");
                        return;
                    }
                }
            }

            _boardManager.Update(
                IsMatchActive,
                CurrentWaveNumber,
                Rules.ForceAutoAttackOnClash,
                _syntheticOpponentSnapshots,
                ResolveActiveClashSnapshot,
                LaunchClashCombatNow,
                UpdateStatusBanner);

            _combatGuards.Update(IsMatchActive, TurnPhase, CurrentWaveNumber);
        }

        // ---- Pre-Match Setup (Host Authoritative) ----

        private bool CanModifyMatchRules()
        {
            return _boundTransport == null ||
                   _boundTransport.State != PvPConnectionState.Connected ||
                   _boundTransport.IsHost;
        }

        public void SetPvPModeArmed(bool armed)
        {
            if (!CanModifyMatchRules()) return;
            IsPvPModeArmed = armed;
            UpdateStatusBanner();
            Plugin.Log?.LogInfo($"[PvPMatch] PvP Mode Armed = {armed} ({Rules.ModeDisplayName}, SharedSeed={Rules.SharedSeed})");

            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected && _boundTransport.IsHost)
                SendMatchConfig();
        }

        public void ToggleSharedSeed()
        {
            if (!CanModifyMatchRules()) return;
            Rules.UseSharedSeed = !Rules.UseSharedSeed;
            Plugin.Log?.LogInfo($"[PvPMatch] UseSharedSeed -> {Rules.UseSharedSeed} (SharedSeed={Rules.SharedSeed})");
            UpdateStatusBanner();

            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected && _boundTransport.IsHost)
                SendMatchConfig();
        }

        public void RerollSharedSeed()
        {
            if (!CanModifyMatchRules()) return;
            Rules.SharedSeed = new System.Random().Next(100000, 999999999);
            Plugin.Log?.LogInfo($"[PvPMatch] Shared Seed rerolled -> {Rules.SharedSeed}");
            UpdateStatusBanner();

            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected)
                SendMatchConfig();
        }

        public void CycleGameMode()
        {
            if (!CanModifyMatchRules()) return;
            Rules.Mode = Rules.Mode == PvPGameMode.BuildAndClash
                ? PvPGameMode.EveryYearDuel
                : PvPGameMode.BuildAndClash;
            Plugin.Log?.LogInfo($"[PvPMatch] Game Mode -> {Rules.ModeDisplayName}");
            UpdateStatusBanner();

            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected && _boundTransport.IsHost)
                SendMatchConfig();
        }

        public void ToggleTieBreaker()
        {
            if (!CanModifyMatchRules()) return;
            Rules.TieBreaker = Rules.TieBreaker == PvPTieBreakerMode.DrawOnDoubleWin
                ? PvPTieBreakerMode.FasterClearWins
                : PvPTieBreakerMode.DrawOnDoubleWin;
            Plugin.Log?.LogInfo($"[PvPMatch] Tie-Breaker -> {Rules.TieBreaker}");
            UpdateStatusBanner();

            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected && _boundTransport.IsHost)
                SendMatchConfig();
        }

        public void CyclePvEDifficulty()
        {
            if (!CanModifyMatchRules()) return;
            int maxIndex = FallbackDifficultyNames.Length - 1;
            try
            {
                var levels = Difficulty.DifficultySO.Instance?.Levels;
                if (levels != null && levels.Length > 0)
                {
                    maxIndex = Math.Min(levels.Length - 1, 8);
                    for (int i = 0; i < levels.Length; i++)
                    {
                        var lvl = levels[i];
                        if (lvl != null && string.Equals(lvl.Name, "Difficulty_King", StringComparison.OrdinalIgnoreCase))
                        {
                            maxIndex = i;
                            break;
                        }
                    }
                }
            }
            catch { }

            Rules.PvEDifficultyIndex = (Rules.PvEDifficultyIndex + 1) % (maxIndex + 1);
            Plugin.Log?.LogInfo($"[PvPMatch] Synced PvE Difficulty -> {GetSyncedDifficultyDisplayName()} (index={Rules.PvEDifficultyIndex})");
            UpdateStatusBanner();

            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected && _boundTransport.IsHost)
                SendMatchConfig();
        }

        public Difficulty.DifficultyLevelSO ResolveSyncedDifficulty()
        {
            try
            {
                var diffSo = Difficulty.DifficultySO.Instance;
                if (diffSo == null) return null;

                var levels = diffSo.Levels;
                if (levels != null && levels.Length > 0)
                {
                    int idx = Math.Clamp(Rules.PvEDifficultyIndex, 0, levels.Length - 1);
                    var level = diffSo.GetLevel(idx);
                    if (level != null) return level;
                }

                return diffSo.GetSelectedDifficulty();
            }
            catch
            {
                return null;
            }
        }

        public string GetSyncedDifficultyDisplayName()
        {
            try
            {
                var level = ResolveSyncedDifficulty();
                if (level != null && !string.IsNullOrEmpty(level.Name))
                {
                    string clean = level.Name.Replace("Difficulty_", string.Empty).Trim();
                    if (!string.IsNullOrEmpty(clean))
                        return clean;
                }
            }
            catch { }

            int idx = Math.Clamp(Rules.PvEDifficultyIndex, 0, FallbackDifficultyNames.Length - 1);
            return FallbackDifficultyNames[idx];
        }

        public void SendMatchConfig()
        {
            if (_boundTransport == null || _boundTransport.State != PvPConnectionState.Connected)
                return;

            _boundTransport.SendText(PvPPacketType.MatchConfig, Rules.Serialize(IsPvPModeArmed));
        }

        // ---- Match Lifecycle Hooks ----

        public bool ShouldInterceptNewGame()
        {
            if (!IsPvPModeArmed || _boundTransport == null || _boundTransport.State != PvPConnectionState.Connected)
                return false;

            // On live Steam P2P, require mod GUID + version handshake verification before launching a 1v1 match
            if (!PvPTransportHost.IsOverridden && !SteamPvPManager.Instance.IsVersionVerified)
                return false;

            return true;
        }

        public void PrepareSyntheticMultiplayerSession(
            string localPlayerKingName,
            Il2CppSystem.Collections.Generic.List<string> disabledKings = null)
        {
            IsMatchActive = true;
            MatchOutcome = PvPMatchOutcome.None;
            CurrentWaveNumber = 1;
            TurnPhase = PvPTurnPhase.PvEBuilding;
            LocalHearts = Rules.StartingHearts;
            OpponentHearts = Rules.StartingHearts;
            ClashesCompleted = 0;
            LastClashSummary = string.Empty;
            MatchOverReason = string.Empty;
            OpponentWantsRematch = false;
            LocalRequestedRematch = false;
            _clashHistory.Clear();

            LocalReady = false;
            _activeClashSnapshot = null;
            _opponentSnapshotsByWave.Clear();
            _opponentReadyWaves.Clear();
            _localClashReportsByWave.Clear();
            _opponentClashReportsByWave.Clear();
            _resolvedClashWaves.Clear();
            _capturedClashReportForEndWave = null;
            _capturedPvELossForEndWave = false;
            LatestOpponentSnapshotSummary = string.Empty;
            ClashToastTitle = string.Empty;
            ClashToastSubtitle = string.Empty;
            ClashToastTone = 0;
            _clashToastExpiresUtc = DateTime.MinValue;
            _hasEnteredGameplayScene = false;
            _loggedExceptionTraces.Clear();
            SuppressPvELifeChange = false;
            BypassTurnGateOnce = false;
            _resumeViaStartBattleButton = false;

            _boardManager.Reset();
            _shopPenalty.Reset();
            _kingPool.BeginMatch(localPlayerKingName, disabledKings);
            _controlOverrides.ResetState();
            _combatGuards.ResetAll();
            _castleAutoAim.Reset();
            SanitizeNativeGameplayStaticState("PrepareSyntheticMultiplayerSession");

            int resolvedKingId = ResolveKingIdForName(localPlayerKingName);
            string opponentDisplayName = !string.IsNullOrEmpty(_boundTransport?.OpponentName)
                ? _boundTransport.OpponentName
                : "Opponent";

            _syntheticOpponentSnapshots = new MultiplayerGameSnapshots();
            _syntheticOpponentRun = new MultiplayerRunData
            {
                runId = 999001,
                playerId = SyntheticOpponentPlayerId,
                yearPlayed = 999,
                finalPosition = 1,
                kingId = resolvedKingId,
                currentHP = Rules.StartingHearts,
                gameVersion = MultiplayerManager.GetGameVersion() ?? "9Kings 1.0.4",
                snapshot = _syntheticOpponentSnapshots,
                player = new PlayerProfileData
                {
                    playerId = SyntheticOpponentPlayerId,
                    username = opponentDisplayName
                }
            };

            var runs = new Il2CppReferenceArray<MultiplayerRunData>(1);
            runs[0] = _syntheticOpponentRun;

            var emptyPool = new Il2CppStringArray(0);
            MultiplayerManager.Session = new MultiplayerSession(runs, emptyPool, emptyPool, emptyPool, emptyPool);

            if (Wave.Options != null)
            {
                if (!_hasSavedDisableSubmitRun)
                {
                    _savedDisableSubmitRun = Wave.Options.DisableMultiplayerSubmitRun;
                    _hasSavedDisableSubmitRun = true;
                }
                Wave.Options.DisableMultiplayerSubmitRun = true;

                if (!_hasSavedStalemateStart)
                {
                    _savedStalemateStartMultiplayer = Wave.Options.StalemateStartMultiplayer;
                    _hasSavedStalemateStart = true;
                }

                const float MinClashStalemateSeconds = 300f;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Stalemate timers: SP={Wave.Options.StalemateStart:0.0}s, " +
                    $"MP(orig)={Wave.Options.StalemateStartMultiplayer:0.0}s -> MP(1v1)={Math.Max(Wave.Options.StalemateStartMultiplayer, MinClashStalemateSeconds):0.0}s");
                if (Wave.Options.StalemateStartMultiplayer < MinClashStalemateSeconds)
                {
                    Wave.Options.StalemateStartMultiplayer = MinClashStalemateSeconds;
                }
            }

            UpdateStatusBanner();
            Plugin.Log?.LogInfo(
                $"[PvPMatch] Starting {Rules.ModeDisplayName} vs '{opponentDisplayName}' " +
                $"(Diff={GetSyncedDifficultyDisplayName()}, SharedSeed={Rules.SharedSeed}, Hearts={Rules.StartingHearts}, ForceAutoAttack={Rules.ForceAutoAttackOnClash}).");

            // Apply any opponent KingSelected/ReadyState that arrived while we were still on King Selection
            if (!string.IsNullOrEmpty(_pendingPreMatchOpponentKing))
            {
                string bufferedKing = _pendingPreMatchOpponentKing;
                _pendingPreMatchOpponentKing = null;
                HandleOpponentKingSelected(bufferedKing);
            }
            if (_pendingPreMatchReadyWaves.Count > 0)
            {
                foreach (int bufferedWave in _pendingPreMatchReadyWaves)
                {
                    _opponentReadyWaves.Add(bufferedWave);
                    Plugin.Log?.LogInfo($"[PvPMatch] Applied buffered pre-match Opponent Ready for Year {bufferedWave}.");
                }
                _pendingPreMatchReadyWaves.Clear();
            }

            _boundTransport?.SendText(PvPPacketType.KingSelected, localPlayerKingName ?? string.Empty);
        }

        public void OnStartNewGameFinished()
        {
            if (!IsMatchActive) return;

            if (Wave.Data != null)
            {
                Wave.Data.InvalidateMultiplayerRun = true;
                Wave.Data.DisableWin33 = true;
                Wave.Data.PlayerMaxLives = Rules.StartingHearts;
                _kingPool.EnsureSoloEnemyKingProgression("StartNewGame", refreshWaveSchedule: false);
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] StartNewGame complete: IsMultiplayer={Wave.Data.IsMultiplayer}, " +
                    $"Seed={Wave.Data.Seed}, Wave={Wave.Data.Wave}, MaxLives={Wave.Data.PlayerMaxLives}, DisableWin33=True");
            }
        }

        public void OnGameplaySceneStarted()
        {
            if (!IsMatchActive) return;

            SanitizeNativeGameplayStaticState("OnGameplaySceneStarted");
            _castleAutoAim.CacheLocalPlayerCastleIfValid();
            if (Wave.Data != null)
                Wave.Data.DisableWin33 = true;
            SyncLocalPlayerLifeUI();

            try
            {
                var hand = GameplayUI.HandCards;
                if (hand != null)
                {
                    hand.ForceHidden = false;
                    hand.EnableRaycast(true);
                }
            }
            catch { }

            bool wave1IsClash = Rules.IsClashWave(1);
            _boardManager.ConfigureWaveMode(wave1IsClash, Rules.ForceAutoAttackOnClash, _syntheticOpponentSnapshots);
            _kingPool.EnsureSoloEnemyKingProgression("GameplayStart", refreshWaveSchedule: true);
            TurnPhase = PvPTurnPhase.PvEBuilding;
            CurrentWaveNumber = 1;

            if (!wave1IsClash)
            {
                try
                {
                    if (Wave.Enemies == null || Wave.Enemies.Count == 0)
                    {
                        Wave.SpawnWave();
                        Plugin.Log?.LogInfo("[PvPMatch] Spawned Year 1 PvE enemy wave cleanly.");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log?.LogWarning($"[PvPMatch] Year 1 SpawnWave warning: {ex.Message}");
                }
            }

            if (_pendingPreMatchSnapshotJsons.Count > 0)
            {
                var queued = new List<string>(_pendingPreMatchSnapshotJsons);
                _pendingPreMatchSnapshotJsons.Clear();
                for (int i = 0; i < queued.Count; i++)
                {
                    Plugin.Log?.LogInfo($"[PvPMatch] Replaying buffered pre-match opponent snapshot {i + 1}/{queued.Count}...");
                    HandleOpponentSnapshotPacket(queued[i]);
                }
            }

            UpdateStatusBanner();

            try
            {
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Gameplay scene ready. Wave 1 mode={(wave1IsClash ? "CLASH" : "PvE Build")}, " +
                    $"NextClash=Year {Rules.GetNextClashWave(1)}, WaveData.Wave={Wave.Data?.Wave ?? -1}, " +
                    $"GoToNextBlocks={Wave._goToNextWaveBlocks}, AllowNext={Wave.AllowGoToNextWave}, " +
                    $"ShowingUI={GameplayUI.ShowingUI}, AnyUI={GameplayUI.AnyUIActive()}, Enemies={Wave.Enemies?.Count ?? -1}.");
            }
            catch
            {
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Gameplay scene ready. Wave 1 mode={(wave1IsClash ? "CLASH" : "PvE Build")}, " +
                    $"NextClash=Year {Rules.GetNextClashWave(1)}.");
            }
        }

        public bool TryHandleBuildToBattleTransition(bool fromStartBattleButton)
        {
            if (!IsMatchActive) return false;

            if (TurnPhase == PvPTurnPhase.MatchOver)
                return true;

            if (BypassTurnGateOnce)
            {
                BypassTurnGateOnce = false;
                TurnPhase = PvPTurnPhase.ClashInBattle;
                UpdateStatusBanner();
                return false;
            }

            if (TurnPhase == PvPTurnPhase.ClashWaitingForOpponent)
                return true;

            if (TurnPhase == PvPTurnPhase.ClashReadyToStart)
            {
                TurnPhase = PvPTurnPhase.ClashInBattle;
                UpdateStatusBanner();
                return false;
            }

            int currentWave = Wave.Data != null ? Wave.Data.Wave : 0;
            int upcomingWave = currentWave + 1;
            CurrentWaveNumber = upcomingWave;

            // ---- PvE BUILD YEAR ----
            if (!Rules.IsClashWave(upcomingWave))
            {
                _boardManager.ConfigureWaveMode(false, Rules.ForceAutoAttackOnClash, _syntheticOpponentSnapshots);
                SuppressPvELifeChange = true;
                TurnPhase = PvPTurnPhase.PvEInBattle;
                UpdateStatusBanner();
                Plugin.Log?.LogInfo($"[PvPMatch] Year {upcomingWave} is a PvE Build year (Next Clash: Year {Rules.GetNextClashWave(upcomingWave)}). Starting immediately.");
                return false;
            }

            // ---- PVP CLASH YEAR ----
            _resumeViaStartBattleButton = fromStartBattleButton;
            LocalReady = true;
            _capturedClashReportForEndWave = null;
            TurnPhase = PvPTurnPhase.ClashWaitingForOpponent;

            try
            {
                var hand = GameplayUI.HandCards;
                if (hand != null)
                {
                    hand.EnableRaycast(false);
                    hand.Hide();
                }
            }
            catch { }

            Plugin.Log?.LogInfo($"[PvPMatch] === YEAR {upcomingWave} PVP CLASH === Pausing to swap snapshots & sync Ready...");
            UpdateStatusBanner();

            if (SnapshotSerializer.TryCaptureAndSerialize(out var localSnap, out _, out string error))
            {
                if (localSnap.WaveData != null)
                    localSnap.WaveData.WaveNumber = upcomingWave;

                string taggedJson = SnapshotSerializer.Serialize(localSnap);
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Sending Clash Year {upcomingWave} snapshot " +
                    $"({SnapshotSerializer.DescribeSnapshot(localSnap)}, {taggedJson.Length} chars)");

                _boundTransport?.SendText(PvPPacketType.KingdomSnapshot, taggedJson, compress: true);
            }
            else
            {
                Plugin.Log?.LogError($"[PvPMatch] Failed to capture Clash snapshot: {error}");
            }

            _boundTransport?.SendText(PvPPacketType.ReadyState, $"wave={upcomingWave}");

            CheckIfClashSyncComplete();
            return true;
        }

        public void ForceStartBattleNow()
        {
            if (!IsMatchActive || TurnPhase != PvPTurnPhase.ClashWaitingForOpponent) return;
            Plugin.Log?.LogWarning($"[PvPMatch] Force-starting Year {CurrentWaveNumber} Clash (bypassing wait).");
            TurnPhase = PvPTurnPhase.ClashReadyToStart;
            _boardManager.ScheduleClashBoardPreparation();
        }

        public void OnBeforeEndWave()
        {
            if (!IsMatchActive) return;

            _capturedPvELossForEndWave = false;

            // Keep PlayerLife >= 2 during EndWave() so 9 Kings always runs full Wave.Entities cleanup
            try
            {
                if (PlayerLife.Instance != null && PlayerLife.Instance.HealthPoints <= 1)
                {
                    PlayerLife.Instance.SetLife(2, bypassGameOver: true, force: true);
                }
            }
            catch { }

            if (TurnPhase == PvPTurnPhase.ClashInBattle)
            {
                _capturedClashReportForEndWave = BuildLocalClashReport(CurrentWaveNumber);

                if (Wave.Data != null && Wave.Data.IsMultiplayer)
                {
                    Wave.Data.IsMultiplayer = false;
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Clash Year {CurrentWaveNumber} ending -> switched IsMultiplayer=false before EndWave() " +
                        $"for clean wave advance & Shop/Build return.");
                }

                _kingPool.ArmClashSpoilsShopIfApplicable(Rules.Mode, CurrentWaveNumber, _activeClashSnapshot);
            }
            else if (TurnPhase == PvPTurnPhase.PvEInBattle)
            {
                var props = Wave.CurrentWaveProperties;
                bool pveLost = (props != null && props.Status == WaveStatus.Lost) ||
                               (Wave.Instance != null && Wave.AlliesAlive <= 0 && Wave.EnemiesAlive > 0);
                _capturedPvELossForEndWave = pveLost;
                if (pveLost)
                {
                    _shopPenalty.ArmSingleCardRestriction();
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] PvE Build Year {CurrentWaveNumber} LOST -> locking next card shop to 1 random card (no rerolls)!");
                }
            }
        }

        public void OnWaveCompleted()
        {
            if (!IsMatchActive) return;

            int completedWave = CurrentWaveNumber > 0
                ? CurrentWaveNumber
                : (Wave.Data != null ? Wave.Data.Wave : 1);
            bool wasClash = TurnPhase == PvPTurnPhase.ClashInBattle || _capturedClashReportForEndWave.HasValue;

            SuppressPvELifeChange = false;

            try
            {
                GameplayUI.HandCards?.EnableRaycast(true);
            }
            catch { }

            if (wasClash)
            {
                _shopPenalty.ClearWaveRestriction();
                _castleAutoAim.RestorePlayerBaseAutoAttackDelegate();
                _controlOverrides.RestoreAll();
                var report = _capturedClashReportForEndWave ?? BuildLocalClashReport(completedWave);
                _capturedClashReportForEndWave = null;
                SubmitLocalClashReport(report);
            }
            else
            {
                SyncLocalPlayerLifeUI();

                bool pveLost = _capturedPvELossForEndWave ||
                               (Wave.CurrentWaveProperties != null && Wave.CurrentWaveProperties.Status == WaveStatus.Lost);
                _capturedPvELossForEndWave = false;

                if (pveLost)
                {
                    _shopPenalty.ArmSingleCardRestriction();
                    _boardManager.MarkLeftoverPvEEnemiesForDespawn();
                    ShowClashToast(
                        $"YEAR {completedWave} PvE DEFEAT - 1 CARD ONLY",
                        $"Shop locked to 1 random card & no rerolls. (Hearts: You {LocalHearts} - {OpponentHearts})",
                        -1,
                        5.5);
                    Plugin.Log?.LogInfo($"[PvPMatch] PvE Build Year {completedWave} LOST — shop restricted to 1 random card, no rerolls (Hearts: {LocalHearts} vs {OpponentHearts}).");
                }
                else
                {
                    _shopPenalty.ClearWaveRestriction();
                    _boardManager.ClearLeftoverPvEEnemiesFlag();
                    Plugin.Log?.LogInfo($"[PvPMatch] PvE Build Year {completedWave} finished (Hearts: {LocalHearts} vs {OpponentHearts}).");
                }
            }

            int nextWave = completedWave + 1;
            CurrentWaveNumber = nextWave;
            LocalReady = false;
            _activeClashSnapshot = null;
            _combatGuards.ResetForNewWave();
            _opponentReadyWaves.Remove(completedWave);
            _opponentSnapshotsByWave.Remove(completedWave);

            if (MatchOutcome == PvPMatchOutcome.None)
            {
                TurnPhase = PvPTurnPhase.PvEBuilding;
                if (wasClash && !Rules.IsClashWave(nextWave))
                {
                    _boardManager.ScheduleDeferredMultiplayerBoardCleanup();
                }
            }

            UpdateStatusBanner();
        }

        public void OnAfterCallEndWaveUIs()
        {
            if (!IsMatchActive) return;

            FlushDeferredMultiplayerBoardCleanup();
            FlushLeftoverPvEEnemiesCleanup("PostPvELossEndWaveUIs");
        }

        public void FlushDeferredMultiplayerBoardCleanup()
        {
            _boardManager.FlushDeferredMultiplayerBoardCleanup(
                IsMatchActive,
                CurrentWaveNumber,
                Rules.IsClashWave(CurrentWaveNumber),
                Rules.ForceAutoAttackOnClash,
                _syntheticOpponentSnapshots);
        }

        public void FlushLeftoverPvEEnemiesCleanup(string context)
        {
            _boardManager.FlushLeftoverPvEEnemiesCleanup(IsMatchActive, context);
        }

        public void OnPlacingViewShown()
        {
            if (!IsMatchActive) return;
            FlushDeferredMultiplayerBoardCleanup();
            _shopPenalty.ClearWaveRestriction();
            _kingPool.ClearClashSpoilsState();
        }

        public void OnBeforeStartWave()
        {
            if (!IsMatchActive) return;
            _shopPenalty.ClearWaveRestriction();
            _kingPool.ClearClashSpoilsState();
            _controlOverrides.ResetForNewWave();
            _combatGuards.ResetForNewWave();
            _castleAutoAim.EnsureLocalPlayerCastleInstanceIntact("BeforeStartWave");
        }

        // ---- Subsystem Facades for Harmony Patches ----

        public void OnBeforeShopCreateStoreCards(GameplayUI_ShopView shop) => _kingPool.OnBeforeShopCreateStoreCards(IsMatchActive, shop);

        public void OnShopCreateStoreCards(GameplayUI_ShopView shop)
        {
            _kingPool.OnAfterShopCreateStoreCards(IsMatchActive, shop);
            _shopPenalty.OnShopCreateStoreCards(IsMatchActive, shop);
        }

        public void OnShopShown(GameplayUI_ShopView shop)
        {
            _kingPool.OnShopShown(IsMatchActive, shop);
            _shopPenalty.OnShopShown(IsMatchActive, shop);
        }

        public bool ShouldBlockShopReroll(GameplayUI_ShopView shop) => _shopPenalty.ShouldBlockShopReroll(IsMatchActive, shop);

        public void OnShopHidden(GameplayUI_ShopView shop)
        {
            _kingPool.OnShopHidden(shop);
            _shopPenalty.OnShopHidden(shop);
        }

        public void OnChangeSpeedViewShown(GameplayUI_ChangeSpeedView speedView, string source) =>
            _controlOverrides.OnChangeSpeedViewShown(IsMatchActive, TurnPhase, speedView, source);

        public bool ShouldAllowStartCombat(bool instant) =>
            _combatGuards.ShouldAllowStartCombat(IsMatchActive, CurrentWaveNumber, instant);
        public bool ShouldAllowStalemateUpdate() => _combatGuards.ShouldAllowStalemateUpdate(IsMatchActive);
        public bool ShouldAllowStalemateUI() => _combatGuards.ShouldAllowStalemateUI(IsMatchActive, CurrentWaveNumber);
        public bool ShouldAllowStalemateActivation(StalemateManager manager) =>
            _combatGuards.ShouldAllowStalemateActivation(IsMatchActive, CurrentWaveNumber, manager);
        public void LogStartWaveDiagnostics() =>
            _combatGuards.LogStartWaveDiagnostics(IsMatchActive, TurnPhase, IsCurrentWaveClash, CurrentWaveNumber);
        public void LogClashCombatDiagnostics(bool instant) =>
            _combatGuards.LogClashCombatDiagnostics(IsMatchActive, TurnPhase, CurrentWaveNumber, instant);
        public void LogCastleAttackEvent(CastleBase castle) =>
            _combatGuards.LogCastleAttackEvent(IsMatchActive, TurnPhase, CurrentWaveNumber, castle);
        public void LogBaseTargetExposed(PlayerBase playerBase) =>
            _combatGuards.LogBaseTargetExposed(IsMatchActive, CurrentWaveNumber, playerBase);

        public bool IsClashHighlightPhase =>
            IsMatchActive && (TurnPhase == PvPTurnPhase.ClashReadyToStart || TurnPhase == PvPTurnPhase.ClashInBattle);

        public void OnClashTroopStarted(Troop troop)
        {
            if (IsClashHighlightPhase)
                _boardManager.ApplyEnemyHighlightToTroop(troop);
        }

        public void OnPlayerBaseCombatOnChanged(PlayerBase pb, bool combatOn)
        {
            if (!IsMatchActive || pb == null) return;

            bool isClashPhase = TurnPhase == PvPTurnPhase.ClashInBattle || TurnPhase == PvPTurnPhase.ClashReadyToStart;
            if (combatOn && isClashPhase && !pb._multiplayerEnemyBase)
            {
                _controlOverrides.ApplyClashAuto1xSpeed(GameplayUI.ChangeSpeedView, "CombatOn");
                _boardManager.HighlightActiveClashEnemies();
            }

            _castleAutoAim.OnPlayerBaseCombatOnChanged(pb, combatOn, isClashPhase);
        }

        // ---- Early Exit, Rematch & Match End ----

        public void PrepareForEarlyExitToMenu(string source)
        {
            if (!IsMatchActive) return;

            Plugin.Log?.LogInfo($"[PvPMatch] Early exit requested via {source} -> switching to singleplayer exit flow.");

            if (TurnPhase != PvPTurnPhase.MatchOver &&
                _boundTransport != null &&
                _boundTransport.State == PvPConnectionState.Connected)
            {
                _boundTransport.SendText(PvPPacketType.MatchForfeit, $"wave={CurrentWaveNumber}|source={source}");
            }

            try
            {
                if (Wave.Data != null)
                    Wave.Data.IsMultiplayer = false;
            }
            catch { }

            EndMatch($"Exited early ({source})", preserveNewRunBuffers: false);
        }

        public void HandleQuickRestartRequested(string source)
        {
            Plugin.Log?.LogInfo($"[PvPMatch] Quick Restart intercepted via {source} -> routing to clean 1v1 King Selection.");

            if (IsMatchActive && TurnPhase == PvPTurnPhase.MatchOver)
            {
                RequestRematchAndGoToKingSelection();
                return;
            }

            if (IsMatchActive)
            {
                PrepareForEarlyExitToMenu(source);
            }
            else
            {
                SanitizeNativeGameplayStaticState(source);
            }

            IsPvPModeArmed = true;
            LoadSceneSafely("KingSelection", fallbackScene: "MainMenu");
        }

        public void RequestRematchAndGoToKingSelection()
        {
            bool wasMatchOver = TurnPhase == PvPTurnPhase.MatchOver;
            LocalRequestedRematch = true;
            if (_boundTransport != null && _boundTransport.State == PvPConnectionState.Connected)
            {
                _boundTransport.SendText(PvPPacketType.RematchReady, "rematch");
                if (_boundTransport.IsHost && Rules.UseSharedSeed)
                {
                    RerollSharedSeed();
                }
            }

            IsPvPModeArmed = true;

            try
            {
                if (Wave.Data != null)
                    Wave.Data.IsMultiplayer = false;
            }
            catch { }

            EndMatch("Rematch requested (returning to King Selection)", preserveNewRunBuffers: wasMatchOver);
            LoadSceneSafely("KingSelection", fallbackScene: "MainMenu");
        }

        public void ReturnToMainMenuFromMatchOver()
        {
            bool wasMatchOver = TurnPhase == PvPTurnPhase.MatchOver;
            try
            {
                if (Wave.Data != null)
                    Wave.Data.IsMultiplayer = false;
            }
            catch { }

            EndMatch("Returned to Main Menu from Match Over", preserveNewRunBuffers: wasMatchOver);
            LoadSceneSafely("MainMenu", fallbackScene: null);
        }

        public void EndMatch(string reason, bool preserveNewRunBuffers = false)
        {
            if (!IsMatchActive) return;
            Plugin.Log?.LogInfo($"[PvPMatch] Ending 1v1 PvP match: {reason}");

            _serverShieldCooldownUntilUtc = DateTime.UtcNow.AddSeconds(15);

            _castleAutoAim.RestorePlayerBaseAutoAttackDelegate();
            _controlOverrides.RestoreAll();

            try
            {
                var session = MultiplayerManager.Session;
                if (session != null && session.TryGetDataByPlayerId(SyntheticOpponentPlayerId, out _))
                {
                    MultiplayerManager.Session = null;
                    Plugin.Log?.LogInfo("[PvP-Safety] Cleared synthetic 1v1 MultiplayerSession on match end.");
                }

                if (_hasSavedDisableSubmitRun && Wave.Options != null)
                {
                    Wave.Options.DisableMultiplayerSubmitRun = _savedDisableSubmitRun;
                    _hasSavedDisableSubmitRun = false;
                }

                if (_hasSavedStalemateStart && Wave.Options != null)
                {
                    Wave.Options.StalemateStartMultiplayer = _savedStalemateStartMultiplayer;
                    _hasSavedStalemateStart = false;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvP-Safety] Cleanup warning: {ex.Message}");
            }

            IsMatchActive = false;
            MatchOutcome = PvPMatchOutcome.None;
            MatchOverReason = string.Empty;
            OpponentWantsRematch = false;
            LocalRequestedRematch = false;
            _clashHistory.Clear();
            TurnPhase = PvPTurnPhase.Idle;
            CurrentWaveNumber = 0;
            LocalReady = false;
            SuppressPvELifeChange = false;
            _activeClashSnapshot = null;
            _opponentSnapshotsByWave.Clear();
            _opponentReadyWaves.Clear();
            _localClashReportsByWave.Clear();
            _opponentClashReportsByWave.Clear();
            _resolvedClashWaves.Clear();
            _capturedClashReportForEndWave = null;
            _capturedPvELossForEndWave = false;
            _syntheticOpponentRun = null;
            _syntheticOpponentSnapshots = null;
            _hasEnteredGameplayScene = false;
            ClashToastTitle = string.Empty;
            ClashToastSubtitle = string.Empty;
            ClashToastTone = 0;
            _clashToastExpiresUtc = DateTime.MinValue;
            BypassTurnGateOnce = false;
            _resumeViaStartBattleButton = false;

            if (!preserveNewRunBuffers)
            {
                ClearPreMatchBuffers();
            }

            _boardManager.Reset();
            _shopPenalty.Reset();
            _kingPool.Reset();
            _controlOverrides.ResetState();
            _combatGuards.ResetAll();
            _castleAutoAim.Reset();
            SanitizeNativeGameplayStaticState($"EndMatch({reason})");

            UpdateStatusBanner();
        }

        /// <summary>
        /// Clears 9 Kings' static Wave/GameplayUI modal &amp; wave-progression flags that survive scene reloads
        /// when exiting Gameplay while a post-wave UI (Shop, Diplomat, Policy, Merchant, Pause Menu) is open.
        /// Without this, Run #2 loads into Year 1 with Wave._goToNextWaveBlocks &gt; 0 or GameplayUI.ShowingUI == true
        /// and soft-locks on Year 1 until the entire game process is restarted.
        /// </summary>
        private static void SanitizeNativeGameplayStaticState(string context)
        {
            try
            {
                int prevBlocks = Wave._goToNextWaveBlocks;
                bool prevPending = Wave._pendingPlacedCardResolution;
                bool prevShowingUi = GameplayUI.ShowingUI;
                bool prevShowingEnd = GameplayUI.ShowingEndUIEvents;
                bool prevShopOn = GameplayUI_ShopView.OnScreen;
                int prevQueuedUis = GameplayUI.m_NextUIs != null ? GameplayUI.m_NextUIs.Count : 0;

                Wave._goToNextWaveBlocks = 0;
                Wave._pendingPlacedCardResolution = false;
                Wave._skipWave = false;
                Wave._oneEnteredOnCastleArea = false;
                Wave.m_Chaos66BossDefeatedThisWave = false;
                Wave.CurrentMultiplayerEnemySnapshot = null;

                GameplayUI.ShowingUI = false;
                GameplayUI.ShowingSingleUI = false;
                GameplayUI.ShowingEndUIEvents = false;
                GameplayUI.SkipNextUI = false;
                GameplayUI.m_ApplyConstructionPitGrant = false;
                GameplayUI.m_NextUIs?.Clear();

                GameplayUI_ShopView.OnScreen = false;
                GameplayUI_DiplomatView.OnScreen = false;
                GameplayUI_MerchantView.OnScreen = false;
                GameplayUI_PolicyView.OnScreen = false;
                GameplayUI_ProphetView.OnScreen = false;
                GameplayUI_PauseMenu.PauseMenuOnScreen = false;

                Card.Selected = null;
                CardUI.IsDragging = false;
                KingdomAreaManager.UsedAtLeastOneCardThisWave = false;
                KingdomAreaManager._levelUpRequests?.Clear();

                KingSelection.ForcePlayWithKing = null;
                KingSelection.ForceOpenPerkScreen = false;
                KingSelection.ForceDisableKings = null;
                MultiplayerManager.m_QueuedQuickRestartKing = new Il2CppSystem.Nullable<CardOwnership>();
                Core.Game.OverrideSpeed = new Il2CppSystem.Nullable<float>();
                UnityEngine.Time.timeScale = 1f;

                if (prevBlocks != 0 || prevPending || prevShowingUi || prevShowingEnd || prevShopOn || prevQueuedUis > 0)
                {
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Sanitized dirty native static state ({context}): " +
                        $"goToNextWaveBlocks={prevBlocks}->0, pendingPlaced={prevPending}->false, " +
                        $"ShowingUI={prevShowingUi}->false, ShowingEndUIEvents={prevShowingEnd}->false, " +
                        $"ShopOnScreen={prevShopOn}->false, queuedEndUIs={prevQueuedUis}->0.");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] SanitizeNativeGameplayStaticState({context}) warning: {ex.Message}");
            }
        }

        private static void LoadSceneSafely(string preferredScene, string fallbackScene)
        {
            try
            {
                UnityEngine.Time.timeScale = 1f;
            }
            catch { }

            try
            {
                string target = preferredScene;
                if (!Core.Scene.Contains(target) && !string.IsNullOrEmpty(fallbackScene) && Core.Scene.Contains(fallbackScene))
                {
                    target = fallbackScene;
                }

                Plugin.Log?.LogInfo($"[PvPMatch] Loading scene '{target}' via Core.Scene.Begin().Load()...");
                Core.Scene.Begin(target).Load();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPMatch] Failed loading scene '{preferredScene}': {ex.Message}");
                if (!string.IsNullOrEmpty(fallbackScene))
                {
                    try
                    {
                        Core.Scene.Begin(fallbackScene).Load();
                    }
                    catch (Exception ex2)
                    {
                        Plugin.Log?.LogError($"[PvPMatch] Fallback scene '{fallbackScene}' load also failed: {ex2.Message}");
                    }
                }
            }
        }

        // ---- Hearts UI & Round Arbiter ----

        private void SyncLocalPlayerLifeUI()
        {
            try
            {
                if (Wave.Data != null)
                    Wave.Data.PlayerMaxLives = Rules.StartingHearts;

                if (PlayerLife.Instance != null)
                {
                    SuppressPvELifeChange = false;
                    PlayerLife.Instance.SetLife(Math.Max(1, LocalHearts), bypassGameOver: true, force: true);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] SyncLocalPlayerLifeUI warning: {ex.Message}");
            }
        }

        private static PvPBattleReport BuildLocalClashReport(int waveNumber)
        {
            var props = Wave.CurrentWaveProperties;
            string statusName = props != null ? props.Status.ToString() : "null";
            int alliesAlive = Wave.Instance != null ? Wave.AlliesAlive : 0;
            int enemiesAlive = Wave.Instance != null ? Wave.EnemiesAlive : 0;
            bool pBaseTarget = Wave.PlayerBase != null && Wave.PlayerBase.HasTarget;
            bool eBaseTarget = Wave.MultiplayerEnemyBase != null && Wave.MultiplayerEnemyBase.HasTarget;

            bool won;
            if (props != null && (props.Status == WaveStatus.Won || props.Status == WaveStatus.Lost))
            {
                won = props.Status == WaveStatus.Won;
            }
            else
            {
                won = alliesAlive > 0 && enemiesAlive <= 0;
            }

            float duration = props != null && props.BattleDuration > 0f
                ? props.BattleDuration
                : (Wave.Instance != null ? Wave.CurrentBattleDuration : 0f);
            int total = Wave.Instance != null ? Wave.TotalAllies : 0;

            Plugin.Log?.LogInfo(
                $"[PvPMatch] Clash Y{waveNumber} Outcome Snapshot: WaveStatus={statusName}, " +
                $"AlliesAlive={alliesAlive}, EnemiesAlive={enemiesAlive}, " +
                $"BaseTargets=P:{pBaseTarget}/E:{eBaseTarget}, Dur={duration:0.00}s -> localWon={won}");

            return new PvPBattleReport(waveNumber, won, duration, alliesAlive, total);
        }

        private void SubmitLocalClashReport(PvPBattleReport report)
        {
            _localClashReportsByWave[report.Wave] = report;

            string oppName = !string.IsNullOrEmpty(_boundTransport?.OpponentName)
                ? _boundTransport.OpponentName
                : "Opponent";
            ShowClashToast(
                report.Won
                    ? $"CLASH YEAR {report.Wave}: YOU DEFENDED! ({report.DurationSeconds:0.0}s)"
                    : $"CLASH YEAR {report.Wave}: YOUR CASTLE FELL! ({report.DurationSeconds:0.0}s)",
                $"Waiting for {oppName}'s Clash result...",
                report.Won ? 1 : -1,
                8.0);

            Plugin.Log?.LogInfo($"[PvPMatch] Local Clash Y{report.Wave} finished: {report.Serialize()}");
            _boundTransport?.SendText(PvPPacketType.BattleResult, report.Serialize());

            TryResolveClashArbiterForWave(report.Wave);
        }

        private void ShowClashToast(string title, string subtitle, int tone, double durationSeconds)
        {
            ClashToastTitle = title ?? string.Empty;
            ClashToastSubtitle = subtitle ?? string.Empty;
            ClashToastTone = tone;
            _clashToastExpiresUtc = DateTime.UtcNow.AddSeconds(durationSeconds);
        }

        private bool HasUnresolvedEarlierClash(int targetWave, out int unresolvedWave)
        {
            foreach (var kv in _localClashReportsByWave)
            {
                if (kv.Key < targetWave && !_resolvedClashWaves.Contains(kv.Key))
                {
                    unresolvedWave = kv.Key;
                    return true;
                }
            }
            unresolvedWave = 0;
            return false;
        }

        private void TryResolveClashArbiterForWave(int wave)
        {
            if (_resolvedClashWaves.Contains(wave))
                return;

            if (!_localClashReportsByWave.TryGetValue(wave, out var local) ||
                !_opponentClashReportsByWave.TryGetValue(wave, out var opp))
            {
                return;
            }

            _resolvedClashWaves.Add(wave);
            _localClashReportsByWave.Remove(wave);
            _opponentClashReportsByWave.Remove(wave);
            _capturedClashReportForEndWave = null;

            var res = PvPRoundArbiter.Resolve(local, opp, LocalHearts, OpponentHearts, Rules.TieBreaker);
            LocalHearts = Math.Max(0, LocalHearts + res.LocalHeartDelta);
            OpponentHearts = Math.Max(0, OpponentHearts + res.OpponentHeartDelta);
            ClashesCompleted++;
            LastClashSummary = res.Summary;
            _clashHistory.Add(new ClashHistoryEntry(
                wave,
                local.Won,
                opp.Won,
                local.DurationSeconds,
                opp.DurationSeconds,
                LocalHearts,
                OpponentHearts,
                res.Summary));

            if (_syntheticOpponentRun != null)
                _syntheticOpponentRun.currentHP = Math.Max(1, OpponentHearts);

            SyncLocalPlayerLifeUI();

            Plugin.Log?.LogInfo(
                $"[PvPMatch] ARBITER: {res.Summary} | Score: You {LocalHearts} - {OpponentHearts} Opponent (Clashes={ClashesCompleted})");

            string oppName = !string.IsNullOrEmpty(_boundTransport?.OpponentName)
                ? _boundTransport.OpponentName
                : "Opponent";
            string localOutcomeText = local.Won ? $"Defended ({local.DurationSeconds:0.0}s)" : $"Fell ({local.DurationSeconds:0.0}s)";
            string oppOutcomeText = opp.Won ? $"Defended ({opp.DurationSeconds:0.0}s)" : $"Fell ({opp.DurationSeconds:0.0}s)";
            int tone = res.LocalHeartDelta < 0 && res.OpponentHeartDelta == 0
                ? -1
                : (res.OpponentHeartDelta < 0 && res.LocalHeartDelta == 0 ? 1 : 2);
            ShowClashToast(
                res.Summary.ToUpperInvariant(),
                $"Hearts: You {LocalHearts} - {OpponentHearts} {oppName}  |  You: {localOutcomeText}  |  {oppName}: {oppOutcomeText}",
                tone,
                7.0);

            if (LocalHearts <= 0 || OpponentHearts <= 0)
            {
                PvPMatchOutcome outcome;
                string reason;
                if (LocalHearts > OpponentHearts)
                {
                    outcome = PvPMatchOutcome.Victory;
                    reason = $"{oppName} ran out of Hearts on Year {wave}!";
                }
                else if (OpponentHearts > LocalHearts)
                {
                    outcome = PvPMatchOutcome.Defeat;
                    reason = $"Your kingdom ran out of Hearts on Year {wave}.";
                }
                else
                {
                    outcome = PvPMatchOutcome.Draw;
                    reason = $"Both kingdoms fell simultaneously on Year {wave}!";
                }

                TriggerMatchOver(outcome, reason);
            }

            UpdateStatusBanner();

            if (MatchOutcome == PvPMatchOutcome.None && TurnPhase == PvPTurnPhase.ClashWaitingForOpponent)
            {
                CheckIfClashSyncComplete();
            }
        }

        private void TriggerMatchOver(PvPMatchOutcome outcome, string reason)
        {
            if (TurnPhase == PvPTurnPhase.MatchOver) return;

            TurnPhase = PvPTurnPhase.MatchOver;
            MatchOutcome = outcome;
            MatchOverReason = reason ?? string.Empty;
            _clashToastExpiresUtc = DateTime.MinValue;

            // Clear any pre-match buffers now so ONLY fresh Run #2 packets arriving after Match Over
            // (starting with the opponent's new KingSelected) can be buffered for a Rematch.
            ClearPreMatchBuffers();

            Plugin.Log?.LogInfo(
                $"[PvPMatch] === MATCH OVER: {MatchOutcome} ({MatchOverReason}) | Final: You {LocalHearts} - {OpponentHearts} Opp ===");

            PlayMatchOverSfx(outcome);
            UpdateStatusBanner();
        }

        private static void PlayMatchOverSfx(PvPMatchOutcome outcome)
        {
            try
            {
                var endUi = GameplayUI.EndUI;
                if (endUi != null)
                {
                    if (outcome == PvPMatchOutcome.Victory && endUi.confettiParticles != null)
                        endUi.confettiParticles.Play();

                    UnityEngine.AudioClip endClip = outcome == PvPMatchOutcome.Defeat
                        ? endUi.loseSFX
                        : endUi.winSFX;
                    if (endClip != null)
                    {
                        Core.Audio.Play(Core.Audio.UI(endClip));
                        return;
                    }
                }

                if (Wave.Instance == null) return;
                UnityEngine.AudioClip clip = outcome == PvPMatchOutcome.Defeat
                    ? Wave.WaveLoseSFX
                    : Wave.Instance.m_WaveVictorySFX;
                if (clip != null)
                {
                    Core.Audio.Play(Core.Audio.UI(clip));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] MatchOver SFX warning: {ex.Message}");
            }
        }

        // ---- Transport Wiring & Packet Routing ----

        private void RebindTransport(IPvPTransport transport)
        {
            if (_boundTransport != null)
            {
                _boundTransport.OnOpponentJoined -= HandleOpponentJoined;
                _boundTransport.OnOpponentLeft -= HandleOpponentLeft;
                _boundTransport.OnPacketReceived -= HandlePacketReceived;
            }

            _boundTransport = transport;

            if (_boundTransport != null)
            {
                _boundTransport.OnOpponentJoined += HandleOpponentJoined;
                _boundTransport.OnOpponentLeft += HandleOpponentLeft;
                _boundTransport.OnPacketReceived += HandlePacketReceived;

                if (_boundTransport.State == PvPConnectionState.Connected)
                    OnConnectedToPeer();
            }
        }

        private void HandleOpponentJoined(ulong opponentId, string opponentName) => OnConnectedToPeer();

        private void ClearPreMatchBuffers()
        {
            _pendingPreMatchOpponentKing = null;
            _pendingPreMatchReadyWaves.Clear();
            _pendingPreMatchSnapshotJsons.Clear();
        }

        private void OnConnectedToPeer()
        {
            ClearPreMatchBuffers();
            IsPvPModeArmed = true;
            if (_boundTransport.IsHost)
                SendMatchConfig();
            UpdateStatusBanner();
        }

        private void HandleOpponentLeft(ulong opponentId)
        {
            ClearPreMatchBuffers();
            Plugin.Log?.LogWarning("[PvPMatch] Opponent disconnected.");
            if (TurnPhase == PvPTurnPhase.ClashWaitingForOpponent)
                StatusBanner = "Opponent disconnected during Clash! Click 'Force Start' to continue.";
        }

        private void HandlePacketReceived(PvPPacket packet)
        {
            // Extra defense-in-depth on live Steam P2P: ignore all gameplay packets before version verification
            if (!PvPTransportHost.IsOverridden && !SteamPvPManager.Instance.IsVersionVerified)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] Ignored {packet.Type} from unverified peer.");
                return;
            }

            switch (packet.Type)
            {
                case PvPPacketType.MatchConfig:
                    // Only Guest accepts MatchConfig; Host is strictly authoritative
                    if (_boundTransport != null && _boundTransport.IsHost)
                    {
                        Plugin.Log?.LogWarning("[PvPMatch] Ignored MatchConfig sent by Guest (Host is authoritative).");
                        return;
                    }
                    Rules.ApplyFromWire(packet.GetPayloadAsUtf8(), out bool? armed);
                    if (armed.HasValue) IsPvPModeArmed = armed.Value;
                    Plugin.Log?.LogInfo($"[PvPMatch] Synced MatchConfig: {Rules.ModeDisplayName}, Diff={GetSyncedDifficultyDisplayName()}, Seed={Rules.SharedSeed}, Hearts={Rules.StartingHearts}");
                    UpdateStatusBanner();
                    break;

                case PvPPacketType.KingSelected:
                    HandleOpponentKingSelected(packet.GetPayloadAsUtf8());
                    break;

                case PvPPacketType.ReadyState:
                    HandleOpponentReadyPacket(packet.GetPayloadAsUtf8());
                    break;

                case PvPPacketType.KingdomSnapshot:
                    HandleOpponentSnapshotPacket(packet.GetPayloadAsUtf8());
                    break;

                case PvPPacketType.BattleResult:
                    if (!IsMatchActive) return;
                    if (PvPBattleReport.TryParse(packet.GetPayloadAsUtf8(), out var oppReport) &&
                        oppReport.Wave >= 1 && oppReport.Wave <= 999 &&
                        oppReport.DurationSeconds >= 0f && oppReport.DurationSeconds <= 3600f)
                    {
                        _opponentClashReportsByWave[oppReport.Wave] = oppReport;
                        Plugin.Log?.LogInfo($"[PvPMatch] Received opponent Clash result: {oppReport.Serialize()}");
                        TryResolveClashArbiterForWave(oppReport.Wave);
                    }
                    else
                    {
                        Plugin.Log?.LogWarning("[PvPMatch] Dropped malformed or out-of-range BattleResult packet.");
                    }
                    break;

                case PvPPacketType.MatchForfeit:
                    if (IsMatchActive && TurnPhase != PvPTurnPhase.MatchOver)
                    {
                        string oppName = !string.IsNullOrEmpty(_boundTransport?.OpponentName)
                            ? _boundTransport.OpponentName
                            : "Opponent";
                        Plugin.Log?.LogInfo("[PvPMatch] Opponent forfeited -> awarding Victory!");
                        OpponentHearts = 0;
                        TriggerMatchOver(PvPMatchOutcome.Victory, $"{oppName} forfeited the match!");
                    }
                    break;

                case PvPPacketType.RematchReady:
                    if (IsMatchActive && TurnPhase == PvPTurnPhase.MatchOver)
                    {
                        OpponentWantsRematch = true;
                        Plugin.Log?.LogInfo("[PvPMatch] Opponent requested a Rematch!");
                        UpdateStatusBanner();
                    }
                    break;
            }
        }

        private void HandleOpponentKingSelected(string kingName)
        {
            if (string.IsNullOrWhiteSpace(kingName)) return;
            kingName = kingName.Trim();
            if (kingName.Length > 64)
            {
                Plugin.Log?.LogWarning("[PvPMatch] Dropped oversized KingSelected packet.");
                return;
            }

            if (!IsMatchActive || TurnPhase == PvPTurnPhase.MatchOver || _syntheticOpponentRun == null)
            {
                if (IsPvPModeArmed)
                {
                    // KingSelected always marks the start of a fresh run; discard any stale earlier buffers first.
                    _pendingPreMatchReadyWaves.Clear();
                    _pendingPreMatchSnapshotJsons.Clear();
                    _pendingPreMatchOpponentKing = kingName;
                    Plugin.Log?.LogInfo($"[PvPMatch] Buffered pre-match opponent king -> {kingName}");
                }
                return;
            }

            _kingPool.RecordOpponentKing(kingName);

            int kingId = ResolveKingIdForName(kingName);
            if (kingId >= 0)
            {
                _syntheticOpponentRun.kingId = kingId;
                Plugin.Log?.LogInfo($"[PvPMatch] Updated opponent king -> {kingName} (kingId={kingId})");
            }
        }

        private static bool TryParseValidWaveFromPayload(string payload, out int wave)
        {
            wave = 0;
            if (string.IsNullOrWhiteSpace(payload) || payload.Length > 128) return false;

            foreach (string part in payload.Split('|'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim();
                string val = part.Substring(eq + 1).Trim();
                if (string.Equals(key, "wave", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(val, out int parsed) && parsed >= 1 && parsed <= 999)
                {
                    wave = parsed;
                    return true;
                }
            }
            return false;
        }

        private void HandleOpponentReadyPacket(string payload)
        {
            if (!TryParseValidWaveFromPayload(payload, out int readyWave))
            {
                Plugin.Log?.LogWarning("[PvPMatch] Dropped malformed or out-of-range ReadyState packet.");
                return;
            }

            if (!IsMatchActive || TurnPhase == PvPTurnPhase.MatchOver)
            {
                if (IsPvPModeArmed && !string.IsNullOrEmpty(_pendingPreMatchOpponentKing) && _pendingPreMatchReadyWaves.Count < 8)
                {
                    _pendingPreMatchReadyWaves.Add(readyWave);
                    Plugin.Log?.LogInfo($"[PvPMatch] Buffered pre-match Opponent Ready (Year {readyWave}).");
                }
                else
                {
                    Plugin.Log?.LogInfo($"[PvPMatch] Ignored stale ReadyState (Year {readyWave}) while no new opponent run has started.");
                }
                return;
            }

            _opponentReadyWaves.Add(readyWave);
            Plugin.Log?.LogInfo($"[PvPMatch] Opponent Ready received (Year {readyWave}).");
            UpdateStatusBanner();
            CheckIfClashSyncComplete();
        }

        private void HandleOpponentSnapshotPacket(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > PvPPacketCodec.MaxDecompressedPayloadBytes)
            {
                Plugin.Log?.LogWarning("[PvPMatch] Dropped empty or oversized opponent snapshot packet.");
                return;
            }

            // Always validate snapshot structure BEFORE buffering (even for pre-match packets!)
            if (!SnapshotSerializer.TryDeserializeAndValidate(json, out var snapshot, out string error))
            {
                Plugin.Log?.LogWarning($"[PvPMatch] Rejected invalid opponent snapshot: {error}");
                return;
            }

            if (!IsMatchActive || TurnPhase == PvPTurnPhase.MatchOver)
            {
                if (IsPvPModeArmed && !string.IsNullOrEmpty(_pendingPreMatchOpponentKing))
                {
                    if (_pendingPreMatchSnapshotJsons.Count >= 4)
                        _pendingPreMatchSnapshotJsons.RemoveAt(0);
                    _pendingPreMatchSnapshotJsons.Add(json);
                    Plugin.Log?.LogInfo($"[PvPMatch] Buffered validated pre-match opponent snapshot ({json.Length} chars; queued={_pendingPreMatchSnapshotJsons.Count}).");
                }
                else
                {
                    Plugin.Log?.LogInfo("[PvPMatch] Ignored stale KingdomSnapshot while no new opponent run has started.");
                }
                return;
            }

            InjectOpponentSnapshot(snapshot);
            CheckIfClashSyncComplete();
        }

        private void InjectOpponentSnapshot(GameSnapshot snapshot)
        {
            int targetWave = snapshot.WaveData != null && snapshot.WaveData.WaveNumber > 0
                ? snapshot.WaveData.WaveNumber
                : Math.Max(1, CurrentWaveNumber);

            if (snapshot.WaveData != null)
                snapshot.WaveData.WaveNumber = targetWave;

            _opponentSnapshotsByWave[targetWave] = snapshot;
            LatestOpponentSnapshotSummary = SnapshotSerializer.DescribeSnapshot(snapshot);

            if (_syntheticOpponentRun != null)
            {
                string snapKing = snapshot.Kings?.PlayerKing;
                if (!string.IsNullOrEmpty(snapKing))
                {
                    _kingPool.RecordOpponentKing(snapKing);
                    int kingId = ResolveKingIdForName(snapKing);
                    if (kingId >= 0)
                        _syntheticOpponentRun.kingId = kingId;
                }
            }

            Plugin.Log?.LogInfo($"[PvPMatch] Stored opponent snapshot for Clash Year {targetWave}: {LatestOpponentSnapshotSummary}");
            UpdateStatusBanner();
        }

        private GameSnapshot ResolveActiveClashSnapshot()
        {
            if (_activeClashSnapshot == null &&
                _opponentSnapshotsByWave.TryGetValue(CurrentWaveNumber, out var snap))
            {
                _activeClashSnapshot = snap;
            }
            return _activeClashSnapshot;
        }

        private void CheckIfClashSyncComplete()
        {
            if (!IsMatchActive || TurnPhase != PvPTurnPhase.ClashWaitingForOpponent)
                return;

            int wave = CurrentWaveNumber;
            if (HasUnresolvedEarlierClash(wave, out int pendingEarlierWave))
            {
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Holding Clash Year {wave} until opponent finishes earlier Clash Year {pendingEarlierWave}...");
                UpdateStatusBanner();
                return;
            }

            if (LocalReady &&
                _opponentReadyWaves.Contains(wave) &&
                _opponentSnapshotsByWave.TryGetValue(wave, out var oppSnap) &&
                oppSnap != null)
            {
                _activeClashSnapshot = oppSnap;
                LatestOpponentSnapshotSummary = SnapshotSerializer.DescribeSnapshot(oppSnap);
                Plugin.Log?.LogInfo($"[PvPMatch] Both players READY for Year {wave} CLASH! Rebuilding opponent board...");
                TurnPhase = PvPTurnPhase.ClashReadyToStart;
                _boardManager.ScheduleClashBoardPreparation();
                UpdateStatusBanner();
            }
        }

        private void LaunchClashCombatNow()
        {
            if (!IsMatchActive || Wave.Instance == null) return;

            try
            {
                _castleAutoAim.EnsureLocalPlayerCastleInstanceIntact("LaunchClashCombat");
                ClashBoardManager.SetMultiplayerBoardVisible(true);

                BypassTurnGateOnce = true;
                TurnPhase = PvPTurnPhase.ClashInBattle;
                UpdateStatusBanner();

                if (_resumeViaStartBattleButton && GameplayUI.PlacingView != null)
                {
                    GameplayUI.PlacingView.StartBattle();
                }
                else
                {
                    Wave.BeginNextWaveFromPlacedCard();
                }
            }
            catch (Exception ex)
            {
                BypassTurnGateOnce = false;
                Plugin.Log?.LogError($"[PvPMatch] Failed to launch Clash combat: {ex}");
            }
        }

        private void UpdateStatusBanner()
        {
            string oppName = !string.IsNullOrEmpty(_boundTransport?.OpponentName)
                ? _boundTransport.OpponentName
                : "Opponent";

            if (!IsMatchActive)
            {
                StatusBanner = string.Empty;
                return;
            }

            string hearts = $"Hearts {LocalHearts}-{OpponentHearts}";
            string overtimePrefix = CurrentWaveNumber >= 33 ? "OT " : string.Empty;

            switch (TurnPhase)
            {
                case PvPTurnPhase.MatchOver:
                    StatusBanner = $"1v1 {MatchOutcome.ToString().ToUpperInvariant()}  |  {LocalHearts}-{OpponentHearts}";
                    break;

                case PvPTurnPhase.PvEBuilding:
                case PvPTurnPhase.PvEInBattle:
                    int nextClash = Rules.GetNextClashWave(CurrentWaveNumber);
                    string clashTag = nextClash == CurrentWaveNumber
                        ? "CLASH NEXT!"
                        : $"Clash Y{nextClash}";
                    StatusBanner = $"{overtimePrefix}{hearts}  |  {clashTag}";
                    break;

                case PvPTurnPhase.ClashWaitingForOpponent:
                    if (HasUnresolvedEarlierClash(CurrentWaveNumber, out int prevClash))
                    {
                        StatusBanner = $"{overtimePrefix}Y{CurrentWaveNumber} Clash  |  Waiting ({oppName} Y{prevClash})";
                    }
                    else
                    {
                        string oppStatus = OpponentReady ? "Syncing..." : "Building...";
                        StatusBanner = $"{overtimePrefix}Y{CurrentWaveNumber} Clash  |  {oppName}: {oppStatus}";
                    }
                    break;

                case PvPTurnPhase.ClashReadyToStart:
                case PvPTurnPhase.ClashInBattle:
                    StatusBanner = $"{overtimePrefix}Y{CurrentWaveNumber} vs {oppName}  |  {hearts}";
                    break;
            }
        }

        private static int ResolveKingIdForName(string kingName)
        {
            if (string.IsNullOrEmpty(kingName)) return 1;

            int[] candidates = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 16, 32, 64, 128, 256 };
            foreach (int id in candidates)
            {
                try
                {
                    if (MultiplayerManager.TryResolveKing(id, out KingSo resolved) && resolved != null)
                    {
                        if (string.Equals(((UnityEngine.Object)resolved).name, kingName, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(resolved.name, kingName, StringComparison.OrdinalIgnoreCase) ||
                            resolved.Owner.ToString().IndexOf(kingName, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            return id;
                        }
                    }
                }
                catch
                {
                    // Ignore out-of-range IDs
                }
            }

            return 1;
        }
    }
}
