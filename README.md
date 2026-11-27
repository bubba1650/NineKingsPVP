# Nine Kings 1v1 PvP (`NineKingsPvP`)

A **BepInEx 6 (IL2CPP) + Harmony** mod for **9 Kings** that adds **1v1 Live Turn-by-Turn PvP** over **Steam P2P** by hooking 9 Kings' native `Gameplay.GameSnapshot` and `Wave.SpawnWave()` board systems.

> **Official Server Safety:** This mod communicates **exclusively** over Steam P2P (`steam_api64.dll`) and includes a 5-layer Always-On Isolation Shield that blocks all calls to 9 Kings' official multiplayer backend. Never use the official Multiplayer Hub while modded.

---

## Features
- **Native Root Main Menu (`1v1 PvP`):** Integrates directly into 9 Kings' Root Main Menu with a **Royal Obsidian & Gold** native uGUI (`TauSans Outlined Bold`) lobby, 1-click **`Start 1v1`** into King Selection, and unobstructed in-match HUD.
- **Steam P2P Lobby & Strict Version Verification:** Host Lobby, Invite Friend, Copy/Join by Lobby ID, Find Friends, and automatic mod GUID + version verification so mismatched clients never start a desynced match.
- **Host-Authoritative Synced Settings:**
  - **Clash Format:** Every 3 Years (`Build & Clash`) or Every Year (`Every-Year Duel`)
  - **Difficulty:** Synced PvE wave difficulty (`Peasant` through `King`, default `Knight`)
  - **Tiebreaker:** `Draw` (0 Hearts lost on double-win) or `Faster Wins`
  - **Shop Seed:** `Random` (Independent, default) or `Shared` (with `New` reroll)
- **Local QoL & Clash Readability:**
  - **Clash Speed:** Local `Auto 1x` / `Auto 2x` / `Manual` toggle that syncs 9 Kings' native speed buttons and restores your PvE speed afterward
  - **Enemy Foot Rings:** Crisp hollow pixel-art crimson foot rings under opponent troops during Clashes (leaves unit pixel art untouched, super clear in mirror matches)
- **5 Synced PvP Hearts & Round Arbiter:** Non-blocking Clash Result Toasts, Match Over & Rematch Modal (with native Victory confetti/SFX and Clash History), forfeit handling, and Year 33+ Overtime Clashes.
- **Balanced PvE Penalty:** Losing a PvE battle between Clashes restricts that wave's reward shop to 1 random card with no rerolls.
- **Symmetric Clash Castle Auto-Aim:** Forced symmetric Auto-Attack, 1.5s opening-shot hold, and Smart Cluster + Lead targeting for AoE Castles.

---

## Playing a 2-Player 1v1 Match
1. Install **BepInEx 6 (IL2CPP)** for 9 Kings on both PCs.
2. Place `NineKingsPvP.dll` (same version on both PCs!) into `BepInEx\plugins\NineKingsPvP\NineKingsPvP.dll`.
3. Launch 9 Kings via Steam.
4. Click **`1v1 PvP`** on the Root Main Menu.
5. **Host:** Click **`Host Lobby`** → **`Invite Friend`** (or **`Copy ID`**).
6. **Friend:** Accept the Steam invite (or click **`1v1 PvP`** → **`Join by ID`** / **`Find Friends`**).
7. **Host** configures **Match Settings** (syncs automatically to Guest). Both players can set their own **`Clash Speed`**.
8. Click **`Start 1v1`** once verified → pick any King → **`Start`**.
9. During a match, click **`F9`** on the compact top HUD bar (or press `F9`) anytime to check ping, change Clash Speed, or view `Advanced` diagnostics.

---

## Building & Version Management

### Building from Source
By default, `GameDir` points to `%APPDATA%\Thunderstore Mod Manager\DataFolder\9Kings\profiles\Default`. Pass `-p:GameDir="C:\path\to\9Kings"` if your BepInEx 6 IL2CPP install lives elsewhere.

```powershell
dotnet build "9 Kings Mod\9 Kings Mod.csproj" -c Release
```

- **Package a Versioned Release ZIP:**
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\release.ps1
  ```

### Branches
- **`main`** — Public 1v1 Steam P2P release branch only (no test harness or mock bot files).
- **`solo-test`** — Internal development branch kept in lockstep with `main` that exclusively hosts the `F10` Solo Bot Test Suite (`Testing/`) for testing matches solo without a second player.
- **Sync `solo-test` with `main` after any change on `main`:**
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\sync-solo-branch.ps1 -Push
  ```

### Switching Between Versions (Git)
- **List tagged versions:** `git tag -l`
- **Switch to a specific version:** `git checkout v0.2.0`
- **Return to latest `main`:** `git checkout main`
- **Tag a new version after bumping `PLUGIN_VERSION` in `Plugin.cs`:**
  ```powershell
  git tag -a v0.2.0 -m "Release v0.2.0"
  ```

## License
Released under the [MIT License](LICENSE). Not affiliated with or endorsed by the creators of 9 Kings.
