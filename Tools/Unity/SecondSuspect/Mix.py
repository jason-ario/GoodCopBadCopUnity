"""Mix the dry performance and game Foley at 48 kHz. Run from the project root."""
from pathlib import Path
import subprocess as sp
import imageio_ffmpeg as ff
import numpy as np
import wave
root=Path('Docs/Marketing/TikTok/SecondSuspect')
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
voice=root/'Narrator.wav'
mix=load(voice,'highpass=f=70,acompressor=threshold=0.12:ratio=2.5:attack=6:release=90:makeup=1.4')
mix*=.81/np.max(np.abs(mix))
def effect(pattern,at,peak,span=2):
    s=load(next(assets.glob(pattern)))[:round(rate*span)]
    s*=peak/np.max(abs(s))
    s[-2400:]*=np.linspace(1,0,min(2400,len(s)))[:,None]
    insert(at,s,1)
# Keep a clear consonant layer, pitch two shadows down independently.
for pitch,delay,gain in [(.68,.008,.32),(.51,.028,.23)]:
    s=load(voice,f'atrim=start=2.74:end=3.76,asetpts=PTS-STARTPTS,asetrate={round(rate*pitch)},aresample=48000,atempo={1/pitch},lowpass=f=3200')
    s=np.tanh(3*s/np.max(abs(s)))
    s[:1700]*=np.linspace(0,1,1700)[:,None]
    s[-3300:]*=np.linspace(1,0,3300)[:,None]
    for n in range(3):insert(2.74+delay+.073*n,s,gain*(.39**n))
for at in [2.76,2.79,2.84,3.13,3.49,3.55]:
    z=rng.normal(size=(880,2))*np.hanning(880)[:,None]
    insert(at,z,.043)
effect('*bunker*.wav',0,.046,42)
effect('*whoosh_electric*.wav',1.34,.16,1.25)
effect('*horror-whoosh*.mp3',2.48,.17,1.47)
for i,t in enumerate([4.14,4.61,5.14,5.68,13.27,13.78,14.31,23.22,23.76,24.39]):
    effect(f'Outside Footsteps/Dirt Step {1+i%4}.wav',t,.11)
for t in [2.22,7.17,8.7,14.52,17.15,20.79,24.8,28.65,29.48,30.54,39.64]:
    effect('*cloth-grab.wav',t,.075,.51)
for t in [17.65,36.54]:effect('*flashlight_on.wav',t,.14,.4)
effect('*glass-tap.wav',9.08,.16,.52)
for t in [11,11.52,12.54,21,21.53,22.57,31.66,32.21,33.27]:
    effect('Stamp click.wav',t,.125,.28)
for t in [33.85,36.08,38.15]:effect('Stamp.wav',t,.15,.49)
mix=np.tanh(mix*1.33)
mix[-4500:]*=np.linspace(1,0,4500)[:,None]
with wave.open(str(root/'Mix.wav'),'wb') as out:
    out.setparams((2,2,rate,0,'NONE','not compressed'))
    out.writeframes((mix*32766).astype('<i2').tobytes())
