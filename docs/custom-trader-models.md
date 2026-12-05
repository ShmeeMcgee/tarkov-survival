# Custom trader models (2026-11-23)

## What shipped
Each trader can have a bespoke body: `BepInEx/plugins/TarkovSurvival/traders/<Name>.tsm` + PNG textures.
`src/Survival.Client/CustomTraderModels.cs` loads it when the camp figure spawns and builds a `SkinnedMeshRenderer`
on the **native figure's own animated skeleton** (same bone names), then hides the native outfit renderers. The
trader therefore keeps the native idle animation, the truce, the desk and the task pane unchanged. If the file is
missing, a bone is missing or anything throws, the native outfit stays (logged as a warning).

No Unity editor is needed (and none is installed): the mesh is created at runtime from raw vertex data.

## Build pipeline (tools/traders)
- `eft-skeleton.json` — rest matrices + hierarchy of the 59 native human bones, dumped from a live figure with the
  QA fixture command `skeleton-dump-<trader>` (numbers only, no game meshes or textures).
- `traders.json` — one recipe per trader: MakeHuman phenotype (gender/age/weight/muscle/height/race), skin, eyes,
  eyebrows, hair, clothes (MakeHuman `.mhclo` assets) and per-part tints / solid colours.
- `build_trader_model.py` — run in Blender 5.3 (a portable Blender 5.3 install works)
  with the MPFB extension (MakeHuman for Blender, installed from extensions.blender.org) and MakeHuman asset packs
  in MPFB's user data folder:
  1. MPFB builds the dressed human with its `game_engine` rig.
  2. The human is scaled so its neck matches the EFT neck height.
  3. The EFT skeleton is **re-aimed** (FK, EFT bone lengths kept) so every bone points the way the MPFB A-pose bone
     points; those re-aimed matrices become the shipped bind poses. (Baking MPFB into EFT's own rifle-ready bind
     pose twisted the shoulders badly; re-aiming keeps rotations near zero and only scales limb lengths.)
  4. MPFB joints are pinned onto the re-aimed EFT joints (copy-location + stretch-to; spine mapped
     proportionally), meshes are baked, weights renamed to EFT bones (forearm and thigh twist bones get smooth
     splits, spine weights by height), textures copied/tinted, and the `.tsm` written. Space: EFT mesh space is
     Blender negated (a mirror), so positions/normals are negated and triangle winding flipped.
  5. `--preview` renders a turntable-style still for review.
  Command: `blender -b --python tools/traders/build_trader_model.py -- <Trader> <out_dir> [--preview]`

## .tsm format (little endian)
`"TSM1"`, u32 version 1, u32 boneCount, per bone {u16-len UTF-8 name, 16 f32 rest matrix row-major (Unity m[r,c])},
u32 vertexCount, positions (3 f32), normals (3 f32), uvs (2 f32), per vertex {4 u16 bone indices, 4 f32 weights},
u32 submeshCount, per submesh {name, texture file name, u8 alpha, u32 indexCount, u32 indices}.
Alpha submeshes (hair, eyebrows) use `Legacy Shaders/Transparent/Cutout/Diffuse` (present in the game); the rest
use a copy of the native body material (`p0/Reflective/Bumped Specular SMap_Decal`) with our texture and a matte
spec map.

## Asset licences
MakeHuman base mesh/MPFB: CC0 for exported assets. Asset packs from the MakeHuman community are CC0 or CC-BY;
CC-BY authors used by the shipped traders are credited in the in-game CREDITS page and listed in
`tools/traders/CREDITS.txt`.

## Real trader looks (2026-12-03)
The traders' real outfits are converted on each player's PC from their own live client; no build ships them.
- Converter: `tools/trader-looks/real_trader_looks.py` (+ `eft-skeleton.json`), shipped with a private Python in
  `BepInEx/plugins/TarkovSurvival/trader-looks` (built by `tools/trader-looks/build_runtime.py`).
- Run by `src/Survival.Client/RealTraderLooks.cs` once per live client build; output `traders/real/` (`<Trader>.tsm`,
  `<Trader>.look.json`, `textures/*.tex`, `real-looks.json`, `convert.log`).
- `.look.json`: `submeshes[i]` = {part, cutout, name, shader, floats, colors, keywords, textures{prop: {file, width,
  height, format (Unity TextureFormat id), mips, linear, scale, offset}}}, in the same order as the .tsm submeshes.
- Loading: `CustomTraderModels.Load` prefers the real files; `RealTraderLooks.Materials` uses the original shader if the
  SPT client has it, else a legacy cutout shader (cut-out parts) or the native body shader.
- Manual run: `python real_trader_looks.py --eft <live EFT> --out <traders/real> [--only Prapor]`.