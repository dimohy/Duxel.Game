"""Record independent rig solvers on the Studio movie's frame clock. No sampled camera colors."""
import bpy
from mathutils import Vector


class Capture:
    def __init__(self,scene):
        self.scene=scene
        self.nodes=[]
        self.bones=[]
        self.shapes=[]
        self.paths=[]
        self.clocks=[]

    def objects(self,*items):
        for item in items:
            if item is not None and item not in self.nodes:
                self.nodes.append(item)

    def armature(self,rig):
        armature=rig if isinstance(rig,bpy.types.Object) else rig.object
        if armature.type!='ARMATURE' or not armature.pose.bones:
            raise ValueError('Expected an articulated skeleton.')
        self.bones.extend(armature.pose.bones)

    def expressions(self,mesh):
        self.shapes.extend(mesh.data.shape_keys.key_blocks[1:])

    def spline(self,curve,poses,weights):
        """Convert constant-topology bevelled curves into a mesh with animated shape keys."""
        if len(poses)!=len(weights)+1:
            raise ValueError('Use a basis spline and one pose for each animated shape.')
        self.paths.append((curve,poses,weights,[]))

    def record(self,index):
        if self.clocks and index!=self.clocks[-1]+1:
            raise ValueError('Capture every frame in order.')
        self.clocks.append(index)
        for ob in self.nodes+self.bones:
            key={'QUATERNION':'rotation_quaternion','AXIS_ANGLE':'rotation_axis_angle'}.get(ob.rotation_mode,'rotation_euler')
            for field in ('location',key,'scale'):
                ob.keyframe_insert(field,frame=index)
        for key in self.shapes:
            key.keyframe_insert('value',frame=index)
        for _,_,controls,samples in self.paths:
            samples.append([k.value for k in controls])

    def finish(self):
        scene=self.scene
        if self.clocks!=list(range(scene.frame_start,scene.frame_end+1)):
            raise ValueError('A captured rig must cover the full scene.')
        scene.frame_set(scene.frame_start)
        bpy.context.view_layer.update()
        bpy.ops.object.select_all(action='DESELECT')
        for curve,poses,controls,samples in self.paths:
            for j,path in enumerate(poses):
                knots=curve.data.splines[0].bezier_points
                if len(path)!=len(knots):
                    raise ValueError('Changing spline topology on '+curve.name)
                for p,point in zip(knots,path):
                    p.co=point
                curve.data.update_tag()
                bpy.context.view_layer.update()
                evaluated=curve.evaluated_get(bpy.context.evaluated_depsgraph_get())
                data=bpy.data.meshes.new_from_object(evaluated)
                if j==0:
                    dest=bpy.data.objects.new(curve.name+' / surface',data)
                    scene.collection.objects.link(dest)
                    dest.parent=curve.parent
                    dest.matrix_basis=curve.matrix_basis.copy()
                    dest.shape_key_add(name='Basis')
                    continue
                target=dest.shape_key_add(name=controls[j-1].name,from_mix=False)
                if len(data.vertices)!=len(target.data):
                    raise ValueError('Changing tessellation on '+curve.name)
                for pt,v in zip(target.data,data.vertices):pt.co=v.co
                for frame,amounts in zip(self.clocks,samples):
                    target.value=amounts[j-1]
                    target.keyframe_insert('value',frame=frame)
                bpy.data.meshes.remove(data)
            bpy.data.objects.remove(curve,do_unlink=True)
        curves=[ob for ob in scene.objects if ob.type=='CURVE']
        if curves:
            for ob in curves:ob.select_set(True)
            bpy.context.view_layer.objects.active=curves[0]
            bpy.ops.object.convert(target='MESH')
            bpy.ops.object.select_all(action='DESELECT')
        for ob in list(scene.objects):
            if ob.type!='MESH':continue
            deform=ob.data.shape_keys or any(m.type=='ARMATURE' for m in ob.modifiers)
            for mod in list(ob.modifiers):
                if mod.type=='ARMATURE':mod.use_deform_preserve_volume=False
                elif mod.type in ('SUBSURF','BEVEL'):
                    if deform:
                        # Keep the same control mesh and normalized linear skin weights in both renderers.
                        mod.show_render=mod.show_viewport=False
                    else:
                        bpy.context.view_layer.objects.active=ob
                        bpy.ops.object.modifier_apply(modifier=mod.name)
        scene.frame_set(scene.frame_start)
        bpy.context.view_layer.update()
