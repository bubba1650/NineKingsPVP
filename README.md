# Nine Kings 1v1 PvP (`NineKingsPvP`)

A **BepInEx 6 (IL2CPP) + Harmony** mod for **9 Kings** that adds **1v1 Live Turn-by-Turn PvP** over **Steam P2P** by hooking 9 Kings' native `Gameplay.GameSnapshot` and `Wave.SpawnWave()` board systems.

> **Official Server Safety:** This mod communicates **exclusively** over Steam P2P (`steam_api64.dll`) and includes a 5-layer Always-On Isolation Shield that blocks all calls to 9 Kings' official multiplayer backend. Never use the official Multiplayer Hub while modded.

---

## Features
- **Build & Clash (Every 3 Years)** & **Every-Year Duel** modes
- **Steam P2P Lobby (`F9`)** with Host, Invite Friend, Lobby ID Copy/Join, and Friend Lobby Scanner
- **Host-Authoritative Synced Rules:** Game Mode, Independent vs. Shared Seed, Synced PvE Difficulty (`Peasant`–`King`, default `Knight`), and Double-Win Tie-Breaker (`Draw` vs. `Faster Wins`)
- **5 Synced PvP Hearts** with deterministic Round Arbiter, Clash Result Toasts, Match Over & Rematch Modal (Keep Lobby), and Year 33+ Overtime Clashes
- **Balanced PvE Penalty:** Losing a PvE battle between Clashes restricts that wave's reward shop to 1 random card with no rerolls
- **Symmetric Clash Castle Auto-Aim:** Forced symmetric Auto-Attack, 1.5s opening-shot hold, and Smart Cluster + Lead targeting for AoE Castles

---

## Playing a 2-Player 1v1 Match
1. Install **BepInEx 6 (IL2CPP)** for 9 Kings on both PCs.
2. Place the **Release** `NineKingsPvP.dll` into `BepInEx\plugins\NineKingsPvP\NineKingsPvP.dll`.
3. Launch 9 Kings via Steam.
4. **Host:** Press **`F9`** → **`Host 1v1 Lobby`** → **`Invite Friend`** (or **`Copy ID`**).
5. **Friend:** Accept the Steam invite (or open `F9` → **`Join Clipboard ID`** / **`Scan Friends' Lobbies`**).
6. **Host** configures rules in `F9` (syncs automatically to Guest).
7. **Both players:** Click normal **`Play`** (Singleplayer) → pick any King → **`Start`**.

---

## Building & Version Management

### Build Configurations
By default, `GameDir` points to `%APPDATA%\Thunderstore Mod Manager\DataFolder\9Kings\profiles\Default`. Pass `-p:GameDir="C:\path\to\9Kings"` if your BepInEx 6 IL2CPP install lives elsewhere.

- **Release (Friend-Ready — strips `F10` Solo Test Suite):**
  ```powershell
  dotnet build "9 Kings Mod\9 Kings Mod.csproj" -c Release
  ```
- **Debug (Dev Build — includes `F10` Solo Test Suite):**
  ```powershell
  dotnet build "9 Kings Mod\9 Kings Mod.csproj" -c Debug
  ```
- **Package a Versioned Release ZIP:**
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\release.ps1
  ```

## License
Released under the [MIT License](LICENSE). Not affiliated with or endorsed by the creators of 9 Kings.

### Branches
- **`main`** — Public 1v1 Steam P2P release branch (`Release` builds strip the `F10` Solo Test Suite; `Debug` builds include it).
- **`solo-test`** — Side branch kept in lockstep with `main` where the **`F10` Solo Bot Test Suite** is always enabled (even in `Release` builds) for solo testing without a second player.
- **Sync `solo-test` with `main` after any change on `main`:**
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\scripts\sync-solo-branch.ps1 -Push
  ```

### Switching Between Versions (Git)
- **List tagged versions:** `git tag -l`
- **Switch to a specific version:** `git checkout v0.1.0`
- **Return to latest `main`:** `git checkout main`
- **Start an experimental feature branch:** `git checkout -b feature/my-change`
- **Tag a new version after bumping `PLUGIN_VERSION` in `Plugin.cs`:**
  ```powershell
  git tag -a v0.2.0 -m "Release v0.2.0"
  ```

