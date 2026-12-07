
import bpy, bmesh, math, random
from mathutils import Vector
def build_hair(seed=11):
    ns={}; exec(bpy.data.texts['hairgen'].as_string(),ns); HairGen=ns['HairGen']
    random.seed(seed)
    body=bpy.data.objects['Body']; rig=bpy.data.objects['Rig']
    H=HairGen(body)
    C=Vector((0,-0.03,1.60)); R=math.radians
    def scalp(az,el,off=0.004):
        d=Vector((math.sin(az)*math.cos(el),-math.cos(az)*math.cos(el),math.sin(el)))
        r=H.bvh.ray_cast(C+d*0.4,-d); return r[0]+r[1]*off
    def horiz(az): return Vector((math.sin(az),-math.cos(az),0))
    bm=bmesh.new(); recs=[]      # (vert, chain name or None, t)
    def clump(pts,nrm,w,th,chain=None,ring=8,taper=1.0,free_from=0.0):
        for it in range(4):
            pts=[pts[0]]+[(pts[i-1]+pts[i]*2+pts[i+1])/4 for i in range(1,len(pts)-1)]+[pts[-1]]
        n=len(pts); rings=[]
        for i,p in enumerate(pts):
            t=i/(n-1); tang=(pts[min(i+1,n-1)]-pts[max(i-1,0)]).normalized()
            nn=nrm[i]-tang*nrm[i].dot(tang)
            if nn.length<1e-5: nn=Vector((0,-1,0))
            nn.normalize(); side=tang.cross(nn).normalized()
            prof=max(0.0,1-t**(2.6/taper))**0.8*(0.8+0.2*math.sin(math.pi*min(1,t*1.5)))
            r=[]
            for k in range(ring):
                a=2*math.pi*k/ring; ca=math.cos(a); sa=math.sin(a)
                v=bm.verts.new(p+side*w*prof*ca+nn*th*prof*(sa if sa>0 else sa*0.5)); r.append(v); recs.append((v,chain,t,free_from))
            rings.append(r)
        for i in range(n-1):
            for k in range(ring): bm.faces.new((rings[i][k],rings[i][(k+1)%ring],rings[i+1][(k+1)%ring],rings[i+1][k]))
        bm.faces.new(list(reversed(rings[0]))); bm.faces.new(rings[-1])
        return pts
    chains={}
    # bangs: 2 layers of thick chunks, swept, no bones (they ride the head) except the two long front locks
    for layer,(cnt,el,wid) in enumerate(((7,R(74),0.034),(6,R(66),0.030))):
        for i in range(cnt):
            az=R(-58)+R(116)*(i+0.5)/cnt+random.uniform(-0.04,0.04)+layer*R(5); dz=math.degrees(az)
            root=scalp(az,el,0.012); L=0.105+0.03*random.random()+0.02*abs(dz)/58-0.01*layer
            pts,nr=H.path(root,(horiz(az)+Vector((0,0,-0.25))).normalized(),L,0.014+0.004*layer,0.016,grav=0.12,steps=20,hug_z=1.60,hug_nz=-0.9)
            sweep=Vector((-0.3 if dz>0 else 0.3,0,0))*(0.3+0.7*abs(dz)/58)
            pts=[p+sweep*max(0,k/(len(pts)-1)-0.35)**1.5*0.06 for k,p in enumerate(pts)]
            clump(pts,nr,wid*random.uniform(0.9,1.1),0.012,None,taper=1.15)
    # face-framing front locks (bones)
    for sx in (1,-1):
        root=scalp(sx*R(64),R(48),0.012)
        pts,nr=H.path(root,Vector((sx*0.05,-0.5,-1)),0.36,0.014,0.014,grav=1.0,steps=30,hug_z=1.52,push=Vector((0,-0.4,0)))
        chains['hair_front_'+('l' if sx>0 else 'r')]=clump(pts,nr,0.022,0.010,'hair_front_'+('l' if sx>0 else 'r'),free_from=0.35)
    # sides + back: big chunks
    N=13
    for i in range(N):
        az=R(70)+R(220)*(i+0.5)/N+random.uniform(-0.03,0.03)
        a=abs(math.degrees(((az+math.pi)%(2*math.pi))-math.pi))
        root=scalp(az,R(72),0.014); d0=(horiz(az)+Vector((0,0,-0.2))).normalized()
        L=0.42 if a<105 else random.uniform(0.66,0.74)
        pts,nr=H.path(root,d0,L,0.022,0.022,grav=0.9,steps=40,hug_z=1.53 if a<105 else 1.49,push=Vector((0,0.5,0)))
        name='hair_back_%02d'%i
        chains[name]=clump(pts,nr,0.046,0.016,name,taper=0.9,free_from=0.30)
    # under layer to fill the back (follows the neighbouring back chain)
    for i in range(8):
        az=R(105)+R(150)*(i+0.5)/8
        root=scalp(az,R(32),0.010)
        pts,nr=H.path(root,horiz(az)*0.3+Vector((0,0,-1)),random.uniform(0.5,0.58),0.014,0.02,grav=0.9,steps=30,hug_z=1.48,push=Vector((0,0.5,0)))
        name='hair_under_%02d'%i
        chains[name]=clump(pts,nr,0.05,0.016,name,taper=0.9,free_from=0.15)
    # ahoge
    root=scalp(0.1,R(86),0.0)
    pts=[root+Vector((0.006*math.sin(t*3),-0.05*math.sin(t*1.9),0.045*math.sin(t*2.6))) for t in [i/12 for i in range(13)]]
    clump(pts,[Vector((0,0,1))]*13,0.007,0.003,None)
    # scalp cap with volume
    bmb=bmesh.new(); bmb.from_mesh(body.data); bmb.normal_update(); keep=[]
    for v in bmb.verts:
        d=v.co-C
        if d.length>0.17 or v.co.z<1.44: continue
        el=math.degrees(math.asin(max(-1,min(1,d.z/d.length)))); az=abs(math.degrees(math.atan2(d.x,-d.y)))
        lim=42 if az<52 else (10 if az<98 else -35)
        if el>lim: keep.append(v)
    ks=set(keep); m={}
    for v in keep: m[v]=bm.verts.new(v.co+v.normal*0.014); recs.append((m[v],None,0,0))
    for f in bmb.faces:
        if all(v in ks for v in f.verts): bm.faces.new([m[v] for v in f.verts])
    bmb.free()
    bmesh.ops.recalc_face_normals(bm,faces=bm.faces)
    for n in ('Hair3D',):
        o=bpy.data.objects.get(n)
        if o: bpy.data.objects.remove(o)
    idx={v:i for i,v in enumerate(bm.verts)}
    data=[(idx[v],c,t,ff) for v,c,t,ff in recs]
    me=bpy.data.meshes.new('Hair3D'); bm.to_mesh(me); bm.free()
    for p in me.polygons: p.use_smooth=True
    hair=bpy.data.objects.new('Hair3D',me); bpy.context.scene.collection.objects.link(hair)
    me.materials.append(bpy.data.materials['Toon_Hair']); me.materials.append(bpy.data.materials['Outline_Hair'])
    # bones: 4 per chain, on the free part of each lock
    rig.hide_viewport=False; bpy.context.view_layer.objects.active=rig; bpy.ops.object.mode_set(mode='EDIT')
    eb=rig.data.edit_bones
    for b in [b for b in eb if b.name.startswith('hair_')]: eb.remove(b)
    NB=4; segs={}
    for name,pts in chains.items():
        ff=0.35 if 'front' in name else (0.30 if 'back' in name else 0.15)
        n=len(pts); i0=int(ff*(n-1)); ks=[i0+round((n-1-i0)*k/NB) for k in range(NB+1)]
        parent=eb['head']; segs[name]=[]
        for k in range(NB):
            b=eb.new('%s_%d'%(name,k+1)); b.head=pts[ks[k]]; b.tail=pts[ks[k+1]]; b.parent=parent; b.use_connect=(k>0); parent=b
            segs[name].append((ks[k]/(n-1),ks[k+1]/(n-1)))
    bpy.ops.object.mode_set(mode='OBJECT')
    vg={}
    def g(n):
        if n not in vg: vg[n]=hair.vertex_groups.new(name=n)
        return vg[n]
    for i,c,t,ff in data:
        if c is None: g('head').add([i],1.0,'REPLACE'); continue
        sg=segs[c]
        if t<=sg[0][0]:
            w=max(0.0,1-(sg[0][0]-t)/0.08) if sg[0][0]>0 else 1.0
            if w<1: g('head').add([i],1-w,'REPLACE')
            if w>0: g(c+'_1').add([i],w,'REPLACE')
            continue
        for k,(a,b) in enumerate(sg):
            if t<=b or k==len(sg)-1:
                u=(t-a)/max(b-a,1e-6)
                if k+1<len(sg) and u>0.6:
                    w2=(u-0.6)/0.8; g(c+'_%d'%(k+1)).add([i],1-w2,'REPLACE'); g(c+'_%d'%(k+2)).add([i],w2,'REPLACE')
                else: g(c+'_%d'%(k+1)).add([i],1.0,'REPLACE')
                break
    hair.parent=rig; am=hair.modifiers.new('Armature','ARMATURE'); am.object=rig
    s=hair.modifiers.new('Outline','SOLIDIFY'); s.thickness=-0.0016; s.use_flip_normals=True; s.use_rim=False; s.material_offset=1; s.offset=1
    rig.hide_viewport=True
    return hair,len(chains)
