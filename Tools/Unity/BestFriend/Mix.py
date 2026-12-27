"""Mix the dry performance and game Foley at 48 kHz. Run from the project root."""
from pathlib import Path
import subprocess as sp
import imageio_ffmpeg as ff
import numpy as np
import wave
import sys
root=Path('Docs/Marketing/TikTok/BestFriend')
assets=Path('Assets/_GoodCopBadCop/_Audio')
rate=48000
rng=np.random.default_rng(271)
def load(path,fx='anull'):
    data=sp.check_output([ff.get_ffmpeg_exe(),'-v','error','-i',str(path),'-af',fx,'-ar',str(rate),'-ac','2','-f','f32le','-'])
    return np.frombuffer(data,'<f4').reshape(-1,2).astype(float)
def insert(at,sound,gain):
    i=round(rate*at)
    part=mix[i:i+len(sound)]
    part+=sound[:len(part)]*gain
out=Path('Shorts/BestFriend')
mix=np.zeros((rate*464//10,2))
def save(name,x):
    with wave.open(str(out/name),'wb') as w:
        w.setparams((2,2,rate,0,'NONE','uncompressed'))
        w.writeframes((np.clip(x,-1,1)*32760).astype('<i2').tobytes())
def fx(pattern,time,peak,length=1,filters='anull'):
    data=load(next(assets.glob(pattern)),filters)[:round(rate*length)]
    data*=peak/max(.0001,np.max(abs(data)))
    data[-1800:]*=np.linspace(1,0,min(len(data),1800))[:,None]
    insert(time,data,1)
fx('*bunker*.wav',0,.046,46.4)
fx('*machine-gun-001-loop.ogg',0,.31,.51,'highpass=f=80,lowpass=f=5000')
fx('*mutant-scream.wav',0,.123,.73)
fx('*fleshgibbet*.wav',.43,.14,.49)
for j,start in enumerate([.70,1.11,1.61,2.14,3.82,12.88,22.53,26.11,30.23,33.12,37.21,40.1,43.22]):
    fx('*horror-whoosh*.mp3',start,.117 if j>2 else .16,.77,'atempo=1.31')
for t in [4,4.26,4.51,13.1,13.38,13.66]:
    fx('Outside Footsteps/Dirt Step '+str(int(t*10)%4+1)+'.wav',t,.109,.38)
for t in [2.36,4.86,6.74,7.55,9.56,13.55,15.4,16.45,22.84,23.7,25.27,28.1,33.52,37.69,40.13,44.57]:
    fx('*cloth-grab.wav',t,.082,.48)
for t in [5.04,6,9.38,14.27,15.92,17.99,23.98,25.48,26.17,32.04,34.38,44.38]:
    fx('*fleshgibbet*.wav',t,.21 if t in [14.27,26.17,17.99] else .063,.57,'asetrate=34600,aresample=48000')
for t in [10.9,11.7,12.6,20.48,21.19,22.19,28.02,28.81,29.82]:fx('Stamp click.wav',t,.14,.32)
for t in [30.5,33.48,37.48,40.38]:fx('Stamp.wav',t,.154,.47)
for t in [2.62,2.67,2.83,2.97,3.31,3.47]:
    insert(t,rng.normal(size=(990,2))*np.hanning(990)[:,None],.043)
save('Effects.wav',mix)
path=next(root.glob('*.wav'))
v=load(path,'highpass=f=82,acompressor=threshold=.1:ratio=2.7:attack=6:release=85:makeup=1.45')
insert(0,v,.117/np.sqrt(np.mean(v*v)))
for pitch,gain in [(.67,.25),(.51,.19)]:
    a=load(path,f'atrim=start=2.61:end=3.78,asetpts=PTS-STARTPTS,asetrate={round(rate*pitch)},aresample=48000,atempo={1/pitch},lowpass=f=3100')
    a=np.tanh(3*a/max(abs(a).max(),.001));a[:1536]*=np.linspace(0,1,1536)[:,None];a[-2544:]*=np.linspace(1,0,2544)[:,None]
    for i in range(3):insert(2.616+.07*i,a,gain*.36**i)
mix[-5000:]*=np.linspace(1,0,5000)[:,None]
save('Mix.wav',.94*np.tanh(mix*1.31))
