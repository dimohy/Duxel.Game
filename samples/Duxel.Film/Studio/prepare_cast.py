"""Copy data only from the licensed human model library into a Studio asset.

blender -b --factory-startup --disable-autoexec --offline-mode --python-exit-code 1 \
  --python prepare_cast.py -- human_base_meshes_bundle.blend Actors.blend

Download and credits in the accompanying guide. No add-ons are necessary.
"""
from pathlib import Path
import sys
import bpy

def main():
    source, destination = map(lambda p: Path(p).resolve(), sys.argv[sys.argv.index('--')+1:])
    if destination.exists() or destination.suffix.lower() != '.blend':
        raise FileExistsError('Choose a new .blend file.')
    names = ['GEO-body_'+gender+'_stylized' for gender in ['female','male']]
    bpy.ops.wm.read_factory_settings(use_empty=True)
    with bpy.data.libraries.load(str(source),link=False) as (library, assets):
        if not set(names).issubset(library.meshes):
            raise ValueError('Use the Blender Studio Human Base Meshes library, version 1.4.1.')
        assets.meshes = list(names)
    result = set()
    for base, name in zip(assets.meshes, names):
        if base is None or len(base.vertices) != 12502:
            raise ValueError('Unsupported base geometry.')
        # Reconstruct a clean mesh. No object drivers, rigs, materials, text blocks or actions.
        clean = bpy.data.meshes.new('Studio.'+name)
        clean.from_pydata([v.co.copy() for v in base.vertices],[],[tuple(p.vertices) for p in base.polygons])
        if clean.validate() or len(clean.edges)!=len(base.edges):
            raise ValueError('Invalid character topology.')
        clean.update()
        clean['origin'] = 'Blender Studio and contributors, Human Base Meshes 1.4.1 (CC0)'
        clean['sourceMesh'] = name
        result.add(clean)
    bpy.data.libraries.write(str(destination), result, fake_user=True, compress=True)
    with bpy.data.libraries.load(str(destination)) as (library,_):
        if set(library.meshes)!={o.name for o in result} or any(
              getattr(library,k) for k in ('objects','texts','actions','materials','armatures','libraries') if hasattr(library,k)):
            raise ValueError('Expected only two mesh datablocks.')
    print('Verified:',destination,'bytes:',destination.stat().st_size)

if __name__ == '__main__':
    main()
