"""Headless Blender 5.2 generator for ThreeNet Motocross showcase assets.

Run with:
    blender --background --python tools/blender/motocross-assets.py -- \
        <out_assets_dir> <dirt_src> <grass_src> <chevron_src> <skid_src>

Generates:
  - Assets/start-arch.glb   (truss start/finish gantry with concrete footings & light pods)
  - Assets/pit-tent.glb     (trackside paddock canopy tent with translucent fabric roof)
  - Assets/feather-flag.glb (curved motocross racing feather flag)
  - Assets/Textures/dirt-photo.png, dirt-height.png
  - Assets/Textures/grass-photo.png, grass-height.png
  - Assets/Textures/decal-chevron.png, decal-skid.png
"""

import math
import os
import sys
import bpy
import bmesh
from mathutils import Matrix, Vector


def parse_args():
    argv = sys.argv
    if "--" not in argv:
        raise SystemExit("Pass arguments after '--': <out_assets_dir> <dirt> <grass> <chevron> <skid>")
    args = argv[argv.index("--") + 1 :]
    if len(args) < 5:
        raise SystemExit("Expected 5 arguments: <out_assets_dir> <dirt> <grass> <chevron> <skid>")
    return args[0], args[1], args[2], args[3], args[4]


def clear_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def make_material(name, base_color, metallic=0.0, roughness=0.5, emissive=None, emissive_strength=0.0):
    mat = bpy.data.materials.new(name=name)
    mat.use_nodes = True
    bsdf = next(n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED")
    bsdf.inputs["Base Color"].default_value = (*base_color, 1.0)
    bsdf.inputs["Metallic"].default_value = metallic
    bsdf.inputs["Roughness"].default_value = roughness
    if emissive is not None and emissive_strength > 0.0:
        if "Emission Color" in bsdf.inputs:
            bsdf.inputs["Emission Color"].default_value = (*emissive, 1.0)
            bsdf.inputs["Emission Strength"].default_value = emissive_strength
    return mat


def add_box(name, size, location, rotation=(0.0, 0.0, 0.0), material=None):
    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    bmesh.ops.scale(bm, vec=Vector(size), verts=bm.verts)
    # Clean planar/box UVs.
    uv_layer = bm.loops.layers.uv.new("UVMap")
    for face in bm.faces:
        n = face.normal
        ax = max(range(3), key=lambda i: abs(n[i]))
        for loop in face.loops:
            co = loop.vert.co
            if ax == 0:
                u, v = co.y, co.z
            elif ax == 1:
                u, v = co.x, co.z
            else:
                u, v = co.x, co.y
            loop[uv_layer].uv = (u * 0.5 + 0.5, v * 0.5 + 0.5)
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new(name, mesh)
    obj.location = location
    obj.rotation_euler = rotation
    if material is not None:
        obj.data.materials.append(material)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def add_cylinder(name, radius, depth, location, rotation=(0.0, 0.0, 0.0), segments=12, material=None):
    mesh = bpy.data.meshes.new(name)
    bm = bmesh.new()
    bmesh.ops.create_cone(
        bm,
        cap_ends=True,
        cap_tris=False,
        segments=segments,
        radius1=radius,
        radius2=radius,
        depth=depth,
    )
    uv_layer = bm.loops.layers.uv.new("UVMap")
    for face in bm.faces:
        for loop in face.loops:
            co = loop.vert.co
            u = (math.atan2(co.y, co.x) / (2.0 * math.pi)) + 0.5
            v = (co.z / max(depth, 1e-4)) + 0.5
            loop[uv_layer].uv = (u, v)
    bm.to_mesh(mesh)
    bm.free()

    obj = bpy.data.objects.new(name, mesh)
    obj.location = location
    obj.rotation_euler = rotation
    if material is not None:
        obj.data.materials.append(material)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def export_glb(filepath):
    os.makedirs(os.path.dirname(filepath), exist_ok=True)
    bpy.ops.export_scene.gltf(
        filepath=filepath,
        export_format="GLB",
        export_yup=True,
        export_normals=True,
        export_tangents=True,
        export_texcoords=True,
        export_materials="EXPORT",
    )
    print(f"Exported {filepath}")


def build_start_arch(out_path):
    """Steel-truss motocross start/finish gantry arch (span 15m, height 6.6m)."""
    clear_scene()
    steel = make_material("arch_steel", (0.55, 0.58, 0.62), metallic=0.88, roughness=0.28)
    concrete = make_material("arch_concrete", (0.45, 0.44, 0.42), metallic=0.0, roughness=0.88)
    banner_orange = make_material("arch_banner", (0.94, 0.34, 0.05), metallic=0.05, roughness=0.45)
    banner_dark = make_material("arch_frame", (0.06, 0.07, 0.09), metallic=0.4, roughness=0.35)
    led_red = make_material("arch_led_red", (1.0, 0.12, 0.04), metallic=0.0, roughness=0.2, emissive=(1.0, 0.15, 0.05), emissive_strength=5.0)
    led_white = make_material("arch_led_white", (1.0, 0.96, 0.88), metallic=0.0, roughness=0.15, emissive=(1.0, 0.95, 0.85), emissive_strength=6.0)

    half_span = 7.6
    tower_h = 6.2
    truss_w = 0.72
    tube_r = 0.065

    # Two side truss towers + heavy concrete footing blocks.
    for side in (-1.0, 1.0):
        cx = side * half_span
        add_box(f"footing_{side}", (1.3, 1.3, 0.65), (cx, 0.0, 0.325), material=concrete)
        for ox in (-truss_w * 0.5, truss_w * 0.5):
            for oy in (-truss_w * 0.5, truss_w * 0.5):
                add_cylinder(
                    f"upright_{side}_{ox}_{oy}",
                    tube_r,
                    tower_h,
                    (cx + ox, oy, 0.6 + tower_h * 0.5),
                    material=steel,
                )
        # Horizontal & diagonal braces along tower.
        for level in range(6):
            z = 1.2 + level * 1.0
            add_cylinder(f"brace_x1_{side}_{level}", 0.038, truss_w, (cx, -truss_w * 0.5, z), (0.0, math.pi * 0.5, 0.0), material=steel)
            add_cylinder(f"brace_x2_{side}_{level}", 0.038, truss_w, (cx, truss_w * 0.5, z), (0.0, math.pi * 0.5, 0.0), material=steel)
            add_cylinder(f"brace_y1_{side}_{level}", 0.038, truss_w, (cx - truss_w * 0.5, 0.0, z), (math.pi * 0.5, 0.0, 0.0), material=steel)
            add_cylinder(f"brace_y2_{side}_{level}", 0.038, truss_w, (cx + truss_w * 0.5, 0.0, z), (math.pi * 0.5, 0.0, 0.0), material=steel)

    # Overhead truss bridge beams.
    bridge_len = half_span * 2.0 + truss_w
    for oy in (-0.42, 0.42):
        for oz in (5.65, 6.75):
            add_cylinder(
                f"beam_{oy}_{oz}",
                0.075,
                bridge_len,
                (0.0, oy, oz),
                (0.0, math.pi * 0.5, 0.0),
                material=steel,
            )

    # Overhead vertical struts.
    for i in range(-7, 8):
        x = i * 1.05
        for oy in (-0.42, 0.42):
            add_cylinder(f"strut_{i}_{oy}", 0.04, 1.1, (x, oy, 6.2), material=steel)

    # Sponsor / race gantry signboard (dark frame + vibrant orange accent stripes).
    add_box("sign_backing", (13.6, 0.16, 1.35), (0.0, 0.48, 6.2), material=banner_dark)
    add_box("sign_accent_top", (13.6, 0.20, 0.18), (0.0, 0.49, 6.82), material=banner_orange)
    add_box("sign_accent_bot", (13.6, 0.20, 0.18), (0.0, 0.49, 5.58), material=banner_orange)
    add_box("sign_backing_back", (13.6, 0.16, 1.35), (0.0, -0.48, 6.2), material=banner_dark)

    # Glowing start-light pods hanging below the gantry.
    for i in range(-2, 3):
        x = i * 1.4
        add_box(f"pod_housing_{i}", (0.52, 0.34, 0.34), (x, 0.0, 5.32), material=banner_dark)
        add_box(f"pod_lens_f_{i}", (0.38, 0.06, 0.20), (x, 0.18, 5.32), material=led_red)
        add_box(f"pod_lens_b_{i}", (0.38, 0.06, 0.20), (x, -0.18, 5.32), material=led_red)

    # Floodlight bar on top.
    for i in (-4.5, 0.0, 4.5):
        add_box(f"flood_housing_{i}", (1.1, 0.35, 0.28), (i, 0.0, 7.02), material=banner_dark)
        add_box(f"flood_glow_{i}", (0.95, 0.08, 0.18), (i, 0.18, 7.02), material=led_white)

    export_glb(out_path)


def build_pit_tent(out_path):
    """Trackside paddock canopy tent (4m x 4m) with dedicated translucent fabric canopy."""
    clear_scene()
    frame_mat = make_material("tent_frame", (0.68, 0.70, 0.74), metallic=0.85, roughness=0.30)
    canopy_mat = make_material("tent_canopy_translucent", (0.94, 0.36, 0.08), metallic=0.0, roughness=0.68)
    valance_mat = make_material("tent_valance", (0.96, 0.96, 0.97), metallic=0.0, roughness=0.65)

    hw = 2.0
    leg_h = 2.45
    peak_h = 3.55

    # Four corner aluminum legs + foot plates.
    for sx in (-1.0, 1.0):
        for sy in (-1.0, 1.0):
            add_cylinder(f"leg_{sx}_{sy}", 0.045, leg_h, (sx * hw, sy * hw, leg_h * 0.5), material=frame_mat)
            add_box(f"foot_{sx}_{sy}", (0.22, 0.22, 0.04), (sx * hw, sy * hw, 0.02), material=frame_mat)

    # Perimeter eave valance panels.
    add_box("valance_n", (hw * 2.04, 0.05, 0.36), (0.0, hw, leg_h - 0.10), material=valance_mat)
    add_box("valance_s", (hw * 2.04, 0.05, 0.36), (0.0, -hw, leg_h - 0.10), material=valance_mat)
    add_box("valance_e", (0.05, hw * 2.04, 0.36), (hw, 0.0, leg_h - 0.10), material=valance_mat)
    add_box("valance_w", (0.05, hw * 2.04, 0.36), (-hw, 0.0, leg_h - 0.10), material=valance_mat)

    # Peaked pyramid canopy roof with slight natural sag for translucent backlighting.
    mesh = bpy.data.meshes.new("tent_roof")
    bm = bmesh.new()
    v_peak = bm.verts.new((0.0, 0.0, peak_h))
    corners = [
        bm.verts.new((-hw * 1.02, -hw * 1.02, leg_h + 0.06)),
        bm.verts.new((hw * 1.02, -hw * 1.02, leg_h + 0.06)),
        bm.verts.new((hw * 1.02, hw * 1.02, leg_h + 0.06)),
        bm.verts.new((-hw * 1.02, hw * 1.02, leg_h + 0.06)),
    ]
    for i in range(4):
        bm.faces.new((corners[i], corners[(i + 1) % 4], v_peak))
    # Subdivide once so the roof has smooth normals and gentle fabric droop.
    bmesh.ops.subdivide_edges(bm, edges=list(bm.edges), cuts=2, use_grid_fill=True)
    for v in bm.verts:
        r = math.hypot(v.co.x, v.co.y) / (hw * 1.414)
        if 0.05 < r < 0.95:
            v.co.z -= 0.08 * math.sin(r * math.pi)
    uv_layer = bm.loops.layers.uv.new("UVMap")
    for face in bm.faces:
        for loop in face.loops:
            loop[uv_layer].uv = (loop.vert.co.x / (hw * 2.0) + 0.5, loop.vert.co.y / (hw * 2.0) + 0.5)
    bm.to_mesh(mesh)
    bm.free()

    roof_obj = bpy.data.objects.new("tent_roof", mesh)
    roof_obj.data.materials.append(canopy_mat)
    bpy.context.scene.collection.objects.link(roof_obj)

    export_glb(out_path)


def build_feather_flag(out_path):
    """Curved motocross feather banner flag (3.8m tall) with translucent fabric."""
    clear_scene()
    pole_mat = make_material("flag_pole", (0.12, 0.13, 0.15), metallic=0.65, roughness=0.35)
    cloth_mat = make_material("flag_cloth_translucent", (0.12, 0.72, 0.92), metallic=0.0, roughness=0.65)

    # Vertical fiberglass pole + steel base plate.
    add_box("base", (0.45, 0.45, 0.05), (0.0, 0.0, 0.025), material=pole_mat)
    add_cylinder("pole", 0.028, 3.6, (0.0, 0.0, 1.8), segments=10, material=pole_mat)

    # Curved feather sail mesh with slight wave ripple.
    mesh = bpy.data.meshes.new("feather_sail")
    bm = bmesh.new()
    rows = 14
    cols = 4
    grid = []
    for r in range(rows + 1):
        t = r / rows
        z = 0.75 + t * 2.95
        # Width tapers smoothly near the curved top tip.
        width = 0.85 * math.sin(min(1.0, (1.0 - t) * 1.35 + 0.15) * math.pi * 0.5)
        if t > 0.78:
            width *= max(0.05, (1.0 - t) / 0.22)
        row_verts = []
        for c in range(cols + 1):
            u = c / cols
            x = 0.03 + u * width
            y = 0.05 * math.sin(t * math.pi * 2.5 + u * 2.0) * u
            row_verts.append(bm.verts.new((x, y, z)))
        grid.append(row_verts)

    for r in range(rows):
        for c in range(cols):
            bm.faces.new((grid[r][c], grid[r][c + 1], grid[r + 1][c + 1], grid[r + 1][c]))

    uv_layer = bm.loops.layers.uv.new("UVMap")
    for face in bm.faces:
        for loop in face.loops:
            co = loop.vert.co
            loop[uv_layer].uv = (co.x / 0.9, (co.z - 0.75) / 3.0)
    bm.to_mesh(mesh)
    bm.free()

    sail_obj = bpy.data.objects.new("feather_sail", mesh)
    sail_obj.data.materials.append(cloth_mat)
    bpy.context.scene.collection.objects.link(sail_obj)

    export_glb(out_path)


def save_resized_and_height(src_path, dst_albedo, dst_height=None, size=512):
    src_path = os.path.abspath(src_path)
    dst_albedo = os.path.abspath(dst_albedo)
    os.makedirs(os.path.dirname(dst_albedo), exist_ok=True)
    img = bpy.data.images.load(src_path, check_existing=False)
    img.scale(size, size)
    img.filepath_raw = dst_albedo
    img.file_format = "PNG"
    img.save(filepath=dst_albedo)
    if not os.path.isfile(dst_albedo):
        raise RuntimeError(f"Failed to save texture: {dst_albedo}")
    print(f"Saved resized texture {dst_albedo} ({size}x{size}, {os.path.getsize(dst_albedo)} bytes)")

    if dst_height is not None:
        dst_height = os.path.abspath(dst_height)
        # Derive a crisp normalized grayscale height map from photo luminance.
        pixels = list(img.pixels[:])
        count = size * size
        lumas = [0.0] * count
        lo = 1.0
        hi = 0.0
        for i in range(count):
            p = i * 4
            y = 0.2126 * pixels[p] + 0.7152 * pixels[p + 1] + 0.0722 * pixels[p + 2]
            lumas[i] = y
            if y < lo:
                lo = y
            if y > hi:
                hi = y
        span = max(hi - lo, 1e-4)
        h_pixels = [0.0] * (count * 4)
        for i in range(count):
            v = max(0.0, min(1.0, (lumas[i] - lo) / span))
            p = i * 4
            h_pixels[p] = v
            h_pixels[p + 1] = v
            h_pixels[p + 2] = v
            h_pixels[p + 3] = 1.0
        h_img = bpy.data.images.new("height_tmp", width=size, height=size, alpha=True)
        h_img.colorspace_settings.name = "Non-Color"
        h_img.pixels = h_pixels
        h_img.filepath_raw = dst_height
        h_img.file_format = "PNG"
        h_img.save(filepath=dst_height)
        bpy.data.images.remove(h_img)
        if not os.path.isfile(dst_height):
            raise RuntimeError(f"Failed to save height map: {dst_height}")
        print(f"Saved height map {dst_height} ({size}x{size}, {os.path.getsize(dst_height)} bytes)")

    bpy.data.images.remove(img)


def main():
    out_dir, dirt_src, grass_src, chevron_src, skid_src = parse_args()
    out_dir = os.path.abspath(out_dir)
    tex_dir = os.path.join(out_dir, "Textures")

    build_start_arch(os.path.join(out_dir, "start-arch.glb"))
    build_pit_tent(os.path.join(out_dir, "pit-tent.glb"))
    build_feather_flag(os.path.join(out_dir, "feather-flag.glb"))

    clear_scene()
    save_resized_and_height(dirt_src, os.path.join(tex_dir, "dirt-photo.png"), os.path.join(tex_dir, "dirt-height.png"), 512)
    save_resized_and_height(grass_src, os.path.join(tex_dir, "grass-photo.png"), os.path.join(tex_dir, "grass-height.png"), 512)
    save_resized_and_height(chevron_src, os.path.join(tex_dir, "decal-chevron.png"), None, 512)
    save_resized_and_height(skid_src, os.path.join(tex_dir, "decal-skid.png"), None, 512)
    print("All Motocross assets generated successfully.")


if __name__ == "__main__":
    main()
