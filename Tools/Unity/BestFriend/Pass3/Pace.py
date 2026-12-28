"""39 s cut. All markers refer to the approved 60 Hz Clear timeline."""
import re, wave, sys
import numpy as np

# Quiet intervals only. Retain a beat after each verdict and the complete final word.
cuts=[[477,8],[671,6],[718,7],[1189,8],[1238,5],[1451,13],[1568,6],[1606,8],[1656,6],[1707,7],[1800,9],[1846,14],[1988,21],[2060,7],[2126,12],[2216,28],[2288,18],[2397,10],[2576,18],[2657,7]]
remaining=2664-sum(length for _,length in cuts)
duration=37.6 if "--steam" in sys.argv else 39
tempo=16/15*remaining/(duration*60)

def clock(frame):
    return round((frame-sum(min(length,max(0,frame-a)) for a,length in cuts))*duration*60/remaining)

# Spread the shortened holds across their surrounding gestures. Preserve every
# editorial cut, spoken caption onset, rabbit reveal, scan switch and final grip.
def retime(folder):
    srt=folder/'Best-Friend.srt'
    points={0,220,605,764,1090,1126,1274,1817,1856,2022,2061,2257,2296,2413,2468,2495,2664}
    def remap(m):
        sec,ms=map(int,m.groups())
        frame=round((sec+ms/1000)*60)
        points.add(frame)
        new=round(clock(frame)*1000/60)
        return f'00:00:{new//1000:02},{new%1000:03}'
    sub=re.sub(r'00:00:(\d\d),(\d\d\d)',remap,srt.read_text())
    srt.write_text(sub)
    points=sorted(points)
    keep=[]
    for a,b in zip(points,points[1:]):
        size=clock(b)-clock(a)
        # Adjacent one-frame markers can quantize to the same output frame.
        if size==0 and b-a==1:continue
        assert 0<size<=b-a
        keep.extend(np.linspace(a,b-1,size).round().astype(int))
    assert len(set(keep))==round(duration*60)
    dropped=sorted(set(range(2664))-set(keep))
    tests=[f'eq(n,{i})' for i in dropped]
    expr='+'.join('('+'+'.join(tests[i:i+24])+')' for i in range(0,len(tests),24))
    return f"select='not({expr})',setpts=N/(60*TB)"

def tighten(path):
    with wave.open(str(path)) as w:
        params=w.getparams()
        x=np.frombuffer(w.readframes(params.nframes),dtype='<i2').reshape(-1,2).copy()
    assert params.framerate==48000 and len(x)==2664*800*16//15
    sample=lambda f:round(f*800*16/15)
    w=480
    ramp=np.linspace(0,1,w)[:,None]
    for frame,length in reversed(cuts):
        a,b=sample(frame),sample(frame+length)
        if b==len(x):
            x=x[:a]
            x[-w:]=(1-ramp)*x[-w:]
        else:
            x[a-w:a]=x[a-w:a]*(1-ramp)+x[b-w:b]*ramp
            x=np.concatenate((x[:a],x[b:]))
    with wave.open(str(path),'wb') as f:
        f.setparams(params)
        f.writeframes(x.tobytes())
