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
out=Path('Shorts/BestFriend/Pass-2')
out.mkdir(exist_ok=True,parents=True)
mix=np.zeros((rate*4672//100,2))
def save(name,x):
    with wave.open(str(out/name),'wb') as w:
        w.setparams((2,2,rate,0,'NONE','uncompressed'))
        w.writeframes((np.clip(x,-1,1)*32760).astype('<i2').tobytes())
def fx(pattern,time,peak,length=1,filters='anull'):
    data=load(next(assets.glob(pattern)),filters)[:round(rate*length)]
    data*=peak/max(.0001,np.max(abs(data)))
    data[-1800:]*=np.linspace(1,0,min(len(data),1800))[:,None]
    insert(time,data,1)
# All times use the guide's clock. The 60 Hz capture used a 16/900 s tick.
fx('*bunker*.wav',0,.048,46.72)
shot=16*16/900
# This is the AudioSource clip referenced by the live machine, including its
# own first transient and tail. Attenuate as we turn away from the glass.
gun=load(next(assets.glob('*50-caliber-mg.wav')),'highpass=f=68,equalizer=f=2100:t=q:w=.71:g=-4,lowpass=f=6900')
clock=np.arange(len(gun))/rate
envelope=np.interp(clock,[0,.031,.13,.49,.59,1.10,1.44,1.72,2.25,3.1],[.186,.168,.091,.129,.065,.067,.058,.024,.009,0])
insert(shot,gun*envelope[:,None]/max(.001,np.max(abs(gun))),1)
fx('Close Window.wav',0,.076,.35,'atrim=start=0.34')
fx('*fleshgibbet*.wav',.54,.078,.49)
for j,start in enumerate([1.53,3.79,12.82,22.50,26.05,30.14,43.34]):
    fx('*horror-whoosh*.mp3',start,.153 if j==0 else .088,.77,'atempo=1.31')
for t in [4,4.26,4.51,13.1,13.38,13.66]:
    fx('Outside Footsteps/Dirt Step '+str(int(t*10)%4+1)+'.wav',t,.101,.38)
for t in [2.39,4.86,6.74,7.55,9.56,13.55,15.26,16.45,22.84,23.7,25.27,28.1,30.66,44.57]:
    fx('*cloth-grab.wav',t,.078,.48)
for t in [5.04,6,9.38,14.11,15.80,17.78,23.98,25.48,26.15,30.79]:
    fx('*fleshgibbet*.wav',t,.166 if t in [14.11,26.15,17.78] else .057,.57,'asetrate=34600,aresample=48000')
for j,t in enumerate([14.40,18.20,26.52]):
    fx('*eating-juicy-meat.wav',t,.086,.49,'atrim=start='+str(.61+j*.91)+',asetrate=32100,aresample=48000')
for t in [10.9,11.7,12.6,20.48,21.19,22.19,28.02,28.81,29.82]:fx('Stamp click.wav',t,.14,.32)
for t in [32.30,35.63,39.49]:fx('Stamp.wav',t-.151,.175,.6)
for t in [2.62,2.67,2.83,2.97,3.31,3.47]:
    insert(t,rng.normal(size=(990,2))*np.hanning(990)[:,None],.043)
# Leave the last question dry, including the short silence before “have”.
mix[round(43.37*rate):]*=np.linspace(1,.16,len(mix)-round(43.37*rate))[:,None]
save('Effects.wav',mix)
path=next(root.glob('music-46.4s-*.wav'))
tail=next((root/'Pass2').glob('music-16.9s-*.wav'))
def read(path):
    data=load(path,'highpass=f=82,acompressor=threshold=.1:ratio=2.7:attack=6:release=85:makeup=1.45')
    data=data*.117/np.sqrt(np.mean(data*data))
    return data
v=read(path)[:round(30.25*rate)]
new=read(tail)
v[-2800:]*=np.linspace(1,0,2800)[:,None]
new[:round(.44*rate)]=0
new[round(.44*rate):round(.53*rate)]*=np.linspace(0,1,round(.09*rate))[:,None]
insert(0,v,1)
insert(29.98,new,1.02)
for pitch,gain in [(.67,.25),(.51,.19)]:
    a=load(path,f'atrim=start=2.61:end=3.78,asetpts=PTS-STARTPTS,asetrate={round(rate*pitch)},aresample=48000,atempo={1/pitch},lowpass=f=3100')
    a=np.tanh(3*a/max(abs(a).max(),.001));a[:1536]*=np.linspace(0,1,1536)[:,None];a[-2544:]*=np.linspace(1,0,2544)[:,None]
    for i in range(3):insert(2.616+.07*i,a,gain*.36**i)
mix[-5000:]*=np.linspace(1,0,5000)[:,None]
save('Mix.wav',.94*np.tanh(mix*1.31))
