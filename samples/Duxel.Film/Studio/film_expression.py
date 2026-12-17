"""Build facial blend shapes from reference landmarks on a clothed, UV-mapped character.

Landmarks are in a local front orthographic view. Preserve UVs, normalized armature weights,
and a shared facial topology when the pose and the expression are animated together.
"""
import bpy
import bmesh
import numpy as np
from mathutils import Vector


def smooth(u):
    u=np.clip(u,0.,1.)
    return u*u*(3.-2.*u)


def face_plane(actor,scale,origin):
    mesh=actor.mesh
    transform=actor.rig.matrix_local @ mesh.matrix_local
    head=actor.rig.matrix_local @ actor.rig.data.bones['Head'].head_local
    mat=transform.to_3x3()
    def coords():
        pts=np.empty(len(mesh.data.vertices)*3,dtype=np.float32)
        mesh.data.vertices.foreach_get('co',pts)
        world=pts.reshape((-1,3)) @ np.array(mat).T + np.array(transform.translation-head)
        return pts.reshape((-1,3)), origin[0]+scale*world[:,0], origin[1]-scale*world[:,2], -world[:,1]*scale
    return coords, np.array(mat.inverted()).T / scale


class Expression:
    def __init__(self,actor,eyes,lips,*,scale=1000,origin=(0.,0.),refine=2,enamel=True):
        mesh=actor.mesh
        if mesh.data.shape_keys:raise ValueError('Generate the facial basis before other shapes.')
        if not 0<=refine<=4 or scale<=0:raise ValueError('Invalid subdivision or reference scale.')
        bpy.context.view_layer.update()
        coords,inverse=face_plane(actor,scale,origin)
        base,x,y,depth=coords()
        xl,yl,rx,curve=lips
        if refine:
            region=(abs(x-xl)<rx*1.36)&(abs(y-yl)<rx*.52)
            for cx,cy,dx,dy,slant in eyes:
                region|=(abs(x-cx)<dx*1.3)&(abs(y-cy)<dy*2.5)
            region&=depth>scale*.052
            bm=bmesh.new()
            try:
                bm.from_mesh(mesh.data)
                edges=[e for e in bm.edges if all(region[v.index] for v in e.verts)]
                bmesh.ops.subdivide_edges(bm,edges=edges,cuts=refine,use_grid_fill=True)
                bm.to_mesh(mesh.data)
            finally:bm.free()
            mesh.data.update()
            base,x,y,depth=coords()
        mesh.shape_key_add(name='Basis',from_mix=False)
        self.keys={}
        def shape(name,u,v,w):
            move=np.stack((u,-w,-v),axis=1)
            values=np.ascontiguousarray(base+move@inverse,dtype=np.float32)
            key=mesh.shape_key_add(name=name,from_mix=False)
            key.data.foreach_set('co',values.ravel())
            self.keys[name]=key
        zero=np.zeros_like(x)
        front=smooth((depth/scale-.045)/.021)
        close=zero.copy()
        soften=zero.copy()
        lift=zero.copy()
        for cx,cy,dx,dy,slant in eyes:
            edge=(x-cx)/dx
            offset=y-cy-slant*edge
            fade=smooth((1.22-abs(edge))/.33)
            amount=smooth((2.48-abs(offset)/dy)/1.34)*fade*front
            # The upper lid travels further. Fitting a low-order surface to the surrounding
            # skin prevents the ocular bulge from protruding through a closed lid.
            z=offset/dy
            ring=(abs(edge)<1.22)&(abs(z)<2.25)&(edge*edge+z*z>1.43)&(front>.95)
            if ring.sum()<8:raise ValueError('Too few vertices beside the eye.')
            basis=np.stack([1+zero,edge,z,edge*z,edge**2,z**2],axis=1)
            coeff=np.linalg.lstsq(basis[ring],depth[ring],rcond=None)[0]
            line=dy*(.17+.30*np.clip(1-edge*edge,0.,1.))
            close+=(line-.94*offset)*amount
            surface=coeff[0]+coeff[1]*edge+coeff[2]*line/dy+coeff[3]*edge*line/dy+coeff[4]*edge**2+coeff[5]*(line/dy)**2
            soften+=np.clip(surface-depth,-7.,7.)*amount
            lift-=dy*.52*np.exp(-((edge+.2*np.sign(cx-xl))/1.06)**4-((z+2.68)/1.22)**2)*front
        shape('Blink',zero,close,soften)
        shape('Lift',zero,lift,zero)
        u=(x-xl)/rx
        v=(y-yl)+curve*np.minimum(1.5,u*u)
        corner=front*np.exp(-((abs(u)-.84)/.49)**2-(v/(rx*.68))**2)
        shape('Smile',np.sign(u)*corner*rx*.097,-corner*rx*.14,corner*rx*.021)
        lower=smooth((v/rx+.048)/.1)*smooth((rx*2.26-v)/rx)
        jaw=front*np.exp(-(u/1.48)**4)
        width=smooth((1.-abs(u))/.56)
        aperture=width*front
        shape('Speech',-u*aperture*3.,jaw*lower*(9.+7.*width)-.06*lift,
              -jaw*lower*2.-aperture*np.exp(-(v/3.)**2)*5.)
        lip=front*np.exp(-(u/1.32)**4-(v/(rx*.47))**2)
        shape('Round',-u*lip*rx*.217,zero,lip*rx*.082)

        self.parts=Accents(self,actor,x,y,depth,base,inverse,eyes,lips,enamel).strips
        for name in ('Smile','Lift'):
            self.keys[name].slider_min=-1.
        for ob in self.parts:
            for key in ob.data.shape_keys.key_blocks[1:]:
                key.slider_min=self.keys[key.name].slider_min

    def pose(self,*,blink=0.,brow=0.,smile=0.,jaw=0.,rounding=0.):
        for name,value in zip(('Blink','Lift','Smile','Speech','Round'),(blink,brow,smile,jaw,rounding)):
            self.keys[name].value=max(self.keys[name].slider_min,min(1.,value))
        for part in self.parts:
            for key in part.data.shape_keys.key_blocks[1:]:
                key.value=self.keys[key.name].value


def _face_color(color):
    values=[int(color[i:i+2],16)/255 for i in (0,2,4)]
    return tuple(((v+.055)/1.055)**2.4 if v>.04045 else v/12.92 for v in values)+(1.,)


class Iris:
    """A pair of eye materials bound to the rest surface of a textured, single-mesh face.

    Uses the same front-view calibration as Expression. Attribute interpolation keeps
    the wet surface, limbal ring and lid shadow attached to a posed head. The iris moves
    independently of the head within the aperture. For Blender plate rendering only.
    """
    def __init__(self,actor,eyes,*,scale,origin,radius,depth_min,sclera,colors,convergence=.08):
        if len(eyes)!=2 or len(colors)!=5 or min(scale,radius,depth_min)<=0:
            raise ValueError('Provide both eye apertures and five iris colors.')
        mesh=actor.mesh.data
        if len(mesh.materials)!=1:raise ValueError('Use one skin atlas for the whole face.')
        _,x,y,depth=face_plane(actor,scale,origin)[0]()
        info=np.zeros((len(x),3),dtype=np.float32)
        info[:,2]=-100.
        # Measure the opening in rest space, following the natural slant on each side.
        for j,(cx,cy,rx,ry,slant) in enumerate(eyes):
            t=(x-cx)/rx
            u=y-cy-t*slant
            mask=(abs(t)<1.55)&(abs(u)<2.4*ry)&(depth>depth_min*scale)
            border=np.maximum(0.,1.-np.minimum(t*t,1.))**.65
            upper=ry*.887*border
            lower=ry*.966*np.maximum(0.,1.-t*t)**.86
            d=np.minimum(np.minimum(upper+u,lower-u),rx*(.99-abs(t)))
            info[mask,0]=(x[mask]-cx)/radius-(1. if j==0 else -1.)*convergence
            info[mask,1]=u[mask]/radius
            info[mask,2]=d[mask]
        tag=mesh.attributes.new('Iris reference','FLOAT_VECTOR','POINT')
        tag.data.foreach_set('vector',info.ravel())
        tr=mesh.materials[0].node_tree
        nodes=tr.nodes
        new=nodes.new
        def connect(v,port):
            if isinstance(v,str):port.default_value=_face_color(v)
            elif isinstance(v,(float,int,tuple)):port.default_value=v
            else:tr.links.new(v,port)
        def math(op,a,b=0.):
            m=new('ShaderNodeMath');m.operation=op
            connect(a,m.inputs[0]);connect(b,m.inputs[1])
            return m.outputs[0]
        def mix(r,a,b,op='MIX'):
            m=new('ShaderNodeMixRGB');m.blend_type=op
            connect(r,m.inputs[0]);connect(a,m.inputs[1]);connect(b,m.inputs[2])
            return m.outputs[0]
        def ramp(value,stops):
            m=new('ShaderNodeValToRGB')
            connect(value,m.inputs[0])
            for i,(r,c) in enumerate(stops):
                e=m.color_ramp.elements[i] if i<2 else m.color_ramp.elements.new(r)
                e.position=r
                e.color=_face_color(c)
            return m.outputs[0]
        def split(v):
            m=new('ShaderNodeSeparateXYZ');connect(v,m.inputs[0])
            return list(m.outputs)
        data=new('ShaderNodeAttribute')
        data.attribute_name=tag.name
        _,vertical,edge=split(data.outputs['Vector'])
        displace=new('ShaderNodeVectorMath')
        displace.operation='SUBTRACT'
        connect(data.outputs['Vector'],displace.inputs[0])
        self.offset=displace.inputs[1]
        px,py,_=split(displace.outputs[0])
        def distance(x,y):
            a=math('SUBTRACT',px,x);b=math('SUBTRACT',py,y)
            return math('SQRT',math('ADD',math('MULTIPLY',a,a),math('MULTIPLY',b,b)))
        r=distance(0.,0.)
        pupil,hazel,amber,limbus,rim=colors
        tint=ramp(r,[(0,pupil),(.55,pupil),(.60,hazel),(.72,amber),(.904,hazel),(.954,limbus),(1.,limbus)])
        # Rounded refracting edge and reflected sky in the upper half of the cornea.
        ball=mix(math('MULTIPLY',math('SUBTRACT',r,.932),19.),tint,sclera)
        shadow=math('MULTIPLY',math('ADD',vertical,.95),1.07)
        tone=mix(shadow,mix(.86,ball,rim,'MULTIPLY'),ball)
        glow=math('MULTIPLY',math('SUBTRACT',.55,py),.16)
        tone=mix(glow,tone,'55698c','ADD')
        for cx,cy,size in ((-.276,-.348,.18),(.315,-.19,.078)):
            tone=mix(math('MULTIPLY',math('SUBTRACT',size,distance(cx,cy)),37.),tone,'fff4df')
        cover=math('MULTIPLY',math('ADD',edge,.86),.52)
        shader=nodes['Principled BSDF']
        base=shader.inputs['Base Color']
        connect(mix(cover,base.links[0].from_socket,tone),base)
        shine=shader.inputs['Roughness']
        if shine.links:connect(mix(cover,shine.links[0].from_socket,(.48,.48,.48,1.)),shine)
        # The old baked iris also leaves a highlight in tangent space. Use the
        # smooth corneal surface across the new opening rather than that relief.
        normal=shader.inputs['Normal']
        if normal.links:
            geom=new('ShaderNodeNewGeometry')
            connect(mix(cover,normal.links[0].from_socket,geom.outputs['Normal']),normal)
        specular=shader.inputs['Specular IOR Level']
        level=float(specular.default_value)
        connect(mix(cover,(level,level,level,1.),(.12,.12,.12,1.)),specular)
        if shader.inputs['Metallic'].links:
            metal=shader.inputs['Metallic']
            connect(mix(cover,metal.links[0].from_socket,(0.,0.,0.,1.)),metal)
        self.set()

    def set(self,horizontal=0.,vertical=0.):
        """Offsets measured in iris radii, positive right/down in the actor's front view."""
        if not (-.84<=horizontal<=.84 and -.58<=vertical<=.58):
            raise ValueError('Eye target outside the calibrated opening.')
        self.offset.default_value=(horizontal,vertical,0.)


class Accents:
    """Small skinned strips for the lid margin, mouth cavity, upper incisors and tongue."""
    def __init__(self,expression,actor,x,y,d,base,inverse,eyes,lips,enamel):
        from mathutils.bvhtree import BVHTree
        from mathutils.geometry import barycentric_transform
        geo=actor.mesh.data
        # Only cast rays against the facial surface, so hair on the back of the head cannot be hit.
        lo,hi=min(p[1]-p[3]*1.6 for p in eyes),lips[1]+lips[2]*.5
        keep=(y>=lo-22)&(y<=hi+22)&(d>30)&(abs(x-lips[0])<150)
        ids=np.flatnonzero(keep)
        lookup=np.full(len(x),-1,dtype=np.int32)
        lookup[ids]=np.arange(len(ids))
        tri=np.empty(len(geo.loop_triangles)*3,dtype=np.int32)
        geo.loop_triangles.foreach_get('vertices',tri)
        sel=lookup[tri.reshape(-1,3)]
        subset=sel[(sel>=0).all(axis=1)]
        points=np.stack([x,y,d],axis=1)[ids]
        tree=BVHTree.FromPolygons(points.tolist(),subset.tolist(),all_triangles=True)
        xyz=[Vector(p) for p in points]
        sources={}
        def sample(u,v):
            pos,_,j,_=tree.ray_cast((u,v,500.),(0,0,-1))
            if pos is None:raise ValueError(f'Landmark off surface at {u:.2f} {v:.2f}.')
            corners=subset[j]
            weights=barycentric_transform(pos,*(xyz[k] for k in corners),Vector((1,0,0)),Vector((0,1,0)),Vector((0,0,1)))
            return ids[corners],np.array(weights)
        for key in expression.keys.values():
            buf=np.empty(base.size,dtype=np.float32)
            key.data.foreach_get('co',buf)
            sources[key.name]=(buf.reshape(-1,3)-base)
        self.strips=[]
        def strip(name,color,num,func,controls):
            # Each cross section contains top, centre and bottom vertices. Each follows its own
            # location and weights on the original skin. The raised edge gives a side profile.
            bindings=[]
            pts=[]
            poses={key:[] for key in controls}
            faces=[]
            for j in range(num+1):
                t=2*j/num-1
                x0,y0=func(t,None,0)[:2]
                indices,w=sample(x0,y0)
                p=w @ base[indices]
                offsets={key:w @ sources[key][indices] for key in controls}
                for m in (-1,0,1):
                    def place(key):
                        xx,yy,lift=func(t,key,m)
                        return p+np.array([xx-x0,-lift,y0-yy]) @ inverse
                    n=len(pts)
                    pts.append(place(None))
                    bindings.append(indices[np.argmax(w)])
                    for key in controls:
                        poses[key].append(place(key)+offsets[key])
                    if m!=-1 and j>0:faces.append((n-4,n-3,n,n-1))
            data=bpy.data.meshes.new(name)
            data.from_pydata(pts,[],faces)
            data.polygons.foreach_set('use_smooth',[True]*len(faces))
            data.update()
            mat=bpy.data.materials.new(name)
            mat.diffuse_color=_face_color(color)
            mat.use_nodes=True
            bs=mat.node_tree.nodes['Principled BSDF']
            bs.inputs['Base Color'].default_value=mat.diffuse_color
            bs.inputs['Roughness'].default_value=.63
            bs.inputs['Specular IOR Level'].default_value=.13
            data.materials.append(mat)
            ob=bpy.data.objects.new(name,data)
            bpy.context.scene.collection.objects.link(ob)
            ob.parent=actor.rig
            ob.matrix_basis=actor.mesh.matrix_basis.copy()
            for k,vertex in enumerate(bindings):
                for group in geo.vertices[int(vertex)].groups:
                    tag=actor.mesh.vertex_groups[group.group].name
                    slot=ob.vertex_groups.get(tag) or ob.vertex_groups.new(name=tag)
                    slot.add([k],group.weight,'REPLACE')
            ob.modifiers.new('Follow face','ARMATURE').object=actor.rig
            ob.shape_key_add(name='Basis',from_mix=False)
            for tag,coords in poses.items():
                target=ob.shape_key_add(name=tag,from_mix=False)
                target.data.foreach_set('co',np.asarray(coords,dtype=np.float32).ravel())
            self.strips.append(ob)

        for cx,cy,dx,dy,slant in eyes:
            def edge(t,key,m):
                r=max(.018,1.-t*t)**.58
                h=cy+slant*t-dy*.815*r
                return cx+dx*.95*t,h+m*r*(1.78 if key=='Blink' else 1.02),1.34+.37*(1-abs(m))
            strip('Lid margin','562c2c',34,edge,('Blink','Lift'))
        cx,cy,width,curve=lips
        for title,col,extent,center,height,rise in [
                ('Oral cavity','491923',.82,0.,7.25,1.60),
                ('Upper enamel','d2b497',.637,-3.38,2.79,2.13),
                ('Tongue','8c404b',.597,4.76,1.99,2.25)]:
            if title=='Upper enamel' and not enamel:continue
            def inside(t,key,m):
                r=max(.018,1.-t*t)**.72
                y0=cy-curve*(t*extent)**2
                if key=='Speech':
                    # Teeth disappear behind the vermilion during small openings.
                    arch=(center+m*height)*r
                    if title=='Upper enamel':
                        arch-=.57*t*t+.29*abs(np.sin(t*8.))
                    return cx+width*t*extent,y0+arch,rise+4.37+.25*(1-abs(m))
                return cx+width*t*extent,y0+(.38*r if title=='Oral cavity' else .01)*m,.79 if title=='Oral cavity' else -.93
            strip(title,col,34,inside,('Speech','Round','Smile'))
