
import bpy, bmesh, math
from mathutils import Vector
from mathutils.bvhtree import BVHTree
def srgb(hexs):
    h=hexs.lstrip('#'); c=[int(h[i:i+2],16)/255 for i in (0,2,4)]
    return tuple(((x+0.055)/1.055)**2.4 if x>0.04045 else x/12.92 for x in c)
def flat_mat(name,hexc):
    m=bpy.data.materials.get(name) or bpy.data.materials.new(name); m.use_nodes=True; nt=m.node_tree; nt.nodes.clear()
    o=nt.nodes.new('ShaderNodeOutputMaterial'); e=nt.nodes.new('ShaderNodeEmission'); e.inputs[0].default_value=(*srgb(hexc),1); nt.links.new(e.outputs[0],o.inputs[0]); return m
def eye_mat(name,iris='#58c8c0',dark='#16405a',R=0.0140):
    m=bpy.data.materials.get(name) or bpy.data.materials.new(name); m.use_nodes=True; nt=m.node_tree; nt.nodes.clear()
    N=nt.nodes.new; L=nt.links.new
    out=N('ShaderNodeOutputMaterial'); tc=N('ShaderNodeTexCoord'); sep=N('ShaderNodeSeparateXYZ'); L(tc.outputs['Object'],sep.inputs[0])
    def math_(op,a,b=None):
        n=N('ShaderNodeMath'); n.operation=op
        for i,x in enumerate((a,b)):
            if x is None: continue
            if isinstance(x,(int,float)): n.inputs[i].default_value=x
            else: L(x,n.inputs[i])
        return n.outputs[0]
    def dist(cx,cz,sx=1.0,sz=1.0):
        dx=math_('MULTIPLY',math_('SUBTRACT',sep.outputs['X'],cx),1/sx); dz=math_('MULTIPLY',math_('SUBTRACT',sep.outputs['Z'],cz),1/sz)
        return math_('SQRT',math_('ADD',math_('MULTIPLY',dx,dx),math_('MULTIPLY',dz,dz)))
    r=dist(0,0,0.92,1.0)
    def mix(fac,a,b):
        n=N('ShaderNodeMix'); n.data_type='RGBA'; L(fac,n.inputs['Factor'])
        for i,x in ((6,a),(7,b)):
            if isinstance(x,tuple): n.inputs[i].default_value=x
            else: L(x,n.inputs[i])
        return n.outputs[2]
    white=(*srgb('#f7f3f2'),1)
    # iris vertical gradient: dark top -> bright bottom
    g=N('ShaderNodeMapRange'); L(sep.outputs['Z'],g.inputs[0]); g.inputs[1].default_value=-R; g.inputs[2].default_value=R*0.6
    ramp=N('ShaderNodeValToRGB'); cr=ramp.color_ramp
    cr.elements[0].color=(*[min(1,c*1.5+0.05) for c in srgb(iris)],1); cr.elements[1].color=(*srgb(dark),1); e=cr.elements.new(0.45); e.color=(*srgb(iris),1)
    L(g.outputs[0],ramp.inputs[0])
    col=mix(math_('GREATER_THAN',r,R*0.86),ramp.outputs[0],(*[c*0.5 for c in srgb(dark)],1))        # limbal ring
    col=mix(math_('LESS_THAN',dist(0,R*0.05,0.8,1.0),R*0.36),col,(*[c*0.35 for c in srgb(dark)],1))  # pupil
    col=mix(math_('LESS_THAN',dist(-R*0.42,R*0.45,1.0,1.15),R*0.26),col,(1,1,1,1))                  # big highlight
    col=mix(math_('LESS_THAN',dist(R*0.45,-R*0.5),R*0.12),col,(1,1,1,1))                            # small highlight
    col=mix(math_('GREATER_THAN',r,R),col,white)                                                    # sclera
    # lid shadow across the top of the eye
    sh=N('ShaderNodeMapRange'); L(sep.outputs['Z'],sh.inputs[0]); sh.inputs[1].default_value=R*0.75; sh.inputs[2].default_value=R*1.5
    col=mix(sh.outputs[0],col,mix(sh.outputs[0],col,(*srgb('#3a3550'),1)))
    em=N('ShaderNodeEmission'); L(col,em.inputs[0]); L(em.outputs[0],out.inputs[0]); return m
def lid_edges(bvh,cx,cz,x0,x1,n=24,thr=0.012):
    def d(x,z):
        r=bvh.ray_cast(Vector((x,-0.5,z)),Vector((0,1,0))); return r[0] if r[0] else None
    top=[];bot=[]
    for i in range(n+1):
        x=x0+(x1-x0)*i/n
        inside=[z for z in [cz-0.03+k*0.0005 for k in range(120)] if d(x,z) and d(x,z).y>d(x,cz+0.035).y+thr]
        if not inside: top.append(None); bot.append(None); continue
        zt=max(inside); zb=min(inside)
        top.append(d(x,zt+0.0012)); bot.append(d(x,zb-0.0012))
    return top,bot
def strip(name,pts,thick,up,mat,fwd=0.0012):
    """pts: surface points along the stroke; thick(t): height of the strip above each point; up: direction"""
    o=bpy.data.objects.get(name)
    if o: bpy.data.objects.remove(o)
    bm=bmesh.new(); A=[];B=[];F=[];G=[]; n=len(pts)
    for i,p in enumerate(pts):
        t=i/(n-1); th=thick(t)
        a=p+Vector((0,-fwd,0)); b=p+up(t)*th+Vector((0,-fwd-0.0006,0))
        A.append(bm.verts.new(a)); B.append(bm.verts.new(b)); F.append(bm.verts.new(a+Vector((0,0.004,0)))); G.append(bm.verts.new(b+Vector((0,0.004,0))))
    for i in range(n-1):
        bm.faces.new((A[i],A[i+1],B[i+1],B[i])); bm.faces.new((B[i],B[i+1],G[i+1],G[i])); bm.faces.new((F[i],A[i],B[i],G[i])) if i==0 else None
        bm.faces.new((A[i+1],A[i],F[i],F[i+1]))
    bmesh.ops.recalc_face_normals(bm,faces=bm.faces)
    me=bpy.data.meshes.new(name); bm.to_mesh(me); bm.free(); me.materials.append(mat)
    o=bpy.data.objects.new(name,me); bpy.context.scene.collection.objects.link(o); return o
def build_eyes(h):
    me=h.data; bvh=BVHTree.FromPolygons([v.co for v in me.vertices],[p.vertices[:] for p in me.polygons])
    x0,x1,z0,z1=bpy.context.scene['eyeOpen']; cx=(x0+x1)/2-0.003; cz=(z0+z1)/2
    lash=flat_mat('M_Lash','#2a1c24'); brow=flat_mat('M_Brow3D','#5a4a78'); em=eye_mat('M_Eye3D')
    made=[]
    for sx,suf in ((1,'L'),(-1,'R')):
        n='Eyeball_'+suf; o=bpy.data.objects.get(n)
        if o: bpy.data.objects.remove(o)
        bpy.ops.mesh.primitive_uv_sphere_add(radius=0.030,segments=32,ring_count=16,location=(sx*cx,-0.1135,cz-0.001))
        o=bpy.context.active_object; o.name=n; o.scale=(0.74,0.42,0.74); o.rotation_euler=(0,0,sx*0.12); o.data.materials.append(em); bpy.ops.object.shade_smooth(); made.append(o)
    top,bot=lid_edges(bvh,cx,cz,x0-0.004,x1+0.004)
    tp=[p for p in top if p]; bp=[p for p in bot if p]
    def mirror(pts,sx): return [Vector((p.x*sx,p.y,p.z)) for p in pts]
    for sx,suf in ((1,'L'),(-1,'R')):
        # upper lash: thicker toward the outer corner, with a flick past it
        ext=tp+[tp[-1]+Vector((0.004,0.003,0.002)),tp[-1]+Vector((0.009,0.007,0.006))]
        made.append(strip('LashUp_'+suf,mirror(ext,sx),lambda t:0.0012+0.0045*min(1,t*1.4)**1.2*(1-max(0,(t-0.86)/0.14))**0.8,lambda t:Vector((0,0,1)),lash))
        lo=bp[len(bp)//2:]
        made.append(strip('LashLo_'+suf,mirror(lo,sx),lambda t:-0.0011*math.sin(math.pi*t)**0.6,lambda t:Vector((0,0,1)),lash,fwd=0.0008))
        # brow: arc above the eye, projected to the face
        pts=[]
        for i in range(17):
            t=i/16; x=(x0-0.004)+(x1+0.006-(x0-0.004))*t; z=z1+0.014+0.006*math.sin(math.pi*t**0.8)-0.004*t
            r=bvh.ray_cast(Vector((x,-0.5,z)),Vector((0,1,0))); pts.append(r[0])
        made.append(strip('Brow3D_'+suf,mirror(pts,sx),lambda t:0.0006+0.0032*min(1,t/0.15)**0.5*(1-t)**0.8,lambda t:Vector((0,0,1)),brow))
    rig=bpy.data.objects.get('Rig')
    for o in made:
        o.parent=rig; o.parent_type='BONE'; o.parent_bone='head'; o.matrix_world=o.matrix_world
    return made
