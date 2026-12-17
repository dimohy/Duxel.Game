"""Sample a clothed Blender actor with a native walk action and independently posed neck."""
from pathlib import Path
import bpy
from mathutils import Euler, Matrix, Quaternion, Vector
from math import floor, isfinite
from film_rig import two_bone


class Performer:
    def __init__(self, path, parent, *, seam_seconds=0.):
        self.root=parent
        before=set(bpy.data.objects)
        old=set(bpy.data.actions)
        result=bpy.ops.import_scene.gltf(filepath=str(Path(path).resolve()),import_pack_images=True,
                                          bone_heuristic='BLENDER',merge_vertices=False)
        if 'FINISHED' not in result:raise RuntimeError('Character import failed.')
        new=set(bpy.data.objects)-before
        self.rig,=[o for o in new if o.type=='ARMATURE']
        self.mesh,=[o for o in new if o.type=='MESH' and o.parent==self.rig]
        for o in new-{self.rig,self.mesh}:
            if o.type!='MESH' or o.data.materials:
                raise ValueError('Unexpected character accessory '+o.name)
            for bone in self.rig.pose.bones:
                if bone.custom_shape==o:bone.custom_shape=None
            bpy.data.objects.remove(o,do_unlink=True)
        self.rig.parent=parent
        self.mesh['duxelKeepMaterial']=True
        self.bones=self.rig.pose.bones
        self.actions={a.name.split('.')[0]:a for a in set(bpy.data.actions)-old}
        if 'walk' not in self.actions or not all(k in self.bones for k in ('Head','neck','Hips','Spine')):
            raise ValueError('Use a complete walk clip with head and hip controls.')
        self.rig.animation_data_clear()
        self.walk=self.actions['walk']
        self.start,self.end=self.walk.frame_range
        self.duration=self.end-self.start
        self.channels=[]
        for curve in self.walk.fcurves:
            slot=self.rig.path_resolve(curve.data_path)
            self.channels.append((curve,slot,curve.array_index))
        self.rig.show_in_front=True
        if self.duration<=0:raise ValueError("Empty walking clip.")
        if not 0.<=seam_seconds<=.25:raise ValueError("Invalid loop interval.")
        self.seam=seam_seconds*bpy.context.scene.render.fps/bpy.context.scene.render.fps_base
        self.wrap=[]
        if self.seam:
            for time in (self.end,self.start):
                for curve,slot,k in self.channels:slot[k]=curve.evaluate(time)
                self.wrap.append([p.matrix_basis.copy() for p in self.bones])
        self.neutral=self._resting_pose()
        self.stride_length=None
        self.contacts={}

    def _resting_pose(self):
        # AVERAGE orientations relative to each parent, with the signs of each quaternion aligned.
        # This retains the actor's posed shoulder and wrist angles, unlike the skinner's bind pose.
        poses=[]
        for j in range(12):
            self.sample(j/12)
            poses.append([p.matrix_basis.decompose() for p in self.bones])
        rest=[]
        for samples in zip(*poses):
            positions,rotations,scales=zip(*samples)
            q0=rotations[0]
            aligned=[Vector(q) * (1 if q.dot(q0)>=0 else -1) for q in rotations]
            q=Quaternion(sum(aligned,Vector((0,0,0,0)))).normalized()
            rest.append(Matrix.LocRotScale(sum(positions,Vector())/12,q,sum(scales,Vector())/12))
        return rest

    def sample(self,cycles,look=(0,0,0)):
        f=self.start+(cycles-floor(cycles))*(self.duration+self.seam)
        if f<=self.end:
            for curve,slot,k in self.channels:slot[k]=curve.evaluate(f)
        else:
            # Some clips include the last unique sample but omit the duplicate start key.
            u=(f-self.end)/self.seam
            for bone,a,b in zip(self.bones,*self.wrap):bone.matrix_basis=a.lerp(b,u)
        bpy.context.view_layer.update()
        self.look(look)

    def rotate(self,name,offset):
        """Apply an armature-space rotation about the proximal joint, preserving its position."""
        bone=self.bones[name]
        state=bone.matrix.copy()
        if isinstance(offset,(list,tuple)):offset=Euler(offset).to_quaternion()
        turned=offset.to_matrix().to_4x4() @ state
        turned.translation=state.translation
        bone.matrix=turned
        bpy.context.view_layer.update()

    def look(self,offset):
        if any(offset):
            desired=Euler(offset).to_quaternion()
            for name,portion in [('Spine',.14),('neck',.37),('Head',.49)]:
                self.rotate(name,Quaternion().slerp(desired,portion))

    def offset_joint(self,name,delta):
        """Move an unconnected joint by a world-space delta in metres, without rescaling its descendants."""
        delta=Vector(delta)
        if len(delta)!=3 or not all(isfinite(v) for v in delta):
            raise ValueError('Expected a finite world offset.')
        bone=self.bones[name]
        if bone.bone.use_connect:raise ValueError('Connected joints require an IK target.')
        pose=bone.matrix.copy()
        pose.translation+=self.rig.matrix_world.to_3x3().inverted() @ delta
        bone.matrix=pose
        bpy.context.view_layer.update()

    def joint(self,name):
        return self.rig.matrix_world @ self.bones[name].head

    def idle(self,look=(0,0,0),bend=(0,0,0)):
        for b,mat in zip(self.bones,self.neutral):b.matrix_basis=mat
        self.contacts={}
        bpy.context.view_layer.update()
        if any(bend):
            q=Euler(bend).to_quaternion()
            for b,v in [('Spine02',.51),('Spine01',.31),('Spine',.18)]:
                self.rotate(b,Quaternion().slerp(q,v))
        self.look(look)

    def solve(self,names,target,pole,weight=1.,preserve_end=False):
        """Aim a two-segment chain at a world-space target. Return residual distance in metres."""
        if not 0<=weight<=1:raise ValueError('Expected a blend weight between zero and one.')
        upper,middle,end=[self.bones[n] for n in names]
        inv=self.rig.matrix_world.inverted()
        goal=end.head.lerp(inv @ Vector(target),weight)
        start=upper.head.copy()
        saved=end.matrix.copy()
        direction=inv.to_3x3() @ Vector(pole)
        elbow,wrist=two_bone(start,goal,direction,(middle.head-start).length,(middle.head-end.head).length)
        self.rotate(upper.name,(middle.head-start).rotation_difference(elbow-start))
        self.rotate(middle.name,(end.head-middle.head).rotation_difference(wrist-elbow))
        if preserve_end:
            saved.translation=end.head
            end.matrix=saved
            bpy.context.view_layer.update()
        return (self.rig.matrix_world.to_3x3() @ (goal-end.head)).length

    def reach(self,side,target,weight=1.,pole=None):
        if side not in ('Left','Right'):raise ValueError(side)
        if pole is None:
            pole=self.rig.matrix_world.to_3x3() @ Vector((1 if side=='Left' else -1,.98,-1.3))
        return self.solve([side+n for n in ('Arm','ForeArm','Hand')],target,pole,weight)

    def bounds(self):
        ob=self.mesh.evaluated_get(bpy.context.evaluated_depsgraph_get())
        points=[ob.matrix_world @ Vector(v) for v in ob.bound_box]
        return Vector([min(p[i] for p in points) for i in range(3)]),Vector([max(p[i] for p in points) for i in range(3)])

    def _local_joint(self,name):
        return self.rig.matrix_local @ self.bones[name].head

    def calibrate(self,centers=None,half_stance=.16):
        """Measure metres per cycle from planted ankles. Each phase marks mid-stance in the source."""
        centers=centers if centers is not None else {'RightFoot':0.,'LeftFoot':.5}
        if not 0.<half_stance<.25 or not centers or not all(isfinite(c) for c in centers.values()):
            raise ValueError('Supply finite mid-stance phases and a positive contact interval below half a cycle.')
        anchors={}
        distances=[]
        for joint,c in centers.items():
            self.sample(c-half_stance)
            first=self._local_joint(joint)
            self.sample(c+half_stance)
            last=self._local_joint(joint)
            length=(last.y-first.y)/(2*half_stance)
            if length<=0:raise ValueError('Expected an in-place walk facing local -Y.')
            distances.append(length)
            self.sample(c)
            anchors[joint]=(c,self._local_joint(joint))
        if max(distances)>min(distances)*1.1:raise ValueError('Inconsistent stance intervals.')
        self.stride_length=sum(distances)/len(distances)
        self.anchors=anchors
        self.half_stance=half_stance
        return self.stride_length

    def ground(self,z):
        floor_point=self.bounds()[0].z
        self.root.location.z+=z-floor_point
        bpy.context.view_layer.update()

    def travel(self,cycles,origin,look=(0,0,0)):
        """Follow the action's own weight transfer and correct its support foot in the ground plane."""
        if self.root.parent is not None:raise ValueError('Use an unparented motion root.')
        if self.stride_length is None:self.calibrate()
        self.sample(cycles,look)
        offset=Vector((0,-cycles*self.stride_length,0))
        self.contacts={}
        for joint,(phase,anchor) in self.anchors.items():
            dt=cycles-phase-round(cycles-phase)
            self.contacts[joint]=abs(dt)<=self.half_stance
            if abs(dt)>=.25:continue
            error=anchor+Vector((0,dt*self.stride_length,0))-self._local_joint(joint)
            error.z=0
            u=min(1.,(.25-abs(dt))/(.25-self.half_stance))
            offset+=error*(u*u*(3-2*u))
        self.root.location=Vector(origin)+self.root.matrix_world.to_3x3() @ offset
        bpy.context.view_layer.update()
        self.ground(origin[2])


    def settle_turn(self, joint, amount, radians, ground=0.):
        """Finish an in-place step around its supporting ankle, then look over a shoulder.

        Apply immediately after travel (without look) in the final support phase. Begin
        every sample at the unturned heading. Only the other foot steps around the pivot.
        """
        if not self.contacts.get(joint) or not 0.<=amount<=1. or not isfinite(radians):
            raise ValueError('Settle during support on the named ankle.')
        anchor=self.joint(joint)
        for bone,rest in zip(self.bones,self.neutral):
            bone.matrix_basis=bone.matrix_basis.lerp(rest,amount)
        self.root.rotation_euler.z+=radians
        bpy.context.view_layer.update()
        delta=anchor-self.joint(joint)
        self.root.location+=Vector((delta.x,delta.y,0.))
        bpy.context.view_layer.update()
        self.ground(ground)


def _basis(forward,normal):
    y=Vector(forward).normalized()
    x=y.cross(Vector(normal))
    if x.length<1e-6:raise ValueError('Contact direction and normal must span a plane.')
    x.normalize()
    return Matrix((x,y,x.cross(y))).transposed().to_quaternion()


class Palm:
    """Calibrate an actor's hand in a single reference pose, then keep it on a moving world-space target."""
    def __init__(self,actor,side,offset,forward,normal):
        self.actor=actor
        self.side=side
        self.bone=actor.bones[side+'Hand']
        reference=_basis(forward,normal)
        self.local=reference.inverted() @ Vector(offset)
        self.rotation=reference.inverted() @ self.bone.matrix.to_quaternion()

    def place(self,point,direction,normal,weight=1.,pole=None,arc=0.):
        target=_basis(direction,normal)
        rig=self.actor.rig.matrix_world
        q=rig.to_quaternion().inverted() @ target @ self.rotation
        scale=self.actor.root.matrix_world.to_scale().x
        wrist=Vector(point) - target @ (self.local*scale)
        start=self.actor.joint(self.bone.name)
        original=self.bone.matrix.to_quaternion()
        request=start.lerp(wrist,weight)
        request.z+=4*weight*(1-weight)*arc
        error=self.actor.reach(self.side,request,pole=pole)
        current=self.bone.matrix.to_quaternion()
        self.actor.rotate(self.bone.name,original.slerp(q,weight) @ current.inverted())
        return error


class _WeightedRegion:
    def __init__(self,actor,joint,threshold=.6):
        import numpy as np
        self.actor=actor
        self.joint=joint
        mesh=actor.mesh
        index=mesh.vertex_groups[joint].index
        self.indices=np.array([v.index for v in mesh.data.vertices if
            any(g.group==index and g.weight>threshold for g in v.groups)])
        if not len(self.indices):raise ValueError('A region needs weighted surface vertices.')
        self.cache=np.empty(len(mesh.data.vertices)*3,dtype=np.float32)

    def _surface(self):
        ob=self.actor.mesh.evaluated_get(bpy.context.evaluated_depsgraph_get())
        if self.cache.size!=len(ob.data.vertices)*3:raise ValueError('Use the original skin topology.')
        ob.data.vertices.foreach_get('co',self.cache)
        return ob,self.cache.reshape(-1,3)[self.indices]


class CylindricalGrip(Palm):
    """A corrective hand shape for simplified rigs with hand weights and no phalanges.

    Calibrate after idle(), at unit scale with no parent rotation. Units are metres.
    center is relative to the wrist. The handle axis is forward cross normal.
    thumb_root measures the thumb web along that axis from the center of the grip.
    The hand can then be placed with the same two-bone solver as a flat Palm.
    """
    def __init__(self, actor, side, center, forward, normal, *, radius, thumb_root, finger_depth):
        import numpy as np
        if side not in ('Left','Right') or min(radius,thumb_root,finger_depth)<=0:
            raise ValueError('Use a valid hand and positive handle and knuckle dimensions.')
        if not actor.root.matrix_world.to_3x3().is_identity:
            raise ValueError('Calibrate before rotating or scaling the actor.')
        super().__init__(actor,side,center,forward,normal)
        name=side+'Hand'
        region=_WeightedRegion(actor,name,.5)
        obj,coords=region._surface()
        basis=np.array(_basis(forward,normal).to_matrix())
        origin=np.array(actor.joint(name))+np.array(center)
        world=np.array(obj.matrix_world)
        p=coords@world[:3,:3].T+world[:3,3]
        x,y,z=((p-origin)@basis).T
        sign=1. if side=='Right' else -1.
        def smooth(t):
            u=np.clip(t,0.,1.)
            return u*u*(3.-2.*u)
        # The four fingers roll from the palm to the far side of the handle.
        # Use the measured dorsal and ventral surfaces to retain finger volume.
        R=radius+.5*finger_depth
        theta=np.minimum(3.84,y/R)
        median=-(R+finger_depth*(.45+.64*np.exp(-((y-1.44*R)/(1.6*R))**2)))
        d=np.maximum(radius+.00025,R+.89*(median-z))
        ny=d*np.sin(theta)
        nz=-d*np.cos(theta)
        # Oppose the thumb, crossing the index on the outside.
        thumb=smooth((sign*x-thumb_root)/(.55*finger_depth)+.5)
        tip=smooth((y+.9*R)/(2.9*R))
        phi=np.clip(1.97*tip,0.,2.14)
        dt=np.maximum(radius+.005,1.31*R+.73*(median-z))
        nx=x-sign*.84*R*thumb*tip**2
        ny+=thumb*(-dt*np.sin(phi)-ny)
        nz+=thumb*(-dt*np.cos(phi)-nz)
        blend=smooth((y+R)/R)
        target=np.stack((nx,ny,nz),axis=1)
        delta=blend[:,None]*(target@basis.T+origin-p)
        # Avoid even a shallow penetration where the curled fingers meet the palm.
        posed=(p+delta-origin)@basis
        distance=np.linalg.norm(posed[:,1:],axis=1)
        scale=np.maximum(0.,(radius+.00015)/np.maximum(distance,1e-6)-1.)
        delta+=(posed[:,1:]*scale[:,None])@basis[:,1:].T
        mesh=actor.mesh
        if not mesh.data.shape_keys:
            mesh.shape_key_add(name='Basis',from_mix=False)
        key=mesh.shape_key_add(name=side+' grip',from_mix=False)
        # Express world-space corrections in bind space, including the inverse
        # weighted bone transform for wrist vertices shared by two joints.
        rig=actor.rig.matrix_world
        to_local=rig.inverted()@mesh.matrix_world
        matrices={mesh.vertex_groups[b.name].index:np.array(
            (rig@b.matrix@b.bone.matrix_local.inverted()@to_local).to_3x3())
            for b in actor.bones if b.name in mesh.vertex_groups}
        # Some automatic skins leave forearm weights beyond the wrist, even on
        # fingertips. Transfer just those distal weights to the hand. Otherwise
        # pronation moves a curled fingertip through a held prop.
        transfer=smooth((y+float(self.local.y)-.027)/.03)
        corrections=[]
        for idx,dv,u in zip(region.indices,delta,transfer):
            if dv@dv<1e-14 and u==0:continue
            v=mesh.data.vertices[int(idx)]
            mats={g.group:g.weight for g in v.groups if g.group in matrices and g.weight>0.}
            arm=mesh.vertex_groups.get(side+'ForeArm')
            if u>0. and arm and arm.index in mats:
                a=mesh.vertex_groups[name]
                change=u*mats[arm.index]
                mats[arm.index]-=change
                mats[a.index]+=change
                corrections.append((int(idx),mats[arm.index],mats[a.index]))
            skin=sum(matrices[k]*w for k,w in mats.items())/sum(mats.values())
            key.data[int(idx)].co=v.co+Vector(np.linalg.solve(skin,dv))
        if corrections:
            for index,elbow,fingers in corrections:
                mesh.vertex_groups[name].add([index],fingers,'REPLACE')
                mesh.vertex_groups[side+'ForeArm'].add([index],elbow,'REPLACE')
        self.shape=key
        self.shape.value=1.
        self.radius=radius
        self.region=region
        bpy.context.view_layer.update()

    def radial_gap(self,point,axis):
        """Closest signed radial clearance of the posed hand vertices, in world metres."""
        import numpy as np
        obj,coords=self.region._surface()
        transform=np.array(obj.matrix_world)
        delta=coords@transform[:3,:3].T+transform[:3,3]-np.array(point)
        normal=np.array(Vector(axis).normalized())
        if not normal@normal:raise ValueError('Missing handle axis.')
        d=np.linalg.norm(delta-np.outer(delta@normal,normal),axis=1)
        return float(d.min())-self.radius*self.actor.root.matrix_world.to_scale().x


class BoneAttachment:
    """A rigid accessory modeled over the unposed mesh in actor space.
    Capture evaluated shape once. Keep the root outside the rig, then call sync after
    posing. The parent, shape, child transforms and topology must stay fixed.
    """
    def __init__(self, actor, joint, root):
        import numpy as np
        if root.parent is not None or root.type!='EMPTY':
            raise ValueError('Use an independent empty as the attachment root.')
        self.actor,self.joint,self.root=actor,joint,root
        bone=actor.bones[joint]
        self.rest=bone.bone.matrix_local.inverted() @ actor.rig.matrix_local.inverted()
        bpy.context.view_layer.update()
        self.origin=root.matrix_world.copy()
        inverse=self.origin.inverted()
        parts=[]
        depsgraph=bpy.context.evaluated_depsgraph_get()
        for part in root.children_recursive:
            if part.type not in ('MESH','CURVE','SURFACE'):continue
            ob=part.evaluated_get(depsgraph)
            data=ob.to_mesh()
            try:
                if not len(data.vertices):continue
                v=np.empty(len(data.vertices)*3,dtype=np.float32)
                data.vertices.foreach_get('co',v)
                m=np.asarray(inverse @ ob.matrix_world)
                parts.append(v.reshape(-1,3) @ m[:3,:3].T + m[:3,3])
            finally:ob.to_mesh_clear()
        if not parts:raise ValueError('The attachment has no surface.')
        self.model=np.concatenate(parts)
        self.sync()

    def sync(self):
        actor=self.actor
        self.root.matrix_world=actor.rig.matrix_world @ actor.bones[self.joint].matrix @ self.rest @ self.origin

    def gap(self,point,normal=(0,0,1)):
        import numpy as np
        n=Vector(normal)
        if not isfinite(n.length_squared) or n.length_squared==0:raise ValueError('Missing support normal.')
        n.normalize()
        m=self.root.matrix_world
        local=m.to_3x3().transposed() @ n
        return float((self.model*np.asarray(local)).sum(axis=1).min())+(m.translation-Vector(point)).dot(n)


class SkinSupport(_WeightedRegion):
    """Measure the signed distance of a weighted region from a world-space plane.

    Used for the back of a head on a mattress or the seat of a chair. The normal
    points out of the support. Use a negative distance to allow for soft materials.
    """
    def gap(self,point,normal=(0,0,1)):
        import numpy as np
        ob,points=self._surface()
        n=Vector(normal)
        if not isfinite(n.length_squared) or n.length_squared==0:raise ValueError('Missing support normal.')
        n.normalize()
        local=ob.matrix_world.to_3x3().transposed() @ n
        base=(ob.matrix_world.translation-Vector(point)).dot(n)
        return float((points*np.asarray(local)).sum(axis=1).min())+base

    def settle(self,point,normal=(0,0,1),*,distance=0.,max_shift=.025,attachments=()):
        if not isfinite(distance) or not isfinite(max_shift) or max_shift<0:
            raise ValueError('Provide finite support and a nonnegative shift limit.')
        gap=self.gap(point,normal)
        attachments=tuple(attachments)
        for piece in attachments:
            if piece.actor is not self.actor or piece.joint!=self.joint:
                raise ValueError('The attachment must follow the supported joint.')
            piece.sync()
            gap=min(gap,piece.gap(point,normal))
        if abs(distance-gap)>max_shift:raise ValueError('Outside the support range. Check the pose.')
        self.actor.offset_joint(self.joint,Vector(normal).normalized()*(distance-gap))
        for piece in attachments:piece.sync()
        return gap


class _HandContact(_WeightedRegion):
    def follow(self,side,pole,*,distance=0.,axis=(0,0,1),max_shift=.045,tolerance=.00035):
        """Translate the wrist via IK instead of stretching the fingers or moving the target."""
        if self.joint!=side+'Hand':raise ValueError('Select the side matching the measured hand.')
        actor=self.actor
        axis=Vector(axis).normalized()
        start=actor.joint(self.joint)
        wrist=start.copy()
        for _ in range(5):
            hit=self.closest()
            gap,_,_,normal=hit
            if abs(gap-distance)<=tolerance:return hit
            slope=normal.dot(axis)
            if slope<=.24:raise ValueError('Use an outward approach axis to place the palm.')
            wrist+=axis*((distance-gap)/slope)
            if (wrist-start).length>max_shift:raise ValueError('Outside the contact range. Check the gesture.')
            residual=actor.solve([side+n for n in ('Arm','ForeArm','Hand')],wrist,pole,preserve_end=True)
            if residual>tolerance:raise ValueError('The hand cannot reach its surface target.')
        raise ValueError('Unstable surface contact.')


class SkinContact(_HandContact):
    """Signed distance from a posed, weighted hand to a rigid triangulated surface in metres.

    Use an outward-wound target with uniform scale. Rebuild if its local vertices change.
    """
    def __init__(self,actor,joint,target,threshold=.6):
        from mathutils.bvhtree import BVHTree
        super().__init__(actor,joint,threshold)
        self.target=target
        self.tree=BVHTree.FromObject(target,bpy.context.evaluated_depsgraph_get())

    def closest(self):
        import numpy as np
        ob,points=self._surface()
        world=self.target.matrix_world
        scale=world.to_scale()
        if max(scale)-min(scale)>1e-5 or min(scale)<=0:raise ValueError('Use positive uniform scale.')
        matrix=np.asarray(world.inverted() @ ob.matrix_world)
        pts=points @ matrix[:3,:3].T+matrix[:3,3]
        gap=float('inf')
        for i,p in enumerate(pts):
            q,n,_,d=self.tree.find_nearest(p)
            if (Vector(p)-q).dot(n)<0:d=-d
            if d<gap:
                gap,vertex,closest,normal=d,i,q,n
        return gap*scale.x,world@Vector(pts[vertex]),world@closest,world.to_quaternion() @ normal


class SkinPress(_HandContact):
    """Press a weighted hand onto a deforming open sheet above a support plane.

    Surface distance is measured vertically over the shared XY footprint. An extreme
    occurs at a vertex in a projected face or at the crossing of two projected edges.
    Vertex-only tests miss folds entering a finger between vertices.
    """
    def __init__(self,actor,joint,threshold=.6):
        import numpy as np
        super().__init__(actor,joint,threshold)
        data=actor.mesh.data
        data.calc_loop_triangles()
        lut=np.full(len(data.vertices),-1,dtype=np.int32)
        lut[self.indices]=np.arange(len(self.indices))
        indices=np.empty(len(data.loop_triangles)*3,dtype=np.int32)
        data.loop_triangles.foreach_get('vertices',indices)
        tri=lut[indices.reshape(-1,3)]
        self.faces=tri[(tri>=0).all(axis=1)]
        if not len(self.faces):raise ValueError("The selected region needs triangles.")

    @staticmethod
    def surface(obj):
        import numpy as np
        item=obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
        item.data.calc_loop_triangles()
        vertices=np.empty(len(item.data.vertices)*3,dtype=np.float32)
        item.data.vertices.foreach_get('co',vertices)
        matrix=np.asarray(item.matrix_world)
        world=vertices.reshape(-1,3) @ matrix[:3,:3].T+matrix[:3,3]
        faces=np.empty(len(item.data.loop_triangles)*3,dtype=np.int32)
        item.data.loop_triangles.foreach_get('vertices',faces)
        if not len(faces):raise ValueError("The contact surface needs triangles.")
        return world[faces.reshape(-1,3)]

    def bind(self,surface,floor):
        if not isfinite(floor) or floor>=surface[:,:,2].max():raise ValueError('Use the Z of the supporting plane.')
        self.triangles=surface
        self.floor=floor

    @staticmethod
    def minimum(hand,faces,sheet,floor):
        import numpy as np
        point=hand[np.argmin(hand[:,2])]
        gap=point[2]-floor

        def cross(a,b):
            return a[...,0]*b[...,1]-a[...,1]*b[...,0]
        def update(delta,points,valid):
            nonlocal gap,point
            values=np.where(valid,delta,np.inf)
            i=np.argmin(values)
            value=values.flat[i]
            if value<gap:
                gap=value
                point=points.reshape(-1,3)[i]
        def vertex_face(test,plane,above):
            p=plane[:,:1]
            u=plane[:,1:2]-p
            v=plane[:,2:3]-p
            w=test-p
            denom=cross(u,v)
            valid=np.abs(denom)>1.e-15
            inv=1./np.where(valid,denom,1.)
            a=cross(w,v)*inv
            b=cross(u,w)*inv
            valid=valid & (a>=-1.e-9) & (b>=-1.e-9) & (a+b<=1.+1.e-9)
            z=p[...,2]+a*u[...,2]+b*v[...,2]
            if above:update(test[...,2]-z,test,valid)
            else:
                pts=test.copy()
                pts[...,2]=z
                update(z-test[...,2],pts,valid)

        # A bounded broad phase keeps small hand patches inexpensive on dense cloth.
        h=hand[faces]
        lo,hi=h.min(axis=1),h.max(axis=1)
        low=sheet.min(axis=1)
        high=sheet.max(axis=1)
        sel=(np.all(high[:,:2]>=lo[:,:2].min(axis=0),axis=1) &
             np.all(low[:,:2]<=hi[:,:2].max(axis=0),axis=1))
        ids=np.flatnonzero(sel)
        for start in range(0,len(ids),64):
            js=ids[start:start+64]
            mask=((lo[:,0,None]<=high[js,0]) & (lo[:,1,None]<=high[js,1]) &
                  (hi[:,0,None]>=low[js,0]) & (hi[:,1,None]>=low[js,1]) &
                  (lo[:,2,None]-high[js,2]<gap))
            i,j=np.nonzero(mask)
            if not len(i):continue
            a=h[i]
            b=sheet[js[j]]
            vertex_face(a,b,True)
            vertex_face(b,a,False)
            x=a[:,:,None,:]
            y=b[:,None,:,:]
            u=np.roll(x,-1,axis=1)-x
            v=np.roll(y,-1,axis=2)-y
            denom=cross(u,v)
            valid=np.abs(denom)>1.e-15
            inv=1./np.where(valid,denom,1.)
            t=cross(y-x,v)*inv
            s=cross(y-x,u)*inv
            valid &= (t>=0)&(s>=0)&(t<=1)&(s<=1)
            pts=x+u*t[...,None]
            update(pts[...,2]-y[...,2]-v[...,2]*s,pts,valid)
        return float(gap),Vector(point)

    def closest(self):
        import numpy as np
        item,local=self._surface()
        matrix=np.asarray(item.matrix_world)
        world=local @ matrix[:3,:3].T+matrix[:3,3]
        gap,p=self.minimum(world,self.faces,self.triangles,self.floor)
        return gap,p,p-Vector((0,0,gap)),Vector((0,0,1))
