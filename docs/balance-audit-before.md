# Tarkov Survival balance audit

Source: installed SPT database. All numbers are the game's own values.

## Ammo (175 rounds)

| Caliber | Rounds | Damage min-max | Penetration min-max | Armour damage % | Heavy bleed max |
|---|---|---|---|---|---|
| 127x99 | 4 | 160-260 | 34-115 | 22-90 | 0.40 |
| 127x108 | 2 | 182-199 | 80-88 | 88-95 | 0.00 |
| 86x70 | 4 | 115-196 | 18-79 | 55-89 | 0.55 |
| 762x54R | 9 | 72-102 | 26-70 | 37-88 | 0.00 |
| 762x51 | 8 | 70-105 | 15-65 | 25-85 | 0.20 |
| 545x39 | 13 | 37-76 | 9-62 | 15-59 | 0.15 |
| 762x39 | 9 | 53-80 | 15-58 | 20-76 | 0.15 |
| 556x45NATO | 11 | 38-88 | 3-57 | 11-58 | 0.20 |
| 9x39 | 6 | 58-75 | 17-54 | 28-69 | 0.20 |
| 46x30 | 5 | 35-65 | 18-53 | 28-46 | 0.00 |
| 762x35 | 6 | 51-90 | 14-48 | 18-65 | 0.20 |
| 68x51 | 2 | 72-80 | 36-47 | 49-58 | 0.00 |
| 127x55 | 3 | 102-165 | 10-46 | 22-60 | 0.30 |
| 366TKM | 4 | 73-110 | 14-42 | 38-60 | 0.25 |
| 127x33 | 4 | 85-147 | 12-40 | 23-56 | 0.40 |
| 9x19PARA | 9 | 44-102 | 2-39 | 11-55 | 0.22 |
| 23x75 | 3 | 115-256 | 3-39 | 26-75 | 0.00 |
| 9x21 | 6 | 49-80 | 15-38 | 39-63 | 0.10 |
| 1143x23ACP | 5 | 66-130 | 3-38 | 12-48 | 0.30 |
| 12g | 17 | 140-400 | 1-37 | 11-65 | 0.40 |
| 57x28 | 7 | 49-98 | 8-37 | 7-43 | 0.20 |
| 9x33R | 4 | 70-108 | 12-35 | 15-43 | 0.30 |
| 20g | 11 | 120-208 | 1-30 | 12-54 | 0.30 |
| 9x18PM | 14 | 40-77 | 1-28 | 2-33 | 0.10 |
| 762x25TT | 7 | 50-66 | 7-25 | 27-36 | 0.10 |
| 40x46 | 1 | 2400-2400 | 5-5 | 95-95 | 0.00 |
| 30x29 | 1 | 199-199 | 1-1 | 95-95 | 0.00 |

## Armour plates and soft inserts (733)

| Class | Count | Durability min-max | Blunt throughput avg | Materials |
|---|---|---|---|---|
| 1 | 14 | 24-39 | 0.233 | Aramid, Glass, UHMWPE |
| 2 | 223 | 6-64 | 0.305 | Aramid, Titan |
| 3 | 348 | 8-85 | 0.303 | Aluminium, Aramid, ArmoredSteel, Combined, Titan, UHMWPE |
| 4 | 105 | 8-55 | 0.184 | Aluminium, Aramid, ArmoredSteel, Ceramic, Combined, Titan, UHMWPE |
| 5 | 29 | 15-60 | 0.180 | ArmoredSteel, Ceramic, Combined, Titan, UHMWPE |
| 6 | 14 | 18-65 | 0.241 | Aramid, ArmoredSteel, Ceramic, Combined, Titan, UHMWPE |

## Medical

| Item | HP resource | Heal rate | Use time (s) | Stops bleeds |
|---|---|---|---|---|
| AFAK tactical individual first aid kit | 400 | 60 | 3 | LightBleeding, HeavyBleeding |
| AI-2 medkit | 100 | 50 | 2 |  |
| Aluminum splint | 5 | 0 | 3 | Fracture |
| Army bandage | 2 | 0 | 2 | LightBleeding |
| Aseptic bandage | 0 | 0 | 2 | LightBleeding |
| CALOK-B hemostatic applicator | 3 | 0 | 3 | HeavyBleeding |
| CAT hemostatic tourniquet | 0 | 0 | 3 | HeavyBleeding |
| CMS surgical kit | 3 | 0 | 16 |  |
| Car first aid kit | 220 | 70 | 3 | LightBleeding |
| Esmarch tourniquet | 0 | 0 | 5 | HeavyBleeding |
| Grizzly medical kit | 1800 | 175 | 5 | LightBleeding, HeavyBleeding, Fracture |
| IFAK individual first aid kit | 300 | 50 | 3 | LightBleeding, HeavyBleeding |
| Immobilizing splint | 0 | 0 | 5 | Fracture |
| Salewa first aid kit | 400 | 85 | 3 | LightBleeding, HeavyBleeding |
| Sanitar kit | 3000 | 1 | 16 |  |
| Sanitar's first aid kit | 3000 | 1 | 2 |  |
| Surv12 field surgical kit | 9 | 0 | 20 | Fracture |

## Food and drink

| Item | Energy | Hydration | Use time (s) |
|---|---|---|---|
| Alyonka chocolate bar | 35 | -15 |  |
| Aquamari water bottle with filter | 20 | 100 |  |
| Army crackers | 10 | -5 |  |
| Bottle of Dan Jackiel whiskey | 10 | -35 |  |
| Bottle of Fierce Hatchling moonshine | 20 | -10 |  |
| Bottle of Norvinsky Yadreniy premium kvass (0.6L) | 15 | 65 |  |
| Bottle of Pevko Light beer | 10 | 40 |  |
| Bottle of Tarkovskaya vodka |  | -50 |  |
| Bottle of Tarkovskaya vodka |  | -50 |  |
| Bottle of water (0.6L) |  | 60 |  |
| Can of Hot Rod energy drink | 10 | 20 |  |
| Can of Ice Green tea |  | 15 |  |
| Can of Max Energy energy drink | 12 | 20 |  |
| Can of RatCola soda | 20 | 20 |  |
| Can of TarCola soda | 5 | 15 |  |
| Can of beef stew (Large) | 50 | -5 |  |
| Can of beef stew (Small) | 45 | -5 |  |
| Can of condensed milk | 75 | -65 |  |
| Can of green peas | 35 | 5 |  |
| Can of herring | 47 | -3 |  |
| Can of humpback salmon | 50 | -5 |  |
| Can of pacific saury | 48 | -2 |  |
| Can of sprats | 55 | -5 |  |
| Can of squash spread | 40 |  |  |
| Canister with purified water | 25 | 100 |  |
| Emelya rye croutons | 10 | -10 |  |
| Emergency Water Ration | 5 | 50 |  |
| Iskra ration pack | 80 |  |  |
| Jar of DevilDog mayo | 100 | -99 |  |
| MRE ration pack | 70 |  |  |
| Pack of Grand juice | 6 | 30 |  |
| Pack of Russian Army pineapple juice | 8 | 30 |  |
| Pack of Tarker dried meat | 55 | -5 |  |
| Pack of Vita juice | 8 | 28 |  |
| Pack of apple juice | 5 | 25 |  |
| Pack of instant noodles | 25 | -10 |  |
| Pack of milk | 20 | 30 |  |
| Pack of oat flakes | 40 | -13 |  |
| Pack of sugar | 70 | -45 |  |
| Rye croutons | 20 | -10 |  |
| Salty Dog beef sausage | 50 | -5 |  |
| Slickers chocolate bar | 30 | -15 |  |

## Global survival

- Energy drain: 3.2 per 60s; hydration drain: 2.6 per 60s
- Heavy bleed: 0.9 HP / 4s; light bleed: 0.8 HP / 6s
- Heavy bleed chance curve: {"B": -0.17, "FunctionType": "Linear", "K": 0.45, "Threshold": 0.5}; light: {"B": -0.125, "FunctionType": "Linear", "K": 0.5, "Threshold": 0.35}
- Fracture from bullets: {"B": 0.05, "FunctionType": "SquareRoot", "K": 0.3, "Threshold": 0.3}
- Stamina capacity 115, sprint drain 4/s, restore 4.5/s, jump 14

## Bot health (body part HP, first preset)

| Bot type | Head | Chest | Stomach | Arms | Legs | Total |
|---|---|---|---|---|---|---|
| arenafighterevent | 45 | 160 | 130 | 100 | 110 | 755 |
| assault | 30 | 80 | 70 | 60 | 60 | 420 |
| bear | 35 | 85 | 70 | 60 | 65 | 440 |
| bossboar | 85 | 355 | 260 | 150 | 150 | 1300 |
| bossboarsniper | 50 | 140 | 120 | 100 | 100 | 710 |
| bossbully | 62 | 145 | 125 | 100 | 110 | 752 |
| bossgluhar | 70 | 220 | 140 | 145 | 145 | 1010 |
| bosskilla | 70 | 210 | 170 | 100 | 120 | 890 |
| bosskillaagro | 80 | 260 | 180 | 100 | 120 | 960 |
| bossknight | 80 | 220 | 220 | 150 | 150 | 1120 |
| bosskojaniy | 62 | 180 | 150 | 100 | 110 | 812 |
| bosskolontay | 65 | 300 | 150 | 150 | 120 | 1055 |
| bosspartisan | 80 | 220 | 190 | 110 | 120 | 950 |
| bosssanitar | 70 | 360 | 140 | 120 | 230 | 1270 |
| bosstagilla | 100 | 320 | 260 | 130 | 140 | 1220 |
| bosstagillaagro | 105 | 360 | 280 | 140 | 140 | 1305 |
| bosszryachiy | 175 | 450 | 270 | 190 | 190 | 1655 |
| crazyassaultevent | 35 | 100 | 100 | 70 | 80 | 535 |
| cursedassault | 35 | 100 | 100 | 70 | 80 | 535 |
| exusec | 35 | 180 | 130 | 105 | 110 | 775 |
| followerbigpipe | 70 | 220 | 200 | 110 | 100 | 910 |
| followerbirdeye | 70 | 175 | 150 | 100 | 100 | 795 |
| followerboar | 55 | 150 | 120 | 100 | 100 | 725 |
| followerboarclose1 | 70 | 255 | 225 | 120 | 120 | 1030 |
| followerboarclose2 | 70 | 255 | 225 | 120 | 120 | 1030 |
| followerbully | 50 | 140 | 110 | 80 | 85 | 630 |
| followergluharassault | 45 | 150 | 125 | 100 | 120 | 760 |
| followergluharscout | 40 | 140 | 100 | 70 | 80 | 580 |
| followergluharsecurity | 41 | 180 | 125 | 115 | 115 | 806 |
| followerkojaniy | 62 | 138 | 120 | 100 | 110 | 740 |
| followerkolontayassault | 50 | 170 | 130 | 110 | 110 | 790 |
| followerkolontaysecurity | 55 | 180 | 130 | 120 | 110 | 825 |
| followersanitar | 55 | 200 | 180 | 140 | 170 | 1055 |
| followerzryachiy | 125 | 360 | 220 | 150 | 150 | 1305 |
| gifter | 80 | 280 | 180 | 120 | 130 | 1040 |
| infectedassault | 10 | 180 | 170 | 70 | 70 | 640 |
| infectedcivil | 10 | 180 | 170 | 70 | 70 | 640 |
| infectedlaborant | 10 | 180 | 170 | 70 | 70 | 640 |
| infectedpmc | 10 | 180 | 170 | 70 | 70 | 640 |
| infectedtagilla | 130 | 450 | 350 | 150 | 150 | 1530 |
| marksman | 30 | 85 | 70 | 60 | 60 | 425 |
| peacemaker | 35 | 100 | 100 | 70 | 80 | 535 |
| pmcbear | 35 | 85 | 70 | 60 | 65 | 440 |
| pmcbot | 35 | 160 | 130 | 100 | 110 | 745 |
| pmcusec | 35 | 85 | 70 | 60 | 65 | 440 |
| ravangezryachiyevent | 9999 | 9999 | 6666 | 6666 | 6666 | 53328 |
| sectantoni | 70 | 220 | 200 | 120 | 100 | 930 |
| sectantpredvestnik | 50 | 255 | 210 | 160 | 130 | 1095 |
| sectantpriest | 50 | 200 | 200 | 100 | 100 | 850 |
| sectantprizrak | 80 | 220 | 200 | 100 | 130 | 960 |
| sectantwarrior | 50 | 220 | 180 | 100 | 100 | 850 |
| shooterbtr | 35 | 85 | 70 | 60 | 65 | 440 |
| skier | 35 | 100 | 100 | 70 | 80 | 535 |
| spiritspring | 42 | 160 | 130 | 100 | 110 | 752 |
| spiritwinter | 42 | 160 | 130 | 100 | 110 | 752 |
| tagillahelperagro | 35 | 85 | 70 | 60 | 65 | 440 |
| usec | 35 | 85 | 70 | 60 | 65 | 440 |
