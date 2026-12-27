"""Make the delivery master from sequential Unity frames. Run from project root."""
import math, sys, subprocess, json, os
from pathlib import Path
from PIL import Image,ImageDraw,ImageFont
import imageio_ffmpeg
import numpy as np
base=Path(__file__).resolve().parent
d=Path(sys.argv[1]) if len(sys.argv)>1 else Path('/private/tmp/uvSteamMaster')
output=Path('Shorts/SecondSuspectSteam')
output.mkdir(exist_ok=True,parents=True)
assets=Path('Assets/_GoodCopBadCop')
ff=imageio_ffmpeg.get_ffmpeg_exe()
captions=Path.home()/'.codex/skills/checkpoint-short/scripts/captions.py'
rows=[x.split() for x in (base/'Words.txt').read_text().splitlines()]
groups=[dict(words=list(zip(map(float,r[::2]),r[1::2])),end=float(n[0])) for r,n in zip(rows,rows[1:])]
(output/'Words.json').write_text(json.dumps(groups,indent=2))
# Use the series caption generator, with the installed condensed face for this cut.
import runpy
lines=runpy.run_path(str(captions))['render'](groups,'Impact')
lines=lines.replace('Impact,84','Impact,116').replace('100,100,0,0,1,6,4','107,100,0,0,1,9,4')
(output/'Titles.ass').write_text(lines)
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
 im.resize((270,217),Image.Resampling.LANCZOS).save(d/f'{j}.png')
# Displace narrow horizontal bands of the live camera feed before typesetting.
def signal(i,frame):
    # Preserve the shadows and lift the inspector's midtones in the night preset.
    gray=frame.convert('L').point(lambda v: v+0.68*v*(1-v/255))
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
def make_id():
    # The game's blank ID and Tina’s actual portrait and permit data.
    raw=Image.open(assets/'_Previews/ID card screenshot.png').convert('RGBA')
    card=raw.crop((490,265,1430,820))
    portrait=Image.open(assets/'_Textures/ID photos/Tina.jpg').resize((286,286))
    card.paste(portrait,(56,105))
    draw=ImageDraw.Draw(card)
    font=ImageFont.truetype(str(assets/'_Fonts/SpecialElite-Regular.ttf'),43)
    for x,y,text in [(627,37,'081623'),(564,107,'TINA MESKHI'),(548,235,'01/01/1966'),(549,344,'02 DEC')]:
        draw.text((x,y),text,font=font,fill='#261d16')
    return card
def prepare(count=1206):
    # Keep all originals intact for revisions.
    fx=d/'cut';fx.mkdir(exist_ok=True)

    badges=[Image.open(d/f'{j}.png').convert('RGBA') for j in range(3)]
    for i in range(count):
        src=d/f'{i:04}.jpg'
        dest=fx/src.name
        hit=next(((j,i-start) for j,start in enumerate((976,1057,1123)) if 0<=i-start<15),None)
        if hit:
            j,age=hit
            frame=Image.open(src).convert('RGB')
            size=round(283+117*math.exp(-age)+16*math.sin(age*1.35)*math.exp(-age*.3))
            badge=badges[j].resize((size,round(.804*size)),Image.Resampling.LANCZOS).rotate((9,-8,7)[j],Image.Resampling.BICUBIC,expand=True)
            mask=badge.getchannel('A').point(lambda x:x*min(1,(15-age)/4))
            frame.paste(badge,(720-badge.width//2,1610-badge.height//2),mask)
            if dest.exists() and dest.samefile(src):dest.unlink()
            frame.save(dest,quality=97)
        elif 78<=i<117:
            signal(i,Image.open(src)).save(dest,quality=97)
        elif not dest.exists():
            os.link(src,dest)
    if count==1206:
        from EndCard import render
        render(fx)
    return fx
if __name__=='__main__':
    if '--card' in sys.argv:
        make_id().save('Docs/Marketing/TikTok/SecondSuspect/Tina-ID.png')
        sys.exit()
    opening='--opening' in sys.argv
    fx=prepare(180 if opening else 1206)
    args=[ff,'-v','error','-y','-framerate','30','-i',str(fx/'%04d.jpg'),'-i','Shorts/SecondSuspectSteam/PQK-Mix.wav']
    chain=["[0:v]scale=1080:1920:flags=lanczos:in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p,eq=gamma=1.075:saturation=0.90,avgblur=sizeX=19:sizeY=1:enable='between(n,46,53)',avgblur=sizeX=8:sizeY=5:enable='between(n,12,13)+between(n,27,28)',noise=alls=14:allf=t+u:enable='between(n,78,116)'[base]"]
    last='base'
    for j,starts in enumerate([(10.74,20.90,29.78),(11.38,21.59,30.46),(12.44,22.52,31.47)]):
        args+=['-i',str(d/f'{j}.png')]
        on='+'.join(f'between(t,{a},{b})' for a,b in zip(starts,[13.02,23.10,32.08]))
        a,b,c=starts
        y=f'1209+44*exp(-32*(t-if(lt(t,20),{a},if(lt(t,28),{b},{c}))))'
        chain.append(f"[{last}][{j+2}:v]overlay=x={60+j*345}:y='{y}':enable='{on}'[o{j}]")
        last=f'o{j}'
    chain.append(f"[{last}]ass={output}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental[out]")
    subprocess.run(args+['-filter_complex',';'.join(chain),'-map','[out]','-map','1:a','-c:v','libx264','-preset','veryfast','-crf','17','-maxrate','25M','-bufsize','38M','-pix_fmt','yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-c:a','aac','-b:a','192k','-movflags','+faststart','-t','6' if opening else '41.6',str(output/('Opening.mp4' if opening else 'Second-Suspect.mp4'))],check=True)
