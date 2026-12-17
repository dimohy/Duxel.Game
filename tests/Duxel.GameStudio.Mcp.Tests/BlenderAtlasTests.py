"""Run with Blender --background --factory-startup --python-exit-code 1 --python <this file>."""
from pathlib import Path
import runpy

import bpy


def check(condition, reason):
    if not condition:
        raise AssertionError(reason)


def main():
    bridge = Path(__file__).resolve().parents[2] / 'tools/Duxel.GameStudio/Film/BlenderMaterials.py'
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
    mesh.polygons[2].material_index = 1
    original = [tuple(face.vertices) for face in mesh.polygons]
    resolution = 256
    check(tools['bake'](bpy.context.scene, resolution) == 1, 'Expected one textured object')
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
    for k, channel in ((1,0),(2,2)):
        midpoint = (faces[k][2] + faces[k][6]) * (.5 * resolution)
        for x in (int(midpoint.x - .5), int(midpoint.x - .5) + 1):
            for y in (int(midpoint.y - .5), int(midpoint.y - .5) + 1):
                off = (y * resolution + x) * 4
                check(pixels[off+channel] > .95 and pixels[off+2-channel] < .05, 'Pigment crossed a seam')
    print('PASS Coplanar material borders preserve their own bilinear samples and vertex positions.')


if __name__ == '__main__':
    main()