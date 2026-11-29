# Tarkov Survival — install and update guide

Private single-player survival overhaul for **SPT / SP-Tushonka 4.1.6**, **Escape from Tarkov 0.16.9.5.40743** and **Redeploy 1.1.2**. It turns Tarkov into one continuous world: no raids, no stash or flea market. Instead you get trader camps on the maps, base building, bedroll respawns and a renewing world. How to play is in `PLAYER-GUIDE.md`; what has been built and tested is in `MODLOG.md`.

This package contains the mod source, tests, compiled plugins, readable configuration and the pinned MIT-licensed Redeploy dependency (`licenses/Redeploy-LICENSE.txt`). It contains no Tarkov or SPT files, no profiles and no saves.

## Requirements

- A separate SPT 4.1.6 installation made from your own retail Tarkov (this PC uses `G:\SPT-Survival-Lab`). Never install into the retail game folder.
- The exact versions above. Other SPT, EFT or Redeploy versions, and mods that replace inventory, quest, UI, transit or respawn code, need compatibility work first.

## First install

1. Close the isolated game, launcher and server.
2. In PowerShell, from this folder:

   ```powershell
   ./tools/Install-LabMod.ps1 -LabRoot 'G:\SPT-Survival-Lab' -IncludeLifecycleProbe -IncludeAutoRespawnPrototype -IncludeNativeStorageProbe
   ```

   The installer first backs up and checksum-verifies your profiles and the current Survival plugins. It then installs:
   - the server mod: economy, balance, all nine trader-camp catalogs and the quest data;
   - the client plugins, the main-menu background and the custom trader characters.

   Configuration files you already have are kept, not overwritten.
3. Start the lab:

   ```powershell
   ./tools/Open-Lab.ps1 -LabRoot 'G:\SPT-Survival-Lab'
   ```

4. Create or pick a character with the **Tarkov Survival** edition and press **Start Survival** (new) or **Continue Survival** (existing). **Controls / How to Play** on that screen explains everything in game.

## Updating

- **Client only:** close the game, keep the server running, and add `-ClientOnly` to the install command.
- **Server:** close the game and stop `SPT.Server.exe` before replacing the server mod, then start it again.
- Your saves live in `BepInEx/config/TarkovSurvival` (bases, checkpoints) and `SPT_Runtime/user/profiles`. The installer never deletes them. Keep its backups when switching versions.

## Settings you may want to change

All files below are plain JSON in `SPT_Runtime/user/mods/TarkovSurvival` unless noted.

| File | What it controls |
| --- | --- |
| `balance.json` | Skill speed (default about 2.5x, weapon skills 2x, no skill fatigue). Combat, health, stamina, food/water and medicine are normal Tarkov. |
| `economy.json` | Loot and gear scarcity. |
| `world-traders*.json` | Each trader camp's stock, prices and hourly restock. Changing a catalog is safe: purchases already made this hour still count. |
| `boss-schedule.json` (optional) | How long a killed boss stays away (default 4 hours). |
| `BepInEx/config/TarkovSurvival/survival.json` | Building costs and rules. |
| `BepInEx/config/com.shmees.tarkovsurvival.*.cfg` | Key bindings. These are easier to change in game on the **Customize Survival keys** page. |

## Building from source

Build commands, with tool paths, are in `README.md` (`tools/Build-Core.ps1 -Test`, `tools/Build-Server.ps1`, `tools/Build-Probe.ps1`). They need the matching installed game and server assemblies and a .NET 10 SDK. `tools/Package-Development.ps1 -LabRoot 'G:\SPT-Survival-Lab'` makes a checksummed snapshot ZIP with a manifest.

## Known limits

- The 240-quest Survival campaign is enabled only for the test character until you choose to switch it on.
- Floors between two foundations, and some rarely used edge cases, are tested only in code. `MODLOG.md` lists exactly what was verified in game and what was not.
