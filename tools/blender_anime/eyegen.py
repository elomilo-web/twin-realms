
import bpy, numpy as np
def srgb(hexs):
    h=hexs.lstrip('#'); return np.array([int(h[i:i+2],16)/255 for i in (0,2,4)])
N=512
def stroke(u,v,curve,u0,u1,thick,aa):
    t=np.clip((u-u0)/(u1-u0),0,1)
    hw=thick(t)*np.where((u>=u0)&(u<=u1),1,0)
    d=np.abs(v-curve)-hw
    return np.clip(0.5-d/aa,0,1)*(hw>0)
def topf(u):
    t=np.clip((u-0.07)/0.86,0,1); return 0.31+0.40*np.sin(np.pi*t**0.8)**0.65+0.04*t
def eye_tex(name, iris_hex, iris_dark_hex, lash_hex='#2b1b20'):
    y,x=np.mgrid[0:N,0:N]; u=(x+.5)/N; v=(y+.5)/N
    aa=1.5/N; cov=lambda d: np.clip(0.5-d/aa,0,1)
    U0,U1=0.07,0.93
    t=np.clip((u-U0)/(U1-U0),0,1); ins=(u>U0)&(u<U1)
    top=topf(u)
    bot=0.31-0.12*np.sin(np.pi*t**1.1)**0.85+0.04*t
    sc_a=cov(np.where(ins,np.maximum(v-top,bot-v),1))
    white=srgb('#fbf8f7'); shadow=srgb('#d6c8d2')
    col=(shadow+(white-shadow)*np.clip((top-v)/0.12,0,1)[...,None])*sc_a[...,None]; a=sc_a.copy()
    cx,cy,rx,ry=0.50,0.43,0.225,0.29
    r=np.sqrt(((u-cx)/rx)**2+((v-cy)/ry)**2)
    ia=cov((r-1)*rx)*sc_a
    ic=srgb(iris_hex); idk=srgb(iris_dark_hex)
    g=np.clip((v-(cy-ry))/(2*ry),0,1)[...,None]
    iris=ic+(idk-ic)*np.clip(g*1.3-0.15,0,1)**0.9
    iris=iris*(1-0.30*np.clip((r[...,None]-0.85)/0.15,0,1))
    glow=np.exp(-(((u-cx)/0.17)**2+((v-(cy-0.16))/0.08)**2))[...,None]
    iris=iris+(np.clip(ic*1.45+0.08,0,1)-iris)*glow*0.85
    ang=np.arctan2(v-cy,u-cx); streak=(0.5+0.5*np.sin(ang*22))**6*np.clip((r-0.35)/0.4,0,1)*(1-np.clip((r-0.9)/0.1,0,1))
    iris=iris*(1-0.12*streak[...,None])
    pr=np.sqrt(((u-cx)/0.075)**2+((v-(cy+0.03))/0.12)**2)
    pa=(cov((pr-1)*0.075)*0.75)[...,None]
    iris=iris*(1-pa)+idk*0.45*pa
    col=col*(1-ia[...,None])+iris*ia[...,None]
    for hx,hy,hr,hrv,al in ((0.40,0.57,0.070,0.085,1),(0.63,0.31,0.032,0.032,.95),(0.57,0.60,0.02,0.02,.9)):
        hd=np.sqrt(((u-hx)/hr)**2+((v-hy)/hrv)**2)
        ha=cov((hd-1)*hr)*sc_a*al
        col=col*(1-ha[...,None])+ha[...,None]
    lash=srgb(lash_hex)
    lc=top+0.025+0.03*np.clip((u-0.5)/0.45,0,1)
    up=stroke(u,v,lc,0.05,0.97,lambda s:0.008+0.040*np.sin(np.pi*np.clip(s*0.62,0,1))**1.2*np.clip((1-s)/0.15,0,1)**0.7,aa)
    u0=0.78; y0=float(topf(np.array(u0)))+0.025+0.03*(u0-0.5)/0.45
    s=np.clip((u-u0)/(0.99-u0),0,1)
    wing=stroke(u,v,y0+0.11*s**1.3,u0,0.99,lambda s:0.03*(1-s)**0.9,aa)
    la=np.maximum(up,wing)
    col=col*(1-la[...,None])+lash*la[...,None]; a=np.maximum(a,la)
    lo=stroke(u,v,bot-0.010,0.40,0.92,lambda s:0.009*np.sin(np.pi*s)**0.7,aa)*0.8
    col=col*(1-lo[...,None])+lash*lo[...,None]; a=np.maximum(a,lo)
    cr=stroke(u,v,top+0.13+0.01*t,0.30,0.82,lambda s:0.006*np.sin(np.pi*s),aa)*0.6
    col=col*(1-cr[...,None])+srgb('#c4877a')*cr[...,None]; a=np.maximum(a,cr)
    img=bpy.data.images.get(name) or bpy.data.images.new(name,N,N,alpha=True)
    img.pixels.foreach_set(np.concatenate([col,a[...,None]],2).astype(np.float32).ravel()); img.update(); img.pack()
