from pathlib import Path
import sys,math,subprocess as sp
import imageio_ffmpeg
out=Path('Shorts/BestFriend/Pass-3')
out.mkdir(parents=True,exist_ok=True)
frames=Path(sys.argv[1])
ff=imageio_ffmpeg.get_ffmpeg_exe()
assert all((frames/f'{i:04}.jpg').is_file() for i in range(220 if "--hook" in sys.argv else 2628))
def tick(i):
    # libass timestamps have centisecond precision. Never start one frame late.
    c=i*100//60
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
# The gameplay vote symbols repeat as the three outcome markers.
colors=['#61d654','#ffdb4a','#f63b28']
ink='#150f0d'
for j,col in enumerate(colors):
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
    # Retain midtone detail on Giorgi and keep the word itself undisturbed.
    gray=frame.convert('L').point(lambda v: v+0.28*v*(1-v/255))
    x=np.repeat(np.asarray(gray)[...,None],3,axis=2)
    rng=np.random.default_rng(i)
    strength=1 if i in (148,149,150,166,167,168,184,185,186,192) else .075
    delta=int(14*strength)
    x[:,:,0]=np.roll(x[:,:,0],delta,axis=1)
    x[:,:,2]=np.roll(x[:,:,2],-delta,axis=1)
    for _ in range(11):
        y=rng.integers(0,len(x))
        band=x[y:y+rng.integers(4,74)]
        band[:]=np.roll(band,int(strength*rng.normal(0,52)),axis=1)
    x[1::4]=x[1::4]*.79
    return Image.fromarray(x)
src=Path(__file__).parent
rows=[r.split() for r in (src/'Words.txt').read_text().splitlines()]
srt=[]
def mark(i):
    m=round(i*1000/60)
    return f'00:00:{m//1000:02},{m%1000:03}'
for i,(row,nxt) in enumerate(zip(rows,rows[1:])):
    times=[round(56.25*float(s)) for s in row[::2]+nxt[:1]]
    words=row[1::2];phrase=' '.join(words)
    first=times[0]
    srt.append(f"{i+1}\n{mark(first)} --> {mark(times[-1])}\n{phrase.replace('PSYCHOPATH','SOCIOPATH')}\n")
    # The board already carries the literal words. Never place a second
    # bouncing line of subtitles on top of it.
    start=float(row[0])
    if 32.29<=start<43.71:continue
    y=1444
    if 22.75<=start<28.02 or start>=43.72:y=1465
    if 2.51<=start<3.92:y=1418
    if 4.79<=start<11.41:y=1480
    fs=148 if len(phrase)<9 else 128
    while ImageFont.truetype('/System/Library/Fonts/Supplemental/Impact.ttf',fs).getlength(phrase)>861:fs-=2
    for j,w in enumerate(words):
        color={'PASS':'61E578','KILL?':'3741FF','PSYCHOPATH':'343AFF','BRAIN':'3741FF','EATS':'3741FF','BOTH':'3741FF','YOU?':'3741FF'}.get(w,'36E8FF')
        txt=' '.join((r"{\1c&H"+(color if k==j else 'FFFFFF')+r"&}"+word) for k,word in enumerate(words))
        pop=r'\fscx103\fscy96\t(0,58,\fscx111\fscy103)\t(58,125,\fscx108\fscy100)' if not j else ''
        ass+=interval(times[j],times[j+1],r"{\pos(506,"+str(y)+r")\fs"+str(fs)+pop+"}"+txt)
(out/'Titles.ass').write_text(ass)
(out/'Best-Friend.srt').write_text('\n'.join(srt))
hook='--hook' in sys.argv
clean='--clean' in sys.argv
def board():
    # Keep the bottom 330 px and the right rail clear of the platform UI.
    # Earlier answers stay put as the next line appears.
    scale=3
    fonts=Path('/System/Library/Fonts/Supplemental')
    def font(name,s):return ImageFont.truetype(str(fonts/(name+'.ttf')),s*scale)
    display=font('Impact',61)
    body=font('DIN Alternate Bold',54)
    small=font('DIN Alternate Bold',38)
    def resize(im):return im.resize((im.width//scale,im.height//scale),Image.Resampling.LANCZOS)
    def label(p,xy,text,f,color,shadow=1):
        x,y=xy
        p.text((scale*x,scale*(y+2)),text,font=f,fill='#090909',anchor='lt',stroke_fill='#090909',stroke_width=scale*shadow)
        p.text((scale*x,scale*y),text,font=f,fill=color,anchor='lt')
    lines=[('PASS','You’d risk a whole town','for one friend.'),
           ('QUARANTINE','You love him.','You just don’t trust him.'),
           ('KILL','You could look him in the eye','and pull the trigger.')]
    backdrop=Image.new('RGBA',(1080,1200))
    grad=ImageDraw.Draw(backdrop)
    for y in range(backdrop.height):
        u=min(1,max(0,(y-12)/283));a=u*u*(3-2*u)
        grad.line((0,y,1080,y),fill=(12,12,14,int(202*a)))
    head=Image.new('RGBA',(1080*scale,78*scale))
    p=ImageDraw.Draw(head)
    title='YOUR LAST CHOICE'
    tracking=5
    cursor=499-(sum(small.getlength(c) for c in title)/scale+(len(title)-1)*tracking)/2
    for x,y in [(78,cursor-23),(998-cursor+23,920)]:
        p.line((x*scale,35*scale,y*scale,35*scale),fill=(207,201,183,166),width=scale*2)
    for c in title:
        label(p,(cursor,20),c,small,'#efeada');cursor+=small.getlength(c)/scale+tracking
    backdrop.alpha_composite(resize(head),(0,182))
    backdrop.save(d/'backdrop.png')
    for n,(title,one,two) in enumerate(lines):
        im=Image.new('RGBA',(900*scale,196*scale))
        p=ImageDraw.Draw(im)
        symbol=Image.open(d/f'{n}.png')
        sz=134
        im.alpha_composite(symbol.resize((sz*scale,round(.805*sz*scale)),Image.Resampling.LANCZOS),(scale*28,scale*39))
        shade=['#87eb74','#ffda4e','#ff6250'][n]
        label(p,(192,3),title,display,shade,2)
        for k,line in enumerate([one,two]):
            assert body.getlength(line)/scale<692
            label(p,(192,65+k*53),line,body,'#fcfaf5')
        if n<2:p.line((28*scale,184*scale,868*scale,184*scale),width=scale*2,fill=(212,207,190,82))
        resize(im).save(d/f'verdict{n}.png')
if not hook and not clean:board()
if '--layout' in sys.argv:sys.exit(0)
cut=d/'fx';cut.mkdir(exist_ok=True)
for i in range(220 if hook else 2628):
    source=d/f'{i:04}.jpg';target=cut/source.name
    if 148<=i<220:
        if not target.exists() or target.stat().st_mtime<source.stat().st_mtime:signal(i,Image.open(source)).save(target,quality=97)
    elif not target.exists():os.link(source,target)
    elif not target.samefile(source):raise RuntimeError(f'Unexpected stale frame {target}')
args=[ff,'-v','error','-y','-framerate','60','-i',str(cut/'%04d.jpg'),'-i',str(out/'Mix.wav')]
# Motion blur belongs to the rapid reverse only. All subsequent cuts stay sharp.
chain=["[0:v]scale=1080:1920:flags=lanczos:in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p,eq=gamma=1.007:contrast=1.025:saturation=1.025,gblur=sigma=5:sigmaV=.28:enable='between(n,88,118)',gblur=sigma=14:sigmaV=.22:enable='between(n,94,113)',noise=alls=9:allf=t+u:enable='between(n,148,219)'[base]"]
last='base'
if not hook:
    for j,starts in enumerate([(11.41333,20.56667,28.02),(12.12333,21.36667,28.81),(13.14333,22.30667,29.82)]):
        args+=['-i',str(d/f'{j}.png')]
        on='+'.join(f'between(t,{a*30/32},{b*30/32})' for a,b in zip(starts,[13.565,22.64,30.35]))
        a,b,c=[x*30/32 for x in starts]
        y=f'1135+34*exp(-28*(t-if(lt(t,16),{a},if(lt(t,24),{b},{c}))))'
        x=86+j*300
        chain.append(f"[{last}][{j+2}:v]overlay=x={x}:y='{y}':enable='{on}'[p{j}]")
        last=f'p{j}'
    if not clean:
        args+=['-i',str(d/'backdrop.png')]
        end=43.72*30/32
        def appear(input_id,name,start,length,vanish=.18):
            # Hind and fore layers share the last fade. A soft cut settles the
            # backing before the stamp lands, leaving the face unobscured.
            duration=end-start
            chain.append(f"[{input_id}:v]format=rgba,tpad=stop_mode=clone:stop_duration={duration+.25},fps=60,fade=t=in:st=0:d={length}:alpha=1,fade=t=out:st={duration-vanish}:d={vanish}:alpha=1,setpts=PTS+{start}/TB[{name}]")
        appear(5,'veil',32.3*30/32-.20,.24,.19)
        chain.append(f"[{last}][veil]overlay=x=0:y=720:eof_action=pass:repeatlast=0[shade]")
        last='shade'
        for j,onset in enumerate([32.30,35.63,39.49]):
            start=onset*30/32-.048
            args+=['-i',str(d/f'verdict{j}.png')]
            appear(6+j,f'line{j}',start,.092,.155)
            y=f'{980+j*196}+22*exp(-29*max(0,t-{start}))'
            chain.append(f"[{last}][line{j}]overlay=x=50:y='{y}':eof_action=pass:repeatlast=0[o{j}]")
            last=f'o{j}'
subs='null' if clean else f'ass={out}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental'
chain.append(f'[{last}]{subs}[result]')
path=out/('Hook.mp4' if hook else 'Best-Friend-Clean.mp4' if clean else 'Best-Friend.mp4')
sp.run(args+['-filter_complex',';'.join(chain),'-map','[result]','-map','1:a','-af','atempo=1.0666666667,volume=-0.85dB,apad','-c:v','libx264','-preset','fast','-crf','16','-maxrate','34M','-bufsize','43M','-pix_fmt','yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-bsf:v','h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1','-c:a','aac','-b:a','256k','-movflags','+faststart','-t','3.666667' if hook else '43.8',str(path)],check=True)
