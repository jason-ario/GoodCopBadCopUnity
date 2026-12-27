"""Mix the dry performance and game Foley at 48 kHz. Run from the project root."""
from pathlib import Path
import subprocess as sp
import imageio_ffmpeg as ff
import numpy as np
import wave
import sys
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
voice=root/'PQK.wav'
# Remove slate, off-mic breaths and long gaps. Preserve the pace inside each phrase.
# Source in / source out / destination in seconds
cuts=[(1.24,4.99,0),(5.25,7.20,3.83),(7.48,8.82,5.88),(8.92,10.55,7.23),
      (10.83,12.5,8.91),(12.84,15.02,10.67),(15.77,18.50,12.97),
      (18.66,20.32,15.74),(20.49,21.93,17.44),(22.20,23.95,18.95),
      (24.47,26.62,20.83),(27.23,29.08,23.05),(29.37,31.62,24.96),
      (32.04,34.24,27.29),(34.56,36.83,29.71),(37.39,38.38,32.03),
      (38.51,40.06,33.12),(40.36,41.54,34.75),(41.64,42.66,35.93),
      (42.85,43.74,36.98),(43.91,46.02,37.96)]
clean='highpass=f=72,afftdn=nr=7:nf=-52,equalizer=f=255:t=q:w=1:g=-1.5,equalizer=f=3200:t=q:w=1:g=1.4,acompressor=threshold=0.078:ratio=2.5:attack=5:release=85:makeup=1.5'
raw=load(voice,clean)
mix=np.zeros((round(rate*41.6),2))
def save_to(path,data):
    path.parent.mkdir(parents=True,exist_ok=True)
    with wave.open(str(path),'wb') as out:
        out.setparams((2,2,rate,0,'NONE','not compressed'))
        out.writeframes((np.clip(data,-1,1)*32766).astype('<i2').tobytes())
for start,end,at in cuts:
    segment=raw[round(start*rate):round(end*rate)].copy()
    gain=np.clip(.122/np.sqrt(np.mean(segment**2)),.7,2.4)
    segment[:720]*=np.linspace(0,1,720)[:,None]
    segment[-1920:]*=np.linspace(1,0,1920)[:,None]
    insert(at,segment,gain)
tag=load(root/'Steam.wav',clean)[round(.263*rate):round(1.50*rate)]
tag[:480]*=np.linspace(0,1,480)[:,None]
tag[-1200:]*=np.linspace(1,0,1200)[:,None]
insert(40.2,tag,.122/np.sqrt(np.mean(tag**2)))
output=Path('Shorts/SecondSuspectSteam')
save_to(output/'PQK-Clean.wav',.94*np.tanh(mix*1.36))
def effect(pattern,at,peak,span=2):
    s=load(next(assets.glob(pattern)))[:round(rate*span)]
    s*=peak/np.max(abs(s))
    s[-2400:]*=np.linspace(1,0,min(2400,len(s)))[:,None]
    insert(at,s,1)
# Keep a clear consonant layer, pitch two shadows down independently.
for pitch,delay,gain in [(.68,.008,.32),(.51,.028,.23)]:
    s=load(voice,f'atrim=start=3.81:end=4.98,asetpts=PTS-STARTPTS,asetrate={round(rate*pitch)},aresample=48000,atempo={1/pitch},lowpass=f=3200')
    s=np.tanh(3*s/np.max(abs(s)))
    s[:1700]*=np.linspace(0,1,1700)[:,None]
    s[-3300:]*=np.linspace(1,0,3300)[:,None]
    for n in range(3):insert(2.57+delay+.073*n,s,gain*(.39**n))
# The second stem is a recording guide without the temporary narrator or vocal effects.
foley_only='--foley-only' in sys.argv
if foley_only:
    mix.fill(0)
for at in [2.58,2.61,2.66,2.96,3.34,3.40]:
    z=rng.normal(size=(880,2))*np.hanning(880)[:,None]
    insert(at,z,.043)
effect('*bunker*.wav',0,.046,42)
effect('*whoosh_electric*.wav',1.34,.16,1.25)
effect('*horror-whoosh*.mp3',2.30,.14,1.47)
for i,t in enumerate([3.93,4.23,4.54,13.07,13.37,13.68,23.15,23.45,23.76]):
    effect(f'Outside Footsteps/Dirt Step {1+i%4}.wav',t,.11)
for t in [2.09,7.02,8.7,14.42,17.06,20.69,23.94,25.36,27.85,29,38.65]:
    effect('*cloth-grab.wav',t,.075,.51)
for t in [17.60,35.3]:effect('*flashlight_on.wav',t,.14,.4)
effect('*glass-tap.wav',9.08,.16,.52)
for t in [10.74,11.38,12.44,20.90,21.59,22.52,29.78,30.46,31.47]:
    effect('Stamp click.wav',t,.125,.28)
for t in [32.53,35.23,37.42]:effect('Stamp.wav',t,.15,.49)
effect('Stamp click.wav',41.10,.16,.24)
mix=np.tanh(mix*1.46)
mix[-4500:]*=np.linspace(1,0,4500)[:,None]
save_to(output/('Foley.wav' if foley_only else 'PQK-Mix.wav'),mix)
