using System;
using System.Collections.Generic;
using Core;
using Core.Entities;
using Core.Kingdoms;
using Gameplay;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MultiplayerSystems;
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
    /// Orchestrates a 1v1 Live Turn-by-Turn PvP match over PvPTransportHost.Active.
    /// Default mode is Build & Clash (Shared-Seed PvE build years + Live PvP Clash every 3rd year,
    /// 5 synced Hearts, Auto-Attack forced ON during Clashes, deterministic Round Arbiter),
    /// with slottable PvPMatchRules for future selectable modes (e.g. EveryYearDuel).
    /// </summary>
    public sealed class PvPMatchController
    {
        public static PvPMatchController Instance { get; } = new PvPMatchController();

        public const int SyntheticOpponentPlayerId = 9001;

        public PvPMatchRules Rules { get; } = new PvPMatchRules();
        public bool IsPvPModeArmed { get; private set; }
        /// <summary>Local QoL preference: drop speed to 1x when a PvP Clash launches and restore saved PvE speed afterward.</summary>
        public bool AutoSlowClashTo1x { get; set; } = true;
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

        // Prominent non-blocking Clash Result Toast (eliminates any confusion on Win/Loss/Draw)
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
        /// or we are within the 15-second post-match safety cooldown (catches trailing end-of-run coroutines).
        /// Used by all 5 layers of the official-server isolation shield.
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

        // Wave-keyed sync & arbiter state so faster opponents and long late-game battles
        // (e.g. 60s+ Year 25 Clashes) never drop packets or collide across waves.
        private readonly Dictionary<int, GameSnapshot> _opponentSnapshotsByWave = new();
        private readonly HashSet<int> _opponentReadyWaves = new();
        private readonly Dictionary<int, PvPBattleReport> _localClashReportsByWave = new();
        private readonly Dictionary<int, PvPBattleReport> _opponentClashReportsByWave = new();
        private readonly HashSet<int> _resolvedClashWaves = new();

        // Pre-match buffer for 2-player launch timing skew (e.g. Player A launches & reaches Year 3
        // while Player B is still picking a King or looking at the previous Match Over modal).
        private string _pendingPreMatchOpponentKing;
        private readonly HashSet<int> _pendingPreMatchReadyWaves = new();
        private readonly List<string> _pendingPreMatchSnapshotJsons = new();

        private bool _resumeViaStartBattleButton;
        private bool _pendingPrepareClashOnNextUpdate;
        private bool _waitingForOldBoardDespawn;
        private int _oldBoardDespawnClearFrames;
        private bool _waitingForClashBoardReady;
        private DateTime _clashBoardPrepStartedUtc = DateTime.MinValue;
        private DateTime _clashBoardMinWaitUtc = DateTime.MinValue;
        private DateTime _clashBoardTimeoutUtc = DateTime.MinValue;
        private int _expectedClashPlots;
        private int _expectedTotalTroopQuantity;
        private int _lastPolledEnemyEntities = -1;
        private int _stableReadyFrames;
        private bool _pendingClearMultiplayerBoard;
        private bool _pendingDespawnLeftoverPvEEnemies;
        private bool _restrictShopToSingleCardThisWave;
        private bool _activeRestrictedShop;
        private bool _hidShopRerollButton;
        private string _savedShopTitleText;
        private bool _hasEnteredGameplayScene;
        private bool _savedPrevAutoAttack;
        private bool _restorableAutoAttack;
        private bool _hasSavedPreClashSpeed;
        private bool _appliedClash1xThisWave;
        private Core.GameplayUI_ChangeSpeedView.Speed _savedPreClashSpeed;
        private Core.GameplayUI_ChangeSpeedView.Speed _savedPreferredSpeed;
        private int _startCombatLogCountThisWave;
        private bool _startCombatFiredThisWave;
        private bool _lastStartCombatAllowed;
        private int _blockedDuplicateStartCombatCount;
        private bool _loggedStalemateGateThisWave;
        private int _castleAttackLogCountThisWave;
        private Core.Entities.CastleBase _cachedLocalPlayerCastle;
        private Il2CppSystem.Func<UnityEngine.Vector3> _savedPlayerBaseAutoAttackPos;
        private Il2CppSystem.Func<UnityEngine.Vector3> _wrappedPlayerBaseAutoAttackPos;
        private Il2CppSystem.Func<UnityEngine.Vector3> _wrappedEnemyBaseAutoAttackPos;
        private bool _pendingMidClashInspection;
        private DateTime _midClashInspectionDueUtc = DateTime.MinValue;
        private readonly HashSet<string> _loggedExceptionTraces = new();
        private UnityEngine.Application.LogCallback _unityExceptionCallback;
        private bool _initialized;

        private PvPMatchController()
        {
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
            if (type != UnityEngine.LogType.Exception || !IsMatchActive) return;
            if (_loggedExceptionTraces.Count >= 5) return;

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
                    EnsureLocalPlayerCastleInstanceIntact("Update");
                }
                else if (_hasEnteredGameplayScene && Wave.Data == null)
                {
                    EndMatch("Returned to menu.");
                    return;
                }
            }

            if (_pendingPrepareClashOnNextUpdate)
            {
                _pendingPrepareClashOnNextUpdate = false;
                PrepareClashBoardForLaunch();
            }

            if (_waitingForOldBoardDespawn)
            {
                PollOldBoardDespawnBeforeRebuild();
            }

            if (_waitingForClashBoardReady)
            {
                PollClashBoardReadiness();
            }

            if (_pendingMidClashInspection && DateTime.UtcNow >= _midClashInspectionDueUtc)
            {
                _pendingMidClashInspection = false;
                LogMidClashEntityDiagnostics();
            }
        }

        // ---- Pre-Match Setup (Shared Seed, Mode, Arming — Host Authoritative) ----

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

        private static readonly string[] FallbackDifficultyNames =
        {
            "Peasant", "Squire", "Knight", "Lord", "Baron", "Count", "Duke", "Prince", "King"
        };

        public void CyclePvEDifficulty()
        {
            if (!CanModifyMatchRules()) return;
            int maxIndex = FallbackDifficultyNames.Length - 1;
            try
            {
                var levels = Difficulty.DifficultySO.Instance?.Levels;
                if (levels != null && levels.Length > 0)
                {
                    // Allow cycling from Peasant (0) through King (stop before King II..IX endless tiers)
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
            return IsPvPModeArmed &&
                   _boundTransport != null &&
                   _boundTransport.State == PvPConnectionState.Connected;
        }

        public void PrepareSyntheticMultiplayerSession(string localPlayerKingName)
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
            LatestOpponentSnapshotSummary = string.Empty;
            ClashToastTitle = string.Empty;
            ClashToastSubtitle = string.Empty;
            ClashToastTone = 0;
            _clashToastExpiresUtc = DateTime.MinValue;
            _pendingPrepareClashOnNextUpdate = false;
            _waitingForOldBoardDespawn = false;
            _oldBoardDespawnClearFrames = 0;
            _waitingForClashBoardReady = false;
            _lastPolledEnemyEntities = -1;
            _stableReadyFrames = 0;
            _pendingClearMultiplayerBoard = false;
            _pendingDespawnLeftoverPvEEnemies = false;
            _restrictShopToSingleCardThisWave = false;
            _activeRestrictedShop = false;
            _hidShopRerollButton = false;
            _savedShopTitleText = null;
            _capturedPvELossForEndWave = false;
            _hasEnteredGameplayScene = false;
            _restorableAutoAttack = false;
            _hasSavedPreClashSpeed = false;
            _appliedClash1xThisWave = false;
            _startCombatLogCountThisWave = 0;
            _startCombatFiredThisWave = false;
            _lastStartCombatAllowed = false;
            _blockedDuplicateStartCombatCount = 0;
            _loggedStalemateGateThisWave = false;
            _castleAttackLogCountThisWave = 0;
            _cachedLocalPlayerCastle = null;
            _savedPlayerBaseAutoAttackPos = null;
            _wrappedPlayerBaseAutoAttackPos = null;
            _wrappedEnemyBaseAutoAttackPos = null;
            _pendingMidClashInspection = false;
            _loggedExceptionTraces.Clear();
            SuppressPvELifeChange = false;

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
                // Keep stalemate strictly for genuinely extended deadlocks (5 min game time = matches SP),
                // combined with our StalemateManager.OnEnableStalemate gate so it never fires in seconds.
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
                Wave.Data.DisableWin33 = true; // Keep 1v1 PvP running into Year 33+ Overtime Clashes until 0 Hearts!
                Wave.Data.PlayerMaxLives = Rules.StartingHearts;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] StartNewGame complete: IsMultiplayer={Wave.Data.IsMultiplayer}, " +
                    $"Seed={Wave.Data.Seed}, Wave={Wave.Data.Wave}, MaxLives={Wave.Data.PlayerMaxLives}, DisableWin33=True");
            }
        }

        /// <summary>
        /// Called from Wave.Start() Postfix once the Gameplay scene objects (MultiplayerEnemyBase,
        /// KingdomAreaManager, PlayerLife) have finished spawning.
        /// Configures Wave 1 as either PvE Build or PvP Clash based on Rules.
        /// </summary>
        public void OnGameplaySceneStarted()
        {
            if (!IsMatchActive) return;

            CacheLocalPlayerCastleIfValid();
            if (Wave.Data != null)
                Wave.Data.DisableWin33 = true;
            SyncLocalPlayerLifeUI();

            bool wave1IsClash = Rules.IsClashWave(1);
            ConfigureWaveMode(isClash: wave1IsClash);
            TurnPhase = PvPTurnPhase.PvEBuilding;
            CurrentWaveNumber = 1;

            // Because Wave.StartNewGame launched with isMultiplayer=true so MultiplayerEnemyBase exists,
            // Wave.Start() skipped spawning Year 1 PvE troops. Spawn Year 1's PvE enemies now if Year 1 is PvE!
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

            // Replay any opponent snapshots that arrived while we were still on King Selection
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

            Plugin.Log?.LogInfo(
                $"[PvPMatch] Gameplay scene ready. Wave 1 mode={(wave1IsClash ? "CLASH" : "PvE Build")}, " +
                $"NextClash=Year {Rules.GetNextClashWave(1)}.");
        }

        /// <summary>
        /// Called from Prefix of Core.Wave.BeginNextWaveFromPlacedCard / GameplayUI_PlacingView.StartBattle.
        /// - On PvE Build Years: lets 9 Kings launch the shared-seed AI wave immediately with ZERO pause!
        /// - On PvP Clash Years: pauses, captures/swaps GameSnapshots, waits for both players Ready,
        ///   enables MultiplayerEnemyBase + Auto-Attack, injects opponent snapshot, and launches Clash!
        /// </summary>
        public bool TryHandleBuildToBattleTransition(bool fromStartBattleButton)
        {
            if (!IsMatchActive) return false;

            if (TurnPhase == PvPTurnPhase.MatchOver)
            {
                // Hold the game when match is already decided
                return true;
            }

            if (BypassTurnGateOnce)
            {
                BypassTurnGateOnce = false;
                TurnPhase = PvPTurnPhase.ClashInBattle;
                UpdateStatusBanner();
                return false;
            }

            if (TurnPhase == PvPTurnPhase.ClashWaitingForOpponent)
            {
                return true;
            }

            if (TurnPhase == PvPTurnPhase.ClashReadyToStart)
            {
                TurnPhase = PvPTurnPhase.ClashInBattle;
                UpdateStatusBanner();
                return false;
            }

            int currentWave = Wave.Data != null ? Wave.Data.Wave : 0;
            int upcomingWave = currentWave + 1;
            CurrentWaveNumber = upcomingWave;

            // ---- PvE BUILD YEAR: Zero waiting, normal shared-seed AI wave + full 3-king loot! ----
            if (!Rules.IsClashWave(upcomingWave))
            {
                ConfigureWaveMode(isClash: false);
                SuppressPvELifeChange = true;
                TurnPhase = PvPTurnPhase.PvEInBattle;
                UpdateStatusBanner();
                Plugin.Log?.LogInfo($"[PvPMatch] Year {upcomingWave} is a PvE Build year (Next Clash: Year {Rules.GetNextClashWave(upcomingWave)}). Starting immediately.");
                return false;
            }

            // ---- PVP CLASH YEAR: Pause, capture & swap snapshots, wait for Opponent Ready! ----
            _resumeViaStartBattleButton = fromStartBattleButton;
            LocalReady = true;
            _capturedClashReportForEndWave = null;
            TurnPhase = PvPTurnPhase.ClashWaitingForOpponent;

            // Immediately hide hand cards & disable card interaction while waiting for opponent sync
            // so played/remaining cards don't linger awkwardly on screen during the Ready wait.
            try
            {
                var hand = GameplayInterface.GameplayUI.HandCards;
                if (hand != null)
                {
                    hand.EnableRaycast(false);
                    hand.Hide();
                }
            }
            catch
            {
                // Non-fatal UI polish
            }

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
            _pendingPrepareClashOnNextUpdate = true;
        }

        private PvPBattleReport? _capturedClashReportForEndWave;

        private bool _capturedPvELossForEndWave;

        /// <summary>
        /// Called in Prefix of Core.Wave.EndWave(bool) BEFORE 9 Kings evaluates its end-of-wave
        /// branches.
        /// 1. For a PvP Clash, snapshots battle stats and flips IsMultiplayer = false so EndWave()
        ///    runs its clean normal wave-advance + Shop/Build flow instead of the 8-player Gauntlet branch.
        /// 2. For a PvE Build wave, records whether the player lost so we can forfeit their loot card pick.
        /// 3. If PlayerLife is at 1 Heart, temporarily bumps PlayerLife to 2 right before EndWave() runs
        ///    so 9 Kings executes its full Wave.Entities cleanup (preventing the 1-Heart Entities leak
        ///    across late-game Overtime years!); SyncLocalPlayerLifeUI() restores the true Heart count
        ///    immediately in OnWaveCompleted().
        /// </summary>
        public void OnBeforeEndWave()
        {
            if (!IsMatchActive) return;

            _capturedPvELossForEndWave = false;

            // Keep PlayerLife >= 2 during EndWave() so 9 Kings never takes its aborted GameOver-cleanup
            // branch (which skipped clearing Wave.Entities on lost 1-Heart PvE waves).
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
            }
            else if (TurnPhase == PvPTurnPhase.PvEInBattle)
            {
                var props = Wave.CurrentWaveProperties;
                bool pveLost = (props != null && props.Status == WaveStatus.Lost) ||
                               (Wave.Instance != null && Wave.AlliesAlive <= 0 && Wave.EnemiesAlive > 0);
                _capturedPvELossForEndWave = pveLost;
                if (pveLost)
                {
                    _restrictShopToSingleCardThisWave = true;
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

            // Ensure hand card interaction is restored for the upcoming build phase
            try
            {
                GameplayInterface.GameplayUI.HandCards?.EnableRaycast(true);
            }
            catch
            {
                // Ignore if leaving scene
            }

            if (wasClash)
            {
                _restrictShopToSingleCardThisWave = false;
                _activeRestrictedShop = false;
                RestorePlayerBaseAutoAttackDelegate();
                RestoreAutoAttackAfterClash();
                RestoreSpeedAfterClash();
                var report = _capturedClashReportForEndWave ?? BuildLocalClashReport(completedWave);
                _capturedClashReportForEndWave = null;
                SubmitLocalClashReport(report);
            }
            else
            {
                // Keep PlayerLife locked to authoritative PvP Hearts after PvE waves
                SyncLocalPlayerLifeUI();

                bool pveLost = _capturedPvELossForEndWave ||
                               (Wave.CurrentWaveProperties != null && Wave.CurrentWaveProperties.Status == WaveStatus.Lost);
                _capturedPvELossForEndWave = false;

                if (pveLost)
                {
                    _restrictShopToSingleCardThisWave = true;
                    _pendingDespawnLeftoverPvEEnemies = true;
                    ShowClashToast(
                        $"YEAR {completedWave} PvE DEFEAT — 1 CARD ONLY!",
                        $"Lost battle between Clashes — shop locked to 1 random card & no rerolls. (Hearts: You {LocalHearts} - {OpponentHearts})",
                        -1,
                        5.5);
                    Plugin.Log?.LogInfo($"[PvPMatch] PvE Build Year {completedWave} LOST — shop restricted to 1 random card, no rerolls (Hearts: {LocalHearts} vs {OpponentHearts}).");
                }
                else
                {
                    _restrictShopToSingleCardThisWave = false;
                    _activeRestrictedShop = false;
                    _pendingDespawnLeftoverPvEEnemies = false;
                    Plugin.Log?.LogInfo($"[PvPMatch] PvE Build Year {completedWave} finished (Hearts: {LocalHearts} vs {OpponentHearts}).");
                }
            }

            // Prepare next year — preserve any future-wave Ready/Snapshot packets already received
            // from a faster opponent so we NEVER deadlock across mismatched build speeds!
            int nextWave = completedWave + 1;
            CurrentWaveNumber = nextWave;
            LocalReady = false;
            _activeClashSnapshot = null;
            _startCombatFiredThisWave = false;
            _blockedDuplicateStartCombatCount = 0;
            _loggedStalemateGateThisWave = false;
            _castleAttackLogCountThisWave = 0;
            _opponentReadyWaves.Remove(completedWave);
            _opponentSnapshotsByWave.Remove(completedWave);

            if (MatchOutcome == PvPMatchOutcome.None)
            {
                TurnPhase = PvPTurnPhase.PvEBuilding;
                if (wasClash && !Rules.IsClashWave(nextWave))
                {
                    // Defer clearing & hiding the opponent Clash board until CallEndWaveUIs / PlacingView.Show
                    // so WaveEffectProcessor.ProcessEndEffects finishes cleanly with zero NRE!
                    _pendingClearMultiplayerBoard = true;
                }
            }

            UpdateStatusBanner();
        }

        /// <summary>
        /// Called in Postfix of GameplayUI.CallEndWaveUIs once end-of-wave effects finish (BEFORE
        /// SpawnWave() runs for the next wave).
        /// 1. Safely clears & hides the previous Clash's opponent board before the next PvE Build wave.
        /// 2. Safely despawns any surviving PvE enemies left on the battlefield after a lost PvE wave
        ///    so they never linger idly during the Shop/Build phase or leak into an upcoming Clash!
        /// </summary>
        public void OnAfterCallEndWaveUIs()
        {
            if (!IsMatchActive) return;

            FlushDeferredMultiplayerBoardCleanup();
            FlushLeftoverPvEEnemiesCleanup("PostPvELossEndWaveUIs");
        }

        public void FlushLeftoverPvEEnemiesCleanup(string context)
        {
            if (!IsMatchActive || Wave.Instance == null) return;

            bool shouldDespawn = _pendingDespawnLeftoverPvEEnemies ||
                                 (context == "PreClashSpawnWave" && Wave.Enemies != null && Wave.Enemies.Count > 0);
            _pendingDespawnLeftoverPvEEnemies = false;

            if (!shouldDespawn) return;

            try
            {
                int enemyCount = Wave.Enemies != null ? Wave.Enemies.Count : 0;
                int aliveCount = Wave.EnemiesAlive;
                if (enemyCount > 0 || aliveCount > 0)
                {
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Despawning leftover PvE enemies ({context}: Enemies={enemyCount}, Alive={aliveCount}).");
                    Wave.Instance.DespawnWaveEnemies();
                    Wave.ProcessDespawn();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] FlushLeftoverPvEEnemiesCleanup({context}) warning: {ex.Message}");
            }
        }

        public void FlushDeferredMultiplayerBoardCleanup()
        {
            if (!IsMatchActive || !_pendingClearMultiplayerBoard) return;
            _pendingClearMultiplayerBoard = false;

            if (!Rules.IsClashWave(CurrentWaveNumber))
            {
                Plugin.Log?.LogInfo($"[PvPMatch] Post-effects cleanup: clearing & hiding Clash board for Year {CurrentWaveNumber} PvE Build.");
                ConfigureWaveMode(isClash: false);
                LogWaveIntegrity("PostClashCleanup");
            }
        }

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
            catch
            {
                // Ignore if Wave.Data is already torn down
            }

            EndMatch($"Exited early ({source})");
        }

        /// <summary>
        /// Ends the finished match cleanly, keeps the Steam P2P lobby connected & armed,
        /// rerolls SharedSeed if Host with SharedSeed ON, notifies opponent of Rematch,
        /// and loads King Selection (falling back to MainMenu if needed).
        /// </summary>
        public void RequestRematchAndGoToKingSelection()
        {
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

            EndMatch("Rematch requested (returning to King Selection)");
            LoadSceneSafely("KingSelection", fallbackScene: "MainMenu");
        }

        /// <summary>
        /// Exits a finished 1v1 match cleanly back to Main Menu (keeps Steam Lobby open unless user leaves).
        /// </summary>
        public void ReturnToMainMenuFromMatchOver()
        {
            try
            {
                if (Wave.Data != null)
                    Wave.Data.IsMultiplayer = false;
            }
            catch { }

            EndMatch("Returned to Main Menu from Match Over");
            LoadSceneSafely("MainMenu", fallbackScene: null);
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

        /// <summary>
        /// Enforces the balanced PvE-defeat penalty in GameplayUI_ShopView.CreateStoreCards() Postfix:
        /// instead of taking away your card (which causes an empty-hand death spiral), trims the 3-card
        /// draft down to 1 random card and disables shop rerolls for that wave's reward shop.
        /// Treasure Chests and all normal/Clash shops are completely unaffected.
        /// </summary>
        public void OnShopCreateStoreCards(GameplayInterface.GameplayUI_ShopView shop)
        {
            if (!IsMatchActive || shop == null) return;

            if (!_restrictShopToSingleCardThisWave || shop.m_IsTreasureShop)
            {
                RestoreShopControlsIfModified(shop);
                return;
            }

            try
            {
                _activeRestrictedShop = true;

                var cards = shop.m_Cards;
                int originalCount = cards != null ? cards.Count : 0;
                string keptCardName = "none";

                if (cards != null && cards.Count > 1)
                {
                    int keepIndex = UnityEngine.Random.Range(0, cards.Count);
                    var keptHandCard = cards[keepIndex];
                    keptCardName = keptHandCard?.Card != null ? keptHandCard.Card.name : $"slot#{keepIndex}";

                    // Remove all other cards cleanly so exactly 1 random card remains & centers immediately
                    for (int i = cards.Count - 1; i >= 0; i--)
                    {
                        if (i == keepIndex) continue;
                        var hc = cards[i];
                        cards.RemoveAt(i);
                        if (hc != null && hc.gameObject != null)
                        {
                            hc.gameObject.SetActive(false);
                            UnityEngine.Object.Destroy(hc.gameObject);
                        }
                    }

                    shop.Update_HolderPosition();
                    shop.UpdateNavigations();
                }

                ApplyRestrictedShopUI(shop);

                Plugin.Log?.LogInfo(
                    $"[PvPMatch] PvE defeat penalty applied: trimmed shop from {originalCount} cards -> 1 random card ('{keptCardName}'), rerolls disabled.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] OnShopCreateStoreCards penalty warning: {ex.Message}");
            }
        }

        public void OnShopShown(GameplayInterface.GameplayUI_ShopView shop)
        {
            if (!IsMatchActive || shop == null) return;

            if (_activeRestrictedShop && !shop.m_IsTreasureShop)
            {
                ApplyRestrictedShopUI(shop);
            }
            else if (!_restrictShopToSingleCardThisWave || shop.m_IsTreasureShop)
            {
                RestoreShopControlsIfModified(shop);
            }
        }

        public bool ShouldBlockShopReroll(GameplayInterface.GameplayUI_ShopView shop)
        {
            if (!IsMatchActive || shop == null || shop.m_IsTreasureShop) return false;
            if (!_activeRestrictedShop && !_restrictShopToSingleCardThisWave) return false;

            Plugin.Log?.LogInfo("[PvPMatch] Blocked shop reroll due to PvE Build defeat penalty.");
            return true;
        }

        public void OnShopHidden(GameplayInterface.GameplayUI_ShopView shop)
        {
            if (shop != null)
            {
                RestoreShopControlsIfModified(shop);
            }

            if (_activeRestrictedShop)
            {
                _activeRestrictedShop = false;
                _restrictShopToSingleCardThisWave = false;
            }
        }

        private void ApplyRestrictedShopUI(GameplayInterface.GameplayUI_ShopView shop)
        {
            try
            {
                if (shop.m_RerollButton != null)
                {
                    shop.m_RerollButton.interactable = false;
                    shop.m_RerollButton.gameObject.SetActive(false);
                    _hidShopRerollButton = true;
                }

                if (shop.m_Title != null)
                {
                    if (_savedShopTitleText == null)
                        _savedShopTitleText = shop.m_Title.text;
                    shop.m_Title.text = "PvE DEFEAT - 1 CARD ONLY";
                }
            }
            catch { }
        }

        private void RestoreShopControlsIfModified(GameplayInterface.GameplayUI_ShopView shop)
        {
            try
            {
                if (_hidShopRerollButton && shop.m_RerollButton != null)
                {
                    shop.m_RerollButton.gameObject.SetActive(true);
                    shop.m_RerollButton.interactable = true;
                    _hidShopRerollButton = false;
                }

                if (_savedShopTitleText != null && shop.m_Title != null)
                {
                    shop.m_Title.text = _savedShopTitleText;
                    _savedShopTitleText = null;
                }
            }
            catch { }
        }

        public void OnPlacingViewShown()
        {
            if (!IsMatchActive) return;

            FlushDeferredMultiplayerBoardCleanup();

            // Once PlacingView opens, clear any leftover wave shop-restriction flag so manually
            // triggered build-phase shops (e.g. Treasure Chests) work completely normally.
            _restrictShopToSingleCardThisWave = false;
            _activeRestrictedShop = false;
        }

        public void OnBeforeStartWave()
        {
            if (!IsMatchActive) return;
            _restrictShopToSingleCardThisWave = false;
            _activeRestrictedShop = false;
            _appliedClash1xThisWave = false;
            _startCombatFiredThisWave = false;
            _startCombatLogCountThisWave = 0;
            _blockedDuplicateStartCombatCount = 0;
            _loggedStalemateGateThisWave = false;
            _castleAttackLogCountThisWave = 0;
            EnsureLocalPlayerCastleInstanceIntact("BeforeStartWave");
        }

        public bool ShouldAllowStartCombat(bool instant)
        {
            if (!IsMatchActive)
            {
                _lastStartCombatAllowed = true;
                return true;
            }

            if (_startCombatFiredThisWave)
            {
                _lastStartCombatAllowed = false;
                _blockedDuplicateStartCombatCount++;
                if (_blockedDuplicateStartCombatCount == 1)
                {
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Blocked duplicate StartCombat(instant={instant}) re-entry on Year {CurrentWaveNumber} " +
                        $"(Ready A:{Wave.AlliesReady}/{Wave.TotalAllies}, E:{Wave.EnemiesReady}/{Wave.TotalEnemies}, CombatOn={Wave.Data?.CombatOn}).");
                }
                return false;
            }

            _startCombatFiredThisWave = true;
            _lastStartCombatAllowed = true;
            return true;
        }

        /// <summary>
        /// Called from Postfix of Core.Kingdoms.PlayerBase.CombatOn_Change(bool combatOn).
        /// During 1v1 Clashes, applies symmetrically to BOTH PlayerBase and MultiplayerEnemyBase:
        /// 1. 1.5s opening-shot hold so neither Castle whiffs its first volley while armies sprint to mid-field.
        /// 2. Smart Cluster + Lead Auto-Aim for AoE/lobbed Castles (Ent, Castle, Stronghold, Bastion)
        ///    so volleys target the densest living enemy clump (or exposed Castle) instead of stray outliers.
        /// </summary>
        public void OnPlayerBaseCombatOnChanged(Core.Kingdoms.PlayerBase pb, bool combatOn)
        {
            if (!IsMatchActive || pb == null) return;

            if (!combatOn)
            {
                if (!pb._multiplayerEnemyBase)
                    RestorePlayerBaseAutoAttackDelegate();
                return;
            }

            if (TurnPhase != PvPTurnPhase.ClashInBattle && TurnPhase != PvPTurnPhase.ClashReadyToStart)
                return;

            try
            {
                // Ensure Clash runs at true 1x speed once CombatOn flips true (after ChangeSpeedView initializes)
                if (!pb._multiplayerEnemyBase)
                {
                    ApplyClashAuto1xSpeed(GameplayInterface.GameplayUI.ChangeSpeedView, "CombatOn");
                }

                // 1. Symmetric 1.5s opening-shot hold on both Castles
                const float ClashOpeningHoldSeconds = 1.5f;
                float holdUntil = UnityEngine.Time.time + ClashOpeningHoldSeconds;
                if (pb._nextAttackTime < holdUntil)
                {
                    pb._nextAttackTime = holdUntil;
                }

                // 2. Smart Cluster + Lead Auto-Aim for AoE/lobbed Castles (leaves Wat/Citadel/Mothership/Pagoda native)
                if (IsAoEClusterTargetCastle(pb, out float leadSeconds))
                {
                    InstallSmartClusterAutoAim(pb, leadSeconds);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] OnPlayerBaseCombatOnChanged warning: {ex.Message}");
            }
        }

        private static bool IsAoEClusterTargetCastle(Core.Kingdoms.PlayerBase pb, out float leadSeconds)
        {
            leadSeconds = 0.65f;
            var area = pb?._targetArea;
            if (area == null || area.InPlot == null) return false;

            for (int i = 0; i < area.InPlot.Count; i++)
            {
                var ent = area.InPlot[i];
                if (ent == null || ent.Pointer == IntPtr.Zero) continue;

                if (ent.TryCast<Core.Entities.Castle>() != null)
                {
                    leadSeconds = 0.75f; // Boulder flight time
                    return true;
                }
                if (ent.TryCast<Core.Entities.Ent>() != null)
                {
                    leadSeconds = 0.55f; // Grass/root eruption delay
                    return true;
                }
                if (ent.TryCast<Core.Entities.Stronghold>() != null)
                {
                    leadSeconds = 0.60f;
                    return true;
                }
                if (ent.TryCast<Core.Entities.Bastion>() != null)
                {
                    leadSeconds = 0.45f;
                    return true;
                }
            }

            return false;
        }

        private void InstallSmartClusterAutoAim(Core.Kingdoms.PlayerBase pb, float leadSeconds)
        {
            var origDelegate = pb._autoAttackPosition;
            if (origDelegate == null) return;

            bool isEnemyBase = pb._multiplayerEnemyBase;

            // Avoid double-wrapping if already wrapped
            if (!isEnemyBase && _wrappedPlayerBaseAutoAttackPos != null &&
                origDelegate.Pointer == _wrappedPlayerBaseAutoAttackPos.Pointer)
            {
                return;
            }
            if (isEnemyBase && _wrappedEnemyBaseAutoAttackPos != null &&
                origDelegate.Pointer == _wrappedEnemyBaseAutoAttackPos.Pointer)
            {
                return;
            }

            if (!isEnemyBase)
                _savedPlayerBaseAutoAttackPos = origDelegate;

            var wrapped = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Func<UnityEngine.Vector3>>(
                new Func<UnityEngine.Vector3>(() => ComputeSmartCastleTargetPosition(pb, isEnemyBase, leadSeconds, origDelegate)));

            pb._autoAttackPosition = wrapped;
            if (!isEnemyBase)
                _wrappedPlayerBaseAutoAttackPos = wrapped;
            else
                _wrappedEnemyBaseAutoAttackPos = wrapped;

            Plugin.Log?.LogInfo(
                $"[PvPMatch] Smart Cluster+Lead Auto-Aim enabled for {(isEnemyBase ? "ENEMY" : "PLAYER")} AoE Castle " +
                $"(openingHold=1.50s, lead={leadSeconds:0.00}s).");
        }

        private void RestorePlayerBaseAutoAttackDelegate()
        {
            try
            {
                if (_savedPlayerBaseAutoAttackPos != null && Wave.PlayerBase != null)
                {
                    Wave.PlayerBase._autoAttackPosition = _savedPlayerBaseAutoAttackPos;
                }
            }
            catch
            {
                // Ignore if scene is tearing down
            }
            finally
            {
                _savedPlayerBaseAutoAttackPos = null;
                _wrappedPlayerBaseAutoAttackPos = null;
                _wrappedEnemyBaseAutoAttackPos = null;
            }
        }

        private static UnityEngine.Vector3 ComputeSmartCastleTargetPosition(
            Core.Kingdoms.PlayerBase pb,
            bool isEnemyCastle,
            float leadSeconds,
            Il2CppSystem.Func<UnityEngine.Vector3> fallback)
        {
            try
            {
                var targetList = isEnemyCastle ? Wave.Allies : Wave.Enemies;
                if (targetList == null || targetList.Count == 0)
                    return fallback != null ? fallback.Invoke() : UnityEngine.Vector3.zero;

                // Determine Castle's actual blast radius (falls back to 3.5 world units)
                float blastRadius = 3.5f;
                try
                {
                    if (pb != null && pb._getAttackCircleRadius != null)
                    {
                        var rad = pb._getAttackCircleRadius.Invoke();
                        float r = Math.Max(rad.x, rad.y);
                        if (r >= 0.75f && r <= 15f)
                            blastRadius = r;
                    }
                }
                catch { }

                // Sample up to 40 living enemy troops (keeps late-game 500-unit Clashes < 0.05ms!)
                const int MaxSamples = 40;
                int totalCount = targetList.Count;
                int stride = totalCount > MaxSamples ? Math.Max(1, totalCount / MaxSamples) : 1;

                var predictedPositions = new List<UnityEngine.Vector3>(Math.Min(totalCount, MaxSamples + 4));
                Core.Entities.Troop exposedBaseTarget = null;

                for (int i = 0; i < totalCount; i += stride)
                {
                    var t = targetList[i];
                    if (t == null || t.Pointer == IntPtr.Zero || t.CurrentHP <= 0) continue;
                    if (t.gameObject == null || !t.gameObject.activeInHierarchy) continue;

                    if (t.TryCast<Core.Entities.PlayerBaseTarget>() != null)
                    {
                        exposedBaseTarget = t;
                        continue;
                    }

                    var pos = t.Position;
                    // Apply movement lead only while marching (stationary attacking troops get zero lead)
                    if (!t.IsEnemyOnAttackRange && leadSeconds > 0f)
                    {
                        UnityEngine.Vector3 dest = t.m_AttackEntity != null && t.m_AttackEntity.Pointer != IntPtr.Zero
                            ? t.m_AttackEntity.Position
                            : t.TargetBattlePoint;
                        UnityEngine.Vector3 delta = dest - pos;
                        float distSq = delta.x * delta.x + delta.y * delta.y;
                        if (distSq > 0.25f)
                        {
                            float dist = (float)Math.Sqrt(distSq);
                            float speed = (float)Math.Clamp(t.GetMoveSpeed(), 0.0, 12.0);
                            float leadDist = Math.Min(dist * 0.75f, Math.Min(speed * leadSeconds, 2.8f));
                            pos = new UnityEngine.Vector3(
                                pos.x + (delta.x / dist) * leadDist,
                                pos.y + (delta.y / dist) * leadDist,
                                pos.z);
                        }
                    }

                    predictedPositions.Add(pos);
                }

                // If striding skipped the exposed base target or zero regular troops remain, check exact base target
                if (predictedPositions.Count == 0)
                {
                    if (exposedBaseTarget != null)
                        return exposedBaseTarget.Position;

                    var oppBase = isEnemyCastle ? Wave.PlayerBase : Wave.MultiplayerEnemyBase;
                    if (oppBase != null && oppBase.HasTarget && oppBase._target != null)
                        return oppBase._target.Position;

                    return fallback != null ? fallback.Invoke() : UnityEngine.Vector3.zero;
                }

                // Score each sampled unit's blast neighborhood and aim at the centroid of the densest cluster
                UnityEngine.Vector3 castlePos = pb != null ? pb.transform.position : UnityEngine.Vector3.zero;
                float radiusSq = blastRadius * blastRadius;
                int bestIndex = 0;
                float bestScore = -1f;

                int n = predictedPositions.Count;
                for (int i = 0; i < n; i++)
                {
                    var center = predictedPositions[i];
                    int clusterHits = 0;
                    for (int j = 0; j < n; j++)
                    {
                        float dx = predictedPositions[j].x - center.x;
                        float dy = predictedPositions[j].y - center.y;
                        if (dx * dx + dy * dy <= radiusSq)
                            clusterHits++;
                    }

                    // Tie-breaker slightly favors frontline clusters closer to this Castle
                    float cdx = center.x - castlePos.x;
                    float cdy = center.y - castlePos.y;
                    float distToCastle = (float)Math.Sqrt(cdx * cdx + cdy * cdy);
                    float score = clusterHits + (1f / (1f + distToCastle * 0.1f)) * 0.35f;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIndex = i;
                    }
                }

                // Compute centroid of the winning cluster so AoE lands dead-center on the group
                var winCenter = predictedPositions[bestIndex];
                float sumX = 0f, sumY = 0f;
                int count = 0;
                for (int j = 0; j < n; j++)
                {
                    float dx = predictedPositions[j].x - winCenter.x;
                    float dy = predictedPositions[j].y - winCenter.y;
                    if (dx * dx + dy * dy <= radiusSq)
                    {
                        sumX += predictedPositions[j].x;
                        sumY += predictedPositions[j].y;
                        count++;
                    }
                }

                if (count > 0)
                    return new UnityEngine.Vector3(sumX / count, sumY / count, winCenter.z);

                return winCenter;
            }
            catch
            {
                return fallback != null ? fallback.Invoke() : UnityEngine.Vector3.zero;
            }
        }

        public bool ShouldAllowStalemateUpdate()
        {
            if (!IsMatchActive || Wave.Instance == null || Wave.Data == null)
                return true;

            if (!Wave.Data.CombatOn)
                return true;

            float battleDur = Wave.CurrentBattleDuration;
            int alliesAlive = Wave.AlliesAlive;
            int enemiesAlive = Wave.EnemiesAlive;

            // Require an extended period of battle before stalemate can ever start ticking:
            // - 120s of battle time whenever troops are still alive or fighting
            // - 45s minimum even if zero troops remain (gives Castles/Towers plenty of time to finish)
            const float ExtendedClashStalemateSeconds = 120f;
            const float ZeroTroopStalemateFloorSeconds = 45f;

            bool noTroopsAlive = alliesAlive <= 0 && enemiesAlive <= 0;
            float requiredSeconds = noTroopsAlive ? ZeroTroopStalemateFloorSeconds : ExtendedClashStalemateSeconds;

            if (battleDur < requiredSeconds)
            {
                if (Wave.Data.StalemateActive)
                    Wave.Data.StalemateActive = false;
                return false;
            }

            return true;
        }

        public bool ShouldAllowStalemateUI()
        {
            if (!IsMatchActive) return true;
            bool allow = ShouldAllowStalemateUpdate();
            if (!allow && !_loggedStalemateGateThisWave)
            {
                _loggedStalemateGateThisWave = true;
                float battleDur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Blocked early GameplayUI_Stalemate.Show() on Y{CurrentWaveNumber} (battleDur={battleDur:0.0}s).");
            }
            return allow;
        }

        public bool ShouldAllowStalemateActivation(StalemateSystem.StalemateManager manager)
        {
            if (!IsMatchActive) return true;

            float battleDur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
            int alliesAlive = Wave.Instance != null ? Wave.AlliesAlive : 0;
            int enemiesAlive = Wave.Instance != null ? Wave.EnemiesAlive : 0;
            bool pBaseTarget = Wave.PlayerBase != null && Wave.PlayerBase.HasTarget;
            bool eBaseTarget = Wave.MultiplayerEnemyBase != null && Wave.MultiplayerEnemyBase.HasTarget;

            const float ExtendedClashStalemateSeconds = 120f;
            const float ZeroTroopStalemateFloorSeconds = 45f;

            bool noTroopsAlive = alliesAlive <= 0 && enemiesAlive <= 0;
            float requiredSeconds = noTroopsAlive ? ZeroTroopStalemateFloorSeconds : ExtendedClashStalemateSeconds;
            bool allow = battleDur >= requiredSeconds;

            if (!_loggedStalemateGateThisWave || allow)
            {
                _loggedStalemateGateThisWave = true;
                float actSec = manager != null ? manager._combatActivatedSeconds : -1f;
                float lastDmg = manager != null ? manager._lastDamageTime : -1f;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] StalemateManager.OnEnableStalemate -> {(allow ? "ALLOWED" : "BLOCKED")} " +
                    $"(Y{CurrentWaveNumber}, battleDur={battleDur:0.0}s, req={requiredSeconds:0.0}s, " +
                    $"_combatAct={actSec:0.0}, _lastDmg={lastDmg:0.0}, time={UnityEngine.Time.time:0.0}, " +
                    $"Alive A:{alliesAlive}/E:{enemiesAlive}, BaseTargets P:{pBaseTarget}/E:{eBaseTarget})");
            }

            if (!allow && Wave.Data != null)
            {
                Wave.Data.StalemateActive = false;
            }

            return allow;
        }

        public void LogCastleAttackEvent(Core.Entities.CastleBase castle)
        {
            if (!IsMatchActive || TurnPhase != PvPTurnPhase.ClashInBattle) return;
            if (_castleAttackLogCountThisWave >= 6) return;
            _castleAttackLogCountThisWave++;

            float dur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
            var pb = castle != null && castle.IsMultiplayerEnemy ? Wave.MultiplayerEnemyBase : Wave.PlayerBase;
            double delay = pb != null ? pb.attackDelay : -1;
            float nextAtk = pb != null ? pb._nextAttackTime : -1f;
            bool forceAuto = pb != null && pb.forceAutoAttack;
            var aim = pb != null ? pb.AimingPosition : UnityEngine.Vector3.zero;

            Plugin.Log?.LogInfo(
                $"[PvPMatch] CastleAttack #{_castleAttackLogCountThisWave} (Y{CurrentWaveNumber}, dur={dur:0.00}s): " +
                $"side={(castle != null && castle.IsMultiplayerEnemy ? "ENEMY" : "PLAYER")}, " +
                $"delay={delay:0.00}s, nextAtk={nextAtk:0.00}, forceAuto={forceAuto}, aim=({aim.x:0.0},{aim.y:0.0})");
        }

        public void LogBaseTargetExposed(Core.Kingdoms.PlayerBase playerBase)
        {
            if (!IsMatchActive || playerBase == null) return;
            float dur = Wave.Instance != null ? Wave.CurrentBattleDuration : 0f;
            Plugin.Log?.LogInfo(
                $"[PvPMatch] PlayerBase.ExposeTarget (Y{CurrentWaveNumber}, dur={dur:0.00}s): " +
                $"side={(playerBase._multiplayerEnemyBase ? "ENEMY" : "PLAYER")}, " +
                $"HasTarget={playerBase.HasTarget}, AlliesAlive={Wave.AlliesAlive}, EnemiesAlive={Wave.EnemiesAlive}");
        }

        private void CacheLocalPlayerCastleIfValid()
        {
            try
            {
                var inst = Core.Entities.CastleBase.Instance;
                if (inst != null && inst.Pointer != IntPtr.Zero && !inst.IsMultiplayerEnemy)
                {
                    _cachedLocalPlayerCastle = inst;
                }
            }
            catch
            {
                // Ignore during teardown
            }
        }

        private void EnsureLocalPlayerCastleInstanceIntact(string context)
        {
            try
            {
                var inst = Core.Entities.CastleBase.Instance;
                if (inst != null && inst.Pointer != IntPtr.Zero && !inst.IsMultiplayerEnemy)
                {
                    _cachedLocalPlayerCastle = inst;
                    return;
                }

                if (_cachedLocalPlayerCastle != null && _cachedLocalPlayerCastle.Pointer != IntPtr.Zero)
                {
                    Plugin.Log?.LogWarning(
                        $"[PvPMatch] Restored CastleBase.Instance to local player castle ({context}; " +
                        $"was {(inst == null ? "null" : "MultiplayerEnemy")}).");
                    Core.Entities.CastleBase.Instance = _cachedLocalPlayerCastle;
                }
            }
            catch
            {
                // Ignore
            }
        }

        public void LogStartWaveDiagnostics()
        {
            if (!IsMatchActive) return;

            if (TurnPhase == PvPTurnPhase.ClashInBattle || IsCurrentWaveClash)
            {
                LogWaveIntegrity($"Clash Y{CurrentWaveNumber} StartWave");
                _pendingMidClashInspection = true;
                _midClashInspectionDueUtc = DateTime.UtcNow.AddSeconds(1.5);
            }
        }

        public void LogClashCombatDiagnostics(bool instant)
        {
            if (!IsMatchActive || !_lastStartCombatAllowed) return;

            _startCombatLogCountThisWave++;
            if (_startCombatLogCountThisWave > 3) return;

            string tag = TurnPhase == PvPTurnPhase.ClashInBattle
                ? $"Clash Y{CurrentWaveNumber} StartCombat#{_startCombatLogCountThisWave}(instant={instant})"
                : $"PvE Y{CurrentWaveNumber} StartCombat#{_startCombatLogCountThisWave}(instant={instant})";
            LogWaveIntegrity(tag);
        }

        private void LogWaveIntegrity(string tag)
        {
            try
            {
                int allies = Wave.Allies != null ? Wave.Allies.Count : -1;
                int enemies = Wave.Enemies != null ? Wave.Enemies.Count : -1;
                int entities = Wave.Entities != null ? Wave.Entities.Count : -1;
                int valid = Wave.ValidTroops != null ? Wave.ValidTroops.Count : -1;
                int despawnQ = Wave.DespawnQueue != null ? Wave.DespawnQueue.Count : -1;
                int aMelee = Wave.PlayerMeleeTroops != null ? Wave.PlayerMeleeTroops.count : -1;
                int aRanged = Wave.PlayerRangedTroops != null ? Wave.PlayerRangedTroops.count : -1;
                int aNotPrio = Wave.PlayerNotPriorityTroops != null ? Wave.PlayerNotPriorityTroops.count : -1;
                int eMelee = Wave.EnemyMeleeTroops != null ? Wave.EnemyMeleeTroops.count : -1;
                int eRanged = Wave.EnemyRangedTroops != null ? Wave.EnemyRangedTroops.count : -1;
                int eNotPrio = Wave.EnemyNotPriorityTroops != null ? Wave.EnemyNotPriorityTroops.count : -1;
                bool pBaseTarget = Wave.PlayerBase != null && Wave.PlayerBase.HasTarget;
                bool eBaseTarget = Wave.MultiplayerEnemyBase != null && Wave.MultiplayerEnemyBase.HasTarget;
                bool combatOn = Wave.Data != null && Wave.Data.CombatOn;
                bool canAct = Wave.Data != null && Wave.Data.EntitiesCanAct;
                bool isMp = Wave.Data != null && Wave.Data.IsMultiplayer;

                int enemyAreaEntities = 0;
                var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
                if (enemyAreas != null)
                {
                    for (int i = 0; i < enemyAreas.Length; i++)
                    {
                        var area = enemyAreas[i];
                        if (area != null && area.InPlot != null)
                            enemyAreaEntities += area.InPlot.Count;
                    }
                }

                Plugin.Log?.LogInfo(
                    $"[PvPMatch] {tag}: IsMP={isMp}, CombatOn={combatOn}, CanAct={canAct} | " +
                    $"Allies={allies} (Ready={Wave.AlliesReady}/{Wave.TotalAllies}, Alive={Wave.AlliesAlive}, M:{aMelee}/R:{aRanged}/NP:{aNotPrio}) | " +
                    $"Enemies={enemies} (Ready={Wave.EnemiesReady}/{Wave.TotalEnemies}, Alive={Wave.EnemiesAlive}, M:{eMelee}/R:{eRanged}/NP:{eNotPrio}) | " +
                    $"Entities={entities}, Valid={valid}, EnemyPlotEnts={enemyAreaEntities}, DespawnQ={despawnQ} | " +
                    $"BaseTargets=P:{pBaseTarget}/E:{eBaseTarget}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] {tag} diagnostics warning: {ex.Message}");
            }
        }

        private void LogMidClashEntityDiagnostics()
        {
            if (!IsMatchActive || TurnPhase != PvPTurnPhase.ClashInBattle) return;

            try
            {
                LogWaveIntegrity($"Clash Y{CurrentWaveNumber} MidCombat(+1.5s)");

                if (Wave.Allies != null && Wave.Allies.Count > 0)
                {
                    var a = Wave.Allies[0];
                    if (a != null)
                    {
                        Plugin.Log?.LogInfo(
                            $"[PvPMatch] Sample Ally[0]: name={a.name}, IsEnemy={a.IsEnemy}, IsMpEnemy={a.IsMultiplayerEnemy}, " +
                            $"Range={a.Range}, HP={a.CurrentHP:0.0}, CanAtk={a.CanAttack}, Blk={a.AttackBlocked}, " +
                            $"HasTargetCol={a.TargetCollection != null}, AtkTarget={a.m_AttackEntity?.name ?? "null"}, " +
                            $"idx={a.indexInTroopsList}, pos=({a.Position.x:0.1},{a.Position.y:0.1})");
                    }
                }

                Core.Entities.Troop sampleEnemy = null;
                int nonNullWaveEnemies = 0;
                if (Wave.Enemies != null)
                {
                    for (int i = 0; i < Wave.Enemies.Count; i++)
                    {
                        var e = Wave.Enemies[i];
                        if (e != null && e.Pointer != IntPtr.Zero)
                        {
                            nonNullWaveEnemies++;
                            if (sampleEnemy == null) sampleEnemy = e;
                        }
                    }
                }
                if (sampleEnemy == null && KingdomAreaManager.multiplayerEnemyAreas != null)
                {
                    var areas = KingdomAreaManager.multiplayerEnemyAreas;
                    for (int i = 0; i < areas.Length && sampleEnemy == null; i++)
                    {
                        var area = areas[i];
                        if (area == null || !area.IsTroop || area.InPlot == null) continue;
                        for (int j = 0; j < area.InPlot.Count; j++)
                        {
                            sampleEnemy = area.InPlot[j]?.TryCast<Core.Entities.Troop>();
                            if (sampleEnemy != null) break;
                        }
                    }
                }

                if (sampleEnemy != null)
                {
                    bool inWaveEnemies = Wave.Enemies != null && Wave.Enemies.Contains(sampleEnemy);
                    bool inWaveEntities = Wave.Entities != null && Wave.Entities.Contains(sampleEnemy);
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Sample Enemy[0] (nonNullWaveEnemies={nonNullWaveEnemies}): name={sampleEnemy.name}, IsEnemy={sampleEnemy.IsEnemy}, IsMpEnemy={sampleEnemy.IsMultiplayerEnemy}, " +
                        $"Range={sampleEnemy.Range}, HP={sampleEnemy.CurrentHP:0.0}, CanAtk={sampleEnemy.CanAttack}, Blk={sampleEnemy.AttackBlocked}, " +
                        $"HasTargetCol={sampleEnemy.TargetCollection != null}, inWaveEnemies={inWaveEnemies}, inWaveEntities={inWaveEntities}, " +
                        $"AtkTarget={sampleEnemy.m_AttackEntity?.name ?? "null"}, idx={sampleEnemy.indexInTroopsList}, " +
                        $"pos=({sampleEnemy.Position.x:0.1},{sampleEnemy.Position.y:0.1})");
                }
                else
                {
                    Plugin.Log?.LogWarning($"[PvPMatch] Sample Enemy[0]: NONE found (nonNullWaveEnemies={nonNullWaveEnemies})!");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] MidCombat diagnostics warning: {ex.Message}");
            }
        }

        public void EndMatch(string reason)
        {
            if (!IsMatchActive) return;
            Plugin.Log?.LogInfo($"[PvPMatch] Ending 1v1 PvP match: {reason}");

            // Keep official-server isolation shield active for 15s to block any trailing end-of-run coroutines
            _serverShieldCooldownUntilUtc = DateTime.UtcNow.AddSeconds(15);

            RestorePlayerBaseAutoAttackDelegate();
            RestoreAutoAttackAfterClash();
            RestoreSpeedAfterClash();

            // Clear our synthetic MultiplayerSession so 9 Kings never attempts to submit/abandon runId 999001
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
            LocalReady = false;
            SuppressPvELifeChange = false;
            _activeClashSnapshot = null;
            _opponentSnapshotsByWave.Clear();
            _opponentReadyWaves.Clear();
            _localClashReportsByWave.Clear();
            _opponentClashReportsByWave.Clear();
            _resolvedClashWaves.Clear();
            _capturedClashReportForEndWave = null;
            _syntheticOpponentRun = null;
            _syntheticOpponentSnapshots = null;
            _pendingPrepareClashOnNextUpdate = false;
            _waitingForOldBoardDespawn = false;
            _oldBoardDespawnClearFrames = 0;
            _waitingForClashBoardReady = false;
            _lastPolledEnemyEntities = -1;
            _stableReadyFrames = 0;
            _pendingClearMultiplayerBoard = false;
            _pendingDespawnLeftoverPvEEnemies = false;
            _restrictShopToSingleCardThisWave = false;
            _activeRestrictedShop = false;
            _hidShopRerollButton = false;
            _savedShopTitleText = null;
            _capturedPvELossForEndWave = false;
            _hasEnteredGameplayScene = false;
            _startCombatLogCountThisWave = 0;
            _startCombatFiredThisWave = false;
            _lastStartCombatAllowed = false;
            _blockedDuplicateStartCombatCount = 0;
            _loggedStalemateGateThisWave = false;
            _castleAttackLogCountThisWave = 0;
            _cachedLocalPlayerCastle = null;
            _savedPlayerBaseAutoAttackPos = null;
            _wrappedPlayerBaseAutoAttackPos = null;
            _wrappedEnemyBaseAutoAttackPos = null;
            _pendingMidClashInspection = false;
            ClashToastTitle = string.Empty;
            ClashToastSubtitle = string.Empty;
            ClashToastTone = 0;
            _clashToastExpiresUtc = DateTime.MinValue;
            BypassTurnGateOnce = false;

            UpdateStatusBanner();
        }

        // ---- PvE vs Clash Switching & Auto-Attack Enforcement ----

        private void ConfigureWaveMode(bool isClash)
        {
            if (!isClash && (HasAnyPlacedMultiplayerEnemyArea() || Wave.CurrentMultiplayerEnemySnapshot != null))
            {
                ClearMultiplayerBoard();
            }

            if (Wave.Data != null)
            {
                Wave.Data.IsMultiplayer = isClash;
            }

            SetMultiplayerBoardVisible(isClash);

            if (isClash)
            {
                EnforceAutoAttackForClash();
            }
        }

        private static bool HasAnyPlacedMultiplayerEnemyArea()
        {
            var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
            if (enemyAreas == null) return false;

            for (int i = 0; i < enemyAreas.Length; i++)
            {
                var area = enemyAreas[i];
                if (area == null) continue;
                if (area.HasPlaced ||
                    (area.InPlot != null && area.InPlot.Count > 0) ||
                    (area.Skeletons != null && area.Skeletons.Count > 0))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Clears the opponent's Clash board exclusively through 9 Kings' native KingdomArea.ClearInternal
        /// lifecycle. NEVER manually mutate Wave.Entities, Wave.EntityTransforms, Wave.EntityDatas,
        /// Wave.ValidTroops, or Wave.ClearTargetCollections — those are parallel job-system arrays
        /// indexed by Entity.indexInTroopsList and are kept in lockstep by Entity.OnDestroy/Dispose.
        /// </summary>
        private static void ClearMultiplayerBoard()
        {
            try
            {
                if (Wave.Instance == null) return;
                Instance.CacheLocalPlayerCastleIfValid();

                var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
                if (enemyAreas != null)
                {
                    for (int i = 0; i < enemyAreas.Length; i++)
                    {
                        var area = enemyAreas[i];
                        if (area == null) continue;

                        if (!area.gameObject.activeSelf)
                            area.gameObject.SetActive(true);

                        area.CancelPendingTroopSpawns();

                        if (area.HasPlaced ||
                            (area.InPlot != null && area.InPlot.Count > 0) ||
                            (area.Skeletons != null && area.Skeletons.Count > 0))
                        {
                            area.ClearInternal(
                                trackPermanentLoss: false,
                                triggerTroopRemovalEffects: false,
                                playClearSFX: false);
                        }
                    }
                }

                TrapperTrapsManager.ReleaseMultiplayerEnemyTraps();
                Wave.MultiplayerEnemyWallsRepresentation?.Clear(false);

                // CRITICAL: Clear dangling attack delegates & reset attack timers on MultiplayerEnemyBase
                // and MultiplayerEnemyWarlordManager so PlayerBase.Update() never throws NRE during PvE
                // and never carries stale attack cooldown timestamps into the next Clash.
                var enemyBase = Wave.MultiplayerEnemyBase;
                if (enemyBase != null)
                {
                    enemyBase._canAttack = null;
                    enemyBase._attackFunction = null;
                    enemyBase._autoAttackPosition = null;
                    enemyBase._getAttackCircleRadius = null;
                    enemyBase._targetArea = null;
                    enemyBase._lastAttackTime = 0f;
                    enemyBase._nextAttackTime = 0f;
                    enemyBase.TakingDamage = false;
                    enemyBase.forceAutoAttack = false;
                }

                var enemyWarlords = Wave.MultiplayerEnemyWarlordManager;
                if (enemyWarlords != null)
                {
                    enemyWarlords.HideBanner();
                    enemyWarlords._canAttack = null;
                    enemyWarlords._attackFunction = null;
                    enemyWarlords._autoAttackPosition = null;
                    enemyWarlords._getAttackCircleRadius = null;
                }

                Wave.CurrentMultiplayerEnemySnapshot = null;
                if (Instance._syntheticOpponentSnapshots != null)
                {
                    Instance._syntheticOpponentSnapshots.Clear();
                    Instance._syntheticOpponentSnapshots.FinalSnapshot = null;
                }

                Instance.EnsureLocalPlayerCastleInstanceIntact("PostClearMultiplayerBoard");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] ClearMultiplayerBoard warning: {ex.Message}");
            }
        }

        private static void SetMultiplayerBoardVisible(bool visible)
        {
            try
            {
                if (Wave.Instance == null) return;

                // IMPORTANT: Keep Wave.MultiplayerEnemyBase and KingdomAreaManager.multiplayerEnemyAreas
                // GameObjects ACTIVE at all times! Toggling SetActive(false) on them breaks PlayerBaseTarget
                // subscriptions and causes NullReferenceExceptions inside SpawnWave/RefreshMultiplayerMap.
                // ClearMultiplayerBoard() already wipes all placed enemy entities cleanly during PvE Build years;
                // we only toggle the purely visual map/life/wall overlays here.
                if (Wave.MultiplayerMap != null)
                    Wave.MultiplayerMap.SetActive(visible);

                if (Wave.MultiplayerEnemyLifeVisual != null)
                    Wave.MultiplayerEnemyLifeVisual.gameObject.SetActive(visible);

                if (Wave.MultiplayerEnemyWallsRepresentation != null)
                    Wave.MultiplayerEnemyWallsRepresentation.gameObject.SetActive(visible);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] SetMultiplayerBoardVisible({visible}) warning: {ex.Message}");
            }
        }

        private void EnforceAutoAttackForClash()
        {
            if (!Rules.ForceAutoAttackOnClash) return;

            try
            {
                if (!_restorableAutoAttack && Wave.PlayerBase != null)
                {
                    _savedPrevAutoAttack = Wave.PlayerBase.forceAutoAttack;
                    _restorableAutoAttack = true;
                }

                GameplayManager.SetAutoAttack(true);
                if (Wave.PlayerBase != null)
                {
                    Wave.PlayerBase.forceAutoAttack = true;
                }
                if (Wave.MultiplayerEnemyBase != null)
                {
                    Wave.MultiplayerEnemyBase.forceAutoAttack = true;
                }
                Plugin.Log?.LogInfo("[PvPMatch] Auto-Attack forced ON symmetrically for both castles in PvP Clash.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] EnforceAutoAttackForClash warning: {ex.Message}");
            }
        }

        private void RestoreAutoAttackAfterClash()
        {
            if (!_restorableAutoAttack) return;
            _restorableAutoAttack = false;

            try
            {
                if (Wave.PlayerBase != null)
                {
                    Wave.PlayerBase.forceAutoAttack = _savedPrevAutoAttack;
                }
            }
            catch
            {
                // Ignore if leaving scene
            }
        }

        public void OnChangeSpeedViewShown(Core.GameplayUI_ChangeSpeedView speedView, string source)
        {
            if (!IsMatchActive || !AutoSlowClashTo1x) return;
            if (TurnPhase != PvPTurnPhase.ClashInBattle && TurnPhase != PvPTurnPhase.ClashReadyToStart) return;

            ApplyClashAuto1xSpeed(speedView, source);
        }

        private void ApplyClashAuto1xSpeed(Core.GameplayUI_ChangeSpeedView speedView, string source)
        {
            if (!AutoSlowClashTo1x || _appliedClash1xThisWave) return;

            try
            {
                speedView ??= GameplayInterface.GameplayUI.ChangeSpeedView;
                if (speedView == null) return;

                float beforeScale = UnityEngine.Time.timeScale;
                if (!_hasSavedPreClashSpeed)
                {
                    _savedPreClashSpeed = Core.GameplayUI_ChangeSpeedView.FastingForward;
                    _savedPreferredSpeed = speedView.m_PreferredFastingForward;
                    _hasSavedPreClashSpeed = true;
                }

                speedView.SetNormalSpeed();
                if (UnityEngine.Time.timeScale > 1.01f)
                {
                    UnityEngine.Time.timeScale = 1f;
                }

                _appliedClash1xThisWave = true;
                Plugin.Log?.LogInfo(
                    $"[PvPMatch] Clash Auto-1x ({source}): speed -> {Core.GameplayUI_ChangeSpeedView.FastingForward}, " +
                    $"timeScale {beforeScale:0.00} -> {UnityEngine.Time.timeScale:0.00} " +
                    $"(saved PvE={_savedPreClashSpeed}, pref={_savedPreferredSpeed}).");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[PvPMatch] ApplyClashAuto1xSpeed({source}) warning: {ex.Message}");
            }
        }

        private void RestoreSpeedAfterClash()
        {
            _appliedClash1xThisWave = false;
            if (!_hasSavedPreClashSpeed) return;
            _hasSavedPreClashSpeed = false;

            try
            {
                var speedView = GameplayInterface.GameplayUI.ChangeSpeedView;
                if (speedView != null)
                {
                    speedView.m_PreferredFastingForward = _savedPreferredSpeed;
                    speedView.SetPreferred(_savedPreferredSpeed);
                    speedView.EnableFastingForward(_savedPreClashSpeed);
                    Plugin.Log?.LogInfo(
                        $"[PvPMatch] Clash ended: restored PvE speed -> {_savedPreClashSpeed} " +
                        $"(pref={_savedPreferredSpeed}, timeScale={UnityEngine.Time.timeScale:0.00}).");
                }
            }
            catch
            {
                // Ignore if leaving scene
            }
        }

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

        // ---- Round Arbiter (Synced Hearts) ----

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

            // If we were waiting at the next Clash for this earlier Clash's long battle to finish,
            // re-check whether the next Clash can launch now!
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
            _clashToastExpiresUtc = DateTime.MinValue; // Modal takes over from toast

            Plugin.Log?.LogInfo(
                $"[PvPMatch] === MATCH OVER: {MatchOutcome} ({MatchOverReason}) | Final: You {LocalHearts} - {OpponentHearts} Opp ===");

            PlayMatchOverSfx(outcome);
            UpdateStatusBanner();
        }

        private static void PlayMatchOverSfx(PvPMatchOutcome outcome)
        {
            try
            {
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

        // ---- Transport Event Wiring ----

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
            switch (packet.Type)
            {
                case PvPPacketType.MatchConfig:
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
                    if (PvPBattleReport.TryParse(packet.GetPayloadAsUtf8(), out var oppReport))
                    {
                        _opponentClashReportsByWave[oppReport.Wave] = oppReport;
                        Plugin.Log?.LogInfo($"[PvPMatch] Received opponent Clash result: {oppReport.Serialize()}");
                        TryResolveClashArbiterForWave(oppReport.Wave);
                    }
                    break;

                case PvPPacketType.MatchForfeit:
                    if (IsMatchActive && TurnPhase != PvPTurnPhase.MatchOver)
                    {
                        string oppName = !string.IsNullOrEmpty(_boundTransport?.OpponentName)
                            ? _boundTransport.OpponentName
                            : "Opponent";
                        Plugin.Log?.LogInfo($"[PvPMatch] Opponent forfeited ({packet.GetPayloadAsUtf8()}) -> awarding Victory!");
                        OpponentHearts = 0;
                        TriggerMatchOver(PvPMatchOutcome.Victory, $"{oppName} forfeited the match!");
                    }
                    break;

                case PvPPacketType.RematchReady:
                    OpponentWantsRematch = true;
                    Plugin.Log?.LogInfo("[PvPMatch] Opponent requested a Rematch!");
                    UpdateStatusBanner();
                    break;
            }
        }

        private void HandleOpponentKingSelected(string kingName)
        {
            if (string.IsNullOrEmpty(kingName)) return;

            if (!IsMatchActive || TurnPhase == PvPTurnPhase.MatchOver || _syntheticOpponentRun == null)
            {
                if (IsPvPModeArmed)
                {
                    _pendingPreMatchOpponentKing = kingName;
                    Plugin.Log?.LogInfo($"[PvPMatch] Buffered pre-match opponent king -> {kingName}");
                }
                return;
            }

            int kingId = ResolveKingIdForName(kingName);
            if (kingId >= 0)
            {
                _syntheticOpponentRun.kingId = kingId;
                Plugin.Log?.LogInfo($"[PvPMatch] Updated opponent king -> {kingName} (kingId={kingId})");
            }
        }

        private static int ParseWaveFromPayload(string payload, int fallbackWave)
        {
            if (!string.IsNullOrWhiteSpace(payload))
            {
                foreach (string part in payload.Split('|'))
                {
                    int eq = part.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = part.Substring(0, eq).Trim();
                    string val = part.Substring(eq + 1).Trim();
                    if (string.Equals(key, "wave", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(val, out int parsed) && parsed > 0)
                    {
                        return parsed;
                    }
                }
            }
            return Math.Max(1, fallbackWave);
        }

        private void HandleOpponentReadyPacket(string payload)
        {
            int readyWave = ParseWaveFromPayload(payload, CurrentWaveNumber);

            if (!IsMatchActive || TurnPhase == PvPTurnPhase.MatchOver)
            {
                if (IsPvPModeArmed)
                {
                    _pendingPreMatchReadyWaves.Add(readyWave);
                    Plugin.Log?.LogInfo($"[PvPMatch] Buffered pre-match Opponent Ready ({payload} -> Year {readyWave}).");
                }
                return;
            }

            // Always record opponent Ready keyed by wave (even if we are still in an earlier PvE wave!)
            // so a faster opponent NEVER deadlocks our Clash sync.
            _opponentReadyWaves.Add(readyWave);
            Plugin.Log?.LogInfo($"[PvPMatch] Opponent Ready received ({payload} -> stored for Year {readyWave}).");
            UpdateStatusBanner();
            CheckIfClashSyncComplete();
        }

        private void HandleOpponentSnapshotPacket(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return;

            if (!IsMatchActive || TurnPhase == PvPTurnPhase.MatchOver)
            {
                if (IsPvPModeArmed)
                {
                    if (_pendingPreMatchSnapshotJsons.Count >= 4)
                        _pendingPreMatchSnapshotJsons.RemoveAt(0);
                    _pendingPreMatchSnapshotJsons.Add(json);
                    Plugin.Log?.LogInfo($"[PvPMatch] Buffered pre-match opponent snapshot ({json.Length} chars; queued={_pendingPreMatchSnapshotJsons.Count}).");
                }
                return;
            }

            if (!SnapshotSerializer.TryDeserializeAndValidate(json, out var snapshot, out string error))
            {
                Plugin.Log?.LogError($"[PvPMatch] Invalid opponent snapshot received: {error}");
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
                    int kingId = ResolveKingIdForName(snapKing);
                    if (kingId >= 0)
                        _syntheticOpponentRun.kingId = kingId;
                }
            }

            Plugin.Log?.LogInfo($"[PvPMatch] Stored opponent snapshot for Clash Year {targetWave}: {LatestOpponentSnapshotSummary}");
            UpdateStatusBanner();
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
                _pendingPrepareClashOnNextUpdate = true;
                UpdateStatusBanner();
            }
        }

        /// <summary>
        /// Stage 1 of Clash launch: if any previous opponent entities remain on multiplayerEnemyAreas
        /// (e.g. Every-Year Duel mode), clear them cleanly and wait for Unity OnDestroy / Wave.DespawnQueue
        /// to finish draining BEFORE invoking RefreshMultiplayerMap().
        /// </summary>
        private void PrepareClashBoardForLaunch()
        {
            if (!IsMatchActive || Wave.Instance == null) return;

            try
            {
                _pendingClearMultiplayerBoard = false;

                if (_activeClashSnapshot == null &&
                    _opponentSnapshotsByWave.TryGetValue(CurrentWaveNumber, out var snap))
                {
                    _activeClashSnapshot = snap;
                }

                if (HasAnyPlacedMultiplayerEnemyArea())
                {
                    Plugin.Log?.LogInfo("[PvPMatch] Previous enemy plots still present — clearing & draining despawn before Clash rebuild.");
                    ClearMultiplayerBoard();
                    Wave.ProcessDespawn();
                    _waitingForOldBoardDespawn = true;
                    _oldBoardDespawnClearFrames = 0;
                    return;
                }

                BeginMultiplayerMapRebuild();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPMatch] Failed to prepare Clash board: {ex}");
                LaunchClashCombatNow();
            }
        }

        private void PollOldBoardDespawnBeforeRebuild()
        {
            if (!IsMatchActive || Wave.Instance == null)
            {
                _waitingForOldBoardDespawn = false;
                return;
            }

            try
            {
                if (Wave.Despawning)
                {
                    Wave.ProcessDespawn();
                    _oldBoardDespawnClearFrames = 0;
                    return;
                }

                if (HasAnyPlacedMultiplayerEnemyArea())
                {
                    _oldBoardDespawnClearFrames = 0;
                    return;
                }

                // Wait 2 clean frames so Unity finishes End-of-Frame OnDestroy() -> Entity.Dispose()
                // for all old opponent entities before spawning the new Clash board.
                _oldBoardDespawnClearFrames++;
                if (_oldBoardDespawnClearFrames < 2)
                    return;

                _waitingForOldBoardDespawn = false;
                BeginMultiplayerMapRebuild();
            }
            catch (Exception ex)
            {
                _waitingForOldBoardDespawn = false;
                Plugin.Log?.LogError($"[PvPMatch] PollOldBoardDespawnBeforeRebuild failed: {ex}");
                BeginMultiplayerMapRebuild();
            }
        }

        /// <summary>
        /// Stage 2 of Clash launch: switch wave mode to Clash, trigger RefreshMultiplayerMap(),
        /// and poll until every expected plot and full troop squad has finished spawning (scales
        /// dynamically from early 3-plot Year 3 boards up to massive 25-plot / 500+ troop Year 33 boards).
        /// </summary>
        private void BeginMultiplayerMapRebuild()
        {
            try
            {
                ConfigureWaveMode(isClash: true);

                var snap = _activeClashSnapshot;
                _expectedClashPlots = 0;
                _expectedTotalTroopQuantity = 0;

                if (snap?.Areas != null)
                {
                    for (int i = 0; i < snap.Areas.Count; i++)
                    {
                        var a = snap.Areas[i];
                        if (a != null && !string.IsNullOrEmpty(a.PlacedCardName))
                        {
                            _expectedClashPlots++;
                            if (a.TroopQuantity > 0)
                                _expectedTotalTroopQuantity += a.TroopQuantity;
                        }
                    }
                }

                if (snap != null)
                {
                    if (_syntheticOpponentSnapshots != null)
                    {
                        _syntheticOpponentSnapshots.Clear();
                        _syntheticOpponentSnapshots.Add(snap);
                        _syntheticOpponentSnapshots.FinalSnapshot = snap;
                    }

                    // Clear CurrentMultiplayerEnemySnapshot first so Wave.SpawnWave() -> RefreshMultiplayerMap()
                    // never early-outs thinking the board is already loaded; GetWaveSnapshot / GetBoardSnapshots
                    // supply the fresh Clash snapshot directly.
                    Wave.CurrentMultiplayerEnemySnapshot = null;
                    Plugin.Log?.LogInfo($"[PvPMatch] Calling Wave.SpawnWave() for Clash Year {CurrentWaveNumber} with fresh snapshot...");
                    Wave.SpawnWave();
                }

                // Scale readiness timeout dynamically for late-game armies (Year 20-33, 25 plots, 500+ troops)
                double timeoutSec = Math.Clamp(6.0 + _expectedClashPlots * 0.4 + _expectedTotalTroopQuantity * 0.02, 6.0, 25.0);
                var now = DateTime.UtcNow;
                _clashBoardPrepStartedUtc = now;
                _clashBoardMinWaitUtc = now.AddMilliseconds(250);
                _clashBoardTimeoutUtc = now.AddSeconds(timeoutSec);
                _lastPolledEnemyEntities = -1;
                _stableReadyFrames = 0;
                _waitingForClashBoardReady = true;
                UpdateStatusBanner();
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[PvPMatch] BeginMultiplayerMapRebuild failed: {ex}");
                LaunchClashCombatNow();
            }
        }

        private void PollClashBoardReadiness()
        {
            var now = DateTime.UtcNow;
            if (now < _clashBoardMinWaitUtc) return;

            int spawnedPlots = 0;
            int populatedPlots = 0;
            int troopPlots = 0;
            int fullTroopPlots = 0;
            int totalEnemyEntities = 0;

            try
            {
                var enemyAreas = KingdomAreaManager.multiplayerEnemyAreas;
                if (enemyAreas != null)
                {
                    for (int i = 0; i < enemyAreas.Length; i++)
                    {
                        var area = enemyAreas[i];
                        if (area == null || !area.HasPlaced) continue;
                        spawnedPlots++;

                        int inPlot = area.InPlot != null ? area.InPlot.Count : 0;
                        totalEnemyEntities += inPlot;
                        if (inPlot > 0)
                            populatedPlots++;

                        if (area.IsTroop)
                        {
                            troopPlots++;
                            int targetPhys = Math.Max(1, area.TargetPhysicalTroopCount);
                            if (inPlot >= targetPhys)
                                fullTroopPlots++;
                        }
                    }
                }
            }
            catch
            {
                // Keep waiting until timeout if transiently unavailable
            }

            bool spawningDone = Wave.Data == null ||
                                (!Wave.Data.SpawningEnemies && Wave.Data.AreasSpawningAllies == 0 && !Wave.Despawning);
            bool criteriaMet = spawnedPlots >= _expectedClashPlots &&
                               populatedPlots >= _expectedClashPlots &&
                               fullTroopPlots >= troopPlots &&
                               spawningDone;

            if (criteriaMet && totalEnemyEntities == _lastPolledEnemyEntities)
            {
                _stableReadyFrames++;
            }
            else
            {
                _stableReadyFrames = 0;
            }
            _lastPolledEnemyEntities = totalEnemyEntities;

            bool boardReady = criteriaMet && _stableReadyFrames >= 2;
            bool timedOut = now >= _clashBoardTimeoutUtc;

            if (!boardReady && !timedOut)
                return;

            _waitingForClashBoardReady = false;

            int elapsedMs = (int)(now - _clashBoardPrepStartedUtc).TotalMilliseconds;
            int waveEnemiesNow = Wave.Enemies != null ? Wave.Enemies.Count : -1;
            Plugin.Log?.LogInfo(
                $"[PvPMatch] Opponent Clash board {(boardReady ? "READY" : "TIMEOUT")} in {elapsedMs}ms " +
                $"(plots={spawnedPlots}/{_expectedClashPlots}, populated={populatedPlots}/{_expectedClashPlots}, " +
                $"troopSquads={fullTroopPlots}/{troopPlots}, plotEnts={totalEnemyEntities}, Wave.Enemies={waveEnemiesNow}) -> launching combat!");

            LaunchClashCombatNow();
        }

        /// <summary>
        /// Stage 2 of Clash launch: opponent grid is rendered, now resume combat.
        /// </summary>
        private void LaunchClashCombatNow()
        {
            if (!IsMatchActive || Wave.Instance == null) return;

            try
            {
                // Ensure opponent board stays visible & local castle singleton intact right as combat starts
                EnsureLocalPlayerCastleInstanceIntact("LaunchClashCombat");
                SetMultiplayerBoardVisible(true);

                BypassTurnGateOnce = true;
                TurnPhase = PvPTurnPhase.ClashInBattle;
                UpdateStatusBanner();

                if (_resumeViaStartBattleButton && GameplayInterface.GameplayUI.PlacingView != null)
                {
                    GameplayInterface.GameplayUI.PlacingView.StartBattle();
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

            string seedLabel = Rules.UseSharedSeed ? $"Seed {Rules.SharedSeed}" : "Indep. Seeds";

            if (!IsMatchActive)
            {
                StatusBanner = IsPvPModeArmed
                    ? $"1v1 {Rules.ModeDisplayName} | Diff: {GetSyncedDifficultyDisplayName()} | {seedLabel} | {Rules.StartingHearts} HP | Pick King & Play"
                    : string.Empty;
                return;
            }

            string hearts = $"Hearts {LocalHearts}-{OpponentHearts}";
            string clashNote = !string.IsNullOrEmpty(LastClashSummary) ? $" | {LastClashSummary}" : string.Empty;
            string overtimePrefix = CurrentWaveNumber >= 33 ? "OVERTIME " : string.Empty;

            switch (TurnPhase)
            {
                case PvPTurnPhase.MatchOver:
                    StatusBanner = $"1v1 MATCH OVER: {MatchOutcome}! Final {hearts} ({ClashesCompleted} Clashes) | {MatchOverReason}";
                    break;

                case PvPTurnPhase.PvEBuilding:
                case PvPTurnPhase.PvEInBattle:
                    int nextClash = Rules.GetNextClashWave(CurrentWaveNumber);
                    string yearTag = nextClash == CurrentWaveNumber
                        ? $"{overtimePrefix}Year {CurrentWaveNumber} CLASH NEXT!"
                        : $"{overtimePrefix}Year {CurrentWaveNumber} PvE Build (Clash Y{nextClash})";
                    StatusBanner = $"1v1 | {yearTag} | {hearts} | {seedLabel}{clashNote}";
                    break;

                case PvPTurnPhase.ClashWaitingForOpponent:
                    if (HasUnresolvedEarlierClash(CurrentWaveNumber, out int prevClash))
                    {
                        StatusBanner = $"{overtimePrefix}CLASH YEAR {CurrentWaveNumber} | {hearts} | Waiting for {oppName}'s Year {prevClash} Clash battle to finish...";
                    }
                    else
                    {
                        string oppReadyText = OpponentReady ? "Ready" : "Building...";
                        string snapText = HasOpponentSnapshotForTurn ? "Snap OK" : "Waiting Snap...";
                        StatusBanner = $"{overtimePrefix}CLASH YEAR {CurrentWaveNumber} SYNC | {hearts} | You: Ready | {oppName}: {oppReadyText} ({snapText})";
                    }
                    break;

                case PvPTurnPhase.ClashReadyToStart:
                case PvPTurnPhase.ClashInBattle:
                    string autoStr = Rules.ForceAutoAttackOnClash ? " [AUTO-ATK]" : "";
                    StatusBanner = $"{overtimePrefix}CLASH YEAR {CurrentWaveNumber} vs {oppName}{autoStr} | {hearts} | {LatestOpponentSnapshotSummary}";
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
