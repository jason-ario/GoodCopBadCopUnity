"""Head-tracked radiograph for Nini, measured in a 450 x 800 guide frame."""
from PIL import Image, ImageDraw, ImageFilter, ImageOps, ImageChops
from math import sin, cos, pi
import numpy as np

def ease(a,b,x):
    t=max(0,min(1,(x-a)/(b-a)))
    return t*t*(3-2*t)

def curve(points):
    p=np.array([points[0],*points,points[-1]],float)
    a,b,c,d=p[:-3],p[1:-2],p[2:-1],p[3:]
    t=np.arange(0,1,.1)[:,None,None]
    r=b+.5*t*((c-a)+t*((2*a-5*b+4*c-d)+t*(3*(b-c)+d-a)))
    return [*map(tuple,r.transpose(1,0,2).reshape(-1,2)),points[-1]]

def scan(src,folder,i):
    W,H=src.size
    scale=W/450
    origin,right,top,*ridge=np.loadtxt(folder/f'face-{i}.csv',delimiter=',')[1:].reshape(-1,2)*[W,H]
    u=(right-origin)/45
    v=(origin-top)/90
    k=float(np.linalg.norm(v))
    def pt(x,y):
        return tuple(origin+x*u+y*v)
    film=Image.new('L',src.size)
    pen=ImageDraw.Draw(film)
    def path(coords,color=168,width=2,fill=None):
        pts=curve([pt(x,y) for x,y in coords])
        if fill is not None:pen.polygon(pts,fill)
        pen.line(pts,color,width=max(1,round(k*width)),joint='curve')
    # Frontal plate, orbital rims, maxilla and cervical vertebrae.
    for j in range(5):
        y=138+j*18
        path([(-30,y),(-21,y+11),(19,y+11),(30,y),(14,y-4),(-16,y-4),(-30,y)],90,2,39)
    for s in [-1,1]:
        def side(coords,*args):
            path([(s*x,y) for x,y in coords],*args)
        side([(0,-207),(66,-194),(110,-159),(126,-108),(119,-45),(112,-4),(120,16),(87,42),(75,95),(34,129),(0,132)],186,3,43)
        side([(0,-199),(65,-186),(103,-150),(118,-107),(106,-53),(91,-35)],106,2)
        side([(10,-26),(28,-56),(77,-65),(103,-47),(94,-9),(48,6),(20,-3),(10,-26)],161,4,2)
        side([(6,-31),(27,-63),(73,-73),(110,-52)],209,2)
        side([(109,-10),(87,18),(62,31),(54,56),(40,61)],146,4)
        side([(85,32),(63,91),(32,111),(0,114)],104,3)
        side([(1,-9),(18,19),(16,34),(5,30),(0,36)],160,2,0)
        for j in range(5):
            x=j*11+1
            y=76-j*j*.55
            side([(x,y),(x+1,y-17),(x+6,y-23),(x+10,y-14),(x+10,y),(x,y)],175,1,103)
            side([(x,y+3),(x+9,y+3),(x+8,y+14),(x+4,y+19),(x,y+3)],144,1,89)
        # Paired hemispheres with branching folds and a central fissure.
        side([(5,-85),(4,-162),(12,-183),(43,-182),(67,-171),(90,-154),(103,-130),(107,-110),(99,-87),(72,-82),(48,-88),(25,-78),(5,-85)],229,3,122)
        folds=[
          [(8,-106),(28,-98),(37,-107),(32,-121),(45,-130),(61,-122),(65,-101),(77,-93)],
          [(7,-147),(21,-139),(25,-123)],[(24,-137),(40,-152),(59,-145),(60,-133)],
          [(22,-184),(19,-166),(28,-157)],[(37,-179),(44,-164),(66,-160),(79,-147),(75,-128),(95,-112)],
          [(102,-127),(90,-135),(87,-152)],[(82,-120),(76,-111),(86,-101),(100,-104)],
          [(39,-108),(52,-104),(54,-91)],[(7,-118),(17,-113),(18,-100)]]
        for fold in folds:
            if s<0:fold=[(x+3*sin(.1*y),y+3*cos(.16*x)) for x,y in fold]
            side(fold,52,8)
            side([(x+2,y-3) for x,y in fold],205,2)
    plate=ImageChops.add(film,film.filter(ImageFilter.GaussianBlur(5*k)),scale=1.26)
    plate=ImageOps.colorize(plate,'#000000','#ecffff','#329fd2')
    base=ImageOps.colorize(src.convert('L'),'#020612','#235581','#09203c')
    xray=ImageChops.add(base,plate)
    # Segment delay makes the tail follow the same curved route as the head.
    route=curve([pt(68,21),pt(92,5),pt(106,-15),pt(101,-42),pt(83,-57),pt(75,-72)])
    parasite=Image.new('RGB',src.size)
    draw=ImageDraw.Draw(parasite)
    for j in reversed(range(8)):
        progress=ease(1070,1126,i)
        t=max(0,progress-j*.055)
        phase=(i-1070-j*2)*.25
        z=t*(len(route)-1)
        m=min(len(route)-2,int(z))
        xy=np.array(route[m])*(1-z+m)+np.array(route[m+1])*(z-m)
        xy+=u*3.6*sin(phase)+v*1.8*cos(phase)
        x,y=ridge[j]*(1-ease(0,.34,progress))+xy*ease(0,.34,progress)
        r=k*(8.6-j*.41+sin(phase)*.75)
        if j<7:draw.line([prev,(x,y)],'#f43816',round(r*1.55))
        for frac,col,shift in [(1,'#fe2710',0),(.76,'#ff801c',0),(.46,'#ffe4a6',-.16)]:
            size=frac*r
            draw.ellipse((x-size+r*shift,y-size+r*shift,x+size+r*shift,y+size+r*shift),col)
        prev=x,y
    flare=parasite.filter(ImageFilter.GaussianBlur(8*k))
    xray=ImageChops.add(xray,flare)
    xray.paste(parasite,mask=parasite.getchannel('R'))
    # Moving scan front. Clear the treatment before the vote.
    y=np.arange(H)/scale
    sweep=820-880*ease(1047,1075,i)
    alpha=np.clip((y-sweep+16)/32,0,1)*(1-ease(1134,1153,i))
    alpha*=.94+.055*np.cos(y*1.78)
    mask=Image.fromarray((255*alpha).astype('uint8')[:,None]).resize(src.size)
    blend=Image.composite(xray,src,mask)
    light=Image.fromarray((np.exp(-((y-sweep)/5)**2)*192).astype('uint8')[:,None]).resize(src.size)
    return Image.composite(Image.new('RGB',src.size,'#8eeaff'),blend,light)

