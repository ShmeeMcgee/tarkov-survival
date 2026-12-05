# Tarkov Survival — player guide

One continuous Tarkov world. No raids, no stash, no flea market. You build, trade at camps and come back after death. Combat, health, stamina, food, water and medicine stay normal Tarkov. Loot and gear are scarcer, and skills level faster.

## Starting out

- **Hatchet**: you start with a Camper axe in the melee slot, and get a fresh one every time you wake up after a death (everything else outside the Waist pouch is lost). Any Tarkov melee weapon chops trees.
- Press **Start Survival** on the Tarkov Survival edition. You wake on **Woods** with empty pockets and a **2x2 Waist pouch**.
- Find any Tarkov melee weapon (dead PMCs, weapon crates, scavs - most scavs carry a knife). Land **six hits on the same tree** to gather 10 wood: each hit thumps and throws wood chips, the tree shakes, and the last hit fells a log. Pines, spruces, birches and the big hazel (filbert) trees all count, on Woods, Shoreline and Lighthouse. Bare hands or a gun don't work (you get a reminder). A chopped-out tree grows back after about 30 minutes. Dying loses carried wood and your melee weapon too.
- **Soft start** (edition **Tarkov Survival (Soft)** in the launcher): the same world and rules, but you start with Tarkov's standard kit, every skill at level 10, and a small cabin with a bedroll and a storage box built for you near your first spawn on Woods. Pick it when you want to skip the first hard hour.
- **Fast travel (Soft edition only, F5):** stand by one of your bedrolls and press F5. Pick any map you have already walked to (never Labs); you wake at your bedroll on that map if you have one, otherwise where the road brings you in. You take what you carry. Packing up takes four seconds - moving or losing health (a hit or a bleed) cancels it - and you rest ten minutes between trips (`FastTravel/RestMinutes` in the config).
- **Sleep until morning (Soft edition only):** at night (21:00 - 05:00) the same F5 window by your bedroll has a "Sleep until morning" button. You lie down for five seconds - moving or losing health gets you up - the screen goes dark and you wake at 07:00. Hunger, thirst and health are left as they were.
- **Continue Survival** returns you to exactly where you saved. Leave through the pause menu; the game also saves automatically.

## Building (Woods, Shoreline and Lighthouse only)

- **Build mode** (H): starts with the piece you used last. Left click builds it; hold right click for the wheel, point at another piece and let go to switch. H again leaves build mode (J still builds too). Your weapon does not fire or aim while you are in build mode.
- **Crafting** (F2) and **Building** (F1) menus list every recipe with its wood cost. Wood is only spent when the piece is actually placed.
- Pieces: foundation (12), wall (8), doorway (8), door (5), window frame (8), window shutter (3), window bars (3), foundation steps (4), high wooden wall (20), high wooden gate (30), roof (8), ramp (10), stairs (10), triangle foundation (6), floor (8), storage box (8), bedroll (4), weapon workbench (30).
- **Second storey:** aim at a finished roof to put walls, doorways or windows on it, then roof them over. Build a ramp up to the roof and put an upper doorway where it lands to walk in.
- **Foundations on slopes:** the first foundation can go on sloping ground too - it sits level on the highest point and stands on log legs where the ground falls away (up to 1.5 m). Too steep, and the hint says so.
- **Roads stay clear:** nothing can be built on a road or on the BTR's route (Woods) - foundations, triangles, bedrolls, storage boxes, workbenches, lights and every other placed piece. The ghost turns red and says why ("You can't build on the road" / "...the BTR's route"). This keeps every base out of the BTR's way. Settings are under **Building** in the building settings (`KeepRoadsClear`, `BtrRouteClearance` 5 m, `RoadMargin` 1 m; `RoadsOnlyOnBtrMaps` lets you build on roads on maps where no BTR drives).
- **Stairs** (Building menu): U-shaped wooden stairs fill a foundation that has no roof (the stairwell) and arrive at roof height on the side they start from, onto the roof behind. They climb away from you first; press Rotate (. (period) by default) to turn them before building. A new foundation placed right beside another is built level with it. Step onto the first stair from the stairwell's open side (or crouch if you come in through a doorway from the house - the upper flight is low overhead there).
- **Triangle foundations**: snap onto any edge of a foundation or another triangle (aim at the edge, or at a wall already standing on it); like foundations next to others they stand on log legs over a drop of up to 1.5 m. Walls and half walls fit triangle edges too: pick Wall or Half wall and aim at the triangle near the edge you want (an edge shared with a square foundation takes one wall, from either side). A triangle with two full walls (its own, or a square foundation's wall on a shared edge) takes a flat triangle roof (4 wood): pick Roof and aim at the triangle. Log pillars work on triangles too: aimed near a triangle's corner they snap into it, and a side with a pillar in both corners counts like a wall - three corner pillars hold a triangle roof with no walls at all. Demolish the roof, then the walls, then the triangle.
- **Water**: shallow water (swamp edges, puddles, streams) does not get in the way - you can aim through the surface and build there.
- **More pieces** (Building menu, grouped by section): half walls (1.1 m railings/parapets - they don't hold a roof), pitched roofs that sit on a finished flat roof (on the ground floor only if no upper storey stands there), and furniture you can put on the ground, a floor or a foundation: table (6), chair (3), shelves (5), rug (2), log pillar (3), wooden barricade (6), standing lantern (3, gives light), wall lantern (2, aim at any wall - it hangs on a bracket and lights the area), campfire (4, warm light - stay within a few steps of it, out of trouble for 20 seconds, and your wounds slowly mend; it does not stop bleeding, set fractures or bring back a lost limb), and a hanging sign (3) showing the text you type in the menu's Signs section. Pieces face you; . (period) turns them before building. Shelves, chairs, tables, signs and barricades aimed close to a wall back onto it, square to the wall. A hatch wall (8) is a wall with a small chest-high lookout opening; fit its little wooden hatch with the Window shutter recipe. Demolish gives the wood back like every other piece. New in the next update: wooden bench (4), supply crate (4), practice target (3), standing torch (2, gives light), picket fence (4, two metres) and a canvas canopy on four posts (8).
- **Water barrel** (5 wood, Building > Outside): look at it and press the door key (F6) to drink. Soft edition: +25 water, then it takes ten minutes to fill again. Standard edition: +15 water and fifteen minutes to fill. Turn it off with Barrel > Drinking in the building settings.
- **Light switch**: look at a lantern, wall lantern, torch or campfire you built and press the door key (F6) to put it out or light it again. A doused campfire gives no rest. Lights you put out stay out, also after a reload. Turn it off with Lights > Switch.
- **Way home**: more than 40 m from your nearest bedroll on the map, a small line under the wood counter tells you how far it is and which way to walk ("Base 240 m · to your left"). Turn it off with HUD > WayHome.
- **Campfire rest**: Soft edition mends a point every 1.5 seconds after 20 calm seconds, all the way to full health. Standard edition mends a point every 4 seconds after 30 calm seconds, and only up to 60% of each body part - medical items do the rest. Turn it off with Campfire > RestHealing.
- **Newer pieces**: water barrel (5, Outside), chopping block (3, Outside), wooden stool (2), weapon rack (4, backs onto a wall), firewood pile (6), camp banner (4), bench (4), supply crate (4), picket fence (4), standing torch (2), canvas canopy (8), wooden spikes (8, yard ring - a square of sharpened stakes that wounds the legs of anyone who moves across it; bots do not avoid them, they hurt you too, standing still on them does nothing; when something else steps on them you get a note with how far away and which way), practice target (3) - shoot it and it keeps the bullet marks and tells you what you hit and from how far ("BULLSEYE  43 m"). The build wheel has three rings: scroll the mouse wheel while holding it open to turn from structure to furnishing to yard and lights. The storage box and the workbench are on the furnishing ring too. Reinforce a wall (6) adds log braces and makes it stop bullets.
- **Stability**: the hint under the crosshair shows a stability % for the piece - 100% on the ground, less for foundations on long legs, 75% for second-storey pieces, 85% for floors. It is information only; nothing decays or collapses.
- **Demolish** (Building menu): aim at a piece and build to take it down. You get all the wood back within a minute of placing it, half after that. Furniture, lights, signs, high walls/gates and the workbench are picked up whole at any time; an empty storage box is picked up with a full refund. Pieces something rests on (a wall under a roof, a roof under an upper storey, a foundation with walls) must be cleared first; the hint tells you what.
- Doors, shutters and high gates open and close with the door key (F6). Bots never use your doors.
- Look at your door, gate, storage box (with its item count), workbench, water barrel, light or generator from close by and the key to press shows under the crosshair (turn it off with Controls > KeyPrompts in the building settings).
- **High wooden gate** (Building > Outside): a palisade-sized gate that snaps into a line of high walls; its two leaves open and close with the door key (F6) and stay as you left them.
- **High wooden wall** (Building > Outside): a 3 m section of tall upright logs, braced at the back - Rust's palisade for walling in a yard. Aim near the end of one you built and the next section snaps on - straight on, or turned 90 degrees to make a corner (aim a little to the side of the end).
- **Foundation steps** (Building > Foundations): small wooden steps up onto a foundation standing on legs. Aim at the foundation near the edge to step up from (or at a wall on that edge); the steps are sized to the drop there.
- When a placement ghost is green, the hint under the crosshair also shows the piece's wood cost and how much wood you carry.
- **Window bars** (Building > Doors & windows): wooden bars fixed in a window frame instead of a shutter - you can see and shoot out, nobody climbs in. Aim at the window frame and build; Demolish takes them out again (then a shutter fits).
- While placing, a **green ghost** means the spot is valid and a **red ghost** means it is blocked; the hint under your crosshair says why. Tarkov's own pop-ups tell you what was built or why it was refused.
- Roofs need supports on two opposite sides: walls, doorways, windows, or log pillars in both corners of that side - so four corner pillars carry a roof with no walls at all. Aim a pillar near a corner of the deck (or of a flat roof, for the storey above) and it stands in that corner. A wall or doorway between two rooms holds up the roof on both sides. Ramps need level ground below an open roof edge. Floors bridge a one-tile gap between two level foundations.
- Everything is built from the map's own weathered Tarkov wood and tarps.
- **Storage boxes** hold real Tarkov items (12x25) and keep them forever, including everything inside them.
- The **weapon workbench** lets you swap or remove attachments on a carried gun, using only parts you carry. It never repairs the gun.
- **Workbench crafting:** at the workbench, pick **Craft items** to turn parts into something useful - 16 recipes from Tarkov's own hideout: Fleece into six bandages, car kits and tourniquets into a Salewa, meds into IFAKs, AI-2s and morphine, gunpowder into 9x18 rounds, grenades from TNT and fuzes, wire, cords, plugs, fabric and a Scav backpack. Each recipe shows what it needs and what you're missing.
  - Ingredients come from your bags, rig and pockets - never from what you wear in a slot, the gun in your hands, or a bag that still has things in it. Meds and food must be unused. Tools (scissors, screwdriver, sewing kit, multitool) are needed but kept.
  - It takes a moment and saves straight away. If there's no room for the result, nothing is used.
  - Recipes are in `BepInEx/config/TarkovSurvival/recipes.json`; edit or add your own.
- **Salvage:** hit a car wreck, truck, tractor or trailer, a junk pile, or electronics (PCs, TVs, electrical boxes) with your melee weapon, the same way you chop a tree. Six hits give parts straight into your bags: wrecks give two (bolts, screw nuts, screws, metal spare parts, wires, tape, now and then a spark plug, hose, light bulb or car battery), junk piles one (screws, nails, tape, bolts), electronics one (wires, capacitors, plugs, CPU fans, power supplies, sometimes a circuit board or broken LCD). Metal fuel barrels and barrel heaps can be drained the same way (one find: usually a hose or tube, sometimes a propane tank, fuel conditioner or a fuel tank for your generator; four hours before the same barrels give again). Then that spot is picked clean for 90 minutes - move on to the next. With full bags nothing is lost: make room and hit it once more. Works on every map; the city maps have the most electronics. The first time you walk up to each kind of salvage, a short tip tells you it can be salvaged. Settings are under **Salvage** in the world settings (`HitsPerHarvest`, `PartsPerHarvest`, `RegrowMinutes`; `Tips` turns the walk-up tip off; `Enabled` turns salvage off); what counts and what it gives is in `BepInEx/config/TarkovSurvival/salvage.json`.
- **Wanted board:** every camp trader wants three items from his own line of work at double the usual sale price, and the three change every hour. Open the trader's Sell page: the green line at the top lists what he wants now and when it changes, and wanted items in your bags are marked WANTED. Mechanic wants hardware, Skier and Peacekeeper electronics, Ragman fabrics, Therapist medical and hygiene supplies, Jaeger fire-making and outdoor gear, Prapor metal and powder, Fence odds and ends - so salvage sells best at the right camp. Rules are in `user/mods/TarkovSurvival/wanted-board.json` on the server side (`Enabled`, `ItemsPerTrader`, `Multiplier` up to 2.5, `RotationMinutes`, and each trader's list).
- **Barter:** the **Barter** button in a trader's window lists his swaps - goods for goods, no roubles. Each row shows what you get, what you give and what you are still missing; **Trade** does the swap. Examples: Mechanic gives Weapon parts for Bolts + Screw nuts and rifle ammo for metal parts or wires; Prapor grenades for metal parts and nails; Therapist an AI-2 for two Fleece and a Salewa for wires and a power supply; Jaeger an MRE for two Bolts, water for tape and nails, and a fuel tank for a Car battery; Skier a Scav backpack for a Broken LCD + Capacitors; Fence, Ragman and Peacekeeper have their own. With no room in your bags nothing is taken. The list is `BepInEx/config/TarkovSurvival/barters.json` - edit it or add your own.
- **Firewood:** the wood you carry buys gear at two camps - never roubles. On the **Barter** page Jaeger and Skier have offers that ask for wood. Jaeger: 20 buckshot shells for 15 wood, 20 rounds of 7.62x54R for 60, an SSh-68 helmet for 80, Kirasa-N body armor for 180 (both class 3), an MP-133 shotgun for 150, a Mosin rifle for 200. Skier: 40 rounds of 9x18 for 15, 50 rounds of 9x19 for 30, a Makarov pistol for 60, a 6B47 helmet in white Arctic camo for 80, MF-UNTAR body armor for 180 (both class 3), a Kedr submachine gun for 200. Guns and armor arrive complete. The row shows how much wood you carry; with full bags the wood is not taken. Edit or add offers in `BepInEx/config/TarkovSurvival/barters.json` with `"Wood": 20` on an offer (it can ask for wood and items together, for any trader).
- **Standing:** selling and bartering at a camp builds your standing with that trader - one point per 1,000 roubles sold (at least one per sale) and five per swap. At 100 points you are a Regular, at 400 Trusted, at 1,000 a Partner, and each rank makes that trader pay 5% more for everything you sell him. Higher standing also opens better swaps on the Barter page: offers tagged "Regular offer" or "Trusted offer" (a Toolset at Mechanic, an IFAK and Grizzly at Therapist, bigger backpacks at Skier and Ragman, and more) stay greyed until you reach that rank. Standing is per trader, never drops, and shows under the roubles line in his window with how far the next rank is. Settings are under **TraderStanding** in the world settings; the bonus per rank is `StandingBonusPerLevel` in the server's `wanted-board.json`.
- **Generator** (12 wood, Building > Power, or the yard ring of the build wheel): a steel skid with an engine, electric motor, fuel tank and battery. Look at it and press the workbench key (F9):
  - Running, the key switches it off. Stopped, with a **Metal fuel tank** or **Expeditionary fuel tank** (from loot) in your bags, it pours in fuel and starts; with no can (or a full tank), it just starts. Refuelling needs it stopped.
  - It only takes the fuel that fits; the rest stays in your can. A full Metal tank runs it for 3 hours, an Expeditionary tank for about 1 hour 50 minutes. It holds up to 6 hours.
  - The small light on its side is green when running, red when off and dark when empty. The prompt under the crosshair shows what the key will do and the fuel left.
  - It only burns fuel while you are on its map. Leave and it waits for you; nothing runs down while you are away.
  - A running generator powers everything within 25 m (`Generator/PowerRange`).
- **Electric lamp** (3 wood, Building > Power): a pole lamp that gives a bright, steady light, but only while a running generator reaches it. It has no switch; turn the generator off and every lamp on it goes dark.
- **Powered recipes:** with a running generator in reach, the workbench's Craft page also makes 7.62x39 BP (60 from a Hawk and an Eagle), 5.45 BT (120 from two Kites), a rechargeable battery (from two D-size batteries and wires) and a canister of purified water (from a water filter and two bottles of water). They are in `BepInEx/config/TarkovSurvival/recipes-powered.json`.
- Settings are under **Generator** in the world settings (`HoursPerFullTank`, `MaxFuelHours`, `PowerRange`; `Enabled` turns generators off).

## Raid night (optional, off by default)

- Turn it on with **BaseRaid > Enabled** in the world settings. At night (21:00 - 05:00), once you have spent a minute **inside your own base**, a party of scavs (3 by default, `BaseRaid/PartySize`) sets out for it from a few hundred metres away, out of sight. A warning tells you they are coming. They walk in and fight like any scav once they see you. Walls, gates, window bars, reinforced walls and spikes are what keep them out.
- "Inside your base" means standing on or right beside one of your foundations, triangles, bedrolls, storage boxes or workbenches on that map (upper floors count), with one of your bedrolls nearby. Out in the open at night, nothing comes.
- **Raids only happen with you there.** Walk away from your base (about 30 m, for 15 seconds), fast travel, die or quit, and the raid ends: "You left your base: the raiders turned back", and the party leaves the map. Nothing at your base is ever damaged or taken while you are away, and loading a save never brings a raid back.
- Toasts count them down ("Raider down: 1 of 3"), and "Raid repelled" when the last one falls. After ten minutes the raid is over ("The raiders have pulled back") and any raiders still standing leave.
- One raid per map an hour (`BaseRaid/MinutesBetweenRaids`), also across restarts.

## Supply drops (optional, off by default)

- Turn them on with **SupplyDrop > Enabled** in the world settings. Now and then a plane flies over the map you are on and drops a crate by parachute, 200-700 m from you (`MinDistance` / `MaxDistance`), never right on top of your base. Not on Factory, Labs or the Labyrinth.
- **They're rare:** every hour (`SupplyDrop/MinutesBetweenDrops`) there is a 60% chance (`ChancePercent`) a plane comes. The timer is saved, so restarting the game does not bring the next one forward. The first chance comes about five minutes after you switch the setting on.
- **They're where the good gear is.** Camps don't sell real assault rifles or armour above class 2; crates do. Each crate rolls a tier:
  - **Standard** (most crates): often a complete AKS-74U, AK-74N, AKM or MP5 with two boxes of ammo, maybe a Trooper vest or an AVS/TV-110 rig, maybe a Kiver or ZSh helmet, plus medical kit and grenades.
  - **Rare**: an AK-74M, M4A1, HK 416, AK-104 or Mk47 with three boxes of better ammo, likely Korund, Slick or Trooper armour, maybe a Fast MT or ZSh.
  - **Top** (rarely): an MDR, RSASS or SVDS, top armour (Hexgrid, Slick, Korund), likely an Altyn or Fast MT, and the best meds.
  - Guns come with their parts and a magazine, armour with its plates, ammo boxes full. Nothing is guaranteed: a Standard crate can be just meds and grenades.
- **You won't be alone:** a few scavs already on the map nearby (3 by default, `ContestingScavs`) hear the plane and head for the landing spot. Get there first or fight for it.
- A message says it is coming and roughly where ("about 640 m ahead to your right"), and a second one when the crate is down. Open it like any container.
- Odds and loot lists are in `BepInEx/config/TarkovSurvival/drop-loot.json` and the world settings (`StandardWeight`, `RareWeight`, `TopWeight`).
- The crate belongs to the map you are on: leave the map and it is gone.

## Death and bedrolls

- When you die you lose everything you carried, **except the Waist pouch, what is in it, and items in your pockets' special slots**. Base storage is safe.
- A death screen lets you choose where to wake up: any of your bedrolls on any map, or a random spot on Woods. After 60 seconds it picks your last bed.
- Name your bedrolls under **Crafting > Bedrolls** so you can tell bases apart. Look at a bedroll and its name shows under the crosshair; in the Soft edition the same line says what F5 does there - "Fast travel", "Fast travel or sleep" at night, or how long until you can travel again.

## Traders

| Map | Trader |
| --- | --- |
| Woods | Therapist, Jaeger |
| Customs | Peacekeeper |
| Factory | Mechanic |
| Interchange | Ragman |
| Streets of Tarkov | Fence |
| Reserve | Prapor |
| Shoreline | Skier |
| Lighthouse | (no trader - the story ends here) |

There are no traders on Labs.

- Walk up to the camp, aim at the trader and press the trader key (F10 by default).
- **Supplies:** each trader sells a few themed supplies and some basic gear. Armour comes with its plates and guns come complete. Stock restocks every hour.
- **Sell:** traders buy your searched, loose items for roubles at about a third of their value.
- **Tasks:** each trader has their own task list.
- Camps are neutral ground: ordinary scavs won't start a fight there, but shooting one breaks that camp's truce for a while. Bosses, raiders and PMCs ignore it.
- **You are safe while trading:** while a trader window is open you take no damage, and any bots within about 40 m of that camp are removed (no bodies or loot left behind). Bots don't respawn at the camp afterwards.

## A world that renews

- Ordinary scavs keep coming back, about one every 5 minutes while fewer than 10 are alive, spawning out of sight.
- Containers you empty refill about 25 minutes later, while you are away and can't see them. Leaving a map and coming back does not reset loot you already took. Only rooms behind locked doors re-roll.
- A boss you kill stays away from that map for about 4 hours.

## Travel

Use the in-world transit points to move between maps. Labs needs an access keycard.

## The story and the way out

You are KESTREL, an operator stranded in the Norvinsk zone after your extraction was cancelled (the intro plays once on your
first day; the full text is under How to Play > STORY). The traders can get you out, for a price:

- **A place to stand:** a bedroll, two foundations, four walls and a door.
- **A name:** standing 0.20 or more with three traders (trader tasks raise standing).
- **Something they want:** carry one rare item: LEDX, graphics card, physical bitcoin, golden rooster, Tetriz or Roler.

A short radio log plays as you reach each step (first bedroll, first walls, first task, five tasks, three traders who
know you, a rare item, and when the way out opens); they stay on the STORY page. When all three are done, go to
**Lighthouse after dark (21:00-05:00)** and stand at the boat by the **Path to Shoreline** extract on the coast road.
Hold position for 10 seconds. You can't be hurt while the ending plays. Afterwards you see your numbers (time in the
zone, structures built, trees felled, traders who know your name, tasks finished, deaths) and choose:

- **Enter - CONTINUE:** back into the same world with everything kept, marked ESCAPED.
- **End - END THE RUN**, then **Y** to confirm (Backspace goes back): your Survival saves are *copied* into
  `BepInEx/config/TarkovSurvival/archive/` and the story is marked complete. Nothing is deleted and the character
  stays playable; start a new Survival character for a fresh run.

## Controls

All Survival keys can be changed in game: **Controls / How to Play > Customize Survival keys**.
