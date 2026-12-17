"""Exercise a small built-in Blender scene and a real, revision-checked MCP edit.

Usage: python check_plates.py PATH/TO/Duxel.GameStudio.dll NEW_EMPTY_DIRECTORY
"""
import json
from pathlib import Path
import sys
from film_client import Studio, digest

SCENE = """import bpy
scene = bpy.context.scene
scene.frame_start = 1
scene.frame_end = 6
scene.render.resolution_x = 360
scene.render.resolution_y = 480
scene.render.resolution_percentage = 100
scene.render.fps = 30
scene.render.engine = 'CYCLES'
scene.cycles.samples = 2
scene.cycles.use_denoising = False
cube = bpy.data.objects['Cube']
cube.rotation_euler.z = 0
cube.keyframe_insert('rotation_euler', frame=1)
cube.rotation_euler.z = 1.1
cube.keyframe_insert('rotation_euler', frame=6)
"""


DISPLAY = SCENE + """
# A small monitor in front of the camera, rotated on its hinge. A hidden interval must stay empty.
display = bpy.data.objects.new('Display', None)
scene.collection.objects.link(display)
display.parent = scene.camera
display.location = (0, 0, -6)
display['duxelPanel'] = 'meter'
display['duxelCorners'] = [-1., .5, 0., 1., .5, 0., 1., -.5, 0., -1., -.5, 0.]

def duxel_frame(scene, frame):
    display.rotation_euler.y = .6 - frame * .19
    display['duxelVisible'] = frame in (2, 4, 5)
"""


def check(result, message):
    if not result: raise ValueError(message)


def main(dll, folder):
    folder.mkdir(parents=True,exist_ok=False)
    ws = folder/'workspace'
    with Studio(dll,ws,folder/'untrusted') as client:
        check('film_blender' not in client.tools and 'film_render' not in client.tools,'Code execution without opt-in')
    with Studio(dll,ws,folder/'client',trusted=True) as c:
        c.open('TestPlate',create=True)
        empty = c.revision
        c.edit({'Assets/motion.py':SCENE})
        current = c.revision
        args = dict(mode='plate',input='motion.py',destination='cube.plate.json',first=1,last=6)
        for invalid in [dict(input='../motion.py'),dict(destination='../escape.plate.json'),
                        dict(destination='cube.json'),dict(first=2,last=1),dict(last=16385),
                        dict(mode='sequence',destination='frames'),dict(revision=empty)]:
            c.call('film_blender',expect_error=True,**(args|invalid))
        check(c.open('TestPlate')['revision']==current,'A failed import changed the revision.')
        plate = c.call('film_blender',**args)
        check(plate['scene']['frames']==6 and len(plate['plateKey'])==64,'Missing content address.')
        c.call('film_blender',expect_error=True,**args)
        movie = plate['suggested']
        name = 'Assets/film.json'
        base = movie['scenes'][0]
        c.edit({name:json.dumps(movie)})
        with Studio(dll,ws,folder/'probe') as reader:
            check('film_probe_plate' in reader.tools and 'film_preview' not in reader.tools,
                  'A plate probe must not require execution rights.')
            reader.open('TestPlate')
            probe = reader.call('film_probe_plate',scene=base['name'],count=6)
            for invalid in [dict(first=-1),dict(first=6),dict(first=5,count=2),dict(count=0),dict(count=241),
                            dict(revision=empty),dict(scene='../other'),dict(scene='missing')]:
                reader.call('film_probe_plate',expect_error=True,**(dict(scene=base['name'])|invalid))
            check(reader.open('TestPlate')['revision']==c.revision,'Inspection wrote to the project.')
        plain = c.call('film_preview',frame=4)
        check(probe['frames'][4]['rgbaSha256']==plain['result']['rgbaSha256'] and
              probe['plateKey']==plate['plateKey'] and not probe['proxy'],'Plate pixels differ from plain playback.')
        c.edit({name:json.dumps(movie | dict(frames=3,scenes=[base | dict(firstImage=3,end=3)]))})
        trimmed=c.call('film_probe_plate',scene=base['name'],first=1,count=2)
        check(trimmed['frames']==probe['frames'][4:] and trimmed['timelineFirst']==1,
              'Plate offset was ignored or applied twice.')
        movie.update(bloom=dict(radius=9,threshold=.24,strength=.55),
                     captions=[dict(start=0,end=6,text='Duxel Film',fadeInFrames=2,risePixels=4)],
                     centerY=390,fontSize=27,captionAccent='#7BEEDD',
                     labels=[dict(centerY=94,fontSize=28,cues=[dict(start=0,end=6,text='Blender',accent='Blender')])])
        c.edit({name:json.dumps(movie)})
        shot = c.call('film_preview',frame=4)
        second = c.call('film_preview',frame=1)
        check(digest(shot['imagePath'])!=digest(second['imagePath']),'Animation did not move.')
        c.call('game_edit',edits=[dict(path='Film/'+name,find='#7BEEDD',text='#EBA267'),
                                  dict(path='Film/'+name,find='"text": "Duxel Film"',text='"text": "Take Two"')])
        revised = c.call('film_preview',frame=4)
        check(digest(revised['imagePath'])!=digest(shot['imagePath']),'Revision did not reach the renderer.')
        if sys.platform == 'win32':
            final=c.call('film_render',poster=4)
            check(digest(final['imagePath'])==digest(revised['imagePath']),'Preview differs from export.')
            srt=Path(final['subtitlePath']).read_text(encoding='utf-8-sig')
            check('Take Two' in srt and 'Blender' not in srt,'A label appeared in the subtitles.')
        # A small proxy can carry native-resolution titles for review. Neither a
        # default preview nor a movie may silently promote the draft to a master.
        check(not revised['result']['usesProxyPlates'], 'Original plate was marked as a proxy.')
        larger=movie | dict(width=900,height=1200)
        c.edit({name:json.dumps(larger)})
        c.call('film_preview',frame=4,expect_error=True)
        small=c.call('film_probe_plate',scene=base['name'],first=4)
        check(small['proxy'] and small['frames'][0]==probe['frames'][4],'Inspection must return unscaled source pixels.')
        proxy=c.call('film_preview',frame=4,allowProxyPlates=True)
        check(proxy['result']['usesProxyPlates'] and proxy['result']['width']==900 and proxy['result']['height']==1200,
              'Proxy did not use the full film canvas.')
        if sys.platform == 'win32':
            c.call('film_render',poster=4,expect_error=True)
        for invalid in [dict(width=901),dict(frameRate=24),dict(width=180,height=240)]:
            c.edit({name:json.dumps(larger | invalid)})
            c.call('film_preview',frame=4,allowProxyPlates=True,expect_error=True)
        c.edit({name:json.dumps(movie | dict(frameRate=24))})
        c.call('film_preview',frame=0,expect_error=True)
        c.edit({name:json.dumps(movie)})
        # Corrupt only a newly generated frame from this disposable test. Even seeking a
        # different frame must fail. Restore the exact bytes before checking a fresh render.
        data = ws/'.duxel'/'plates'/'TestPlate'/plate['plateKey']
        frame = data/'000002.png'
        before = frame.read_bytes()
        try:
            frame.write_bytes((data/'000004.png').read_bytes())
            check(frame.read_bytes()!=before,'Expected moving frames.')
            c.call('film_probe_plate',scene=base['name'],first=1,expect_error=True)
            c.call('film_preview',frame=4,expect_error=True)
        finally:
            frame.write_bytes(before)
        check(digest(c.call('film_preview',frame=4)['imagePath'])==digest(shot['imagePath']),'Restored frame differs.')
        c.edit({'Assets/display.py':DISPLAY})
        request = dict(mode='plate', input='display.py', destination='display.plate.json', first=1, last=6)
        tracked = c.call('film_blender', **request)
        check(tracked['displays']==[dict(anchor='meter', samples=3, first=1, last=4)],'Wrong display range.')
        with_panel = tracked['suggested']
        display = dict(width=240,height=120,anchor='meter',
                       diagram=dict(figures=[dict(kind='bar',x=120,y=60,width=173,height=81,
                                                  color='#135372',radius=18)]),
                       labels=[dict(centerY=70,fontSize=36,cues=[dict(start=0,end=6,text='48 Hz')])])
        scene=with_panel['scenes'][0]
        c.edit({name:json.dumps(with_panel)})
        raw=[digest(c.call('film_preview',frame=i)['imagePath']) for i in (1,2,4)]
        scene['panels']=[display]
        c.edit({name:json.dumps(with_panel)})
        active=[digest(c.call('film_preview',frame=i)['imagePath']) for i in (1,2,4)]
        check([a!=b for a,b in zip(raw,active)]==[True,False,True],'Missing camera visibility sample was interpolated.')
        c.call('game_edit',edits=[dict(path='Film/'+name,find='48 Hz',text='60 Hz')])
        check(digest(c.call('film_preview',frame=1)['imagePath'])!=active[0],'Editing panel labels must not require a rebake.')
        if sys.platform=='win32':
            frame4=c.call('film_preview',frame=4)
            result=c.call('film_render',poster=4)
            check(digest(frame4['imagePath'])==digest(result['imagePath']),'Tracked preview differs from export.')
        scene['panels'][0]['anchor']='unknown'
        c.edit({name:json.dumps(with_panel)})
        c.call('film_preview',frame=1,expect_error=True)
        scene['panels'][0]['anchor']='meter'
        c.edit({name:json.dumps(with_panel)})
        for code in [DISPLAY.replace("'meter'", "'../wrong'"), DISPLAY.replace("1., .5, 0., 1., -.5", "-1., .5, 0., 1., -.5")]:
            c.edit({'Assets/display.py':code})
            before=c.revision
            c.call('film_blender',expect_error=True,**request,replace=True)
            check(c.open('TestPlate')['revision']==before,'Invalid track changed the revision.')
        c.edit({'Assets/display.py':DISPLAY})
        check(digest(c.call('film_preview',frame=4)['imagePath'])==active[-1],'Failed rebake replaced a working display.')
        c.open('Separate',create=True)
        c.edit({name:json.dumps(movie), 'Assets/cube.plate.json':ws/'TestPlate'/'Film'/'Assets'/'cube.plate.json'})
        c.call('film_preview',frame=4,expect_error=True)
        print('Plate test passed.')


if __name__=='__main__':
    main(sys.argv[1],Path(sys.argv[2]))
