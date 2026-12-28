from pathlib import Path
import sys,math,subprocess as sp
import imageio_ffmpeg
out=Path('Shorts/BestFriend/Pass-3')
spaced='--spaced' in sys.argv and '--hook' not in sys.argv
pauses=(35.4,39.2) if spaced else ()
def timing(t):
    return t*30/32+.30*sum(t>=p for p in pauses)
show='--show' in sys.argv
if show and not spaced:raise ValueError('--show requires --spaced')
monitor='--monitor' in sys.argv
if monitor and (show or not spaced):raise ValueError('--monitor requires --spaced without --show')
clear='--clear' in sys.argv
light='--light' in sys.argv or clear
if light and not monitor:raise ValueError('--light requires --monitor')
if spaced:out=out/('Clear' if clear else 'Light' if light else 'Monitor' if monitor else 'Show' if show else 'Spaced')
steam='--steam' in sys.argv
short='--39' in sys.argv
if steam and not short:raise ValueError('--steam requires --39')
if short:
    if not clear or '--both' not in sys.argv:raise ValueError('Use --39 with --clear --monitor --spaced --both')
    import Pace
    out=out.parent/('Hare' if steam else 'Cut39')
adam='--adam' in sys.argv
if adam:
    assert clear and spaced and '--both' in sys.argv and not short
    import Adam
    out=out.parent/'Adam'
out.mkdir(parents=True,exist_ok=True)
frames=Path(sys.argv[1])
ff=imageio_ffmpeg.get_ffmpeg_exe()
def originals():
    if '--hook' in sys.argv:return range(220)
    if spaced:return (*range(1817),*range(2459,2628))
    return range(2628)
if not adam:assert all((frames/f'{i:04}.jpg').is_file() for i in originals())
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
if adam:
    rows.insert(-1,'46.72 WHAT 46.9 DO 47 YOU 47.1 CHOOSE?'.split())
    assert len(rows)==len(Adam.beats)
srt=[]
def mark(i):
    m=round(i*1000/60)
    return f'00:00:{m//1000:02},{m%1000:03}'
for i,(row,nxt) in enumerate(zip(rows,rows[1:])):
    times=[round(60*timing(float(s))) for s in row[::2]+nxt[:1]]
    if adam:
        times=list(map(Adam.at,Adam.beats[i]+Adam.beats[i+1][:1]))
        assert len(times)==len(row)//2+1
    words=row[1::2];phrase=' '.join(words)
    # Leave the incoming face free of the previous suspect's verdict.
    for cut_frame in (map(Adam.frame,(220,764,1274)) if adam else (220,764,1274)):
        if times[0]<cut_frame<times[-1]:
            assert times[-2]<cut_frame
            times[-1]=cut_frame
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
if adam:
    srt.extend([f"62\n{mark(Adam.store)} --> {mark(Adam.store+32)}\nPLAY NOW\n", f"63\n{mark(Adam.store+32)} --> {mark(2340)}\nON STEAM\n"])
(out/'Titles.ass').write_text(ass)
(out/'Best-Friend.srt').write_text('\n'.join(srt))
hook='--hook' in sys.argv
clean='--clean' in sys.argv
both='--both' in sys.argv and not clean and not hook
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
    backdrop.alpha_composite(resize(head),(0,158 if spaced else 182))
    backdrop.save(d/'backdrop.png')
    pitch=232 if spaced else 196
    for n,(title,one,two) in enumerate(lines):
        im=Image.new('RGBA',(900*scale,pitch*scale))
        p=ImageDraw.Draw(im)
        symbol=Image.open(d/f'{n}.png')
        sz=134
        im.alpha_composite(symbol.resize((sz*scale,round(.805*sz*scale)),Image.Resampling.LANCZOS),(scale*28,scale*39))
        shade=['#87eb74','#ffda4e','#ff6250'][n]
        label(p,(192,3),title,display,shade,2)
        for k,line in enumerate([one,two]):
            assert body.getlength(line)/scale<692
            label(p,(192,65+k*53),line,body,'#fcfaf5')
        if n<2:p.line((28*scale,(pitch//2+86)*scale,868*scale,(pitch//2+86)*scale),width=scale*2,fill=(212,207,190,82))
        resize(im).save(d/f'verdict{n}.png')
if not hook and not clean:board()
if '--layout' in sys.argv:sys.exit(0)
if show:from Scan import scan
cut=d/('show-fx' if show else 'fx');cut.mkdir(exist_ok=True)
for i in (() if adam else originals()):
    source=d/f'{i:04}.jpg';target=cut/source.name
    if show and 1047<=i<=1152:
        with Image.open(source) as raw:
            scan(raw,d,i).save(target,quality=97)
    elif 148<=i<220:
        if not target.exists() or target.stat().st_mtime<source.stat().st_mtime:signal(i,Image.open(source)).save(target,quality=97)
    elif not target.exists():os.link(source,target)
    elif not target.samefile(source):raise RuntimeError(f'Unexpected stale frame {target}')
if adam:
    cut=Adam.prepare(d,out)
    Adam.mix(d,out)
elif spaced:
    import wave
    def space_audio(name):
        with wave.open(str(out.parent/name),'rb') as source:
            params=source.getparams()
            pcm=np.frombuffer(source.readframes(params.nframes),dtype='<i2').reshape(-1,2)
        # Extend quiet room tone between the two pairs of results without stretching speech.
        for t in reversed(pauses):
            i=round(t*params.framerate)
            tone=pcm[i-round(.16*params.framerate):i]
            pcm=np.concatenate((pcm[:i],tone[::-1],tone,pcm[i:]))
        with wave.open(str(out/name),'wb') as dest:
            dest.setparams(params)
            dest.writeframes(pcm.tobytes())
        if short:Pace.tighten(out/name)
    space_audio('Mix.wav')
    if both:space_audio('Effects.wav')
    # The new insert sequence is already shot at final speed, including pauses.
    paced=d/('show-cut' if show else 'result-cut')
    paced.mkdir(exist_ok=True)
    for i in range(2664):
        if i<1817:original=cut/f'{i:04}.jpg'
        elif i<2495:original=d/'Outcomes'/f'{i:04}.jpg'
        else:original=cut/f'{i-36:04}.jpg'
        target=paced/f'{i:04}.jpg'
        if not target.exists():os.link(original,target)
        else:assert original.samefile(target)
    cut=paced
args=[ff,'-v','error','-y','-framerate','60','-i',str(cut/'%04d.jpg'),'-i',str(out/'Mix.wav')]
def daylight(folder):
    # Lift low-chroma surfaces before graphics, protecting blacks and bright snow.
    grid=np.linspace(0,1,49)
    rgb=np.stack(np.meshgrid(grid,grid,grid,indexing="ij"),axis=-1).reshape(-1,3)[:,::-1]
    def ramp(x):
        t=x.clip(0,1)
        return t*t*(3-2*t)
    y=rgb @ np.array([.2126,.7152,.0722])
    gray=1-ramp((np.ptp(rgb,axis=1)-.037)/.108)
    amount=.175*gray*ramp((y-.084)/.31)*(1-ramp((y-.46)/.47))
    if clear:
        # Roll off the lift above mid-gray, keeping hair, rails and fence separate.
        amount=.157*(1-ramp((np.ptp(rgb,axis=1)-.036)/.082))*ramp((y-.118)/.33)*(1-ramp((y-.5)/.45))
    grade=rgb+amount[:,None]
    lut=folder/'Daylight.cube'
    np.savetxt(lut,grade.clip(0,1),fmt='%.6f',header='LUT_3D_SIZE 49',comments='')
    return f"lut3d=file={lut}:interp=tetrahedral"

# Motion blur belongs to the rapid reverse only. All subsequent cuts stay sharp.
grade="scale=1080:1920:flags=lanczos:in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p"
if light:
    grade=("scale=1080:1920:flags=lanczos:in_range=full,format=gbrp,"+daylight(d)+
           ":enable='not(between(n,148,219)+between(n,1068,1141))',"+
           "scale=iw:ih:out_range=tv:out_color_matrix=bt709,format=yuv420p")
chain=["[0:v]"+grade+",eq=gamma=1.007:contrast=1.025:saturation=1.025,gblur=sigma=5:sigmaV=.28:enable='between(n,92,115)',gblur=sigma=14:sigmaV=.22:enable='between(n,97,111)',noise=alls=9:allf=t+u:enable='between(n,148,219)'[base]"]
if adam:
    import re
    chain[0]=re.sub(r'between\(n,(\d+),(\d+)\)',lambda m:f'between(n,{Adam.frame(int(m[1]))},{Adam.frame(int(m[2]))})',chain[0])
    chain[0]=chain[0].replace("not(between",f"lt(n,{Adam.store})*not(between")
last='base'
if not hook:
    for j,starts in enumerate([(11.41333,20.56667,28.02),(12.12333,21.36667,28.81),(13.14333,22.30667,29.82)]):
        args+=['-i',str(d/f'{j}.png')]
        on='+'.join(f'between(t,{a*30/32},{b*30/32})' for a,b in zip(starts,[13.565,22.64,30.35]))
        a,b,c=[x*30/32 for x in starts]
        if adam:
            a,b,c=[Adam.at(cs)/60 for cs in [(952,1815,2464),(1019,1878,2530),(1108,1973,2620)][j]]
            on='+'.join(f'between(t,{lo},{Adam.frame(hi)/60-.02})' for lo,hi in zip([a,b,c],[764,1274,1717]))
        y=f'1135+34*exp(-28*(t-if(lt(t,16),{a},if(lt(t,24),{b},{c}))))'
        if adam:y=y.replace('t,16','t,15').replace('t,24','t,21')
        x=86+j*300
        chain.append(f"[{last}][{j+2}:v]overlay=x={x}:y='{y}':enable='{on}'[p{j}]")
        last=f'p{j}'
    if both:
        chain.append(f'[{last}]split=2[clean][titles]')
        last='titles'
    if not clean:
        args+=['-i',str(d/'backdrop.png')]
        end=Adam.frame(2495)/60 if adam else timing(43.72)
        def appear(input_id,name,start,length,vanish=.18):
            # Hind and fore layers share the last fade. A soft cut settles the
            # backing before the stamp lands, leaving the face unobscured.
            duration=end-start
            chain.append(f"[{input_id}:v]format=rgba,tpad=stop_mode=clone:stop_duration={duration+.25},fps=60,fade=t=in:st=0:d={length}:alpha=1,fade=t=out:st={duration-vanish}:d={vanish}:alpha=1,setpts=PTS+{start}/TB[{name}]")
        appear(5,'veil',(Adam.frame(1817)/60 if adam else 32.3*30/32)-.20,.24,.19)
        chain.append(f"[{last}][veil]overlay=x=0:y=720:eof_action=pass:repeatlast=0[shade]")
        last='shade'
        for j,onset in enumerate([32.30,35.63,39.49]):
            start=(Adam.frame([1817,2022,2257][j])/60 if adam else timing(onset))-.048
            args+=['-i',str(d/f'verdict{j}.png')]
            appear(6+j,f'line{j}',start,.092,.155)
            y=f'{(950+j*232) if spaced else (980+j*196)}+22*exp(-29*max(0,t-{start}))'
            chain.append(f"[{last}][line{j}]overlay=x=50:y='{y}':eof_action=pass:repeatlast=0[o{j}]")
            last=f'o{j}'
subs='null' if clean else f'ass={out}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental'
chain.append(f'[{last}]{subs}[result]')
path=out/('Hook.mp4' if hook else 'Best-Friend-Clean.mp4' if clean else 'Best-Friend.mp4')
# Split after the verdict symbols so both masters use the same decoded frames.
exports=[('result',path)]
if both:exports.append(('clean',out/'Best-Friend-Clean.mp4'))
if short:
    pacing=Pace.retime(out)
    for video,_ in exports:chain.append(f'[{video}]{pacing}[{video}39]')
    exports=[(video+'39',dest) for video,dest in exports]
audio_filter=f'atempo={Pace.tempo if short else 1.0666666667},volume=-0.85dB,apad'
if steam:
    # Render the previous store animation at native 60 fps and reuse its recorded tag.
    sys.path.insert(0,str(src.parents[1]/'SecondSuspect'))
    from EndCard import render
    card=d/'store'
    card.mkdir(exist_ok=True)
    render(card,samples=2)
    index=args.count('-i')
    args+=['-framerate','60','-start_number','1206','-i',str(card/'%04d.jpg')]
    chain.append(f'[{index}:v]scale=1080:1920:flags=lanczos:in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p,setsar=1,split[tag0][tag1]')
    for j,(video,_) in enumerate(exports):
        chain.append(f'[{video}]setsar=1[story{j}]')
        chain.append(f'[story{j}][tag{j}]concat=n=2:v=1:a=0,fps=60[finish{j}]')
    exports=[(f'finish{j}',dest) for j,(_,dest) in enumerate(exports)]
    for name in ['Mix','Effects']:
        sound='Shorts/SecondSuspectSteam/Steam.mp4' if name=='Mix' else 'Assets/_GoodCopBadCop/_Audio/Stamp click.wav'
        fx='anull' if name=='Mix' else 'volume=0.25,adelay=900:all=1'
        graph=f'[0:a]{audio_filter},atrim=end=37.6,asetpts=PTS-STARTPTS[a];[1:a]aresample=48000,{fx},apad,atrim=end=1.4,asetpts=PTS-STARTPTS[b];[a][b]concat=n=2:v=0:a=1'
        sp.run([ff,'-v','error','-y','-i',str(out/(name+'.wav')),'-i',sound,'-filter_complex',graph,str(out/(name+'39.wav'))],check=True)
    args[args.index(str(out/'Mix.wav'))]=str(out/'Mix39.wav')
    audio_filter='anull'
    with (out/'Best-Friend.srt').open('a') as f:
        f.write('\n61\n00:00:37,600 --> 00:00:38,133\nPLAY NOW\n\n62\n00:00:38,133 --> 00:00:39,000\nON STEAM\n')
if adam:audio_filter='anull'
cmd=args+['-filter_complex',';'.join(chain)]
for video,dest in exports:
    cmd+=['-map',f'[{video}]','-map','1:a','-af',audio_filter,'-c:v','libx264','-preset','fast','-crf','16','-maxrate','34M','-bufsize','43M','-pix_fmt','yuv420p','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-bsf:v','h264_metadata=colour_primaries=1:transfer_characteristics=1:matrix_coefficients=1','-c:a','aac','-b:a','256k','-movflags','+faststart','-t','3.666667' if hook else str(39 if short or adam else timing(46.72)),str(dest.with_suffix('.encoding.mp4'))]
sp.run(cmd,check=True)
for _,dest in exports:dest.with_suffix('.encoding.mp4').replace(dest)

if spaced and both:
    # Preserve the clean picture and game audio for a replacement narration.
    guide=out/'Record-Over.mp4'
    sp.run([ff,'-v','error','-y','-i',str(out/'Best-Friend-Clean.mp4'),'-i',str(out/('Effects39.wav' if steam else 'Effects.wav')),
            '-map','0:v','-map','1:a','-c:v','copy','-af',audio_filter,
            '-c:a','aac','-b:a','256k','-movflags','+faststart','-t',str(39 if short or adam else timing(46.72)),
            str(guide.with_suffix('.encoding.mp4'))],check=True)
    guide.with_suffix('.encoding.mp4').replace(guide)
    if adam:sys.exit(0)
    lines=(src/'Read.txt').read_text().splitlines()
    groups=[(0,1),(1,5),(5,8),(8,11),(11,12),(12,13),(13,14),(14,15),(15,16)]
    (out/'Voiceover.txt').write_text('\n\n'.join('\n'.join(lines[a:b]) for a,b in groups)+('\n\nPlay now on Steam.\n' if steam else '\n'))
