
import bpy, bmesh, math
from mathutils import Vector
def ring_r(bvh,z,cx,cy,n):
    out=[]
    for i in range(n):
        a=2*math.pi*i/n; d=Vector((math.sin(a),-math.cos(a),0))
        r=bvh.ray_cast(Vector((cx,cy,z))+d*0.4,-d,0.5)
        out.append((r[0]-Vector((cx,cy,z))).length if r[0] else 0.15)
    return out
def mkobj(name,bm,mats,ol=0.0018,thick=0.0015):
    o=bpy.data.objects.get(name)
    if o: bpy.data.objects.remove(o)
    bm.faces.ensure_lookup_table()
    m=bpy.data.meshes.new(name); bm.to_mesh(m); bm.free()
    o=bpy.data.objects.new(name,m); bpy.context.scene.collection.objects.link(o)
    for x in mats: m.materials.append(x)
    for p in m.polygons: p.use_smooth=True
    if thick: s=o.modifiers.new('Thick','SOLIDIFY'); s.thickness=thick; s.offset=1
    s2=o.modifiers.new('Outline','SOLIDIFY'); s2.thickness=-ol; s2.use_flip_normals=True; s2.use_rim=False; s2.material_offset=1; s2.offset=1
    return o
def outward(bm,cx,cy):
    bm.faces.ensure_lookup_table(); f=bm.faces[0]; c=f.calc_center_median()
    if f.normal.dot(Vector((c.x-cx,c.y-cy,0)))<0: bmesh.ops.reverse_faces(bm,faces=bm.faces)
def band(bvh,name,z0,z1,cx,cy,off,mat,n=72,off1=None):
    r0=ring_r(bvh,z0,cx,cy,n); r1=ring_r(bvh,z1,cx,cy,n); off1=off if off1 is None else off1
    bm=bmesh.new(); A=[];B=[]
    for i in range(n):
        a=2*math.pi*i/n
        A.append(bm.verts.new((cx+math.sin(a)*(r0[i]+off),cy-math.cos(a)*(r0[i]+off),z0)))
        B.append(bm.verts.new((cx+math.sin(a)*(r1[i]+off1),cy-math.cos(a)*(r1[i]+off1),z1)))
    for i in range(n): bm.faces.new((A[i],A[(i+1)%n],B[(i+1)%n],B[i]))
    outward(bm,cx,cy)
    return mkobj(name,bm,[mat,bpy.data.materials['Outline_Dark']],thick=0.003)
