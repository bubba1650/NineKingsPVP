# Changelog

All notable changes to **Nine Kings 1v1 PvP** (`NineKingsPvP`) are documented here.

## [0.2.2] - Enemy King Variety (2 -> 3 Kings) & Friend's King Clash Spoils
### Added
- **Friend's King Clash Spoils (`CLASH SPOILS`):** After fighting your friend in a PvP Clash (every Clash in Build & Clash, and every 3rd Clash in Every-Year Duel), the post-Clash reward shop now rolls cards directly from **your friend's King** (including Rerolls, while leaving Treasure Chests and Rainbow shops untouched).

### Fixed
- **Authentic Solo Enemy King Pool (2 -> 3 Kings + Full Diplomacy):** Restores Solo 9 Kings' full Enemy King progression at match start (`PvPKingPoolManager`) — removes any accidental local-King entry from `EnemyKings`, guarantees **2 distinct starting AI Enemy Kings** + all **6 remaining Friendly Kings** enabled for Diplomacy (respecting Banisher / disabled kings), refreshes the Match Timeline icons immediately, and lets War/Peace Diplomacy cleanly expand your enemy pool to **3 Enemy Kings**.

## [0.2.1] - Rematch & Restart Year 1 Soft-Lock Hotfix
### Fixed
- **Year 1 Soft-Lock on Rematch / Restart:** Sanitizes 9 Kings' static `Wave` and `GameplayUI` modal/progression flags (`Wave._goToNextWaveBlocks`, `Wave._pendingPlacedCardResolution`, `GameplayUI.ShowingUI`, `ShowingEndUIEvents`, `m_NextUIs`, and view `OnScreen` flags) on match end, before `StartNewGame`, and on Year 1 entry — fixing the bug where restarting or rematching after a run got stuck on Year 1 until restarting the game.
- **Pause Menu Quick Restart in 1v1:** Intercepts `PauseMenu → Quit → Quick Restart` during an active 1v1 match and routes cleanly through match forfeit/cleanup into King Selection instead of launching a broken half-reset run or attempting to enter the official Multiplayer Hub.
- **Post-Match UI & Rematch Buffer Hygiene:** Suppresses post-wave `GameplayUI.CallEndWaveUIs()` once Match Over is active, detects non-Gameplay scene exits safely, and uses `KingSelected`-delimited pre-match buffering so late packets from a finished match never contaminate Run #2 while fast-rematching friends stay cleanly in sync.

## [0.2.0] - Public Beta: Native Royal UI, Enemy Highlighting & Version Verification
### Added
- **Native Root Main Menu Integration (`1v1 PvP`):** Adds a native `1v1 PvP` menu button directly onto 9 Kings' Root Main Menu (right below `Play`), opening a clean **Royal Obsidian & Gold** uGUI lobby & match setup screen using 9 Kings' native `TauSans Outlined Bold` font, pixel-art 9-slice frames, and native menu SFX — with 1-click **`Start 1v1`** directly into King Selection.
- **Strict Mod GUID, Version & Packet Validation:** Enforces matching `com.bubba1650.ninekings.pvp` mod GUID and exact plugin version across Steam Lobby metadata, P2P Handshake, and a 10-second verification timeout, plus bounded GZip/chunk reassembly caps, pre-handshake packet gating, Host-only `MatchConfig` authority, and pre-match snapshot validation.
- **Clash Enemy Highlighting:** Attaches crisp hollow pixel-art crimson foot rings beneath opponent troops (including mid-battle summons) during 1v1 Clashes so armies stand out cleanly in mirror matchups without distorting unit pixel art.
- **Clash Auto-Speed Options (`Auto 1x` / `Auto 2x` / `Manual`):** Syncs native 9 Kings `SpeedControlButton` selection visuals during Clashes and restores your saved PvE speed afterward.
- **Native Match Over Fanfare & Confetti:** Plays 9 Kings' native `GameplayUI.EndUI` Victory confetti + win/lose SFX alongside the Royal Match Over & Rematch modal.

### Changed
- **Unobstructed Gameplay Layout:** No floating UI or corner pill appears on the Main Menu or King Selection; in-match, the compact 1v1 HUD bar and docked `[F9]` quick drawer sit cleanly in the top gap between the Gold display and the Match Timeline, with Clash Toasts positioned below the timeline.
- **Plain-English Settings & Collapsible Advanced Drawer:** Simplified settings labels (`Clash`, `Difficulty`, `Tiebreaker`, `Shop Seed`, `Clash Speed`) and tucked P2P diagnostics/event logs under `> Advanced`.
- **Modular Codebase & Clean Public `main` Branch:** Refactored `Gameplay/`, `Patches/`, and `UI/` into focused subsystems, and moved the `F10` Solo Bot Test Suite exclusively to the `solo-test` branch so `main` contains public release source only.

## [0.1.3] - True Clash Auto-1x Speed Timing Fix
### Fixed
- **Clash Auto-1x Speed (`Time.timeScale`):** Moved the 1x speed drop to fire in `GameplayUI_ChangeSpeedView.Show` / `ApplyInitialState` (and `CombatOn` fallback) *after* 9 Kings initializes its speed bar, instead of before `BeginNextWaveFromPlacedCard()` (where `m_PreferredFastingForward` immediately re-applied 3x). Now truly drops `Time.timeScale` to `1.00` for Clashes while still allowing manual speed-up mid-Clash, and restores both `FastingForward` and `m_PreferredFastingForward` cleanly afterward.

## [0.1.2] - Clash Auto-1x Speed QoL
### Added
- **Clash Auto-1x Speed (Restores Saved PvE Speed):** Automatically drops game speed to **1x** via 9 Kings' native `GameplayUI.ChangeSpeedView` when a PvP Clash launches (still allowing manual speed-up mid-Clash if desired) and snaps right back to your previous PvE speed (`2x`/`3x`/`1x`) as soon as the Clash ends.
- **Local `F9` Toggle (`Clash Auto-1x Speed: ON/OFF`):** Independently configurable by both Host and Guest in the `F9` panel.

## [0.1.1] - Post-Playtest Bugfix & Polish
### Fixed
- **Leftover PvE Enemies After PvE Defeat:** Explicitly calls 9 Kings' native `Wave.Instance.DespawnWaveEnemies()` + `Wave.ProcessDespawn()` after lost PvE Build waves (and before flipping `IsMultiplayer = true` for upcoming Clash waves), preventing surviving PvE enemies from idling on the battlefield or carrying over into a Clash.
- **Synced PvE Difficulty Range:** Expanded the `F9` `PvE Diff` selector to dynamically include all core difficulties through **King** (`Peasant → Squire → Knight → Lord → Baron → Count → Duke → Prince → King`) instead of wrapping after `Duke`.
- **Log Hygiene:** Throttled modded Steam achievement suppression logs to once per wave instead of repeating per unit.

## [0.1.0] - Initial 2-Player Playtest Build
### Added
- **Steam P2P 1v1 Lobby & Networking:** Host/Join/Invite Friend via Steamworks (`F9` panel), Lobby ID clipboard copy/join, Friend lobby scanner, GZip-compressed chunked reliable P2P packet framing (`48 KB` chunks), ping/handshake, and disconnect handling.
- **Build & Clash (Every 3 Years) + Every-Year Duel Modes:** Live turn-by-turn PvP via 9 Kings' native `Gameplay.GameSnapshot` and `Wave.SpawnWave()` board rebuilds.
- **Synced Match Rules (`MatchConfig`):** Host-authoritative rules (read-only on Guest) for Game Mode, Independent vs. Shared Seed (with Reroll), Synced PvE Difficulty (`Peasant`–`King`, default `Knight`), and Double-Win Tie-Breaker (`Draw (0 HP)` vs. `Faster Wins`).
- **5 Synced PvP Hearts & Deterministic Round Arbiter:** Wave-keyed sync and arbiter with non-blocking Clash result toasts, full Match Over & Rematch modal (with Clash history + Keep Lobby Rematch), forfeit detection, and Year 33+ Overtime Clashes (`DisableWin33 = true`).
- **Balanced PvE Defeat Penalty:** Losing a PvE battle between Clashes trims that wave's card reward shop to 1 random card and disables rerolls (no empty-hand death spiral; Treasure Chests and Clash shops unaffected).
- **Symmetric Clash Castle Auto-Aim & Stalemate Protection:** Forced symmetric Auto-Attack during Clashes, 1.5s opening-shot hold, Smart Cluster + Lead targeting for AoE Castles (`Castle`, `Ent`, `Stronghold`, `Bastion`), and extended Clash stalemate guard (`120s` with troops / `45s` castle-only).
- **Always-On Official Server Isolation Shield:** 5-layer unconditional protection blocking `Multiplayer.TryGetAuthToken`, `UnityWebRequest.SendWebRequest` to official backend routes, `SubmitMultiplayerRun`, `SaveMissionSettings`, and modded Steam achievements.
- **Release/Debug Build Split:** `Testing/` Solo Test Suite (`F10`) compiles in `Debug` builds only and is automatically stripped from `Release` builds.

