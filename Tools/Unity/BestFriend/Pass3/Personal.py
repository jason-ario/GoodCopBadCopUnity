"""Run from repo root with the personal VO.wav as argument. Recut the approved picture masters."""
from pathlib import Path
import subprocess as sp, sys, wave
import imageio_ffmpeg, numpy as np
import Adam
ff=imageio_ffmpeg.get_ffmpeg_exe()
src=Path('Shorts/BestFriend/Pass-3/Adam')
out=src.parent/'Jason'
out.mkdir(exist_ok=True)
# Keep soft consonants and remove inhale and mic bumps between takes. Units are 10 ms.
takes=[(30,412),(454,692),(715,895),(927,1125),(1157,1209),(1220,1368),
 (1450,1755),(1787,2044),(2092,2146),(2154,2302),(2375,2614),(2649,2788),
 (2826,2884),(2895,3034),(3084,3241),(3300,3360),(3374,3596),(3635,3709),
 (3734,3803),(3819,3934),(3987,4041),(4074,4296),(4343,4524),(4582,4676),(4715,4831)]
def clock(t):return sum(max(0,min(b,t)-a) for a,b in takes)
speed=1
def pos(t):return round(clock(t)*.6/speed)
# Manually marked words from the new recording.
words=[
 [30,56],[95,141],[162,176],[197,210,224],[280,296],
 [458,478,501],[515],[565,587,633],[719,735],[767,785],[823,842],
 [930,944],[957],[1016,1030,1045],[1057,1073,1084],[1160],[1223],[1297,1319],
 [1454,1461,1490],[1520],[1550,1582,1612],[1622,1640,1654],[1670],
 [1791,1809,1834],[1849,1860,1878,1888],[1907,1930],[1941,1967],[1982],
 [2095],[2157],[2227,2257],[2379,2399,2430],[2461,2483,2496,2505],
 [2516],[2548],[2654,2670],[2691],[2723],[2830],[2898],[2965,2995],
 [3088,3100,3120],[3149,3164],[3199,3212],
 [3304],[3377,3390,3417],[3425,3453],[3494,3509,3540],
 [3639],[3738,3751,3776],[3823,3835,3854],[3873,3904],
 [3992],[4078,4090,4103],[4118,4130,4138,4146],[4191,4210,4231],[4244],
 [4347,4360,4374],[4387,4418],[4450,4468,4496],[4586,4600,4611,4625],[4719,4742],[4771,4785]]
# Pin the major cuts and verdict icons, leaving continuous motion within each shot.
pins=[(0,30),(95,280),(182,455),(221,515),(302,716),(413,928),(499,1084),
 (533,1160),(568,1223),(621,1319),(646,1451),(836,1788),(923,1923),(956,1982),
 (995,2095),(1028,2157),(1085,2257),(1108,2376),(1247,2650),(1277,2691),
 (1330,2830),(1364,2898),(1418,2995),(1445,3085),(1541,3301),(1577,3375),
 (1717,3636),(1763,3736),(1873,3989),(1904,4076),(1967,4191),(2034,4344),
 (2168,4583),(2231,4716),(2263,4771),(2340,4831)]
old,new=map(list,zip(*[(i,pos(t)) for i,t in pins]))
new[-1]=2340
def frame(i):return round(np.interp(i,old,new))
print('speed',speed,'anchors',new)
def load(path,filters):
    return np.frombuffer(sp.check_output([ff,'-v','error','-i',str(path),'-af',filters,'-ar','48000','-ac','1','-f','f32le','-']),'<f4').copy()
def save(path,x):
    with wave.open(str(out/path),'wb') as w:
        w.setparams((1 if x.ndim==1 else 2,2,48000,0,'NONE','NONE'))
        w.writeframes((32760*np.clip(x,-1,1)).astype('<i2').tobytes())
def mix():
    raw=load(sys.argv[1],'highpass=f=82,equalizer=f=270:t=q:w=1.1:g=-1.6,equalizer=f=3400:t=q:w=1:g=1.3,acompressor=threshold=0.075:ratio=3:attack=3:release=80')
    pieces=[]
    for a,b in takes:
        x=raw[a*480:b*480]
        x[:770]*=np.linspace(0,1,770)
        x[-1200:]*=np.linspace(1,0,1200)
        x*=min(3.3,.127/np.std(x))
        pieces.append(x)
    voice=np.concatenate(pieces)[:48000*39]
    voice[-1300:]*=np.linspace(1,0,1300)
    save('Voice.wav',.96*np.tanh(voice))
    # Replace the lead for the exact word, with pitch and tempo compensated independently.
    a,b=pos(295)*800,pos(412)*800
    word=voice[a:b].copy()
    def drop(ratio):
        filters=f'asetrate={round(48000*ratio)},aresample=48000,atempo={1/ratio},highpass=f=54'
        data=sp.check_output([ff,'-v','error','-f','f32le','-ar','48000','-ac','1','-i','-',
                              '-af',filters,'-f','f32le','-'],input=np.pad(word,(0,4800)).astype('<f4').tobytes())
        return np.frombuffer(data,'<f4')[:len(word)]
    t=np.arange(len(word))/48000
    lead=drop(.74)
    grit=np.sin(2*np.pi*(33*t+6*t*t))
    wet=np.tanh(5.1*(lead*(1+.42*grit)+.42*drop(.54)))
    wet*=1.18*np.std(word)/np.std(wet)
    fade=np.minimum(1,np.minimum(t,t[::-1])/.015)
    voice[a:b]=word*(1-fade)+wet*fade
    save('Voice-Distorted.wav',.96*np.tanh(voice))
    # Reposition the effects stem independently of the voice. Keep jaw attacks and click transients intact.
    with wave.open(str(src/'Effects.wav')) as f:
        fx=np.frombuffer(f.readframes(f.getnframes()),'<i2').reshape(-1,2)/32768.
    points=sorted(set(old+[Adam.frame(i) for i in (94,264,493,845,1007,1068,1467,1928,2076,2434,2467)]+[2296]))
    bed=np.zeros_like(fx)
    # Crossfade in the spaces between cues without pitch-shifting the original samples.
    for j,i in enumerate(points[:-1]):
        start=frame(i)*800
        stop=frame(points[j+1])*800
        length=stop-start
        n=min(2600,length//4)
        offset=i*800-start
        seg=np.arange(start,stop)
        bed[seg]=fx[np.clip(seg+offset,0,len(fx)-1)]
        if j:
            s=np.arange(start-n,start)
            bed[s]=bed[s]*np.linspace(1,0,n)[:,None]+fx[s+offset]*np.linspace(0,1,n)[:,None]
    # Preserve the continuous automatic burst under the longer hook.
    blend=np.linspace(0,1,24000)[:,None]
    bed[:96000]=fx[:96000]
    bed[96000:120000]=fx[96000:120000]*(1-blend)+bed[96000:120000]*blend
    save('Effects.wav',bed)
    voice_gain = 10 ** (-1.5 / 20)
    save('Mix.wav',1.075*np.tanh(voice_gain*voice[:,None]+bed))
mix()
def stamp(f):
    ms=round(f*1000/60)
    return f'00:00:{ms//1000:02},{ms%1000:03}'
def tick(f):
    cs=f*100//60
    return f'0:00:{cs//100:02}.{cs%100:02}'
srt=[];ass=[]
for i,block in enumerate((src/'Best-Friend.srt').read_text().strip().split('\n\n')):
    _,_,phrase=block.replace("HE CLAIMS","HE CLAIMED").splitlines()
    ends=pos(words[i+1][0]) if i+1<len(words) else 2340
    times=[pos(t) for t in words[i]]+[ends]
    if i in (4,17,30,56,59,60):times[-1]=frame([182,646,1108,2034,2168,2231][(4,17,30,56,59,60).index(i)])
    assert times==sorted(set(times)),times
    srt.append(f'{i+1}\n{stamp(times[0])} --> {stamp(times[-1])}\n{phrase}\n')
    if i<44 or 57<=i<61:ass.extend(zip(times,times[1:]))
lines=(src/'Titles.ass').read_text().splitlines()
assert len(lines)-10==len(ass),(len(lines),len(ass))
for i,(a,b) in enumerate(ass,10):
    body=lines[i].split(',',3)[3]
    if 'WOMAN' not in body:body=body.replace("CLAIMS","CLAIMED")
    lines[i]=','.join(['Dialogue: 1',tick(a),tick(b),body])
(out/'Titles.ass').write_text('\n'.join(lines)+'\n')
(out/'Best-Friend.srt').write_text('\n'.join(srt))
if '--sound' in sys.argv:sys.exit()
# Retime the two matching masters on a high-precision clock. Take only the animated
# scorecard from the titled pass. Rebuild the other subtitles from new word marks.
terms=[f'clip(N-{a},0,{b-a})*{d-c}/{b-a}' for a,b,c,d in zip(old,old[1:],new,new[1:])]
timing="settb=1/60000,setpts='1000*("+'+'.join(terms)+")',fps=60,tpad=stop_mode=clone:stop=3,trim=end_frame=2340"
chain=f"[0:v]split=2[plain][shot];[plain]{timing}[clean];[shot][1:v]overlay=enable='between(n,1543,2034)'[scored];[scored]{timing},ass={out}/Titles.ass:fontsdir=/System/Library/Fonts/Supplemental[final]"
cmd=[ff,'-y','-v','error','-i',str(src/'Best-Friend-Clean.mp4'),'-i',str(src/'Best-Friend.mp4'),'-i',str(out/'Mix.wav'),'-filter_complex',chain]
for stream,name in [('final','Best-Friend'),('clean','Best-Friend-Clean')]:
    cmd+=['-map',f'[{stream}]','-map','2:a','-c:v','libx264','-preset','fast','-crf','15','-maxrate','36M','-bufsize','48M','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-pix_fmt','yuv420p','-c:a','aac','-b:a','256k','-movflags','+faststart',str(out/(name+'.mp4'))]
sp.run(cmd,check=True)
