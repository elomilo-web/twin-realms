
import bpy, bmesh, math
from mathutils import Vector
def decal(bvh,h,name,cx,cz,width,height,mat,mirror=False,offset=0.0010,res=14,yaw=0.0,pitch=0.0):
    ob=bpy.data.objects.get(name)
    if ob: bpy.data.objects.remove(ob)
    S=bvh.ray_cast(Vector((cx,-0.6,cz)),Vector((0,1,0)))[0]
    right=Vector((math.cos(yaw),math.sin(yaw),0)); fwd=Vector((-math.sin(yaw),math.cos(yaw),0))
    up=Vector((0,0,1)); fwd=(fwd*math.cos(pitch)+up*math.sin(pitch)).normalized(); up=right.cross(fwd).normalized()*-1
    if up.z<0: up=-up
    bm=bmesh.new(); uvl=bm.loops.layers.uv.new(); grid=[]
    for j in range(res+1):
        row=[]
        for i in range(res+1):
            u=i/res; v=j/res
            p=S+right*((u-0.5)*width)+up*((v-0.5)*height)-fwd*0.08
            hit=bvh.ray_cast(p,fwd,0.3)
            q=(hit[0]+hit[1]*offset) if hit[0] else p+fwd*0.08
            row.append((bm.verts.new(q),(1-u if mirror else u,v)))
        grid.append(row)
    for j in range(res):
        for i in range(res):
            vs=[grid[j][i],grid[j][i+1],grid[j+1][i+1],grid[j+1][i]]
            f=bm.faces.new([x[0] for x in vs])
            for l,(vv,uv) in zip(f.loops,vs): l[uvl].uv=uv
    me2=bpy.data.meshes.new(name); bm.to_mesh(me2); bm.free()
    ob=bpy.data.objects.new(name,me2); bpy.context.scene.collection.objects.link(ob)
    me2.materials.append(mat)
    for p in me2.polygons: p.use_smooth=True
    me2.update()
    n=me2.polygons[len(me2.polygons)//2].normal
    if n.dot(fwd)>0:
        bm=bmesh.new(); bm.from_mesh(me2); bmesh.ops.reverse_faces(bm,faces=bm.faces); bm.to_mesh(me2); bm.free()
    ob.parent=h
    return ob
