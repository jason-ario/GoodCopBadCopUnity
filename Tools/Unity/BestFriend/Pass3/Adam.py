"""Run Edit.py /private/tmp/bfAdam --spaced --monitor --clear --both --adam.
Inputs: 1.wav (Adam, mono 48k), Outcomes/ reshoots, sibling bfHare raw edit.
"""
import wave, subprocess as sp, os
import numpy as np
from pathlib import Path
import imageio_ffmpeg
# Centiseconds of verified silence in the continuous first read.
gaps=[(295,331),(518,541),(709,733),(923,952),(998,1019),(1141,1198),
      (1503,1531),(1780,1815),(1858,1878),(2004,2059),(2278,2308),
      (2431,2464),(2509,2530),(2653,2705),(2854,2888),(2935,2968),
      (3190,3226),(3291,3326),(3390,3417),(3513,3560),(3598,3639),
      (3846,3890),(4103,4153),(4242,4280)]
cuts=[(a+6,b-6) for a,b in gaps]
def trim(t):
    return t-sum(max(0,min(t,b)-a) for a,b in cuts)

def at(cs):return round(trim(cs)*.6)
# Attack markers for word highlights, in the uncut read.
beats=[
[0,24],[48,82],[96,107],[117,125,136],[159,172],
[331,350,374],[395],[415,426,464],[541,554],[581,595],[627,659],
[733,749],[760],[809,819,836],[850,865,878],[952],[1019],[1093,1108],
[1198,1206,1236],[1266],[1295,1329,1357],[1375,1393,1405],[1417],
[1531,1553,1583],[1599,1609,1627,1635],[1651,1679],[1687,1714],[1724],
[1815],[1878],[1956,1973],[2059,2073,2099],[2127,2150,2162,2174],
[2187],[2216],[2308,2321],[2344],[2366],[2464],[2530],[2605,2620],
[2705,2717,2730],[2758,2770],[2805,2818],
[2888],[2968,2985,3020],[3030,3054],[3078,3097,3138],
[3226],[3326,3341,3362],[3417,3429,3446],[3464,3487],
[3560],[3639,3650,3660],[3674,3682,3689,3698],[3735,3750,3774],[3788],
[3890,3903,3917],[3936,3963],[3991,4009,4045],[4153,4168,4176,4188],[4280]]
store=at(4280)
anchors=[(0,0),(94,100),(148,159),(220,327),(268,393),(358,539),(490,736),
         (605,878),(642,952),(764,1194),(940,1528),(1068,1672),(1124,1727),
         (1157,1815),(1274,2054),(1462,2305),(1511,2355),(1576,2464),
         (1717,2704),(1817,2886),(1856,2967),(2022,3224),(2061,3325),
         (2257,3558),(2296,3638),(2413,3744),(2495,3887),(2664,4149),(2724,4280)]
raw,edited=zip(*[(i,at(t)) for i,t in anchors])
def frame(i):return round(np.interp(i,raw,edited))
def prepare(d,out):
    src=d.parent/'bfHare'
    folder=d/'timed'
    folder.mkdir(exist_ok=True)
    frames=np.interp(np.arange(store),edited,raw).astype(int)
    frames=np.r_[frames, np.floor(np.interp(np.arange(2340-store),[0,32,2340-store],[0,32,84])).astype(int)+2724]
    for j,i in enumerate(frames):
        p=(src/'result-cut'/f'{i:04}.jpg')
        if 2257<=i<2495 or i>=2664:p=d/'Outcomes'/p.name
        if i>=2724:p=src/'store'/f'{1206+i-2724}.jpg'
        target=folder/f'{j:04}.jpg'
        if target.is_symlink():target.unlink()
        target.symlink_to(p.resolve(strict=True))
    (out/'Voiceover.txt').write_text((out.parent/'Hare/Voiceover.txt').read_text().replace('Play now','What do you choose?\n\nPlay now'))
    return folder

def mix(d,out):
    ff=imageio_ffmpeg.get_ffmpeg_exe()
    rate=48000
    def sound(p,filters='anull'):
        return np.frombuffer(sp.check_output([ff,'-v','error','-i',str(p),'-af',filters,'-ar','48000','-ac','2','-f','f32le','-']),'<f4').reshape(-1,2).copy()
    def save(name,data):
        with wave.open(str(out/name),'wb') as w:
            w.setparams((2,2,rate,0,'NONE','uncompressed'))
            w.writeframes((np.clip(data,-1,1)*32760).astype('<i2').tobytes())
    read=sound(d/'1.wav','highpass=f=68,acompressor=threshold=.115:ratio=2.7:attack=5:release=80')
    for a,b in reversed(cuts):
        read[a*480-384:a*480]*=np.linspace(1,0,384)[:,None]
        read[b*480:b*480+384]*=np.linspace(0,1,384)[:,None]
        read=np.concatenate([read[:a*480],read[b*480:]])
    voice=np.zeros((39*rate,2))
    voice[:len(read)]=read*(.125/np.sqrt(np.mean(read**2)))
    # A low double fades in only under the glitched final word of the hook.
    start=at(190)*800
    n=at(294)*800-start
    voice[start:start+n]+=voice[start+(.74*np.arange(n)).astype(int)]*(.52*np.hanning(n)**.32)[:,None]
    fx=np.zeros_like(voice)
    assets=Path('Assets/_GoodCopBadCop/_Audio')
    def layer(pattern,i,peak,length,filters='anull'):
        a=sound(next(assets.glob(pattern)),filters)[:int(rate*length)]
        a*=peak/max(.0001,np.max(abs(a)))
        a[:96]*=np.linspace(0,1,96)[:,None]
        a[-1600:]*=np.linspace(1,0,min(1600,len(a)))[:,None]
        part=fx[i*800:i*800+len(a)]
        part+=a[:len(part)]
    bed=sound(out.parent/'Clear/Effects.wav')
    # Keep the original live gun burst. Place the other cues independently.
    fx[:rate*2]=bed[:rate*2]
    fx[rate:rate*2]*=np.linspace(1,0,rate)[:,None]
    layer('*bunker*.wav',0,.038,38)
    for i in [94,214,752,1264,1705,2485,2656]:
        layer('*horror-whoosh*.mp3',frame(i),.115,.52,'atempo=1.32')
    for i in [221,765]:
        for j in range(3):layer(f'Outside Footsteps/Dirt Step {j+1}.wav',frame(i+j*16),.09,.32)
    for i in [264,493,1467,1928]:
        t=frame(i)
        low=30500 if i<1400 else 26200
        pitch=f'aresample=48000,asetrate={low},aresample=48000'
        layer('*tearing-paper*.wav',t,.19,.42,pitch+',lowpass=f=4600')
        layer('*fleshgibbet*.wav',t+4,.29,.48,pitch)
        # A throaty tail makes the jaw sound distinct even on phone speakers.
        speed={264:36200,493:39800,1467:31800,1928:34500}[i]
        layer('*mutant-scream.wav',t+5,.195 if i!=493 else .125,.77,
              f'atrim=start=0.16,aresample=48000,asetrate={speed},aresample=48000,lowpass=f=2900,afade=t=out:st=0.42:d=0.34')
        layer('Dog Sounds/*doggrowl2.wav',t+6,.168,.68,'atrim=start=0.21,'+pitch+',highpass=f=80')
        layer('*eating-juicy-meat.wav',t+12,.125,.33,'atrim=start=0.61,'+pitch)
    for i in [845,913,1393,1541,2136]:layer('*fleshgibbet*.wav',frame(i),.094,.27)
    layer('XRay Carriage.wav',frame(1007),.145,.83)
    layer('*metal-latching*.wav',frame(2076),.128,.62)
    layer('*4-beep-c.wav',frame(1068),.08,.19)
    for cs in [952,1019,1108,1815,1878,1973,2464,2530,2620]:layer('Stamp click.wav',at(cs),.15,.24)
    for i in [1817,2022,2257]:layer('Stamp.wav',frame(i)-5,.195,.48)
    layer('*cloth-grab.wav',frame(2434),.16,.38)
    layer('Stamp click.wav',frame(2467),.16,.23)
    layer('Stamp click.wav',store+round(32+22*(2340-store-32)/52),.19,.26)
    save('Effects.wav',fx)
    save('Mix.wav',.91*np.tanh(voice+fx))
