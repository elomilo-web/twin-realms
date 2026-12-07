
import bpy, bmesh
from mathutils import Vector
def ss(e0,e1,x):
    t=max(0,min(1,(x-e0)/(e1-e0))); return t*t*(3-2*t)
def ball(p,c,r): return 1-ss(0,r,(p-c).length)
def relax(bm,W,iters,k=0.5):
    for it in range(iters):
        new={}
        for v,w in W.items():
            avg=sum((e.other_vert(v).co for e in v.link_edges),Vector())/len(v.link_edges)
            new[v]=v.co.lerp(avg,k*w)
        for v,c in new.items(): v.co=c
def anime_face(h):
    bm=bmesh.new(); bm.from_mesh(h.data)
    E=Vector(bpy.context.scene['eyeL'][:3])
    mid=[v for v in bm.verts if abs(v.co.x)<0.003 and v.co.y<-0.09 and 1.45<v.co.z<1.66]
    NT=min([v for v in mid if 1.53<v.co.z<1.585],key=lambda v:v.co.y).co.copy()
    lipl=[v for v in bm.verts if abs(v.co.x)<0.004 and NT.z-0.06<v.co.z<NT.z-0.015 and v.co.y<-0.10]
    MZ=NT.z-0.036
    info={'nose':tuple(NT),'eye':tuple(E)}
    # B) nose smaller
    base=Vector((0,NT.y+0.016,NT.z+0.004))
    for v in bm.verts:
        p=v.co
        if p.y>-0.08: continue
        w=ball(p,NT+Vector((0,0.006,0.004)),0.034)
        if w>0:
            if p.y<base.y: p.y=p.y+(base.y-p.y)*0.50*w
            p.x*=1-0.35*w
    # C) muzzle flatter
    MC=Vector((0,NT.y+0.012,MZ))
    for v in bm.verts:
        p=v.co
        if p.y>-0.05: continue
        w=ball(p,MC,0.050)
        p.y+=0.0065*w
    # A) relax nose sides / cheek hollows (front-facing skin only)
    bm.normal_update(); W={}
    for v in bm.verts:
        p=v.co
        if p.y>-0.08 or abs(p.x)>0.06 or v.normal.y>-0.25: continue
        w=max(ball(p,Vector((0.024,NT.y+0.022,NT.z-0.004)),0.030),ball(p,Vector((-0.024,NT.y+0.022,NT.z-0.004)),0.030))
        w*=ss(MZ+0.008,MZ+0.016,p.z)
        if w>0.01: W[v]=w
    relax(bm,W,8,0.45)
    # tiny sharp tip back on
    for v in bm.verts:
        b=ball(v.co,Vector((0,NT.y+0.009,NT.z+0.001)),0.011)
        if b>0 and v.co.y<-0.1: v.co.y-=0.004*b
    # D) bigger eyes
    for v in bm.verts:
        p=v.co
        if p.y>-0.06 or p.z<1.5: continue
        sx=1 if p.x>0 else -1; c=Vector((E.x*sx,E.y,E.z))
        r=((p.x-c.x)**2+(p.z-c.z)**2)**.5
        w=1-ss(0.016,0.0335,r)
        if w<=0: continue
        p.x=c.x+(p.x-c.x)*(1+0.18*w)
        p.z=c.z+(p.z-c.z)*(1+0.45*w)-0.002*w
    bm.to_mesh(h.data); bm.free(); h.data.update()
    return info
