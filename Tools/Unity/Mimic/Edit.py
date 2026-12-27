"""Run from repo root with the Unity frame directory as the first argument."""
from pathlib import Path
import numpy as np, runpy, subprocess as sp, sys, wave
import imageio_ffmpeg
ff=imageio_ffmpeg.get_ffmpeg_exe()
out=Path('Shorts/Mimic')
frames=Path(sys.argv[1])
rate=48000
def load(path,fx='anull'):
    return np.frombuffer(sp.check_output([ff,'-v','error','-i',str(path),'-af',fx,'-ar','48000','-ac','2','-f','f32le','-']),'<f4').reshape(-1,2).astype(float)
def put(at,x,peak=None,level=None):
    x=x.copy()
    n=min(len(x)//3,900)
    x[:n]*=np.linspace(0,1,n)[:,None]
    x[-n:]*=np.linspace(1,0,n)[:,None]
    if peak:x*=peak/np.max(abs(x))
    if level:x*=level/np.sqrt(np.mean(x*x))
    i=round(rate*at)
    mix[i:i+len(x)]+=x[:len(mix)-i]
def fx(name,t,peak,span):
    put(t,load(next(Path('Assets/_GoodCopBadCop/_Audio').glob(name)))[:round(rate*span)],peak)
mix=np.zeros((30*rate,2))
fx('*bunker*.wav',0,.057,30)
for t in [.09,.69,2.32,6.12,7.22,9.26,11.52,12.1,12.64,13.29,13.94,15.2,15.81,16,16.55,18.15,21.93,23.4,24.07,26.52,27.85,28.4]:
    fx('*cloth-grab.wav',t,.073,.37)
fx('*flashlight_on.wav',9.53,.15,.37)
fx('*flashlight_off.wav',11.28,.12,.36)
fx('Stamp click.wav',23.97,.18,.35)
fx('Stamp.wav',27.83,.15,.45)
for t,vol in [(15.59,.105),(20.55,.085),(26.53,.125)]:
    fx('*horror-whoosh*.mp3',t,vol,1.56)
# Two low heart sounds accelerate into the grasp.
for i,t in enumerate([17.6,18.6,19.55,20.42,21.23,22,22.73,23.44,24.1,24.72,25.3,25.85,26.37]):
    z=np.arange(13000)/rate
    pulse=np.sin(2*np.pi*(82*z-78*z*z))*np.exp(-z*21)*(1-np.exp(-z*180))
    for delay,k in [(0,1),(.173,.56)]:put(t+delay,np.repeat(pulse[:,None],2,1),(.084+.007*i)*k)
def save(name):
    with wave.open(str(out/name),'wb') as f:
        f.setparams((2,2,rate,0,'NONE','not compressed'))
        f.writeframes((.89*np.tanh(mix*1.42)*32767).astype('<i2').tobytes())
save('Foley.wav')
clean='highpass=f=80,equalizer=f=3200:t=q:w=1:g=1.3,acompressor=threshold=.04:ratio=2.8:attack=4:release=85'
voice=load(out/'music-30s-081a20434769.wav',clean)
pickup=load(out/'music-30s-d286211489ea.wav',clean)
for j in range(9):
    a=j*3
    put(a,voice[a*rate:(a+3)*rate],level=[.11,.11,.104,.11,.11,.108,.09,.12,.134,.079][j])
put(27.23,pickup[:round(2.75*rate)],level=.092)
shadow=load(out/"music-30s-d286211489ea.wav","atrim=end=2.72,asetrate=36000,aresample=48000,atempo=1.333,lowpass=f=1800")
put(27.25,shadow,level=.044)
save('Mix.wav')
rows=[s.split() for s in Path(__file__).with_name('Words.txt').read_text().splitlines()]
groups=[dict(words=list(zip(map(float,r[::2]),r[1::2])),end=float(n[0])) for r,n in zip(rows,rows[1:])]
render=runpy.run_path(str(Path.home()/'.codex/skills/checkpoint-short/scripts/captions.py'))['render']
titles=render(groups,'Impact',large=True)
# Leave the red handle and stamp clear through the pickup.
def position(line):
    if line.startswith('Dialogue:'):
        sec=float(line.split(',')[1].split(':')[-1])
        if 21<=sec<27:return line.replace('540,1536','540,1000')
    return line
(out/'Titles.ass').write_text('\n'.join(map(position,titles.splitlines()))+'\n')
if '--audio' in sys.argv:sys.exit()
assert all((frames/f'{i:04}.jpg').is_file() for i in range(900))
for sound,name in [('Mix.wav','The-Mimic.mp4'),('Foley.wav','The-Mimic-Clean.mp4')]:
    filters='scale=1080:1920:flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p'
    if sound=='Mix.wav':
        filters+=f',ass={out}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental'
    sp.run([ff,'-loglevel','error','-y','-framerate','30','-i',str(frames/'%04d.jpg'),
            '-i',str(out/sound),'-vf',filters,'-colorspace','bt709','-color_trc','bt709',
            '-color_primaries','bt709','-c:v','libx264','-preset','veryfast','-crf','16',
            '-maxrate','24M','-bufsize','36M','-c:a','aac','-b:a','192k','-movflags',
            '+faststart','-t','30',str(out/name)],check=True)
