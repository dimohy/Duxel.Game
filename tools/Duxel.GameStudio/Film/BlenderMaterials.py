"""Bake base pigments, roughness and tangent-space relief on a disposable Blender scene for direct glTF rendering.

The generated colors live on surfaces, independent of the target camera.
No rendered background, screen-space projection or movie frames are used.
"""
import bmesh
import bpy

ATTRIBUTE = "DuxelBase"


def pigment(mat):
    if not mat.use_nodes:
        return None, mat.diffuse_color[:], mat.roughness, mat.metallic, False
    tree = mat.node_tree
    output = tree.get_output_node("CYCLES")
    if output is None or not output.inputs["Surface"].is_linked:
        raise ValueError(f"Missing material surface on {mat.name}")
    shader = output.inputs["Surface"].links[0].from_node
    if shader.type == "EMISSION":
        base = shader.inputs["Color"]
        glow = shader.inputs["Strength"].default_value
        return base, tuple(min(1., x * glow) for x in base.default_value[:3]) + (1.,), 1., 0., True
    if shader.type != "BSDF_PRINCIPLED" or shader.inputs["Alpha"].is_linked or shader.inputs["Alpha"].default_value != 1:
        raise ValueError(f"Vertex colors need opaque Principled BSDF or Emission. Check '{mat.name}', or use a plate.")
    base = shader.inputs["Base Color"]
    return (base, tuple(base.default_value[:3])+(1.,), shader.inputs["Roughness"].default_value,
            shader.inputs["Metallic"].default_value, False)


UV_MAP = 'DuxelAtlas'


def select(items):
    bpy.ops.object.select_all(action='DESELECT')
    for obj in items:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = items[0]
    if len(bpy.context.selected_objects) != len(items):
        raise ValueError("Include the objects to bake in the active view layer.")


def bake_pass(kind, size=0):
    target = 'IMAGE_TEXTURES' if size else 'VERTEX_COLORS'
    options = dict(uv_layer=UV_MAP, normal_space='TANGENT', margin_type='EXTEND', margin=4) if size else {}
    status = bpy.ops.object.bake(type=kind, target=target, use_clear=True, use_selected_to_active=False,
                                 save_mode='INTERNAL', **options)
    if 'FINISHED' not in status:
        raise RuntimeError(f"Cycles failed to bake {kind} to {target}.")


def diffuse(materials, links, size=0):
    # Sample the node graph without camera-dependent highlights, shadows or lighting.
    outputs = {}
    for mat in materials:
        base, value, _, _, _ = links[mat]
        mat.use_nodes = True
        tree = mat.node_tree
        surface = tree.get_output_node('CYCLES').inputs['Surface']
        outputs[mat] = surface.links[0].from_socket
        emit = tree.nodes.new('ShaderNodeEmission')
        if base and base.is_linked:
            tree.links.new(base.links[0].from_socket, emit.inputs['Color'])
        else:
            emit.inputs['Color'].default_value = value
        tree.links.new(emit.outputs[0], surface)
    bake_pass('EMIT', size)
    for mat, original in outputs.items():
        tree = mat.node_tree
        surface = tree.get_output_node('CYCLES').inputs['Surface']
        emit = surface.links[0].from_node
        tree.links.new(original, surface)
        tree.nodes.remove(emit)


def textured_roughness(info):
    base, _, _, _, unlit = info
    return base is not None and not unlit and base.node.inputs['Roughness'].is_linked


def atlas(objects, materials, links, size):
    # Reserve a unique UV region per island in rest space. Keep the old UVs and graph
    # alive until all passes finish. A shared material can also be used on a different mesh.
    select(objects)
    states = []
    for obj in objects:
        layers = obj.data.uv_layers
        if UV_MAP in layers or len(layers) >= 8:
            raise ValueError(f"Reserve a UV slot named {UV_MAP} on {obj.name}.")
        layers.new(name=UV_MAP, do_init=False)
        layers.active_index = len(layers)-1
        for mod in obj.modifiers:
            if mod.type == 'ARMATURE':
                states.append((mod, mod.show_render, mod.show_viewport))
                mod.show_render = mod.show_viewport = False
    bpy.ops.object.mode_set(mode='EDIT')
    try:
        bpy.ops.mesh.select_all(action='SELECT')
        bpy.ops.mesh.reveal()
        bpy.ops.mesh.select_all(action='SELECT')
        # Adjacent faces can use different pigments even when their normals agree.
        # Cut only the bake UVs at these boundaries so each side gets its own padding.
        for obj in objects:
            mesh = obj.data
            if len(mesh.materials) < 2:
                continue
            edit = bmesh.from_edit_mesh(mesh)
            for edge in edit.edges:
                if not edge.seam and len({face.material_index for face in edge.link_faces}) > 1:
                    edge.seam = True
            bmesh.update_edit_mesh(mesh, loop_triangles=False, destructive=False)
        status = bpy.ops.uv.smart_project(angle_limit=1.105, correct_aspect=False,
                                          margin_method='FRACTION', island_margin=5.0/size)
        if 'FINISHED' not in status:
            raise ValueError("Cannot unwrap selected meshes.")
    finally:
        bpy.ops.object.mode_set(mode='OBJECT')

    def target(label, non_color):
        image = bpy.data.images.new(label, width=size, height=size, alpha=False)
        image.colorspace_settings.name = 'Non-Color' if non_color else 'sRGB'
        for mat in materials:
            mat.use_nodes = True
            nodes = mat.node_tree.nodes
            tex = nodes.new('ShaderNodeTexImage')
            tex.image = image
            nodes.active = tex
        return image

    roughness = None
    if any(textured_roughness(links[mat]) for mat in materials):
        roughness = target("Duxel Roughness", True)
        bake_pass("ROUGHNESS", size)
        roughness.pack()
    normal = target("Duxel Relief", True)
    bake_pass("NORMAL", size)
    normal.pack()
    color = target("Duxel Albedo", False)
    diffuse(materials, links, size)
    color.pack()
    for mod, render, view in states:
        mod.show_render, mod.show_viewport = render, view
    for obj in objects:
        mesh = obj.data
        layers = mesh.uv_layers
        for layer in list(layers):
            if layer.name != UV_MAP:
                layers.remove(layer)
        layers[UV_MAP].active_render = True
        # Neither the original UVs nor paint attributes should modulate the baked image again.
        while len(mesh.color_attributes):
            mesh.color_attributes.remove(mesh.color_attributes[0])
    return color, normal, roughness


def replacement(mat, info, images):
    base, _, roughness, metallic, unlit = info
    dst = bpy.data.materials.new(mat.name + (" / surface" if images else " / vertices"))
    dst.use_nodes = True
    tree = dst.node_tree
    shader = tree.nodes.get("Principled BSDF")
    shader.inputs['Base Color'].default_value = (1., 1., 1., 1.)
    shader.inputs['Roughness'].default_value = roughness
    shader.inputs['Metallic'].default_value = metallic
    if base is not None and not unlit:
        # Export standard glTF specular and sheen factors rather than resetting them on conversion.
        for key in ('IOR', 'Specular IOR Level', 'Specular Tint', 'Sheen Weight', 'Sheen Roughness',
                    'Sheen Tint', 'Subsurface Weight', 'Subsurface Radius', 'Subsurface Scale',
                    'Anisotropic', 'Anisotropic IOR Level', 'Anisotropic Rotation',
                    'Emission Color', 'Emission Strength'):
            if key in base.node.inputs and not base.node.inputs[key].is_linked:
                shader.inputs[key].default_value = base.node.inputs[key].default_value
    elif unlit:
        raise ValueError(f"Use a constant emission color for {mat.name} or render a plate.")
    if images:
        color, normal, grain = images
        if grain is not None and textured_roughness(info):
            link_roughness(tree, shader, grain)
        tex = tree.nodes.new('ShaderNodeTexImage')
        tex.image = color
        tree.links.new(tex.outputs['Color'], shader.inputs['Base Color'])
        relief = tree.nodes.new('ShaderNodeTexImage')
        relief.image = normal
        detail = tree.nodes.new('ShaderNodeNormalMap')
        tree.links.new(relief.outputs['Color'], detail.inputs['Color'])
        tree.links.new(detail.outputs['Normal'], shader.inputs['Normal'])
    return dst


def link_roughness(tree, shader, image):
    # The glTF exporter packs the green channel with metallic. Keep this map in linear space.
    tex = tree.nodes.new('ShaderNodeTexImage')
    tex.image = image
    channels = tree.nodes.new('ShaderNodeSeparateColor')
    tree.links.new(tex.outputs['Color'], channels.inputs[0])
    tree.links.new(channels.outputs[1], shader.inputs['Roughness'])


def local_pigment(obj, links):
    # Only fold graphs proven to depend on generated coordinates and constants.
    # UV/attribute/geometry or world-dependent shaders keep their own bake context.
    if obj.data.shape_keys or any(m.show_render for m in obj.modifiers):
        return False
    for mat in obj.data.materials:
        base = links[mat][0]
        if not base or not base.is_linked:
            continue
        found = False
        for node in mat.node_tree.nodes:
            if node.type == 'TEX_COORD':
                found = True
                if any(slot.is_linked and slot.name != 'Generated' for slot in node.outputs):
                    return False
            elif node.type == 'TEX_NOISE':
                if not node.inputs['Vector'].is_linked:
                    return False
            elif node.type not in ('BSDF_PRINCIPLED', 'OUTPUT_MATERIAL', 'VECT_MATH', 'VALTORGB',
                                   'BUMP', 'MATH', 'RGB', 'VALUE', 'TEX_IMAGE'):
                return False
            elif node.type == 'TEX_IMAGE' and any(slot.is_linked for slot in node.outputs):
                return False
        if not found:
            return False
    return True


def batch_pigment(items):
    """One Cycles bake for many small meshes. Store original Generated coordinates as a point attribute."""
    import numpy as np
    data = bpy.data.meshes.new('Pigment samples')
    mat_index = {}
    pts, faces, starts, material_ids = [], [], [], []
    offset, loops = 0, 0
    for obj in items:
        mesh = obj.data
        local = []
        for mat in mesh.materials:
            if mat not in mat_index:
                mat_index[mat] = len(data.materials)
                copy = mat.copy()
                data.materials.append(copy)
                if copy.use_nodes:
                    tree = copy.node_tree
                    for node in list(tree.nodes):
                        if node.type != 'TEX_COORD':
                            continue
                        attr = tree.nodes.new('ShaderNodeAttribute')
                        attr.attribute_name = 'BakedCoordinates'
                        for link in list(node.outputs['Generated'].links):
                            tree.links.new(attr.outputs['Vector'], link.to_socket)
            local.append(mat_index[mat])
        points = np.empty((len(mesh.vertices), 3), np.float32)
        mesh.vertices.foreach_get('co', points.reshape(-1))
        size = np.array(mesh.texspace_size[:], dtype=np.float32)
        if not np.all(size > 0):
            raise ValueError(f"Degenerate texture space on {obj.name}.")
        points = (points - np.array(mesh.texspace_location[:], dtype=np.float32)) * (.5 / size) + .5
        pts.append(points)
        vi = np.empty(len(mesh.loops), np.int32)
        mesh.loops.foreach_get('vertex_index', vi)
        faces.append(vi + offset)
        starts.extend(loops + polygon.loop_start for polygon in mesh.polygons)
        material_ids.extend(local[polygon.material_index] for polygon in mesh.polygons)
        offset += len(points)
        loops += len(vi)
    coords = np.concatenate(pts).reshape(-1)
    data.vertices.add(offset)
    data.vertices.foreach_set('co', coords)
    data.loops.add(loops)
    data.loops.foreach_set('vertex_index', np.concatenate(faces))
    data.polygons.add(len(starts))
    data.polygons.foreach_set('loop_start', np.asarray(starts, np.int32))
    data.polygons.foreach_set('material_index', np.asarray(material_ids, np.int32))
    data.update(calc_edges=True)
    samples = data.attributes.new('BakedCoordinates', 'FLOAT_VECTOR', 'POINT')
    samples.data.foreach_set('vector', coords)
    colors = data.color_attributes
    colors.active_color = colors.new(name=ATTRIBUTE, type='FLOAT_COLOR', domain='CORNER')
    colors.render_color_index = colors.active_color_index
    obj = bpy.data.objects.new("Sample batch", data)
    bpy.context.scene.collection.objects.link(obj)
    select([obj])
    inputs = {m: pigment(m) for m in data.materials}
    diffuse(data.materials, inputs)
    values = np.empty((loops, 4), np.float32)
    colors[ATTRIBUTE].data.foreach_get('color', values.reshape(-1))
    k = 0
    for item in items:
        last = k + len(item.data.loops)
        item.data.color_attributes[ATTRIBUTE].data.foreach_set('color', values[k:last].reshape(-1))
        k = last
    bpy.data.objects.remove(obj, do_unlink=True)
    bpy.data.meshes.remove(data)


def prepare_gltf(scene):
    # Blender 4.5 exports a constant sheen tint as KHR_materials_sheen.sheenColorFactor,
    # using the weight as an on/off switch. In glTF the strength is encoded in that color.
    seen = set()
    profiles = []
    tangents = False
    for obj in scene.objects:
        if obj.type != 'MESH':
            continue
        # Cycles backdrops that have no light transport must not tint the scene or cast shadows.
        if obj.visible_camera and not any((obj.visible_diffuse, obj.visible_glossy, obj.visible_transmission,
                                          obj.visible_volume_scatter, obj.visible_shadow)):
            obj['duxelCameraOnly'] = True
        for mat in obj.data.materials:
            if not mat or mat in seen or not mat.use_nodes:
                continue
            seen.add(mat)
            output = mat.node_tree.get_output_node("CYCLES")
            if not output or not output.inputs['Surface'].is_linked:
                continue
            bs = output.inputs['Surface'].links[0].from_node
            if bs.type != 'BSDF_PRINCIPLED':
                continue
            aniso = bs.inputs.get('Anisotropic') or bs.inputs.get('Anisotropic IOR Level')
            if aniso and (aniso.is_linked or aniso.default_value > 0):
                tangents = True
                # The exporter writes the Principled slider directly. Film converts the two
                # widths after reading roughness and anisotropy textures at the shading point.
                mat['duxelCyclesAnisotropy'] = True
            amount = bs.inputs.get('Subsurface Weight')
            scale = bs.inputs.get('Subsurface Scale')
            radius = bs.inputs.get('Subsurface Radius')
            if (amount and scale and radius and not any(s.is_linked for s in (amount, scale, radius))
                    and amount.default_value > 0 and scale.default_value > 0):
                # Match the mean radial distance of the two-exponential profile (2.5 d).
                distance = [r * scale.default_value / 2.5 for r in radius.default_value]
                if all(.000001 <= d <= 1 for d in distance):
                    profiles.append(dict(material=mat.name, distance=distance, weight=amount.default_value))
            weight, tint = bs.inputs['Sheen Weight'], bs.inputs['Sheen Tint']
            if not weight.is_linked and not tint.is_linked and weight.default_value:
                tint.default_value = (*[v * weight.default_value for v in tint.default_value[:3]], 1.)
                weight.default_value = 1.
    return profiles, tangents


def bake(scene, texture_size=0):
    objects, inputs, original = {}, {}, {}
    for obj in scene.objects:
        if obj.type != "MESH" or not len(obj.data.polygons) or obj.hide_render:
            continue
        if any(slot.link == "OBJECT" for slot in obj.material_slots):
            raise ValueError("Use mesh-linked material slots before baking.")
        keep = bool(obj.get("duxelKeepMaterial"))
        if original.setdefault(obj.data, keep) != keep:
            raise ValueError(f"Choose one material bake policy for all instances of {obj.data.name}.")
        if keep:
            if obj.get("duxelDetail") or not obj.data.uv_layers:
                raise ValueError(f"Preserved textures require UVs and no additional detail bake on {obj.name}.")
            continue
        if obj.data not in objects or obj.get("duxelDetail"):
            objects[obj.data] = obj
        for mat in obj.data.materials:
            if mat and mat not in inputs:
                inputs[mat] = pigment(mat)
    procedural = {mat for mat, (base, *_) in inputs.items() if base and base.is_linked}
    textured_maps = procedural | {mat for mat, info in inputs.items() if textured_roughness(info)}
    textured_maps.update(mat for mat in inputs if mat.use_nodes and any(
        n.type in ('BUMP', 'NORMAL_MAP') for n in mat.node_tree.nodes))
    marked = {mesh for mesh, obj in objects.items() if obj.get("duxelDetail")}
    textured = {}
    colored = []
    for mesh, obj in objects.items():
        if not mesh.materials:
            continue
        wants_texture = texture_size and (mesh in marked if marked else
                                           not textured_maps.isdisjoint(mesh.materials))
        if not wants_texture and not procedural.intersection(mesh.materials):
            continue
        if not all(mesh.materials):
            raise ValueError(f"Empty material slot on {obj.name}")
        if wants_texture:
            # Small hero surfaces need a separate UV allocation. Group by requested resolution.
            size = obj.get("duxelTextureSize", texture_size)
            if not isinstance(size, int) or size not in (256, 512, 1024, 2048, 4096) or size > texture_size:
                raise ValueError(f"Use a power of two from 256 through {texture_size} for {obj.name}.")
            textured.setdefault(size, []).append(obj)
        else:
            colored.append(obj)

    scene.render.engine = 'CYCLES'
    scene.cycles.samples = 1
    scene.cycles.use_denoising = False
    scene.cycles.device = 'CPU'
    for size, batch in [*textured.items(), (0, colored)]:
        if not batch:
            continue
        mats = dict.fromkeys(mat for obj in batch for mat in obj.data.materials)
        images = None
        if size:
            images = atlas(batch, mats, inputs, size)
        else:
            select(batch)
            for obj in batch:
                colors = obj.data.color_attributes
                if ATTRIBUTE in colors:
                    raise ValueError(f"'{ATTRIBUTE}' already exists on {obj.name}")
                colors.active_color = colors.new(name=ATTRIBUTE, type='FLOAT_COLOR', domain='CORNER')
                colors.render_color_index = colors.active_color_index
            local = [obj for obj in batch if local_pigment(obj, inputs)]
            if len(local) >= 8:
                batch_pigment(local)
                merged = set(local)
                remaining = [obj for obj in batch if obj not in merged]
                if remaining:
                    select(remaining)
                    diffuse(dict.fromkeys(mat for obj in remaining for mat in obj.data.materials), inputs)
            else:
                diffuse(mats, inputs)
        outputs = {mat: replacement(mat, inputs[mat], images) for mat in mats}
        for obj in batch:
            data = obj.data
            if not images and data.color_attributes.active_color.name != ATTRIBUTE:
                raise ValueError("Vertex color target changed during bake.")
            for i, mat in enumerate(data.materials):
                data.materials[i] = outputs[mat]
    bpy.ops.object.select_all(action='DESELECT')
    return len(colored) + sum(map(len, textured.values()))
