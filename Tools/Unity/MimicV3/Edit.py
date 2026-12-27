"""Run from repo root with the Unity frame directory as the first argument."""
from pathlib import Path
import numpy as np, runpy, subprocess as sp, sys, wave
import imageio_ffmpeg
ff=imageio_ffmpeg.get_ffmpeg_exe()
out=Path('Shorts/MimicV3')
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
for t in [.12,.69,1.69,2.15,2.55,3.14,3.61,4.01,4.48,5.24,7.47,10.42,10.94,11.62,12.05,12.53,13.06,13.52,13.93,15.67,16.28,16.67,18.14,18.84,20.41,21.14,21.79,23.24,24.57,25.16,26.41,27.22,29.54]:
    fx('*cloth-grab.wav',t,.078,.265)
fx('*flashlight_on.wav',5.46,.17,.34)
fx('*flashlight_off.wav',7.51,.15,.34)
fx('*whoosh_electric*.wav',7.7,.165,1.12)
fx('Stamp click.wav',21.54,.19,.32)
fx('Stamp.wav',27.09,.17,.41)
for t,vol in [(13.34,.106),(19.45,.082),(24.82,.10),(27.42,.14)]:
    fx('*horror-whoosh*.mp3',t,vol,1.52)
# Accelerate the heartbeat after the first unexpected sign.
for i,t in enumerate([14.1,15.18,16.22,17.22,18.18,19.1,19.98,20.81,21.59,22.34,23.03,23.69,24.32,24.92,25.48,26.01,26.51,26.98]):
    z=np.arange(13000)/rate
    pulse=np.sin(2*np.pi*(82*z-78*z*z))*np.exp(-z*21)*(1-np.exp(-z*180))
    for delay,k in [(0,1),(.173,.56)]:put(t+delay,np.repeat(pulse[:,None],2,1),(.078+.005*i)*k)
def save(name):
    with wave.open(str(out/name),'wb') as f:
        f.setparams((2,2,rate,0,'NONE','not compressed'))
        f.writeframes((.89*np.tanh(mix*1.42)*32767).astype('<i2').tobytes())
save('Foley.wav')
clean='highpass=f=80,equalizer=f=3200:t=q:w=1:g=1.3,acompressor=threshold=.04:ratio=2.8:attack=4:release=85'
voice=load(Path('Shorts/MimicV2/music-30s-87d060033455.wav'),clean)
# Maintain level through the rapid count and bring the whispered ending forward.
cuts=[0,2.2,4.6,6.36,8.47,11.12,13.59,14.35,16.35,17.26,18.49,21,21.87,23.25,25.52,27.42,30]
levels=[.112,.105,.107,.112,.108,.112,.095,.101,.108,.11,.115,.128,.12,.118,.135,.079]
for start,end,level in zip(cuts,cuts[1:],levels):
    put(start,voice[round(start*rate):round(end*rate)],level=level)
shadow=load(Path('Shorts/MimicV2/music-30s-87d060033455.wav'),"atrim=start=28.38,asetpts=PTS-STARTPTS,asetrate=36000,aresample=48000,atempo=1.333,lowpass=f=2100")
put(28.4,shadow,level=.036)
save('Mix.wav')
rows=[s.split() for s in Path(__file__).with_name('Words.txt').read_text().splitlines()]
groups=[dict(words=list(zip(map(float,r[::2]),r[1::2])),end=float(n[0])) for r,n in zip(rows,rows[1:])]
for group in groups:
    if group['words'][0][0]==26.62: group['end']=27.49
render=runpy.run_path(str(Path.home()/'.codex/skills/checkpoint-short/scripts/captions.py'))['render']
titles=render(groups,'Impact',large=True)
# Leave the red handle and stamp clear through the pickup.
def position(line):
    if line.startswith('Dialogue:'):
        sec=float(line.split(',')[1].split(':')[-1])
        if 20<=sec<22 or 25.65<=sec<27:return line.replace('540,1536','540,1020')
        if 22<=sec<25.65:return line.replace('540,1536','540,1580')
        if 5.1<=sec<7.65:return line.replace('540,1536','540,1600')
    return line
(out/'Titles.ass').write_text('\n'.join(map(position,titles.splitlines()))+'\n')
if '--audio' in sys.argv:sys.exit()
assert all((frames/f'{i:04}.jpg').is_file() for i in range(900))
for sound,name in [('Mix.wav','The-Mimic.mp4'),('Foley.wav','The-Mimic-Clean.mp4')]:
    if sound=='Foley.wav' and '--titles-only' in sys.argv:continue
    filters='scale=1080:1920:flags=lanczos:out_color_matrix=bt709:out_range=tv,format=yuv420p'
    if sound=='Mix.wav':
        filters+=f',ass={out}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental'
    sp.run([ff,'-loglevel','error','-y','-framerate','30','-i',str(frames/'%04d.jpg'),
            '-i',str(out/sound),'-vf',filters,'-colorspace','bt709','-color_trc','bt709',
            '-color_primaries','bt709','-c:v','libx264','-preset','veryfast','-crf','16',
            '-maxrate','24M','-bufsize','36M','-c:a','aac','-b:a','192k','-movflags',
            '+faststart','-t','30',str(out/name)],check=True)
