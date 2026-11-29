"""Builds one custom trader model for Tarkov Survival (Claude, 2026-11-23).

Pipeline (no Unity editor needed):
  1. MPFB (MakeHuman for Blender) creates a dressed human from the trader's recipe in traders.json.
  2. The human's game_engine rig is posed so every joint sits exactly on the EFT trader skeleton's rest joint
     (tools/traders/eft-skeleton.json, dumped from the native figure by the QA fixture: numbers only).
  3. The posed meshes are baked, their weights are renamed onto EFT bones (forearm/thigh twist bones get
     smooth splits), and everything is written as a small binary .tsm file plus PNG textures. The client
     builds a SkinnedMeshRenderer on the native animated skeleton from it, so the trader keeps the native idle.

Coordinates: EFT mesh space A (Unity, left-handed): up -Z, left -X, forward +Y. Blender B = -A (a mirror), so
export negates positions/normals and flips triangle winding.

Run: blender -b --python tools/traders/build_trader_model.py -- <trader> <out_dir> [--preview]
"""
import bpy, bmesh, json, math, os, struct, sys
from mathutils import Matrix, Vector

ARGS = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
TRADER, OUT = ARGS[0], os.path.abspath(ARGS[1])
PREVIEW = "--preview" in ARGS
MPFB_DATA = os.path.join(os.environ["APPDATA"], "Blender Foundation", "Blender", "5.3", "extensions", ".user", "blender_org", "mpfb", "data")
HERE = os.path.dirname(os.path.abspath(__file__))
RECIPES = json.load(open(os.path.join(HERE, "traders.json"), encoding="utf-8"))
RECIPE = RECIPES[TRADER]
SKELETON = json.load(open(os.path.join(HERE, "eft-skeleton.json"), encoding="utf-8"))["bones"]

from bl_ext.blender_org.mpfb.services.humanservice import HumanService
from bl_ext.blender_org.mpfb.services.targetservice import TargetService

def log(*parts): print("[trader-model]", *parts, flush=True)

# ---------------------------------------------------------------- EFT skeleton
REST_A = {b["name"]: Matrix([b["rest"][r * 4:(r + 1) * 4] for r in range(4)]) for b in SKELETON}
PARENT = {b["name"]: b["parent"] for b in SKELETON}
ORDER = []
def _visit(name):
    if name in ORDER or name is None: return
    _visit(PARENT[name]); ORDER.append(name)
for _b in SKELETON: _visit(_b["name"])
# EFT joint <-> MPFB joint (bone head). Bones not listed (twist bones, ribcage) just follow their parent.
JOINTS = {"Pelvis": "pelvis", "Spine1": "spine_01", "Spine2": "spine_02", "Spine3": "spine_03", "Neck": "neck_01", "Head": "head"}
# EFT bone -> EFT joint its direction points at (re-aimed to the MPFB direction between the same joints).
AIM = {"Spine1": "Spine2", "Spine2": "Spine3", "Spine3": "Neck", "Neck": "Head"}
for s_, S in (("l", "L"), ("r", "R")):
    JOINTS.update({S + "Collarbone": "clavicle_" + s_, S + "Upperarm": "upperarm_" + s_, S + "Forearm1": "lowerarm_" + s_,
                   S + "Palm": "hand_" + s_, S + "Thigh1": "thigh_" + s_, S + "Calf": "calf_" + s_, S + "Foot": "foot_" + s_, S + "Toe": "ball_" + s_})
    AIM.update({S + "Collarbone": S + "Upperarm", S + "Upperarm": S + "Forearm1", S + "Forearm1": S + "Palm", S + "Palm": S + "Digit31",
                S + "Thigh1": S + "Calf", S + "Calf": S + "Foot", S + "Foot": S + "Toe"})
    for finger, digit in (("thumb", 1), ("index", 2), ("middle", 3), ("ring", 4), ("pinky", 5)):
        for k in (1, 2, 3): JOINTS[S + "Digit" + str(digit) + str(k)] = finger + "_0" + str(k) + "_" + s_
        AIM[S + "Digit" + str(digit) + "1"] = S + "Digit" + str(digit) + "2"; AIM[S + "Digit" + str(digit) + "2"] = S + "Digit" + str(digit) + "3"
NEW_A = {}       # EFT rest re-aimed to the MPFB pose (A space); becomes the shipped bind pose
def J(name): return -NEW_A["Base Human" + name].to_translation()   # re-aimed joint in Blender space

def reaim(mpfb_joint):
    """FK over the EFT skeleton: keep EFT bone lengths, turn each aimed bone to the MPFB direction."""
    for name in ORDER:
        short = name[len("Base Human"):]
        parent = PARENT[name]
        g = REST_A[name].copy() if parent is None else NEW_A[parent] @ REST_A[parent].inverted() @ REST_A[name]
        if short in AIM and short in JOINTS and AIM[short] in JOINTS:
            end_rest = REST_A["Base Human" + AIM[short]].to_translation()
            end_now = g @ REST_A[name].inverted() @ end_rest
            p = g.to_translation()
            u = end_now - p
            if short in ("Spine1", "Spine2", "Spine3"): v = -(mpfb_joint("neck_01") - mpfb_joint("spine_01"))
            else: v = -(mpfb_joint(JOINTS[AIM[short]]) - mpfb_joint(JOINTS[short]))   # MPFB direction, Blender -> A
            d = u.rotation_difference(v).to_matrix().to_4x4()
            g = Matrix.Translation(p) @ d @ Matrix.Translation(-p) @ g
        NEW_A[name] = g

def eft_weights(group, position):
    """MPFB weight group -> list of (EFT bone, share). Twist bones get smooth splits along the limb."""
    if group in ("spine_01", "spine_02", "spine_03"):
        z = [J(n).z for n in ("Spine1", "Spine2", "Spine3", "Neck")]
        centers = [(z[0] + z[1]) / 2, (z[1] + z[2]) / 2, (z[2] + z[3]) / 2]
        names = ["Base HumanSpine1", "Base HumanSpine2", "Base HumanSpine3"]
        if position.z <= centers[0]: return [(names[0], 1.0)]
        if position.z >= centers[2]: return [(names[2], 1.0)]
        k = 0 if position.z < centers[1] else 1
        t = (position.z - centers[k]) / (centers[k + 1] - centers[k])
        return [(names[k], 1 - t), (names[k + 1], t)]
    simple = {"pelvis": "Pelvis", "neck_01": "Neck", "head": "Head"}
    if group in simple: return [("Base Human" + simple[group], 1.0)]
    if group == "Root": return [("Base HumanPelvis", 1.0)]
    side = group[-1]; S = "L" if side == "l" else "R"; core = group[:-2]
    if core == "lowerarm":
        a, b = J(S + "Forearm1"), J(S + "Palm")
        t = max(0.0, min(1.0, (position - a).dot(b - a) / (b - a).length_squared))
        centers = (("Forearm1", 1 / 6), ("Forearm2", .5), ("Forearm3", 5 / 6))
        raw = [(n, max(0.0, 1 - abs(t - c) * 3)) for n, c in centers]
        total = sum(w for _, w in raw) or 1
        return [("Base Human" + S + n, w / total) for n, w in raw if w > 0]
    if core == "thigh":
        a, b = J(S + "Thigh1"), J(S + "Calf")
        t = max(0.0, min(1.0, (position - a).dot(b - a) / (b - a).length_squared))
        w2 = max(0.0, min(1.0, (t - .25) / .5))
        return [("Base Human" + S + "Thigh1", 1 - w2), ("Base Human" + S + "Thigh2", w2)]
    names = {"clavicle": "Collarbone", "upperarm": "Upperarm", "hand": "Palm", "calf": "Calf", "foot": "Foot", "ball": "Toe"}
    if core in names: return [("Base Human" + S + names[core], 1.0)]
    for finger, digit in (("thumb", 1), ("index", 2), ("middle", 3), ("ring", 4), ("pinky", 5)):
        if core.startswith(finger + "_0"):
            return [("Base Human" + S + "Digit" + str(digit) + core[-1], 1.0)]
    return []

# ---------------------------------------------------------------- 1. MPFB human from the recipe
bpy.ops.wm.read_factory_settings(use_empty=True)
macro = TargetService.get_default_macro_info_dict()
for key, value in RECIPE.get("phenotype", {}).items():
    if key == "race": macro["race"].update(value)
    else: macro[key] = value
info = {"name": TRADER, "phenotype": macro, "rig": "game_engine", "skin_material_type": "MAKESKIN",
        "eyes_material_type": "MAKESKIN", "clothes_material_type": "MAKESKIN", "proxy": "", "targets": [],
        "alternative_materials": {}, "skin_mhmat": "", "eyes": "", "eyebrows": "", "eyelashes": "", "hair": "",
        "teeth": "", "tongue": "", "clothes": []}
for key in ("skin_mhmat", "eyes", "eyebrows", "eyelashes", "hair", "teeth", "tongue", "clothes"):
    if key in RECIPE: info[key] = RECIPE[key]
# Shorthands in traders.json
EYE_COLOR = None
if str(info["skin_mhmat"]).startswith("SKIN:"): s_ = info["skin_mhmat"][5:]; info["skin_mhmat"] = s_ + "/" + s_ + ".mhmat"
if str(info["eyes"]).startswith("EYES:"): EYE_COLOR = info["eyes"][5:]; info["eyes"] = "high-poly/high-poly.mhclo"
if str(info["eyebrows"]).startswith("EYEBROWS:"):
    info["eyebrows"] = {"dark": "eyebrow001", "light": "eyebrow010"}.get(info["eyebrows"][9:], "eyebrow001")
    info["eyebrows"] = info["eyebrows"] + "/" + info["eyebrows"] + ".mhclo"
info["clothes"] = ["shoes03/shoes03.mhclo" if c == "BOOTS" else c for c in info["clothes"]]
settings = HumanService.get_default_deserialization_settings()
settings.update({"subdiv_levels": 0, "material_instances": "NEVER", "override_rig": "game_engine"})
body = HumanService.deserialize_from_dict(info, settings)
rig = body.parent
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
log("built", body.name, "rig", rig.name, "meshes", [o.name for o in meshes])
for o in meshes: log("modifiers", o.name, [(m.type, getattr(m, "vertex_group", ""), getattr(m, "invert_vertex_group", None)) for m in o.modifiers])

# ---------------------------------------------------------------- 2. re-aim EFT bones to MPFB, scale MPFB to EFT lengths
def mpfb_joint(bone): return rig.matrix_world @ rig.data.bones[bone].head_local
eft_neck = -REST_A["Base HumanNeck"].to_translation()
factor = eft_neck.z / mpfb_joint("neck_01").z
def collapse_keys(obj):
    if not obj.data.shape_keys: return
    bpy.ops.object.select_all(action="DESELECT"); bpy.context.view_layer.objects.active = obj; obj.select_set(True)
    bpy.ops.object.shape_key_remove(all=True, apply_mix=True)
for o in meshes:
    collapse_keys(o)
    o.data.transform(o.matrix_world.inverted() @ Matrix.Scale(factor, 4) @ o.matrix_world)
bpy.ops.object.select_all(action="DESELECT"); bpy.context.view_layer.objects.active = rig; rig.select_set(True)
bpy.ops.object.mode_set(mode="EDIT")
for eb in rig.data.edit_bones: eb.head = eb.head * factor; eb.tail = eb.tail * factor
bpy.ops.object.mode_set(mode="OBJECT")
bpy.context.view_layer.update()
log("scaled MPFB human by", round(factor, 3))
reaim(mpfb_joint)
for short in ("Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head", "LCollarbone", "LUpperarm", "LForearm1", "LPalm", "LThigh1", "LCalf", "LFoot", "LToe"):
    log("joint", short, "eft", tuple(round(c, 3) for c in J(short)), "mpfb", tuple(round(c, 3) for c in mpfb_joint(JOINTS[short])))
CHILD = {}
for short, mpfb in JOINTS.items():
    if short in AIM and AIM[short] in JOINTS: CHILD[mpfb] = JOINTS[AIM[short]]
for bone in rig.data.bones: bone.inherit_scale = "NONE"
def empty(name, location):
    e = bpy.data.objects.new("T_" + name, None); e.location = location; bpy.context.scene.collection.objects.link(e); return e
SPINE = ("spine_01", "spine_02", "spine_03")
m_pelvis, m_neck = mpfb_joint("spine_01"), mpfb_joint("neck_01")
e_pelvis, e_neck = J("Spine1"), J("Neck")
def spine_target(point):
    t = (point.z - m_pelvis.z) / (m_neck.z - m_pelvis.z)
    return Vector((point.x, point.y + (e_pelvis.y - m_pelvis.y) * (1 - t) + (e_neck.y - m_neck.y) * t, e_pelvis.z + t * (e_neck.z - e_pelvis.z)))
TARGETS = {}
for mpfb in SPINE:
    pb = rig.pose.bones[mpfb]
    head = spine_target(mpfb_joint(mpfb))
    tail = spine_target(rig.matrix_world @ rig.data.bones[mpfb].tail_local)
    loc = pb.constraints.new("COPY_LOCATION"); loc.target = empty(mpfb + "_h", head)
    st = pb.constraints.new("STRETCH_TO"); st.target = empty(mpfb + "_t", tail); st.volume = "NO_VOLUME"
    st.rest_length = rig.data.bones[mpfb].length
    TARGETS[mpfb] = (head, tail)
for short, mpfb in JOINTS.items():
    if mpfb in SPINE: continue
    pb = rig.pose.bones.get(mpfb)
    if pb is None: log("missing MPFB bone", mpfb); continue
    head = J(short)
    loc = pb.constraints.new("COPY_LOCATION"); loc.target = empty(mpfb + "_h", head)
    child = CHILD.get(mpfb)
    if mpfb in ("hand_l", "hand_r", "pelvis"): child = None
    if child is not None:
        tail = J(next(k for k, v in JOINTS.items() if v == child))
        st = pb.constraints.new("STRETCH_TO"); st.target = empty(mpfb + "_t", tail); st.volume = "NO_VOLUME"
        st.rest_length = rig.data.bones[mpfb].length
        TARGETS[mpfb] = (head, tail)
bpy.context.view_layer.update()
worst = max(max(((rig.matrix_world @ rig.pose.bones[b].head) - h).length, ((rig.matrix_world @ rig.pose.bones[b].tail) - t).length) for b, (h, t) in TARGETS.items())
stretch = {b: round(rig.pose.bones[b].matrix.to_scale().y, 2) for b in TARGETS}
turn = max(math.degrees((REST_A[n].to_3x3().inverted() @ NEW_A[n].to_3x3()).to_quaternion().angle) for n in ORDER)
log("joint fit error (m)", round(worst, 4), "max re-aim (deg)", round(turn, 1), "stretch", {k: v for k, v in stretch.items() if abs(v - 1) > .15})

# ---------------------------------------------------------------- 3. bake, remap weights, export
def bake(obj):
    bpy.ops.object.select_all(action="DESELECT"); bpy.context.view_layer.objects.active = obj; obj.select_set(True)
    collapse_keys(obj)
    for mod in list(obj.modifiers):
        if mod.type in ("ARMATURE", "MASK", "SUBSURF"):
            try: bpy.ops.object.modifier_apply(modifier=mod.name)
            except Exception as error: log("could not apply", mod.name, "on", obj.name, error); obj.modifiers.remove(mod)
        else: obj.modifiers.remove(mod)
    obj.parent = None
    obj.data.transform(obj.matrix_world); obj.matrix_world = Matrix.Identity(4)

skip = set(RECIPE.get("skip_parts", ["tongue", "teeth", "eyelashes"]))
parts = []
for obj in meshes:
    if any(word in obj.name.lower() for word in skip): continue
    bake(obj); parts.append(obj)
    tris = sum(len(p.vertices) - 2 for p in obj.data.polygons)
    if obj is not body and tris > 9000:
        mod = obj.modifiers.new("decimate", "DECIMATE"); mod.ratio = 9000 / tris
        bpy.context.view_layer.objects.active = obj; bpy.ops.object.modifier_apply(modifier=mod.name)
        log("decimated", obj.name, tris, "->", sum(len(p.vertices) - 2 for p in obj.data.polygons))
    xs = [v.co.x for v in obj.data.vertices]
    far = [v for v in obj.data.vertices if v.co.x < -0.6]
    log("baked", obj.name, "x range", round(min(xs), 3), round(max(xs), 3), "far verts", len(far), "groups", sorted({obj.vertex_groups[g.group].name for v in far[:200] for g in v.groups if g.weight > .2})[:12])

os.makedirs(OUT, exist_ok=True)
bone_names = [b["name"] for b in SKELETON]
bone_index = {n: i for i, n in enumerate(bone_names)}

def material_texture(mat):
    if mat is None or not mat.use_nodes: return None
    for node in mat.node_tree.nodes:
        if node.type == "TEX_IMAGE" and node.image is not None:
            links = [l for l in node.outputs["Color"].links]
            if any(l.to_socket.name in ("Base Color", "Color", "Diffuse", "diffuseTexture") or "color" in l.to_socket.name.lower() for l in links) or "diffuse" in node.name.lower() or "diffuse" in node.image.name.lower():
                return node.image
    images = [n.image for n in mat.node_tree.nodes if n.type == "TEX_IMAGE" and n.image is not None and "normal" not in n.image.name.lower()]
    return images[0] if images else None

def solid_image(mat, label):
    """Materials with only a colour (no texture) become a small solid texture."""
    color = next((tuple(v) + (1.0,) for k, v in RECIPE.get("colors", {}).items() if k.lower() in label.lower()), None)
    if color is None and mat is not None and mat.use_nodes:
        for node in mat.node_tree.nodes:
            for socket in node.inputs:
                if socket.type == "RGBA" and not socket.is_linked and ("diffuse" in socket.name.lower() or "base color" in socket.name.lower()):
                    color = tuple(socket.default_value); break
            if color: break
    if color is None and mat is not None: color = tuple(mat.diffuse_color)
    if color is None: color = (.35, .33, .3, 1.0)
    image = bpy.data.images.new("solid_" + label, 8, 8, alpha=True)
    image.pixels = list(color[:3]) * 0 + [c for _ in range(64) for c in (color[0], color[1], color[2], 1.0)]
    return image

tints = RECIPE.get("tints", {})
def save_texture(image, label):
    """Copy (optionally tint) a texture to the output as PNG; returns its file name and whether it has alpha."""
    import numpy as np
    w, h = image.size
    if w == 0: return None, False
    pixels = np.array(image.pixels[:], dtype=np.float32).reshape(h, w, 4)
    tint = next((v for k, v in tints.items() if k.lower() in label.lower()), None)
    if tint:
        grey = pixels[..., :3].mean(axis=2, keepdims=True)
        strength = tint[3] if len(tint) > 3 else 1.0
        pixels[..., :3] = pixels[..., :3] * (1 - strength) + grey * np.array(tint[:3], dtype=np.float32) * 1.6 * strength
        pixels[..., :3] = np.clip(pixels[..., :3], 0, 1)
    has_alpha = any(k in label.lower() for k in ("hair", "eyebrow", "eyelash", "braid", "short0", "bun", "glasses")) and bool((pixels[..., 3] < .98).mean() > .01)
    longest = max(w, h); scale = 1
    limit = RECIPE.get("max_texture", 2048 if label.startswith("body") else 1024)
    while longest // scale > limit: scale *= 2
    if scale > 1:
        h2, w2 = (h // scale) * scale, (w // scale) * scale
        h, w = h2, w2
    out = bpy.data.images.new("export_" + label, w // scale, h // scale, alpha=True)
    if scale > 1:
        h2, w2 = (h // scale) * scale, (w // scale) * scale
        pixels = pixels[:h2, :w2]; h, w = h2, w2
        pixels = pixels.reshape(h // scale, scale, w // scale, scale, 4).mean(axis=(1, 3))
    out.pixels = pixels.ravel().tolist()
    name = (TRADER + "_" + label).replace(" ", "_").replace(".", "_") + ".png"
    out.filepath_raw = os.path.join(OUT, name); out.file_format = "PNG"; out.save()
    return name, has_alpha

EXPORTED = {}
submeshes = []   # (material label, texture file, alpha, [verts], [indices])
all_positions, all_normals, all_uvs, all_weights = [], [], [], []
for obj in parts:
    mesh = obj.data
    mesh.calc_loop_triangles()
    uv = mesh.uv_layers.active.data if mesh.uv_layers.active else None
    groups = {g.index: g.name for g in obj.vertex_groups}
    by_material = {}
    for tri in mesh.loop_triangles: by_material.setdefault(tri.material_index, []).append(tri)
    for material_index, tris in by_material.items():
        mat = obj.material_slots[material_index].material if material_index < len(obj.material_slots) else None
        label = (obj.name.split(".")[-1] if "." in obj.name else obj.name) + ("_" + str(material_index) if len(by_material) > 1 else "")
        image = None if any(k.lower() in label.lower() for k in RECIPE.get("colors", {})) else material_texture(mat)
        if image is None: image = solid_image(mat, label)
        if EYE_COLOR and ("high-poly" in obj.name.lower() or "eyes" in obj.name.lower()):
            eye_png = os.path.join(MPFB_DATA, "eyes", "materials", EYE_COLOR + "_eye.png")
            if os.path.exists(eye_png): image = bpy.data.images.load(eye_png)
        texture, alpha = save_texture(image, label) if image is not None else (None, False)
        remap, indices = {}, []
        for tri in tris:
            corner = []
            for loop_index in tri.loops:
                loop = mesh.loops[loop_index]; v = loop.vertex_index
                n = tuple(round(c, 4) for c in mesh.corner_normals[loop_index].vector)
                t = tuple(round(c, 5) for c in uv[loop_index].uv) if uv else (0.0, 0.0)
                key = (v, n, t)
                if key not in remap:
                    remap[key] = len(all_positions)
                    p = mesh.vertices[v].co
                    all_positions.append((-p.x, -p.y, -p.z)); all_normals.append((-n[0], -n[1], -n[2])); all_uvs.append(t)
                    shares = {}
                    for g in mesh.vertices[v].groups:
                        name = groups.get(g.group)
                        if name is None or g.weight <= 0: continue
                        for eft, share in eft_weights(name, p):
                            shares[eft] = shares.get(eft, 0) + g.weight * share
                    top = sorted(shares.items(), key=lambda kv: -kv[1])[:4]
                    total = sum(w for _, w in top)
                    if total <= 0: top, total = [("Base HumanPelvis", 1.0)], 1.0
                    all_weights.append([(bone_index[n_], w / total) for n_, w in top])
                corner.append(remap[key])
            indices += [corner[0], corner[2], corner[1]]   # mirrored space: flip winding
        submeshes.append((label, texture, alpha, indices))
        EXPORTED[(obj.name, material_index)] = (texture, alpha)
        log("part", label, "tris", len(indices) // 3, "texture", texture, "alpha", alpha)

path = os.path.join(OUT, TRADER + ".tsm")
with open(path, "wb") as f:
    def s(text): data = text.encode("utf-8"); f.write(struct.pack("<H", len(data))); f.write(data)
    f.write(b"TSM1"); f.write(struct.pack("<I", 1))
    f.write(struct.pack("<I", len(bone_names)))
    for name in bone_names:
        s(name); f.write(struct.pack("<16f", *[NEW_A[name][r][c] for r in range(4) for c in range(4)]))
    f.write(struct.pack("<I", len(all_positions)))
    for p in all_positions: f.write(struct.pack("<3f", *p))
    for n in all_normals: f.write(struct.pack("<3f", *n))
    for t in all_uvs: f.write(struct.pack("<2f", *t))
    for w in all_weights:
        w = (w + [(0, 0.0)] * 4)[:4]
        f.write(struct.pack("<4H", *[i for i, _ in w])); f.write(struct.pack("<4f", *[x for _, x in w]))
    f.write(struct.pack("<I", len(submeshes)))
    for label, texture, alpha, indices in submeshes:
        s(label); s(texture or ""); f.write(struct.pack("<B", 1 if alpha else 0))
        f.write(struct.pack("<I", len(indices))); f.write(struct.pack("<%dI" % len(indices), *indices))
heights = [p[2] for p in all_positions]
log("wrote", path, "vertices", len(all_positions), "submeshes", len(submeshes), "height", round(-min(heights), 3))

# ---------------------------------------------------------------- 4. preview render (front 3/4 view)
if PREVIEW:
    for e in [o for o in bpy.data.objects if o.type in ("EMPTY", "ARMATURE")]: bpy.data.objects.remove(e)
    for obj in parts:   # preview what the game gets: the exported (tinted) textures, matte
        for index, slot in enumerate(obj.material_slots):
            texture, alpha = EXPORTED.get((obj.name, index), (None, False))
            mat = bpy.data.materials.new("preview_" + obj.name + str(index)); mat.use_nodes = True
            bsdf = mat.node_tree.nodes["Principled BSDF"]; bsdf.inputs["Roughness"].default_value = .8
            if texture:
                tex = mat.node_tree.nodes.new("ShaderNodeTexImage"); tex.image = bpy.data.images.load(os.path.join(OUT, texture))
                mat.node_tree.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
                if alpha: mat.node_tree.links.new(tex.outputs["Alpha"], bsdf.inputs["Alpha"])
            slot.material = mat
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_EEVEE" if "BLENDER_EEVEE" in [i.identifier for i in bpy.types.RenderSettings.bl_rna.properties["engine"].enum_items] else "BLENDER_EEVEE_NEXT"
    scene.render.resolution_x, scene.render.resolution_y = 900, 1200
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam")); scene.collection.objects.link(cam); scene.camera = cam
    cam.location = (1.4, -3.4, 1.2); cam.data.lens = 45
    direction = Vector((0, 0, .9)) - cam.location; cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    for loc, energy in (((2, -3, 3), 900), ((-3, -1, 2), 350), ((0, 3, 3), 400)):
        light = bpy.data.objects.new("l", bpy.data.lights.new("l", "AREA")); light.data.energy = energy; light.data.size = 3
        light.location = loc; light.rotation_euler = (Vector((0, 0, 1)) - Vector(loc)).to_track_quat("-Z", "Y").to_euler(); scene.collection.objects.link(light)
    world = bpy.data.worlds.new("w"); scene.world = world; world.use_nodes = True
    world.node_tree.nodes["Background"].inputs[0].default_value = (.08, .09, .1, 1)
    scene.render.filepath = os.path.join(OUT, TRADER + "_preview.png")
    bpy.ops.render.render(write_still=True)
    log("preview", scene.render.filepath)
