"""Sample the four local corners of a rigid display for a Duxel.Game FilmPanel key."""
from mathutils import Vector
from bpy_extras.object_utils import world_to_camera_view

def display_key(scene, obj, frame, corners):
    if len(corners)!=4 or scene.camera.data.type not in ('PERSP','ORTHO'):
        raise ValueError('Use a perspective or orthographic camera and TL,TR,BR,BL on one plane.')
    w=scene.render.resolution_x*scene.render.resolution_percentage*.01
    h=scene.render.resolution_y*scene.render.resolution_percentage*.01
    data=[]
    for point in corners:
        p=world_to_camera_view(scene,scene.camera,obj.matrix_world @ Vector(point))
        if not scene.camera.data.clip_start<p.z<scene.camera.data.clip_end:
            raise ValueError('Display is outside the depth range of the active camera.')
        data.extend((round(p.x*w,4),round((1.-p.y)*h,4)))
    return dict(frame=frame,corners=data)
