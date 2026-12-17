"""Compare animated glTF joints with world coordinates recorded by the Blender rig, before rendering."""
import argparse, datetime, hashlib, json, math, struct
from pathlib import Path
from film_client import Studio


def check(client, model, frame_rate):
    asset = client.workspace / client.project / 'Film/Assets' / model
    with asset.open('rb') as source:
        magic, version, length, size, kind = struct.unpack('<4sIII4s', source.read(20))
        if (magic, version, length, kind) != (b'glTF', 2, asset.stat().st_size, b'JSON'):
            raise ValueError('Use a GLB 2.0 file.')
        doc = json.loads(source.read(size))
    reference = json.loads(doc['scenes'][doc.get('scene', 0)]['extras']['duxelContacts'])
    nodes = list(reference[0])
    if not 1 <= len(nodes) <= 16 or not all(list(row) == nodes for row in reference):
        raise ValueError('Provide a consistent ordered set of 1 to 16 named scene nodes.')
    windows = min(240, 2048 // len(nodes))
    positions = []
    initial = client.revision
    for first in range(0, len(reference), windows):
        reply = client.call('film_probe', model=model, nodes=nodes, first=first, frameRate=frame_rate,
                            count=min(windows, len(reference)-first))
        if reply['revision'] != initial or reply['nodes'] != nodes:
            raise ValueError('Node set or actor changed during sampling.')
        positions.extend(reply['positions'])
    if len(positions) != len(reference):
        raise ValueError('Incomplete pose sequence.')
    report = dict(revision=initial, model=model, frames=len(reference), rate=frame_rate,
                  samples=len(nodes)*len(reference), joints=[len(s['joints']) for s in doc['skins']],
                  sourceSHA256=hashlib.sha256(asset.read_bytes()).hexdigest(), nodes={})
    for k, name in enumerate(nodes):
        data = [f[k] for f in positions]
        mm = 1000
        diffs = [mm * math.dist(p, row[name][:3]) for p, row in zip(data, reference)]
        track = dict(residualMm=max(diffs), spanMm=max(math.dist(p, data[0]) for p in data)*mm)
        plant, slips, vertical = None, [], []
        for p, row in zip(data, reference):
            if row[name][3] is True:
                if plant is None:
                    plant = p
                slips.append(math.hypot(p[0]-plant[0], p[2]-plant[2])*mm)
                vertical.append(abs(p[1]-plant[1])*mm)
            else:
                plant = None
        if slips:
            track.update(contactFrames=len(slips), slideMm=max(slips), liftMm=max(vertical))
        report['nodes'][name] = track
    client.save('motion', report)
    for name, track in report['nodes'].items():
        print(name, {k:round(v,6) for k,v in track.items()})
    failures = [k for k,t in report['nodes'].items() if
                t['residualMm'] > .05 or t.get('slideMm',0) > .05 or t.get('liftMm',0) > 5]
    if failures:
        raise ValueError('Rig / support mismatch: '+str(failures))
    return report


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    for field in ['studio','workspace','project','model','evidence']:
        parser.add_argument(field)
    parser.add_argument('--rate',type=int,default=30)
    args=parser.parse_args()
    folder=Path(args.evidence)/datetime.datetime.now().strftime('%Y%m%d-%H%M%S-%f')
    with Studio(args.studio,args.workspace,folder) as c:
        c.open(args.project)
        print('evidence',folder)
        print('checked',check(c,args.model,args.rate)['samples'])
