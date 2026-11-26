using System;
using System.Globalization;

namespace _9_Kings_Mod.Gameplay
{
    /// <summary>
    /// Slottable 1v1 PvP game modes. New modes can be added here and resolved
    /// cleanly via PvPMatchRules without changing transport or patch plumbing.
    /// </summary>
    public enum PvPGameMode
    {
        /// <summary>PvE Shared-Seed build years interspersed with Live PvP Clashes every N years (default: 3).</summary>
        BuildAndClash = 0,

        /// <summary>Live PvP Clash every single year (slottable future/selectable mode).</summary>
        EveryYearDuel = 1
    }

    public enum PvPTieBreakerMode
    {
        /// <summary>If both players win locally, the faster clear wins (within 0.5s tolerance = Draw).</summary>
        FasterClearWins = 0,

        /// <summary>If both players win locally, round is a Draw (0 Hearts lost).</summary>
        DrawOnDoubleWin = 1
    }

    /// <summary>
    /// Synced match configuration exchanged via PvPPacketType.MatchConfig.
    /// </summary>
    public sealed class PvPMatchRules
    {
        public PvPGameMode Mode { get; set; } = PvPGameMode.BuildAndClash;
        public int ClashInterval { get; set; } = 3;
        public int StartingHearts { get; set; } = 5;
        public bool ForceAutoAttackOnClash { get; set; } = true;
        public PvPTieBreakerMode TieBreaker { get; set; } = PvPTieBreakerMode.DrawOnDoubleWin;
        public bool UseSharedSeed { get; set; } = false;
        public int SharedSeed { get; set; } = 123456789;
        /// <summary>
        /// Index into DifficultySO.Instance.Levels (0=Peasant, 1=Squire, 2=Knight, 3=Baron, 4=Duke, 5=Prince, 6=King).
        /// Synced via MatchConfig so both players always fight identical PvE waves regardless of local KingSelection UI.
        /// </summary>
        public int PvEDifficultyIndex { get; set; } = 2;

        public int EffectiveClashInterval => Mode == PvPGameMode.EveryYearDuel ? 1 : Math.Max(1, ClashInterval);

        public bool IsClashWave(int waveNumber)
        {
            if (waveNumber <= 0) return false;
            return waveNumber % EffectiveClashInterval == 0;
        }

        public int GetNextClashWave(int currentOrUpcomingWave)
        {
            int interval = EffectiveClashInterval;
            int w = Math.Max(1, currentOrUpcomingWave);
            int rem = w % interval;
            return rem == 0 ? w : w + (interval - rem);
        }

        public string ModeDisplayName => Mode switch
        {
            PvPGameMode.BuildAndClash => $"Build & Clash (Every {EffectiveClashInterval}y)",
            PvPGameMode.EveryYearDuel => "Every-Year Duel",
            _ => Mode.ToString()
        };

        public string Serialize(bool armed)
        {
            return $"seed={SharedSeed}|sharedseed={(UseSharedSeed ? 1 : 0)}|armed={(armed ? 1 : 0)}|mode={(int)Mode}|interval={ClashInterval}|hearts={StartingHearts}|auto={(ForceAutoAttackOnClash ? 1 : 0)}|tie={(int)TieBreaker}|diff={PvEDifficultyIndex}";
        }

        public void ApplyFromWire(string payload, out bool? armed)
        {
            armed = null;
            if (string.IsNullOrWhiteSpace(payload)) return;

            foreach (string part in payload.Split('|'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim();
                string val = part.Substring(eq + 1).Trim();

                switch (key)
                {
                    case "seed" when int.TryParse(val, out int s) && s > 0:
                        SharedSeed = s;
                        break;
                    case "sharedseed":
                        UseSharedSeed = val == "1";
                        break;
                    case "armed":
                        armed = val == "1";
                        break;
                    case "mode" when int.TryParse(val, out int m) && Enum.IsDefined(typeof(PvPGameMode), m):
                        Mode = (PvPGameMode)m;
                        break;
                    case "interval" when int.TryParse(val, out int iv) && iv >= 1 && iv <= 10:
                        ClashInterval = iv;
                        break;
                    case "hearts" when int.TryParse(val, out int h) && h >= 1 && h <= 20:
                        StartingHearts = h;
                        break;
                    case "auto":
                        ForceAutoAttackOnClash = val == "1";
                        break;
                    case "tie" when int.TryParse(val, out int t) && Enum.IsDefined(typeof(PvPTieBreakerMode), t):
                        TieBreaker = (PvPTieBreakerMode)t;
                        break;
                    case "diff" when int.TryParse(val, out int d) && d >= 0 && d <= 15:
                        PvEDifficultyIndex = d;
                        break;
                }
            }
        }
    }

    public readonly struct PvPBattleReport
    {
        public int Wave { get; }
        public bool Won { get; }
        public float DurationSeconds { get; }
        public int AlliesAlive { get; }
        public int TotalAllies { get; }

        public PvPBattleReport(int wave, bool won, float durationSeconds, int alliesAlive, int totalAllies)
        {
            Wave = wave;
            Won = won;
            DurationSeconds = Math.Max(0f, durationSeconds);
            AlliesAlive = Math.Max(0, alliesAlive);
            TotalAllies = Math.Max(0, totalAllies);
        }

        public string Serialize()
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "wave={0}|won={1}|dur={2:0.00}|alive={3}|total={4}",
                Wave, Won ? 1 : 0, DurationSeconds, AlliesAlive, TotalAllies);
        }

        public static bool TryParse(string payload, out PvPBattleReport report)
        {
            report = default;
            if (string.IsNullOrWhiteSpace(payload)) return false;

            int wave = 0;
            bool won = false;
            float dur = 0f;
            int alive = 0;
            int total = 0;
            bool hasWave = false;

            foreach (string part in payload.Split('|'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq).Trim();
                string val = part.Substring(eq + 1).Trim();

                switch (key)
                {
                    case "wave" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w):
                        wave = w;
                        hasWave = true;
                        break;
                    case "won":
                        won = val == "1";
                        break;
                    case "dur" when float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float d):
                        dur = d;
                        break;
                    case "alive" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int a):
                        alive = a;
                        break;
                    case "total" when int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int t):
                        total = t;
                        break;
                }
            }

            if (!hasWave) return false;
            report = new PvPBattleReport(wave, won, dur, alive, total);
            return true;
        }
    }

    public readonly struct PvPRoundResolution
    {
        public int LocalHeartDelta { get; }
        public int OpponentHeartDelta { get; }
        public string Summary { get; }

        public PvPRoundResolution(int localHeartDelta, int opponentHeartDelta, string summary)
        {
            LocalHeartDelta = localHeartDelta;
            OpponentHeartDelta = opponentHeartDelta;
            Summary = summary;
        }
    }

    /// <summary>
    /// Deterministic round arbiter that runs identically on both clients once both
    /// PvPBattleReport packets for a Clash wave are received, guaranteeing 100% synced Hearts.
    /// </summary>
    public static class PvPRoundArbiter
    {
        private const float TieDurationToleranceSeconds = 0.5f;

        public static PvPRoundResolution Resolve(
            PvPBattleReport local,
            PvPBattleReport opponent,
            int currentLocalHearts,
            int currentOpponentHearts,
            PvPTieBreakerMode tieBreaker)
        {
            // Clean asymmetric outcome
            if (local.Won && !opponent.Won)
                return new PvPRoundResolution(0, -1, $"Clash Y{local.Wave} WON! Opponent -1 Heart");

            if (!local.Won && opponent.Won)
                return new PvPRoundResolution(-1, 0, $"Clash Y{local.Wave} LOST! You -1 Heart");

            // Both won their home defense
            if (local.Won && opponent.Won)
            {
                if (tieBreaker == PvPTieBreakerMode.DrawOnDoubleWin)
                    return new PvPRoundResolution(0, 0, $"Clash Y{local.Wave} DRAW (both defended)");

                float diff = opponent.DurationSeconds - local.DurationSeconds;
                if (Math.Abs(diff) <= TieDurationToleranceSeconds)
                    return new PvPRoundResolution(0, 0,
                        $"Clash Y{local.Wave} DRAW ({local.DurationSeconds:0.0}s vs {opponent.DurationSeconds:0.0}s)");

                if (diff > 0f)
                    return new PvPRoundResolution(0, -1,
                        $"Clash Y{local.Wave} WON (faster {local.DurationSeconds:0.0}s vs {opponent.DurationSeconds:0.0}s)! Opp -1");

                return new PvPRoundResolution(-1, 0,
                    $"Clash Y{local.Wave} LOST (slower {local.DurationSeconds:0.0}s vs {opponent.DurationSeconds:0.0}s)! You -1");
            }

            // Both lost their home defense
            if (currentLocalHearts <= 1 && currentOpponentHearts <= 1)
            {
                if (tieBreaker == PvPTieBreakerMode.DrawOnDoubleWin)
                    return new PvPRoundResolution(0, 0, $"Clash Y{local.Wave} SUDDEN DEATH DRAW (both fell at 1 Heart)");

                // Sudden death tie-breaker for FasterClearWins mode: whoever survived longer wins
                float diff = local.DurationSeconds - opponent.DurationSeconds;
                if (Math.Abs(diff) <= TieDurationToleranceSeconds)
                    return new PvPRoundResolution(0, 0, $"Clash Y{local.Wave} SUDDEN DEATH DRAW!");

                return diff > 0f
                    ? new PvPRoundResolution(0, -1, $"Clash Y{local.Wave} SUDDEN DEATH WIN! Opp -1")
                    : new PvPRoundResolution(-1, 0, $"Clash Y{local.Wave} SUDDEN DEATH LOSS! You -1");
            }

            return new PvPRoundResolution(-1, -1, $"Clash Y{local.Wave} DOUBLE KO! Both -1 Heart");
        }
    }
}

