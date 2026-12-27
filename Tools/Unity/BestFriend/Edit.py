from pathlib import Path
import sys,math,subprocess as sp
import imageio_ffmpeg
out=Path('Shorts/BestFriend')
out.mkdir(parents=True,exist_ok=True)
frames=Path(sys.argv[1])
ff=imageio_ffmpeg.get_ffmpeg_exe()
assert all((frames/f'{i:04}.jpg').is_file() for i in range(117 if "--hook" in sys.argv else 1392))
def tick(i):
    # libass timestamps have centisecond precision. Never start one frame late.
    c=i*100//32
    return f"0:00:{c//100:02}.{c%100:02}"
def interval(a,b,text,z=1):
    return f'Dialogue: {z},{tick(a)},{tick(b)},VO,,0,0,0,,{text}\n'
ass="""[Script Info]
ScriptType: v4.00+
PlayResX: 1080
PlayResY: 1920
WrapStyle: 2
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: VO,Impact,124,&H00FFFFFF,&H000000FF,&H00000000,&H65000000,0,0,0,0,108,100,0,0,1,9,5,5,40,40,0,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""
from PIL import Image,ImageDraw,ImageFont
import numpy as np, os
d=frames
# Same vote artwork as Grandma V9.
ink='#150f0d'
for j,col in enumerate(['#61d654','#ffdb4a','#f63b28']):
 im=Image.new('RGBA',(540,434));p=ImageDraw.Draw(im)
 p.rounded_rectangle((1,1,538,432),radius=32,fill=col)
 if j==0:p.polygon([(115,219),(152,196),(223,261),(416,82),(431,94),(222,351)],fill=ink)
 elif j==1:
  p.line([(270,62),(103,351),(437,351),(270,62)],fill=ink,width=10,joint='curve')
  p.ellipse((212,175,328,291),outline=ink,width=13)
  for a in (-90,30,150):
   def circ(r,sz,c):
    x,y=270+r*math.cos(math.radians(a)),234+r*math.sin(math.radians(a));p.ellipse((x-sz,y-sz,x+sz,y+sz),fill=c)
   circ(46,51,ink);circ(62,41,col)
  p.ellipse((260,224,280,244),fill=col)
 else:
  for x in (144,396):
   p.line((x,337,540-x,210),fill=ink,width=24)
   for y in (337,210):p.ellipse((x-19,y-19,x+19,y+19),fill=ink)
  p.ellipse((183,69,357,220),fill=ink);p.rectangle((228,177,312,241),fill=ink)
  for x in (232,308):p.ellipse((x-23,135,x+23,175),fill=col)
  p.polygon([(270,174),(256,197),(284,197)],fill=col)
  for x in (250,270,290):p.rectangle((x-3,218,x+3,242),fill=col)
 im.resize((232,186),Image.Resampling.LANCZOS).save(d/f'{j}.png')
# Displace narrow horizontal bands of the live camera feed before typesetting.
def signal(i,frame):
    # Preserve the shadows and lift the inspector's midtones in the night preset.
    gray=frame.convert('L').point(lambda v: v+0.28*v*(1-v/255))
    x=np.repeat(np.asarray(gray)[...,None],3,axis=2)
    rng=np.random.default_rng(i)
    strength=1 if i in (78,79,80,88,89,100,101) else .18
    delta=int(14*strength)
    x[:,:,0]=np.roll(x[:,:,0],delta,axis=1)
    x[:,:,2]=np.roll(x[:,:,2],-delta,axis=1)
    for _ in range(14):
        y=rng.integers(0,len(x))
        band=x[y:y+rng.integers(4,74)]
        band[:]=np.roll(band,int(strength*rng.normal(0,52)),axis=1)
    x[1::4]=x[1::4]*.74
    return Image.fromarray(x)
src=Path(__file__).parent
rows=[r.split() for r in (src/'Words.txt').read_text().splitlines()]
srt=[]
def mark(i):
    m=round(i*1000/32)
    return f'00:00:{m//1000:02},{m%1000:03}'
for i,(row,nxt) in enumerate(zip(rows,rows[1:])):
    times=[round(30*float(s)) for s in row[::2]+nxt[:1]]
    words=row[1::2];phrase=' '.join(words)
    first=times[0]
    srt.append(f"{i+1}\n{mark(first)} --> {mark(times[-1])}\n{phrase.replace('PSYCHOPATH','SOCIOPATH')}\n")
    y=1468
    if first in range(680,828) or first>=1298:y=1496
    if 1204<=first<1300:y=1398
    fs=148 if len(phrase)<9 else 127
    while ImageFont.truetype('Impact.ttf' if Path('Impact.ttf').is_file() else '/System/Library/Fonts/Supplemental/Impact.ttf',fs).getlength(phrase)>837:fs-=2
    for j,w in enumerate(words):
        color={'PASS':'61E578','PASSES?':'61E578','KILL?':'3741FF','KILLS?':'3741FF','PSYCHOPATH':'343AFF','KILLED':'3741FF','BRAIN':'3741FF','EATS':'3741FF','BOTH':'3741FF'}.get(w,'36E8FF')
        txt=' '.join((r"{\1c&H"+(color if k==j else 'FFFFFF')+r"&}"+word) for k,word in enumerate(words))
        pop=r'\fscx100\fscy93\t(0,54,\fscx113\fscy105)\t(54,119,\fscx108\fscy100)' if not j else ''
        ass+=interval(times[j],times[j+1],r"{\pos(510,"+str(y)+r")\fs"+str(fs)+pop+"}"+txt)
(out/'Titles.ass').write_text(ass)
(out/'Best-Friend.srt').write_text('\n'.join(srt))
hook='--hook' in sys.argv
clean='--clean' in sys.argv
cut=d/'fx';cut.mkdir(exist_ok=True)
for i in range(117 if hook else 1392):
    source=d/f'{i:04}.jpg';target=cut/source.name
    if 79<=i<117:
        if not target.exists() or target.stat().st_mtime<source.stat().st_mtime:signal(i,Image.open(source)).save(target,quality=97)
    elif not target.exists():os.link(source,target)
    elif not target.samefile(source):raise RuntimeError(f'Unexpected stale frame {target}')
args=[ff,'-v','error','-y','-framerate','32','-i',str(cut/'%04d.jpg'),'-i',str(out/'Mix.wav')]
chain=["[0:v]scale=1080:1920:flags=lanczos:in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p,eq=gamma=1.045:saturation=.95,hue=s=0:enable='between(n,67,68)',avgblur=sizeX=12:sizeY=2:enable='between(n,65,69)+between(n,22,23)+between(n,36,37)+between(n,51,52)+between(n,677,681)',noise=alls=11:allf=t+u:enable='between(n,79,116)'[base]"]
last='base'
for j,starts in enumerate([(10.9,20.48,28.02),(11.7,21.19,28.81),(12.64,22.21,29.82)]):
    args+=['-i',str(d/f'{j}.png')]
    on='+'.join(f'between(t,{a*30/32},{b*30/32})' for a,b in zip(starts,[12.95,22.59,30.29]))
    a,b,c=[x*30/32 for x in starts]
    y=f'1155+48*exp(-32*(t-if(lt(t,16),{a},if(lt(t,24),{b},{c}))))'
    x=94+j*300
    chain.append(f"[{last}][{j+2}:v]overlay=x={x}:y='{y}':enable='{on}'[p{j}]")
    last=f'p{j}'
    a,b=[(30.4,31.39),(33.31,34.42),(37.36,38.31)][j]
    chain.append(f"[{last}][{j+2}:v]overlay=x=75:y=238:enable='between(t,{a*30/32},{b*30/32})'[o{j}]")
    last=f'o{j}'
subs='' if clean else f',ass={out}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental'
chain.append(f'[{last}]fps=30{subs}[result]')
path=out/('Hook.mp4' if hook else 'Best-Friend-Clean.mp4' if clean else 'Best-Friend.mp4')
sp.run(args+['-filter_complex',';'.join(chain),'-map','[result]','-map','1:a','-af','atempo=1.0666666667,volume=-0.85dB','-c:v','libx264','-preset','veryfast','-crf','16','-maxrate','32M','-bufsize','42M','-pix_fmt','yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-c:a','aac','-b:a','256k','-movflags','+faststart','-t','3.64' if hook else '43.5',str(path)],check=True)
