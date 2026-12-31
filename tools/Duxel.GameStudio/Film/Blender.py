"""Studio's trusted background entry point. The .blend is opened on a disposable copy."""
import json
import math
import runpy
import sys
from pathlib import Path

import bpy


def png_output(fmt, transparent=False):
    # Blender 5 restricts the available file formats to the selected media type.
    if hasattr(fmt, "media_type"):
        fmt.media_type = "IMAGE"
    fmt.file_format = "PNG"
    fmt.color_mode = "RGBA" if transparent else "RGB"
    fmt.color_depth = "8"


def display_cube(scene, target, info):
    """Sample the chosen view transform in scene-linear space, independent of geometry or frame."""
    from array import array
    from base64 import b64encode
    size = 33
    # Fourth-root spacing gives fine intervals in dark pigments and still covers HDR highlights.
    axis = [16. * (i / (size - 1))**4 for i in range(size)]
    pixels = array('f', (v for b in axis for g in axis for r in axis for v in (r, g, b, 1.)))
    world = info.pop("world", None)
    exposure = scene.view_settings.exposure
    samples = tuple(v * 2**exposure for v in world) if world else (0., 0., 0.)
    pixels.extend((*samples, 1.) * (size * size))
    chart = bpy.data.images.new("Display cube", width=size*size, height=size+1, float_buffer=True)
    chart.pixels.foreach_set(pixels)
    chart.update()
    render = scene.render
    fmt = render.image_settings
    dither, exposure = render.dither_intensity, scene.view_settings.exposure
    render.dither_intensity = 0.
    scene.view_settings.exposure = 0.
    png_output(fmt)
    path = str(target.parent / "view.png")
    chart.save_render(path, scene=scene)
    render.dither_intensity, scene.view_settings.exposure = dither, exposure
    bpy.data.images.remove(chart)
    result = bpy.data.images.load(path, check_existing=False)
    result.colorspace_settings.name = "Non-Color"
    result.pixels.foreach_get(pixels)
    data = bytes(round(v * 255.) for i, v in enumerate(pixels) if i % 4 != 3)
    bpy.data.images.remove(result)
    length = size**3 * 3
    scene["duxelViewRGB33"] = b64encode(data[:length]).decode('ascii')
    if world:
        info["background"] = '#' + data[length:length+3].hex()
        # Residual diffuse light for a non-tracing renderer in a constant environment.
        info["lighting"]["bounce"] = min(4., .035 + sum(world) / 3)
        info["lighting"]["environment"] = world


def environment(scene):
    from mathutils import Vector

    def world(point):
        return [point.x, point.z, -point.y]

    def srgb(linear):
        x = max(0., min(1., linear))
        return round(255 * (12.92 * x if x < .0031308 else 1.055 * x**(1 / 2.4) - .055))

    lamps = []
    for obj in scene.objects:
        if obj.type != 'LIGHT' or obj.hide_render:
            continue
        light = obj.data
        if light.type not in {'AREA', 'POINT', 'SUN'} or len(lamps) >= 16:
            raise ValueError("For direct lighting, supply up to 16 point, area or sun lamps.")
        position = obj.matrix_world.translation
        direction = obj.matrix_world.to_quaternion() @ Vector((0, 0, -1))
        size = light.size if light.type == 'AREA' else light.shadow_soft_size * 2 if light.type == 'POINT' else 0.
        lamps.append(dict(kind=light.type, position=world(position), forward=world(direction),
                          color=list(light.color), energy=light.energy, size=size))
    result = {}
    if lamps:
        lighting = result['lighting'] = dict(lamps=lamps, exposure=scene.view_settings.exposure)
        if scene.render.engine == 'CYCLES':
            mode, width = scene.cycles.pixel_filter_type, scene.cycles.filter_width
            if mode == 'BLACKMAN_HARRIS' and .5 <= width <= 4.:
                lighting.update(pixelFilter='blackmanHarris', filterWidth=width)
            elif mode == 'BOX':
                lighting.update(pixelFilter='box', filterWidth=0.)
            elif mode == 'GAUSSIAN' and .25 <= width * .25 <= 1.:
                lighting.update(pixelFilter='gaussian', filterWidth=width * .25)
    if scene.world and scene.world.use_nodes:
        output = scene.world.node_tree.get_output_node('CYCLES')
        if output and output.inputs['Surface'].is_linked:
            node = output.inputs['Surface'].links[0].from_node
            if node.type == 'BACKGROUND' and not any(inp.is_linked for inp in node.inputs):
                gain = node.inputs['Strength'].default_value
                world_color = [c * gain for c in node.inputs['Color'].default_value[:3]]
                if lamps:
                    result['world'] = world_color
                else:
                    result['background'] = '#' + ''.join('%02x' % srgb(c) for c in world_color)
    return result


def export(scene, target, bake_colors, texture_size):
    # Scene sampling keeps camera, skin and object channels in one clock, starting at t=0.
    scene.frame_set(scene.frame_start)
    info = environment(scene) if bake_colors else {}
    options = {}
    if bake_colors:
        if info.get("lighting"):
            display_cube(scene, target, info)
        script = Path(__file__).with_name("BlenderMaterials.py")
        materials = runpy.run_path(str(script))
        count = materials["bake"](scene, texture_size)
        profiles, tangents = materials["prepare_gltf"](scene)
        if profiles and info.get("lighting"):
            info["lighting"]["subsurface"] = profiles
        if tangents:
            options["export_tangents"] = True
        print(f"Material color bake on {count} meshes", flush=True)
        if count:
            options.update(export_vertex_color='ACTIVE', export_all_vertex_colors=False)
    status = bpy.ops.export_scene.gltf(
        filepath=str(target / "scene.glb"), export_format="GLB",
        export_animation_mode="SCENE", export_anim_scene_split_object=False,
        export_anim_slide_to_zero=True, export_force_sampling=True,
        export_cameras=True, export_lights=False, export_frame_range=True,
        export_animations=True, export_yup=True, export_skins=True, export_extras=True,
        export_all_influences=False, export_influence_nb=4, export_morph=True, export_morph_normal=True, export_morph_animation=True, **options)
    if "FINISHED" not in status:
        raise RuntimeError("Blender did not export the scene.")
    return info


def display_nodes(scene):
    nodes = {}
    for obj in scene.objects:
        if "duxelPanel" not in obj:
            continue
        name = obj["duxelPanel"]
        if (not isinstance(name, str) or not 1 <= len(name) <= 64 or name in nodes
                or not name.isascii() or any(not c.isalnum() and c not in "-_" for c in name)):
            raise ValueError("Use distinct display names with ASCII letters, digits, '-' or '_'.")
        if len(nodes) == 8:
            raise ValueError("A plate supports up to eight displays.")
        nodes[name] = obj
    return nodes


def display_pose(scene, nodes):
    from mathutils import Vector
    from bpy_extras.object_utils import world_to_camera_view

    if not scene.camera or scene.camera.data.type not in ("PERSP", "ORTHO"):
        raise ValueError("A display needs a perspective or orthographic camera.")
    settings = scene.render
    width, height = [v * settings.resolution_percentage // 100 for v in
                     (settings.resolution_x, settings.resolution_y)]
    graph = bpy.context.evaluated_depsgraph_get()
    camera = scene.camera.evaluated_get(graph)
    result = {}
    for name, node in nodes.items():
        obj = node.evaluated_get(graph)
        if not obj.get("duxelVisible", True):
            continue
        values = obj.get("duxelCorners", ())
        if len(values) != 12 or any(not math.isfinite(v) for v in values):
            raise ValueError(f"{name}: provide four local XYZ corners, starting at the top left.")
        local = [Vector(values[i:i+3]) for i in range(0, 12, 3)]
        normal = (local[1]-local[0]).cross(local[3]-local[0])
        if normal.length == 0 or abs(normal.normalized().dot(local[2]-local[0])) > 1e-5 * max(
                1e-5, (local[2]-local[0]).length):
            raise ValueError(f"{name}: display corners must lie in one plane.")
        points = []
        for corner in local:
            p = world_to_camera_view(scene, camera, obj.matrix_world @ corner)
            if not camera.data.clip_start < p.z < camera.data.clip_end:
                raise ValueError(f"{name}: outside the camera depth range. Use duxelVisible for hidden frames.")
            points.append((round(p.x * width, 4), round((1.-p.y) * height, 4)))
        for i, (x, y) in enumerate(points):
            a, b = points[(i+1) % 4]
            c, d = points[(i+2) % 4]
            if not ((a-x)*(d-b) - (c-a)*(b-y) >= .01 and x*x + y*y <= 1e10):
                raise ValueError(f"{name}: expected clockwise convex display at frame {scene.frame_current}.")
        result[name] = [v for p in points for v in p]
    return result


def render(scene, target, frames, request, update):
    if request["camera"] is not None:
        obj = scene.objects.get(request["camera"])
        if obj is None or obj.type != "CAMERA":
            raise ValueError("Choose a camera in the active scene.")
        scene.camera = obj
        # Keep the explicit camera even across timeline camera markers.
        for marker in scene.timeline_markers:
            marker.camera = None
    if scene.camera is None:
        raise ValueError("No camera in the active scene.")
    settings = scene.render
    if settings.use_border or settings.use_multiview:
        raise ValueError("Use a full-frame, single-view camera for a PNG sequence.")
    png_output(settings.image_settings, settings.film_transparent)
    settings.use_file_extension = True
    settings.use_overwrite = False
    settings.use_persistent_data = True
    # The Studio import only collects the composite image, not compositor file-output slots.
    tree = getattr(scene, "compositing_node_group", None) or getattr(scene, "node_tree", None)
    if tree is not None:
        for node in tree.nodes:
            if node.type == "OUTPUT_FILE":
                node.mute = True
    def pose(number):
        scene.frame_set(number)
        if update is not None:
            # Unlike frame handlers, failures in a builder must abort this import.
            update(scene, number)
            bpy.context.view_layer.update()
    # Check geometry, animated visibility and descriptor capacity before the first expensive image.
    # Builders opting into display tracking must evaluate the same number independently of seek order.
    nodes = display_nodes(scene) if request["mode"] == "plate" else {}
    samples = []
    if nodes:
        tracks = {}
        for i, number in enumerate(frames):
            pose(number)
            sample = display_pose(scene, nodes)
            samples.append(sample)
            for name, corners in sample.items():
                tracks.setdefault(name, []).append(dict(frame=i, corners=corners))
        if tracks:
            encoded = json.dumps(tracks, allow_nan=False, sort_keys=True, separators=(",", ":"))
            size = len(encoded) + sum(map(len, tracks.values())) * 17 + len(frames) * 67 + 320
            if size > request["descriptorBytes"]:
                raise ValueError("Display tracks exceed the plate descriptor limit. Use a shorter range.")
            (target.parent / "anchors.json").write_text(encoded, encoding="utf-8")
    total = 0
    for index, number in enumerate(frames, 1):
        pose(number)
        if nodes and samples[index-1] != display_pose(scene, nodes):
            raise ValueError(f"Display moved on replay at frame {number}. Check the builder's seek handling.")
        output = target / f"{index:06d}.png"
        settings.filepath = str(output)
        if "FINISHED" not in bpy.ops.render.render(write_still=True):
            raise RuntimeError(f"Failed to render Blender frame {number}.")
        total += output.stat().st_size
        if total > request["maxBytes"]:
            raise ValueError("The sequence exceeds its byte limit. Use a shorter range.")
        print(f"DUXEL_PLATE {index} {len(frames)}", flush=True)


def main():
    root = Path(__file__).resolve().parent
    request = json.loads((root / "import.json").read_text(encoding="utf-8"))
    update = None
    if request.get("builder"):
        # A separate, explicitly trusted Python asset builds a scene. Automatic .blend scripts stay disabled.
        source = root / request["builder"]
        sys.path.insert(0, str(source.parent))
        update = runpy.run_path(str(source), run_name="__main__").get("duxel_frame")
        if update is not None and (not callable(update) or request["mode"] == "glb"):
            raise ValueError("Use duxel_frame(scene, frame) for a plate. Keyframe the model for GLB export.")
    scene = bpy.context.scene
    start = request["first"] if request["first"] is not None else scene.frame_start
    end = request["last"] if request["last"] is not None else scene.frame_end
    if start < scene.frame_start or end > scene.frame_end or end < start:
        raise ValueError(f"Use a range inside {scene.frame_start}..{scene.frame_end}.")
    # Keep the original local animation clock for previewing a range of a longer shot.
    if request["mode"] != "plate":
        scene.frame_start, scene.frame_end = start, end
    settings = scene.render
    dims = [v * settings.resolution_percentage // 100 for v in (settings.resolution_x, settings.resolution_y)]
    step = request["step"]
    frames = range(start, end + 1, step)
    rate = settings.fps / settings.fps_base / step
    target = root / "result"
    target.mkdir()
    info = {}
    if request["mode"] in ("sequence", "plate"):
        if len(frames) > request["maxFiles"]:
            raise ValueError("Too many PNGs for this project. Use a shorter range or a larger step.")
        if min(dims) < 1 or dims[0] * dims[1] > 16777216:
            raise ValueError("Use a positive canvas of at most 16 megapixels.")
        if not 1 <= rate <= 240 or not math.isclose(rate, round(rate), abs_tol=1e-5):
            raise ValueError("Choose a step and frame rate that give an integer film rate from 1 to 240.")
        if request["mode"] == "plate" and 320 + len(frames) * 67 > request["descriptorBytes"]:
            raise ValueError("Not enough space in the project for the frame hashes.")
        render(scene, target, frames, request, update)
    else:
        info = export(scene, target, request["bakeColors"], request["textureSize"])
    report = dict(first=start, last=frames[-1], step=step, frames=len(frames), frameRate=rate,
                  width=dims[0], height=dims[1], version=bpy.app.version_string,
                  camera=scene.camera.name if scene.camera else None, **info)
    (root / "source.json").write_text(json.dumps(report), encoding="utf-8")


if __name__ == '__main__':
    main()
