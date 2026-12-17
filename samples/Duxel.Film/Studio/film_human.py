"""Studio example. Bind Blender Studio's *two connected body meshes* to the same animated skeleton.

The topology and the vertex landmarks below are specific to Human Base Meshes
1.4.1. All controls are in metres in the space of the rig. No operator-based
automatic weighting is used. A different topology needs its own landmark map.
"""
import bpy
from mathutils import Matrix, Vector as V, Quaternion as Q
from math import pi, sin, cos, exp, sqrt
from film_rig import Rig, transform, two_bone


def ramp(x,a,b):
    u=max(0.,min(1.,(x-a)/(b-a)))
    return u*u*(3.-2.*u)


def fall(x,c,d):
    return exp(-((x-c)/d)**2)


def quat(v):
    if isinstance(v,Q): return v
    from mathutils import Euler
    return Euler(v).to_quaternion()


def basis(start,end):
    return V((0,0,-1)).rotation_difference(end-start) @ Q((1,0,0),pi)


def base_meshes(path):
    names=['Studio.GEO-body_'+k+'_stylized' for k in ('female','male')]
    missing=[n for n in names if n not in bpy.data.meshes]
    if missing:
        with bpy.data.libraries.load(str(path),link=False) as (source,target):
            if set(missing)-set(source.meshes):
                raise ValueError('Use the data-only Actors.blend made by prepare_cast.py.')
            target.meshes=missing
    meshes=[bpy.data.meshes[n] for n in names]
    for m in meshes:
        if len(m.vertices)!=12502 or len(m.polygons)!=12500:
            raise ValueError('Unexpected body topology.')
    return meshes


class Anatomy:
    """Preserve the connected neck, lips, ears, hands and fingers of the source."""
    def __init__(self, source, name, parent, *, mix=0., head_size=1.24, build=1., height=1.,
                 jaw=1., chest=1., arm=1., soft=0., brow=0., neck_length=0., profile=None):
        f,m=base_meshes(source)
        self.head_size=head_size
        self.mix=mix
        self.landmarks=[v.co.copy() for v in f.vertices]
        self.eye_origin=V((0.,-.026,1.472)).lerp(V((0.,-.033,1.639)),mix)
        self.eye_center=V((.04733,-.080404,1.463278)).lerp(V((.040658,-.0843265,1.630014)),mix)
        self.eye_center=(self.eye_center-self.eye_origin)*head_size
        scale=V((build,build,height/(1+.129*mix)))
        def body(female,male):
            return V(female).lerp(V(male),mix)*scale
        self.hip=body((0,-.009,.786),(0,.002,.841))
        self.shoulder=body((.14,.012,1.201),(.194,.018,1.345))
        self.elbow=self.shoulder+arm*(body((.249,.016,1.035),(.331,.032,1.113))-self.shoulder)
        self.wrist=self.shoulder+arm*(body((.324,-.017,.886),(.403,.001,.932))-self.shoulder)
        self.socket=body((.081,-.009,.786),(.084,.002,.841))
        self.knee=body((.077,-.027,.438),(.093,.003,.456))
        self.ankle=body((.073,.005,.081),(.10,.013,.087))
        self.neck=body((0.,-.005,1.261),(0.,0.,1.430))
        self.head=self.neck+V((0,-.024,.197*head_size/1.19+neck_length))
        self.eye_radius=.0384*head_size
        self.jaw_width=jaw
        body_data=f.copy()
        body_data.name='Skin.'+name
        self.xyz=[]
        self.binding=[]
        for v,orig,other in zip(body_data.vertices,self.landmarks,m.vertices):
            x,y,z=orig
            side=-1 if x<0 else 1
            hand=self.side(side)
            p=body(orig,other.co)
            arm_weight=self.arm_region(orig)
            if arm_weight:
                base=self.reflect(self.shoulder,side)
                p+=arm_weight*(arm-1.)*(p-base)
            if z>1.25:
                h=orig.lerp(other.co,mix)-self.eye_origin
                h*=head_size
                h.x*=1.+(jaw-1.)*ramp(z,1.437,1.345)
                h.y+=brow*fall(z,1.493,.027)*ramp(-y,.04,.11)
                h.y-=soft*fall(z,1.41,.052)*fall(abs(x),.073,.029)*ramp(-y,.052,.105)
                if profile is not None:h=profile(h,orig)
                p=p.lerp(self.head+h,ramp(z,1.266,1.325))
                if profile and z<1.334:
                    p.x*=1-.23*fall(z,1.294,.036)
                    p.y*=1-.16*fall(z,1.293,.026)
            elif .85<z<1.19 and arm_weight<.5:
                p.y*=1+(chest-1)*fall(z,1.1,.08)
            v.co=p
            self.xyz.append(p)
            self.binding.append(self.weights(orig,arm_weight,hand))
        body_data.update()
        self.mesh=bpy.data.objects.new(name+' / continuous skin',body_data)
        bpy.context.scene.collection.objects.link(self.mesh)
        self.mesh.data.polygons.foreach_set('use_smooth',[True]*len(body_data.polygons))
        layout={
           'Hips':(None,transform(self.hip),.175),
           'Chest':('Hips',transform(self.hip),self.neck.z-self.hip.z),
           'Neck':('Chest',transform(self.neck),.10),
           'Head':('Neck',transform(self.head),.12)}
        for s in (-1,1):
            side=self.side(s)
            for names,centers,anchor in [
                (('UpperArm','Forearm','Hand'),(self.shoulder,self.elbow,self.wrist),'Chest'),
                (('Thigh','Shin','Foot'),(self.socket,self.knee,self.ankle),'Hips')]:
                aa,bb,cc=(self.reflect(x,s) for x in centers)
                one,two,three=(n+side for n in names)
                layout[one]=(anchor,transform(aa,basis(aa,bb)),(bb-aa).length)
                layout[two]=(one,transform(bb,basis(bb,cc)),(cc-bb).length)
                layout[three]=(two,transform(cc),.096)
        self.rig=Rig(name,parent,layout)
        self.rig.skin(self.mesh,lambda i,p:self.binding[i])
        self.mesh.modifiers.new('Skin smoothing','SUBSURF').render_levels=1
        self.controls={}
        self.expression_keys()

    @staticmethod
    def side(s):
        return '.L' if s>0 else '.R'

    @staticmethod
    def reflect(p,s):
        return V((p.x*s,p.y,p.z))

    @staticmethod
    def arm_region(f):
        x,y,z=f
        if z<.69 or z>1.27:return 0.
        limit=.177-.056*ramp(z,1.035,1.17)
        return ramp(abs(x),limit-.025,limit+.023)*ramp(z,1.269,1.233)

    @staticmethod
    def weights(f,region,side):
        x,y,z=f
        if z>1.215:
            if z>1.278:
                h=ramp(z,1.278,1.326)
                return {'Neck':1-h,'Head':h}
            if not region:
                portion=ramp(z,1.218,1.275)
                return {'Neck':portion,'Chest':1-portion}
        if region>0:
            hand=ramp(z,.914,.855)
            lower=ramp(z,1.10,.967)
            return {'Chest':1.-region,'UpperArm'+side:region*(1.-lower),
                    'Forearm'+side:region*(lower-hand),'Hand'+side:region*hand}
        if z>=.806:
            torso=ramp(z,.806,1.015)
            return {'Chest':torso,'Hips':1-torso}
        leg=ramp(z,.806,.69)
        shin=ramp(z,.501,.372)
        foot=ramp(z,.131,.061)
        return {'Hips':1-leg,'Thigh'+side:leg-shin,'Shin'+side:shin-foot,'Foot'+side:foot}

    def deform(self, i, hips, trunk, neck, head, hands, feet):
        """Set one world-space pose. Each hand or foot is a (point,rotation) pair."""
        hips_t=transform(hips)
        chest=transform(hips,quat(trunk))
        neck_p=chest @ (self.neck-self.hip)
        neck_t=transform(neck_p,quat(neck))
        head_p=neck_t @ (self.head-self.neck)
        head_t=transform(head_p,quat(head))
        frames={'Hips':hips_t,'Chest':chest,'Neck':neck_t,'Head':head_t}
        for s in (-1,1):
            side=self.side(s)
            for arm in (True,False):
                if arm:
                    parts=('UpperArm','Forearm','Hand')
                    start=chest @ (self.reflect(self.shoulder,s)-self.hip)
                    target,rotation=hands[s][:2]
                    pole=V(hands[s][2]) if len(hands[s])>2 else V((.18*s,.72,-.89))
                else:
                    parts=('Thigh','Shin','Foot')
                    start=hips_t @ (self.reflect(self.socket,s)-self.hip)
                    target,rotation=feet[s][:2]
                    pole=V(feet[s][2]) if len(feet[s])>2 else V((.073*s,-1.,0))
                one,two,three=(part+side for part in parts)
                b,c=two_bone(start,target,pole,self.rig.layout[one][2],self.rig.layout[two][2])
                frames[one]=transform(start,basis(start,b))
                frames[two]=transform(b,basis(b,c))
                frames[three]=transform(c,quat(rotation))
        self.rig.pose(frames)
        self.controls=frames
        return frames

    def expression_keys(self):
        """Move eyelid and lip loops, not detached mouth or eyelid meshes."""
        self.mesh.shape_key_add(name='Basis')
        self.shut=self.mesh.shape_key_add(name='Closed eyelids')
        self.arc=self.mesh.shape_key_add(name='Corneal arc')
        self.smile=self.mesh.shape_key_add(name='Cheek raise')
        self.say=self.mesh.shape_key_add(name='Jaw down')
        self.smile.slider_min=-1.
        # Topological lip bands. Moving the lower half together keeps the oral cavity attached.
        adjacency=[set() for _ in self.xyz]
        for edge in self.mesh.data.edges:
            a,b=edge.vertices
            adjacency[a].add(b); adjacency[b].add(a)
        inner=[808,734,736,732,733,738,731,735,729,739,730,728,737,727,
               807,7056,7066,7057,7059,7068,7058,7064,7060,7067,7062,7061,7065,7063]
        def distances(indices):
            d={q:0 for q in indices}
            for _ in range(12):
                for q,v in list(d.items()):
                    for k in adjacency[q]:
                        d[k]=min(d.get(k,100),v+1)
            return d
        bottom=distances(inner[:7]+inner[22:])
        top=distances(inner[8:21])
        self.lip={}
        self.lids={}
        for i,(src,p) in enumerate(zip(self.landmarks,self.xyz)):
            x,y,z=src
            if z<1.305:continue
            x=abs(x)
            if 1.408<z<1.516 and x>.008 and x<.099 and y<-.067:
                eye=self.reflect(self.eye_center,1 if p.x>0 else -1)
                local=p-self.head-eye
                edge=ramp(x,.015,.033)*ramp(x,.093,.075)*ramp(-y,.076,.101)
                vert=ramp(z,1.405,1.444)*ramp(z,1.51,1.476)
                cut=(-.0045-.004*sin(pi*(x-.027)/.055))*self.head_size
                offset=local.z-cut
                h=(1.0-ramp(abs(offset),.012*self.head_size,.039*self.head_size))
                if local.z>-.003:
                    h=ramp(z,1.505,1.475)
                amount=edge*vert
                local.z-=offset*min(1.055,amount*h*1.065)
                radius=self.eye_radius+.00165
                if local.x**2+local.z**2<radius**2:
                    depth=-sqrt(radius**2-local.x**2-local.z**2)
                    local.y=min(local.y,depth)
                end=self.head+eye+local
                self.shut.data[i].co=end
                # Linear blend shapes cut across the cornea. For a chord A->B the
                # missing squared radius at t is t(1-t)|B-A|². Restore this along
                # the local outward axis with a second, parabolic morph.
                start=p-self.head-eye
                front=min(-local.y,-start.y)
                if front>0 and start.z>local.z:
                    shift=(end-p).length_squared/(8*max(radius*.45,front))
                    self.arc.data[i].co=p+V((0,-shift*ramp(front,.009,.022),0))
                self.lids[i]=amount
            if z<1.435 and x<.114 and y<-.052:
                delta=bottom.get(i,100)-top.get(i,100)
                lip=min(bottom.get(i,100),top.get(i,100))
                if lip<=4:self.lip[i]=(delta,lip)
                amount=fall(x,.033,.021)*fall(z,1.379,.021)*ramp(-y,.079,.117)
                lift=fall(x,.063,.026)*fall(z,1.41,.026)*ramp(-y,.07,.111)
                self.smile.data[i].co=p+V((.0042*amount*(1 if p.x>0 else -1),-.003*lift,
                                            .016*amount+.004*lift))
                lower=(.95 if delta<0 else (.18 if not delta else -.09)) if lip<=7 else ramp(z,1.379,1.346)*.65
                strength=ramp(x,.045,.014)*ramp(z,1.409,1.392)*ramp(-y,.052,.114)
                self.say.data[i].co=p+V((0.,.0035*lower*strength,-.022*lower*strength))
        self.lash_ids=(1913,438,333,427,1928,329,335,390,327,626,446,337,331,486,339,708,326,361,810)
        self.other_lash_ids=(8127,6767,6662,6756,8141,6658,6664,6719,6656,6955,6775,6666,6660,6815,6668,7037,6655,6690,7101)

    def lash_arc(self,side):
        ids=self.lash_ids if side>0 else self.other_lash_ids
        return [self.arc.data[i].co-self.xyz[i] for i in ids]

    def express(self,blink,smile,open_jaw):
        self.shut.value=blink
        self.arc.value=4*blink*(1-blink)
        self.smile.value=smile
        self.say.value=open_jaw
