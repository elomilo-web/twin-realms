
import bpy, bmesh, math, random
from mathutils import Vector
from mathutils.bvhtree import BVHTree
def ss(e0,e1,x):
    t=max(0,min(1,(x-e0)/(e1-e0))); return t*t*(3-2*t)
class HairGen:
    def __init__(s,body,extra=()):
        V=[];P=[]
        for ob in (body,)+tuple(extra):
            me=ob.data; o=len(V)
            V+= [ob.matrix_world@v.co for v in me.vertices]; P+=[[i+o for i in p.vertices] for p in me.polygons]
        s.bvh=BVHTree.FromPolygons(V,P)
        s.bm=bmesh.new()
    def path(s,root,d0,length,off0=0.004,off1=0.010,grav=0.6,steps=28,curl=0.0,push=Vector((0,0,0)),gstart=0.25,hug_z=1.50,hug_nz=-0.35,out=0.0):
        pts=[]; nrm=[]; p=root.copy(); d=d0.normalized(); stp=length/steps; hugging=True
        for i in range(steps+1):
            t=i/steps
            off=off0 if hugging else off1
            loc,n,_,dist=s.bvh.find_nearest(p)
            if loc is None: n=Vector((0,-1,0))
            else:
                side=(p-loc).dot(n)
                if hugging and p.z>hug_z and n.z>hug_nz:
                    p=loc+n*off
                elif side<0 or dist<off:
                    p=loc+n*off
                if hugging and (p.z<=hug_z or n.z<=hug_nz): hugging=False
            pts.append(p.copy()); nrm.append(n.copy())
            if hugging and loc is not None:
                tang=d-n*d.dot(n)
                down=Vector((0,0,-1))-n*(-n.z)
                tdir=(tang.normalized() if tang.length>1e-5 else d)
                d=(tdir*(1-grav*0.3)+ (down.normalized() if down.length>1e-5 else tdir)*grav*0.3).normalized()
            else:
                g=grav*ss(gstart,1.0,t)+0.4
                outv=Vector((p.x,p.y-0.0,0)); outv=outv.normalized()*out if outv.length>1e-5 else Vector()
                d=(d+Vector((0,0,-1))*g+push*0.2+outv*0.1).normalized()
            if curl: d=(d+Vector((math.cos(t*6),math.sin(t*6),0))*curl*0.1).normalized()
            p=p+d*stp
        return pts,nrm
    def clump(s,pts,nrm,w,th,ring=8,tip=0.0,taper=1.2,flat_out=True,root_w=1.0):
        n=len(pts); rings=[]
        for it in range(4):
            pts=[pts[0]]+[(pts[i-1]+pts[i]*2+pts[i+1])/4 for i in range(1,len(pts)-1)]+[pts[-1]]
            nrm=[nrm[0]]+[(nrm[i-1]+nrm[i]*2+nrm[i+1]).normalized() for i in range(1,len(nrm)-1)]+[nrm[-1]]
        for i,p in enumerate(pts):
            t=i/(n-1)
            tang=(pts[min(i+1,n-1)]-pts[max(i-1,0)]).normalized()
            nn=nrm[i]-tang*nrm[i].dot(tang)
            if nn.length<1e-5: nn=Vector((0,-1,0))
            nn.normalize(); side=tang.cross(nn).normalized()
            prof=max(0.0,1-t**(2.4/taper))**0.85*(0.82+0.18*math.sin(math.pi*min(1,t*1.6)))
            prof=max(prof,tip)
            ww=w*prof*(root_w if t<0.05 else 1); tt=th*prof
            r=[]
            for k in range(ring):
                a=2*math.pi*k/ring
                # lens shaped: flatter on the scalp side
                ca=math.cos(a); sa=math.sin(a)
                r.append(s.bm.verts.new(p+side*ww*ca+nn*tt*(sa if sa>0 else sa*0.6)))
            rings.append(r)
        for i in range(n-1):
            for k in range(ring):
                a,b=rings[i][k],rings[i][(k+1)%ring]; c,d=rings[i+1][(k+1)%ring],rings[i+1][k]
                s.bm.faces.new((a,b,c,d))
        s.bm.faces.new(list(reversed(rings[0])))
        s.bm.faces.new(rings[-1])
    def build(s,name,mats):
        o=bpy.data.objects.get(name)
        if o: bpy.data.objects.remove(o)
        bmesh.ops.recalc_face_normals(s.bm,faces=s.bm.faces)
        me=bpy.data.meshes.new(name); s.bm.to_mesh(me); s.bm.free()
        for m in mats: me.materials.append(m)
        for p in me.polygons: p.use_smooth=True
        ob=bpy.data.objects.new(name,me); bpy.context.scene.collection.objects.link(ob)
        return ob
