"""Run from project root after capturing frames 0000–1019."""
from pathlib import Path
import math,json,subprocess as sp,sys,runpy,wave
import numpy as np
import imageio_ffmpeg
ff=imageio_ffmpeg.get_ffmpeg_exe()
here=Path(__file__).resolve().parent
out=Path('Shorts/TwoTaps')
out.mkdir(exist_ok=True,parents=True)
rows=[s.split() for s in (here/'Words.txt').read_text().splitlines()]
groups=[dict(words=list(zip(map(float,row[::2]),row[1::2])),end=float(n[0])) for row,n in zip(rows,rows[1:])]
(out/'Words.json').write_text(json.dumps(groups,indent=2))
ass=runpy.run_path(str(Path.home()/'.codex/skills/checkpoint-short/scripts/captions.py'))['render'](groups,'Impact',large=True)
# Short impact lines on the desk and expanding ripples at the glass.
def tick(n):
    c=round(n*100/30)
    return f"0:00:{c//100:02}.{c%100:02}"
for hit,cx,cy in [(318,229,1355),(392,251,1335),(405,232,1350),(680,250,1330),(924,815,849),(941,782,844)]:
    glass=hit>=924
    for k in range(10):
        p=1-(1-k/10)**2
        shapes=[]
        if glass:
            for radius in [21+123*p,11+88*p]:
                shapes.append([(cx+radius*math.cos(i*.098175),cy+radius*math.sin(i*.098175)) for i in range(65)])
        else:
            for angle in [2.02,2.66,3.32,3.95]:
                shapes.append([(cx+r*math.cos(angle),cy+r*math.sin(angle)) for r in [33+70*p,92+40*p]])
        for shape in shapes:
            coords="m "+" l ".join(f"{round(x)} {round(y)}" for x,y in shape)
            alpha=round(55+198*k/10)
            color='FFF2D8' if glass else '54EFFF'
            tags=rf"{{\an7\pos(0,0)\p1\1a&HFF&\3c&H{color}&\3a&H{alpha:02X}&\bord{4 if glass else 7}\shad0\blur1}}"
            ass+=f"Dialogue: 1,{tick(hit+k)},{tick(hit+k+1)},VO,,0,0,0,,{tags}{coords}\n"
(out/'Captions.ass').write_text(ass)
rate=48000
mix=np.zeros((rate*34,2))
assets=Path('Assets/_GoodCopBadCop/_Audio')
def play(pattern,t,peak,dur=1,fx='anull',pan=0):
    path=next(assets.glob(pattern))
    a=np.frombuffer(sp.check_output([ff,'-v','error','-i',str(path),'-af',fx,'-ar','48000','-ac','2','-t',str(dur),'-f','f32le','-']),'<f4').reshape(-1,2).astype(float)
    a*=peak/np.max(abs(a))
    a[-2400:]*=np.linspace(1,0,min(2400,len(a)))[:,None]
    a*=np.array([1-max(0,pan),1+min(0,pan)])
    i=round(t*rate)
    mix[i:i+len(a)]+=a[:len(mix)-i]
play('*bunker*.wav',0,.16,34)
mix[round(29.6*rate):round(30.65*rate)]*=np.linspace(1,.055,round(1.05*rate))[:,None]
mix[round(30.65*rate):]*=.055
for t in (.31,4.14,4.43,4.72,18.88,19.17,19.46):
    play('Outside Footsteps/Dirt Step 2.wav',t,.25,.48)
for t in (2.87,6.92,7.97,10.21,13.89,15.47,16.78,22.33,23.46,25.13,26.99,29.45,32.13):
    play('*cloth-grab.wav',t,.155,.47)
for t in (10.6,13.0667,13.5,22.6667):
    play('Door Knock Sound.wav',t-.033,.58,.25,'highpass=f=95,lowpass=f=1800',.14)
    play('Stamp click.wav',t,.15,.12,pan=.14)
for t in (30.8,31.3667):
    play('*glass-tap.wav',t-.032,.69,.6,'aecho=0.8:0.76:73|141:0.23|0.09')
    play('Door Knock Sound.wav',t-.033,.24,.25,'highpass=f=175')
    # Short inharmonic resonances of a struck pane.
    z=np.arange(16800)/rate
    ring=sum(amp*np.sin(2*np.pi*hz*z)*np.exp(-z/decay) for hz,amp,decay in [(811,.115,.065),(1458,.074,.09),(2419,.055,.042),(3918,.023,.052)])
    i=round(t*rate)
    mix[i:i+len(z)]+=ring[:,None]
for t,gain in ((1.7,.22),(13.71,.24),(31.79,.48)):
    play('*horror-whoosh*.mp3',t,gain,2.1)
mix[-14000:]*=np.linspace(1,0,14000)[:,None]
with wave.open(str(out/'Foley.wav'),'wb') as f:
    f.setparams((2,2,rate,0,'NONE','not compressed'))
    f.writeframes((np.tanh(mix*1.6)*30700).astype('<i2').tobytes())
if '--sound' in sys.argv:sys.exit()
frames=Path(sys.argv[1])
assert all((frames/f'{i:04}.jpg').exists() for i in range(1020))
sp.run([ff,'-v','error','-y','-framerate','30','-i',str(frames/'%04d.jpg'),'-i',str(out/'Foley.wav'),'-vf',f"scale=in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p,eq=gamma=1.08:saturation=.92,ass={out}/Captions.ass:fontsdir=/System/Library/Fonts/Supplemental",'-c:v','libx264','-crf','16','-preset','veryfast','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-movflags','+faststart','-c:a','aac','-b:a','192k','-t','34',str(out/'Two-Taps.mp4')],check=True)
