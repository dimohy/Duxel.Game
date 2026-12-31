"""Run with Blender --background --factory-startup --python-exit-code 1 --python <this file>."""
from pathlib import Path
import json
import runpy
import struct
from tempfile import TemporaryDirectory

import bpy


def check(condition, reason):
    if not condition:
        raise AssertionError(reason)


def movie_source(bridge):
    # A Blender author may have left the scene configured to render an encoded movie.
    with TemporaryDirectory() as temporary:
        target = Path(temporary) / 'result'
        target.mkdir()
        tools = runpy.run_path(str(bridge))
        scene = bpy.context.scene
        opts = scene.render
        fmt = opts.image_settings
        scene.render.engine = 'CYCLES'
        scene.cycles.samples = 1
        scene.cycles.use_denoising = False
        opts.resolution_x = opts.resolution_y = 32
        opts.resolution_percentage = 100
        opts.film_transparent = True
        if hasattr(fmt, 'media_type'):
            fmt.media_type = 'VIDEO'
        fmt.file_format = 'FFMPEG'
        tools['display_cube'](scene, target, {})
        check(fmt.file_format == 'PNG' and fmt.color_mode == 'RGB', 'Display transform needs a regular RGB image')
        if hasattr(fmt, 'media_type'):
            fmt.media_type = 'VIDEO'
        fmt.file_format = 'FFMPEG'
        tools['render'](scene, target, [1], dict(mode='sequence', camera=None, maxBytes=1048576), None)
        check(fmt.color_mode == 'RGBA', 'Lost transparency on movie to PNG conversion')
        check((target / '000001.png').read_bytes().startswith(b'\x89PNG\r\n\x1a\n'), 'Expected a PNG still')
    print('PASS Movie output can be sampled as a display transform and a transparent PNG.')


def main():
    bridge = Path(__file__).resolve().parents[2] / 'tools/Duxel.GameStudio/Film/BlenderMaterials.py'
    movie_source(bridge.with_name('Blender.py'))
    tools = runpy.run_path(str(bridge))
    bpy.ops.object.select_all(action='SELECT')
    bpy.ops.object.delete()
    mesh = bpy.data.meshes.new('Bands')
    # Three coplanar quads. Only the second interior edge changes material.
    mesh.from_pydata([(x,y,0) for y in (0,1) for x in (-.97,-.56,.12,.98)], [],
                     [(i,i+1,i+5,i+4) for i in range(3)])
    obj = bpy.data.objects.new('Bands',mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj["duxelDetail"] = True
    for name, color in (('red',(1,0,0,1)), ('blue',(0,0,1,1))):
        mat = bpy.data.materials.new(name)
        mat.use_nodes = True
        mat.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = color
        mesh.materials.append(mat)
    body = mesh.materials[0].node_tree.nodes['Principled BSDF'].inputs
    body['Subsurface Weight'].default_value = .6
    body['Subsurface Scale'].default_value = .005
    body['Subsurface Radius'].default_value = (1., .5, .25)
    # Some production assets use separate material outputs per engine, without an ALL output.
    tree = mesh.materials[1].node_tree
    tree.get_output_node('ALL').target = 'CYCLES'
    eevee = tree.nodes.new('ShaderNodeOutputMaterial')
    eevee.target = 'EEVEE'
    green = tree.nodes.new('ShaderNodeBsdfPrincipled')
    green.inputs['Base Color'].default_value = (0, 1, 0, 1)
    tree.links.new(green.outputs[0], eevee.inputs['Surface'])
    cloth = tree.nodes['Principled BSDF'].inputs
    key = 'Anisotropic' if 'Anisotropic' in cloth else 'Anisotropic IOR Level'
    cloth[key].default_value = .75
    grain = tree.nodes.new('ShaderNodeValue')
    grain.outputs[0].default_value = .22
    tree.links.new(grain.outputs[0], cloth['Roughness'])
    mesh.polygons[2].material_index = 1
    original = [tuple(face.vertices) for face in mesh.polygons]
    resolution = 256
    check(tools['bake'](bpy.context.scene, resolution) == 1, 'Expected one textured object')
    for name in ('visible_diffuse', 'visible_glossy', 'visible_transmission', 'visible_volume_scatter', 'visible_shadow'):
        setattr(obj, name, False)
    profiles, tangents = tools['prepare_gltf'](bpy.context.scene)
    check(tangents and len(profiles) == 1, 'Lost material properties during the bake')
    profile = profiles[0]
    check(profile['material'] == mesh.materials[0].name and abs(profile['weight'] - .6) < 1e-6,
          'Diffusion must address the exported material')
    check(all(abs(v - expected) < 1e-8 for v, expected in zip(profile['distance'], (.002, .001, .0005))),
          'Check per-channel diffusion lengths')
    baked = mesh.materials[1].node_tree.nodes['Principled BSDF'].inputs['Roughness']
    check(baked.is_linked and baked.links[0].from_socket.name == 'Green', 'Roughness must use the green channel')
    scalar = mesh.materials[0].node_tree.nodes['Principled BSDF'].inputs['Roughness']
    check(not scalar.is_linked, 'A constant roughness must remain a factor')
    print('PASS Baked materials preserve roughness, tangent requests and named RGB diffusion profiles.')
    check(original == [tuple(face.vertices) for face in mesh.polygons], 'A UV seam changed the geometry')
    uv = mesh.uv_layers[tools['UV_MAP']].data
    faces = [{mesh.loops[i].vertex_index: uv[i].uv.copy() for i in f.loop_indices} for f in mesh.polygons]
    for i in (1,5):
        check((faces[0][i] - faces[1][i]).length < 1e-6, 'A continuous color was unnecessarily split')
    for i in (2,6):
        check((faces[1][i] - faces[2][i]).length * resolution > 2, 'Adjacent colors share texels')
    # All four bilinear taps at the boundary should have the pigment from the correct side.
    image = bpy.data.images['Duxel Albedo']
    pixels = image.pixels[:]
    grain = bpy.data.images['Duxel Roughness']
    check(grain.colorspace_settings.name == 'Non-Color', 'Unexpected sRGB conversion of roughness')
    roughness = grain.pixels[:]
    for k, channel in ((1,0),(2,2)):
        midpoint = (faces[k][2] + faces[k][6]) * (.5 * resolution)
        for x in (int(midpoint.x - .5), int(midpoint.x - .5) + 1):
            for y in (int(midpoint.y - .5), int(midpoint.y - .5) + 1):
                off = (y * resolution + x) * 4
                if k == 2:
                    check(abs(roughness[off+1] - .22) < .012, 'Incorrect linear roughness at the seam')
                check(pixels[off+channel] > .95 and pixels[off+2-channel] < .05, 'Pigment crossed a seam')
    # Check what Film will actually see after the Blender exporter packs the scalar channels.
    with TemporaryDirectory() as directory:
        path = Path(directory) / "bands.glb"
        status = bpy.ops.export_scene.gltf(filepath=str(path), export_format='GLB', export_tangents=True,
                                           export_animations=False, export_extras=True)
        check('FINISHED' in status, 'Could not export the atlas')
        glb = path.read_bytes()
        size = struct.unpack_from('<I', glb, 12)[0]
        model = json.loads(glb[20:20+size])
        check(next(n for n in model['nodes'] if n['name'] == 'Bands')['extras']['duxelCameraOnly'] is True,
              'The camera-only setting must survive export on the node')
        by_name = {m['name']: m for m in model['materials']}
        check(by_name[mesh.materials[1].name]['extras']['duxelCyclesAnisotropy'] is True and
              'duxelCyclesAnisotropy' not in by_name[mesh.materials[0].name].get('extras', {}),
              'Tag only materials exported with a Principled anisotropy input')
        bands = [by_name[mat.name]['pbrMetallicRoughness'] for mat in mesh.materials]
        check('metallicRoughnessTexture' not in bands[0] and 'metallicRoughnessTexture' in bands[1],
              'Expected a metallic-roughness texture on the second band only')
    print('PASS Cycles output, coplanar seams, roughness map and constant factor verified in the GLB.')


if __name__ == '__main__':
    main()
