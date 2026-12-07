
import bpy, math, random, bmesh
from mathutils import Vector
ns={}; exec(bpy.data.texts['hairgen'].as_string(),ns); HairGen=ns['HairGen']
random.seed(7)
h=bpy.data.objects['Human']
H=HairGen(h,(bpy.data.objects['Capelet'],bpy.data.objects['Collar']))
C=Vector((0,-0.03,1.605))
def scalp(az,el,off=0.003):
    d=Vector((math.sin(az)*math.cos(el),-math.cos(az)*math.cos(el),math.sin(el)))
    r=H.bvh.ray_cast(C+d*0.4,-d)
    return r[0]+r[1]*off, r[1]
def horiz(az): return Vector((math.sin(az),-math.cos(az),0))
R=math.radians
N=30
for i in range(N):
    az=-math.pi+2*math.pi*(i+0.5)/N + random.uniform(-0.03,0.03)
    a=abs(math.degrees(((az+math.pi)%(2*math.pi))-math.pi))
    root,n=scalp(az,R(74))
    d0=(horiz(az)+Vector((0,0,-0.2))).normalized()
    if a<56:
        continue
    elif a<100:
        L=random.uniform(0.34,0.42)
        pts,nr=H.path(root,d0,L,0.016,0.02,grav=0.9,steps=34,hug_z=1.56,out=0.0,push=Vector((0,0.5,0)))
        H.clump(pts,nr,0.034,0.012,taper=1.0)
    else:
        L=random.uniform(0.66,0.74)
        pts,nr=H.path(root,d0,L,0.020,0.02,grav=0.9,steps=44,hug_z=1.50,out=0.0,push=Vector((0,0.6,0)))
        H.clump(pts,nr,0.042,0.014,taper=0.95)
for i in range(14):
    az=R(100)+R(160)*(i+0.5)/14
    root,n=scalp(az,R(35))
    pts,nr=H.path(root,horiz(az)*0.3+Vector((0,0,-1)),random.uniform(0.55,0.63),0.012,0.02,grav=0.9,steps=36,hug_z=1.48,out=0.0,push=Vector((0,0.6,0)))
    H.clump(pts,nr,0.042,0.014,taper=0.95)
for sx in (1,-1):
    for j,(el,L,w) in enumerate(((R(45),0.42,0.018),(R(32),0.36,0.015))):
        az=sx*R(70+10*j)
        root,n=scalp(az,el)
        pts,nr=H.path(root,Vector((sx*0.05,-0.5,-1)),L,0.012,0.012,grav=1.0,steps=34,hug_z=1.50,out=0.0,push=Vector((0,-0.5,0)))
        H.clump(pts,nr,w,0.006,taper=1.0)
# bangs: two overlapping layers, uneven lengths, tips sweeping to the side
for layer,(cnt,el,wid) in enumerate(((12,R(77),0.036),(9,R(71),0.030))):
    for i in range(cnt):
        az=R(-60)+R(120)*(i+0.5)/cnt+random.uniform(-0.05,0.05)+layer*R(4)
        root,n=scalp(az,el)
        dz=math.degrees(az)
        L=0.115+0.03*random.random()-0.012*layer+0.02*(abs(dz)/60)
        sweep=Vector((-0.25 if dz>0 else 0.25,0,0))*(0.4+0.6*abs(dz)/60)
        d0=(horiz(az)+Vector((0,0,-0.25))).normalized()
        pts,nr=H.path(root,d0,L,0.011+0.003*layer,0.014,grav=0.12,steps=24,hug_z=1.585,hug_nz=-0.9)
        # sideways sweep on the lower half
        pts=[p+sweep*max(0,(k/(len(pts)-1))-0.4)**1.5*0.05 for k,p in enumerate(pts)]
        H.clump(pts,nr,wid*random.uniform(0.9,1.15),0.010,taper=1.1)
for sx in (-1,1):
    az=R(8*sx); root,n=scalp(az,R(78))
    pts,nr=H.path(root,(horiz(az)+Vector((0,0,-0.2))).normalized(),0.16,0.013,0.014,grav=0.1,steps=26,hug_z=1.57,hug_nz=-0.95)
    pts=[p+Vector((-sx*0.012,0,0))*(k/(len(pts)-1))**2 for k,p in enumerate(pts)]
    H.clump(pts,nr,0.016,0.006,taper=1.0)
root,n=scalp(0.12,R(84),0.0)
pts=[root+Vector((0.006*math.sin(t*3),-0.055*math.sin(t*1.9)+0.0*t,0.05*math.sin(t*2.6))) for t in [i/14 for i in range(15)]]
H.clump(pts,[Vector((0,0,1))]*15,0.007,0.003,taper=1.0)
# scalp cap: the body's skull pushed out, so no skin shows between locks
for v in h.data.vertices:
    p=v.co; d=p-C; el=math.degrees(math.asin(max(-1,min(1,d.z/max(d.length,1e-6)))))
    az=math.degrees(math.atan2(d.x,-d.y))
    lim=42 if abs(az)<55 else (5 if abs(az)<100 else -25)
    if d.length<0.16 and el>lim and p.z>1.47:
        pass
hair=H.build('Hair',[])
print(len(hair.data.vertices))
