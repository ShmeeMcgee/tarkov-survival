TARKOV SURVIVAL - public beta
=============================
A single-player survival mod for SPT by Shmees.  https://shmees.dev/tarkov-survival.html

One continuous Tarkov world: no raids, no stash, no flea market. Chop wood and build a Rust-style wooden base,
trade in person with eight traders who live at camps out on the maps, follow the 150-task story campaign
"Still Breathing", and wake up at your own bedroll when you die. Combat, health, food, water and medicine are
normal Tarkov; loot is scarcer and skills level faster.


WHAT YOU NEED
-------------
* A legal copy of Escape from Tarkov.
* A SEPARATE SPT install, version 4.1.6, made with the official SPT installer (https://sp-tarkov.com).
  The SPT folder must contain EscapeFromTarkov.exe (client 0.16.9.5.40743) and SPT_Runtime\SPT.Server.exe.
  Start SPT once normally before installing the mod, so BepInEx is set up.
* Windows 10 or 11. Other SPT or client versions are not supported by this build.

NEVER install the mod into your live Escape from Tarkov folder. The installer refuses to.


INSTALL (2 minutes)
-------------------
1. Close the game, the SPT launcher and SPT.Server.exe.
2. Extract this ZIP anywhere (for example your Downloads folder).
3. Right-click  Install-TarkovSurvival.ps1  >  Run with PowerShell.
   Type the path of your SPT folder when asked (for example  D:\SPT).
   The installer backs up your profiles and any earlier Tarkov Survival files into
   <SPT>\TarkovSurvival-backups\<date>\ , copies the mod, and checks every file against manifest.json.
   If Windows blocks the script: open PowerShell in this folder and run
       powershell -ExecutionPolicy Bypass -File .\Install-TarkovSurvival.ps1

   Manual install instead: copy the BepInEx and SPT_Runtime folders from this ZIP into your SPT folder,
   merging them with the folders already there.

4. Start SPT_Runtime\SPT.Server.exe, then SPT.Launcher.exe.
5. Create a NEW profile and pick the edition  "Tarkov Survival".  (Normal SPT profiles still work as before.)
   Want an easier start? Pick  "Tarkov Survival (Soft)"  instead: Tarkov's standard kit, every skill at level 10,
   and a small cabin with a bedroll and a storage box built for you near your first spawn on Woods.
6. In the game's main menu press  Start Survival.  Controls / How to Play on that screen explains everything.
   Next time, press  Continue Survival  to carry on where you were.


FIRST STEPS
-----------
* You wake on Woods with a Camper axe and a 2x2 Waist pouch. Hit the same tree six times for 10 wood.
* H is build mode: left click builds, hold right click for the wheel to switch piece, H again leaves.
  F1 opens the full Building menu, F2 Crafting. A green ghost means the piece fits (J builds too). Build on Woods,
  Shoreline or Lighthouse. Wood only, no upkeep, no decay.
  Scroll while the wheel is open to turn it (Structure, Furnishing, Yard & Lights). Middle click copies a piece you
  built; the reload key turns the piece.
* F4 crafts and places a bedroll: that is where you wake up after death (you can have several, on any map).
  Soft edition: at one of your bedrolls, F5 fast travels to any map you have been to, or sleeps until morning at night.
* Sit by a campfire you built to mend wounds slowly; press the door key at a water barrel for a drink.
* F8 places a storage box (12x25). What is inside stays forever. Everything you carry is lost when you die,
  except the Waist pouch, its contents and your pocket special slots.
* Walk up to a trader camp and press F10 to buy, sell and take tasks.
  Woods: Therapist, Jaeger  |  Customs: Peacekeeper  |  Factory: Mechanic  |  Interchange: Ragman
  Streets: Fence  |  Reserve: Prapor  |  Shoreline: Skier.  Travel between maps through Tarkov's own transits.
* Every key can be changed in game: Controls / How to Play > Customize Survival keys.
* The full guide is PLAYER-GUIDE.md. The story background is STORY.md (no spoilers).


UPDATING
--------
Run the installer again with the new ZIP. Your saves (SPT_Runtime\user\profiles and BepInEx\config\TarkovSurvival)
and any config files you changed are kept. Add  -ReplaceConfigs  to reset the configs to the new defaults.


UNINSTALL
---------
Delete  BepInEx\plugins\TarkovSurvival  and  SPT_Runtime\user\mods\TarkovSurvival  from your SPT folder.
If you also want Redeploy gone: BepInEx\plugins\maschine-Redeploy.*.dll and SPT_Runtime\user\mods\Redeploy.
Your backups are in  <SPT>\TarkovSurvival-backups.


KNOWN LIMITS (beta)
-------------------
* Tested on one PC with SPT 4.1.6 / client 40743 and no other gameplay mods. Mods that change inventory,
  quests, UI, transit or respawn can conflict.
* The story's Lighthouse ending unlocks only after all 150 tasks.
* Please report bugs with your BepInEx\LogOutput.log on the Discord.


LINKS
-----
Website and dev log:  https://shmees.dev/tarkov-survival.html
Discord:              https://discord.gg/yPWMqtwACm
YouTube:              https://www.youtube.com/@Shmees14


CREDITS AND LICENCES
--------------------
Tarkov Survival by Shmees. See LICENSES\TarkovSurvival-LICENSE.txt.
Automatic respawn uses Redeploy 1.1.2 by maschine (MIT), LICENSES\Redeploy-LICENSE.txt.
Real trader looks: the first time you start the game with the mod, it converts the traders' real outfits from YOUR OWN
live Escape from Tarkov install (read only, on your PC, about a minute in the background); from the next camp you load
they wear them. No Battlestate models or textures are included in this download. Without a live install (or with
[Traders] RealTraderLooks = false) the traders use the mod's own characters, built with MakeHuman / MPFB from CC0 and
CC-BY 4.0 community assets (authors in BepInEx\plugins\TarkovSurvival\traders\CREDITS.txt); Peacekeeper always does.
Details: BepInEx\plugins\TarkovSurvival\trader-looks\README.txt.
Built with BepInEx and Harmony.

Tarkov Survival is a fan-made mod for single-player SPT. It is not affiliated with or endorsed by Battlestate
Games or the SPT team. Escape from Tarkov is a trademark of Battlestate Games. Playing requires your own copy of
the game; the mod is for personal use with it.
