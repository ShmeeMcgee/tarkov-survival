# Tarkov Survival

This development build targets SP-Tushonka **4.1.6** with EFT **40743**. The installed lab is at `G:\SPT-Survival-Lab`. Run `./tools/Open-Lab.ps1` to open the lab launcher and start or reuse its local server. The **SurvivalLab** profile uses the **Tarkov Survival** empty-start PMC edition.

**Tarkov Survival** turns single-player Tarkov into one continuous survival world: no raids, no stash, no flea market. You chop wood, build a wooden base, trade at eight trader camps, follow a 150-task story campaign and wake at your bedroll after death. Combat, health, food, water and medicine stay normal Tarkov. The full player guide is [PLAYER-GUIDE.md](PLAYER-GUIDE.md); the change record is [MODLOG.md](MODLOG.md).

## At a glance (November 26, 2026)

- **World**: start on Woods with a 2x2 Waist pouch and a Camper axe; travel between maps through Tarkov's own transits. The game saves automatically (every 60 s and after important changes) and **Continue Survival** puts you back where you were.
- **Death**: everything you carry is lost except the Waist pouch and the items in your pockets' three special slots. Choose any bedroll (any map) or a random spot on Woods; you wake with a fresh Camper axe. Base storage always stays.
- **Building** (Woods, Shoreline, Lighthouse): foundations, triangles, walls, doorways, doors, windows, bars, roofs, second storeys, stairs, ramps, floors, high walls and gates, furniture, lights, signs, storage boxes (12x25) and a weapon workbench. Wood only; no upkeep, no decay. Walls block bot sight and bullets.
- **Traders**: one camp per trader, never on Labs - Therapist and Jaeger (Woods), Peacekeeper (Customs), Mechanic (Factory), Ragman (Interchange), Fence (Streets), Prapor (Reserve), Skier (Shoreline). Each sells a themed stock (guns come with ammo), buys what you carry and gives tasks. Sale money tops up the roubles you already carry.
- **Story**: the campaign *Still Breathing* - 150 tasks in five acts. Hand-ins must be found in raid. The ending at the Lighthouse boat (after dark) opens only when all 150 are done; you can then continue or end the run.

## Default controls (rebindable under `[Controls]` in the BepInEx config files)

| Key | Action |
| --- | --- |
| F1 / F2 | Building menu / Crafting menu |
| F3 | Foundation preview |
| J | Build the previewed piece |
| , (comma) / . (period) | Next piece / Rotate stairs and furniture |
| F4 | Craft and place a bedroll |
| F6 | Open or close the aimed door, shutter or gate |
| F7 / F8 | Open a nearby storage box / Place a storage box |
| F9 | Weapon workbench |
| F10 | Trader camp: shop and tasks |
| F11 | Save now |


## Development install

For a packaged snapshot, start with [INSTALL-DEVELOPMENT.md](INSTALL-DEVELOPMENT.md). `./tools/Package-Development.ps1 -LabRoot 'G:\SPT-Survival-Lab'` creates a private source/binary/configuration archive, verifies its contents and writes a SHA256 sidecar. It excludes game files, runtime assemblies, profiles, campaign saves and QA helpers. The latest archive path is in `dist/latest-development-package.txt`. This remains an incomplete development build; the player guide and verification record distinguish working features from remaining work.

The workspace has the verified SP-Tushonka 4.1.6 archive, the 3.0.0.0 installer, and the complete 124-file patch from retail EFT **1.3.0.2.48779** to offline EFT **0.16.9.5.40743**. .NET Desktop and ASP.NET Core 10.0.15 are installed. The prerequisites and installer cache are under `.local/`. The releases and supported install procedure are documented by SP-Tushonka. [Release 4.1.6](https://github.com/SP-Tushonka/build/releases/tag/4.1.6) · [Installation guide](https://github.com/SP-Tushonka/wiki/blob/main/SPT_4x/Installation_Guide_4x.md)

1. Confirm the completed retail installation reaches Tarkov's main menu once, then close the retail game and Battlestate launcher.
2. Run `./tools/Open-LabInstaller.ps1` from this folder if the installer is closed. It opens the verified installer with the staged download cache.
3. Select an empty destination, `G:\SPT-Survival-Lab`, and choose **SPT 4.1**.
4. With the SPT client and server closed, run `./tools/Install-LabMod.ps1 -LabRoot G:\SPT-Survival-Lab` from the workspace. This backs up any existing lab profiles and verifies their copies before placing the server DLL. For the dev build, also pass `-IncludeLifecycleProbe -IncludeAutoRespawnPrototype -IncludeNativeStorageProbe`.
5. From the lab's `SPT_Runtime` folder, run `SPT.Server.exe`, then `SPT.Launcher.exe`. Create a fresh profile with edition **Tarkov Survival**. Both PMC factions start with empty intrinsic pockets and an empty stash.

To update the dev plugins while the isolated server is running, exit the game and use the install command with `-ClientOnly` and the three client switches above. This backs up the existing client binaries and verifies that the pinned driver is already installed.

Use the isolated copy for this build. The server DLL is at `bin/package/SPT_Runtime/user/mods/TarkovSurvival/TarkovSurvival.Server.dll`. The optional client probe is at `bin/probe/BepInEx/plugins/TarkovSurvival/TarkovSurvival.LifecycleProbe.dll`. Copy it to the corresponding path in the isolated copy to capture `LocalPlayer.OnDead`, `LocalGame.Stop`, and active scene changes in the BepInEx log.

Automatic respawn uses Redeploy 1.1.2. The lab has verified repeated returns to the same claimed spawn in Woods. If the saved point is blocked, the client checks nearby ground before falling back to a regular raid spawn. [Redeploy release and limitations](https://github.com/maschine34675/Redeploy/releases/tag/v1.1.2)

## Build and test

```powershell
./tools/Build-Core.ps1 -Test
$lab = 'G:/SPT-Survival-Lab'
$sdk = './.local/dotnet10/dotnet.exe' # Existing private SDK; use your .NET 10 SDK path when rebuilding an extracted snapshot.
./tools/Build-Server.ps1 -SptRuntime "$lab/SPT_Runtime" -Dotnet $sdk
$managed = Join-Path $lab 'EscapeFromTarkov_Data/Managed'
./tools/Build-Probe.ps1 -Managed $managed -BepInExCore "$lab/BepInEx/core" -NativeManaged $managed -RedeployClient "$lab/BepInEx/plugins/maschine-Redeploy.Client.dll"
./tools/Test-NativeInventory.ps1 -LabRoot $lab
./tools/Test-ScavHooks.ps1 -LabRoot $lab
./tools/Test-ScavConfiguration.ps1 -LabRoot $lab
./tools/Test-TraderHooks.ps1 -LabRoot $lab
./tools/Test-TraderAdmission.ps1 -LabRoot $lab
./tools/Test-ShopConfiguration.ps1 -LabRoot $lab
./tools/Test-TransitHooks.ps1 -LabRoot $lab
./tools/Test-TransitAdmission.ps1 -LabRoot $lab
./tools/Test-QuestInventoryHooks.ps1 -LabRoot $lab
./tools/Test-QuestInventoryAdmission.ps1 -LabRoot $lab
./tools/Test-ServerQuestRoots.ps1 -LabRoot $lab -QaProfileId '<existing disposable SurvQa Survival ID>' -Dotnet $sdk
./tools/Test-ServerEconomy.ps1 -SptRuntime "$lab/SPT_Runtime" -Dotnet $sdk
```

The staged server economy uses `economy.json` in the installed server mod folder. Each chance applies after the native loot roll, so `0.40` retains about 40% of the eligible items SPT originally generates in that tier. It processes loose loot and normal searchable crates only for the **Tarkov Survival** edition. Premium tiers use ammo performance, armor class, weapon characteristics, rarity, and handbook values. Surviving lower-tier firearms are worn. The current settings keep the original food, medicine and basic ammo probabilities. Bot loadouts, traders, and time-based loot replenishment are still in development.

`Test-ServerEconomy.ps1` reads the installed database and tests loot, normal-scav equipment and field-catalog policies without starting a server or creating accounts. With the isolated backend running and game closed, `Test-TraderCatalog.ps1 -LabRoot $lab -QaProfileId '<existing disposable SurvQa Survival ID>'` checks the read-only catalog route and unchanged profile hashes. It never creates an account. The older `Test-Server.ps1` explicitly creates disposable BEAR and USEC profiles in a separate reference runtime and is not part of this read-only sequence. Core tests use temporary copies under `bin`. Edit [the campaign settings](config/survival.json) to tune wood recipes, harvest yields, regrowth and corpse persistence in the core.

`world-traders.json` in the installed server mod folder defines the initial Therapist supply catalog: two water bottles and three aseptic bandages, a one-hour restock policy and prices calculated from the installed handbook. The backend route only returns catalog policy; it does not restock, trade or deliver items. Core purchase transactions now validate exact payment and native item graphs with atomic stock/progression saves and durable replay rejection. In-world purchasing/selling, native rollback and the trade UI remain unfinished.

Core also provides an immutable advisory stock preview without saving, reserving items or resetting deadlines. The QA-only coordinator uses it to reject sold-out quantities before asset preparation; the final transaction still rechecks saved stock. Tests cover elapsed-time projection, clock rollback, pending transit, policy mismatch and unchanged authoritative save bytes. This does not enable trading during normal play.

Catalog responses include a stable `PolicyId` over the effective prices, product identities, stock limits and restock schedule. The compiled QA-only coordinator now fetches through the installed `BepInEx/plugins/spt/spt-common.dll` session transport, validates immutable typed quotes, prepares native item resources and fetches again before the synchronous payment boundary. It rejects changed policies, cancelled requests and stale world/body/contact scope. This is unhooked: native HTTP execution, asset preparation, payment, rollback and UI behavior still require in-game verification. SPT.Common remains an installed dependency and is excluded from our package.

After obtaining a response with the read-only catalog audit, run `Test-TraderCatalogClient.ps1 -LabRoot $lab -CatalogResponse '<audit directory>/therapist.json'` to verify the client parser against that backend response. This checks canonical hashing, malformed/tampered response rejection and immutable quotes without launching the game or buying items. `Test-TraderHooks.ps1` also checks the installed HTTP method signature; `Test-TraderAdmission.ps1` checks compiled adapter, transport and coordinator rejection outside the Unity context.

## Still to do

Open work and the polish backlog are tracked in [AAA-POLISH-PLAN.md](AAA-POLISH-PLAN.md) and [SURVIVAL-STATUS.txt](SURVIVAL-STATUS.txt); every change and test is in [MODLOG.md](MODLOG.md). Persistence targets the installed EFT 40743 / SPT 4.1.6 native APIs; other mods that change quests, trader progression or the task UI need their own compatibility checks.
