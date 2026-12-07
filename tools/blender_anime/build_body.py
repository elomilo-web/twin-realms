
import bpy, bmesh, importlib, os
from mathutils import Vector
def ss(e0,e1,x):
    t=max(0,min(1,(x-e0)/(e1-e0))); return t*t*(3-2*t)
def build_body():
    for n in ('Body','Rig'):
        o=bpy.data.objects.get(n)
        if o: bpy.data.objects.remove(o)
    bpy.ops.mpfb.create_human()
    h=bpy.context.active_object; h.name='Body'
    HP=importlib.import_module('bl_ext.user_default.mpfb.entities.objectproperties').HumanObjectProperties
    ts=importlib.import_module('bl_ext.user_default.mpfb.services.targetservice').TargetService
    for k,v in {'gender':0.0,'age':0.47,'muscle':0.3,'weight':0.2,'proportions':1.0,'height':0.6,'cupsize':0.72,'firmness':0.95,'asian':0.6,'caucasian':0.4,'african':0.0}.items(): HP.set_value(k,v,entity_reference=h)
    ts.reapply_macro_details(h)
    T={'torso/measure-waist-circ-decr':1.0,'torso/measure-shoulder-dist-decr':0.7,'torso/measure-underbust-circ-decr':0.6,'torso/torso-muscle-pectoral-decr':0.5,
    'stomach/stomach-tone-incr':0.4,'hip/hip-scale-horiz-incr':0.15,'buttocks/buttocks-volume-incr':0.2,
    'neck/measure-neck-circ-decr':1.0,'neck/measure-neck-height-incr':0.6,
    'head/head-invertedtriangular':0.9,'head/head-age-decr':0.55,'head/head-scale-horiz-incr':0.3,'head/head-back-scale-depth-incr':0.3,
    'chin/chin-triangle':0.8,'chin/chin-width-decr':0.8,'chin/chin-bones-decr':0.8,'chin/chin-prominent-decr':0.3,'chin/chin-height-decr':0.5,
    'nose/nose-scale-horiz-decr':0.6,'nose/nose-scale-vert-decr':0.5,'nose/nose-scale-depth-decr':0.8,'nose/nose-volume-decr':0.6,'nose/nose-hump-decr':0.5,'nose/nose-point-up':0.4,'nose/nose-nostrils-width-decr':0.6,
    'mouth/mouth-scale-horiz-decr':0.8,'mouth/mouth-upperlip-volume-decr':0.9,'mouth/mouth-lowerlip-volume-decr':0.7,'mouth/mouth-scale-depth-decr':0.5,'mouth/mouth-laugh-lines-out':1.0,'mouth/mouth-philtrum-volume-decr':0.6,'mouth/mouth-trans-backward':0.6,
    'cheek/l-cheek-bones-decr':0.8,'cheek/r-cheek-bones-decr':0.8,'cheek/l-cheek-volume-incr':0.6,'cheek/r-cheek-volume-incr':0.6,'cheek/l-cheek-inner-incr':0.5,'cheek/r-cheek-inner-incr':0.5,
    'eyes/l-eye-scale-incr':1.0,'eyes/r-eye-scale-incr':1.0,'eyes/l-eye-height2-incr':1.0,'eyes/r-eye-height2-incr':1.0,'eyes/l-eye-bag-decr':1.0,'eyes/r-eye-bag-decr':1.0,'eyes/l-eye-trans-down':0.4,'eyes/r-eye-trans-down':0.4,
    'forehead/forehead-nubian-decr':0.5,'forehead/forehead-scale-vert-incr':0.3,
    'breast/nipple-size-decr':1.0,'breast/nipple-point-decr':1.0,'breast/breast-trans-up':0.4,'breast/breast-dist-decr':0.2,
    'ears/l-ear-scale-decr':0.5,'ears/r-ear-scale-decr':0.5}
    base=importlib.import_module('bl_ext.user_default.mpfb.services.locationservice').LocationService.get_mpfb_data('targets')
    for k,v in T.items(): ts.load_target(h,os.path.join(base,k+'.target.gz'),weight=v,name=k.split('/')[1])
    bpy.context.view_layer.objects.active=h
    h.shape_key_add(name='mix',from_mix=True); co=[d.co.copy() for d in h.data.shape_keys.key_blocks['mix'].data]; h.shape_key_clear()
    for v,c in zip(h.data.vertices,co): v.co=c
    HIP=0.867
    for v in h.data.vertices:
        p=v.co.copy(); arm=abs(p.x)>0.19 and p.z>0.85
        if not arm:
            w=ss(0.93,1.03,p.z)*(1-ss(1.08,1.20,p.z)); p.x*=1-0.16*w; p.y=-0.01+(p.y+0.01)*(1-0.06*w)
            w2=ss(1.05,1.12,p.z)*(1-ss(1.16,1.24,p.z))
            if p.y>-0.06: p.x*=1-0.05*w2
        if abs(p.x)>0.40 and 0.8<p.z<1.15:
            w=ss(0.40,0.44,abs(p.x)); c=Vector((0.426*(1 if p.x>0 else -1),-0.17,0.994)); p=p.lerp(c+(p-c)*0.90,w)
        if p.z<0.10:
            w=1-ss(0.06,0.10,p.z); sx=1 if p.x>0 else -1; c=Vector((0.158*sx,-0.019,0.0)); p=p.lerp(Vector((c.x+(p.x-c.x)*0.9,c.y+(p.y-c.y)*0.88,p.z)),w)
        w=ss(1.40,1.46,p.z)
        if w>0 and abs(p.x)<0.14:
            c=Vector((0,-0.02,1.43)); d=p-c; p=p.lerp(c+Vector((d.x*1.16,d.y*1.10,d.z*1.12)),w)
        if p.z<HIP: p.z*=1.11
        else: p.z+=HIP*0.11
        v.co=p
    bi=h.vertex_groups['body'].index
    top=max(v.co.z for v in h.data.vertices if any(e.group==bi for e in v.groups)); k=1.70/top
    for v in h.data.vertices: v.co*=k
    h.data.update()
    hs=importlib.import_module('bl_ext.user_default.mpfb.services.humanservice').HumanService
    rig=hs.add_builtin_rig(h,'game_engine_with_breast',import_weights=True); rig.name='Rig'
    def grp(name):
        g=h.vertex_groups[name].index; return [v.co.copy() for v in h.data.vertices if any(e.group==g and e.weight>0.5 for e in v.groups)]
    p=grp('helper-l-eye'); c=sum(p,Vector())/len(p); bpy.context.scene['eyeL']=list(c)+[max((q-c).length for q in p)]
    bm=bmesh.new(); bm.from_mesh(h.data); dl=bm.verts.layers.deform.active
    gs=[h.vertex_groups[n].index for n in ('HelperGeometry','JointCubes')]
    bmesh.ops.delete(bm,geom=[v for v in bm.verts if any(g in v[dl] and v[dl][g]>0.5 for g in gs)],context='VERTS')
    bm.to_mesh(h.data); bm.free()
    h.modifiers.remove(h.modifiers['Hide helpers'])
    for p in h.data.polygons: p.use_smooth=True
    rig.hide_viewport=True
    return h
