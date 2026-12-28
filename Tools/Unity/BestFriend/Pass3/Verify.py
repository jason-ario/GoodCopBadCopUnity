"""Verify the delivered pair after encoding. Run from the project root."""
import subprocess as sp
from pathlib import Path
import imageio_ffmpeg
import hashlib
import numpy as np
import re
import sys
ff=imageio_ffmpeg.get_ffmpeg_exe()
out=Path('Shorts/BestFriend/Pass-3')
spaced='--spaced' in sys.argv
show='--show' in sys.argv
if show and not spaced:raise ValueError('--show requires --spaced')
monitor='--monitor' in sys.argv
if monitor and (show or not spaced):raise ValueError('--monitor requires --spaced without --show')
clear='--clear' in sys.argv
light='--light' in sys.argv or clear
if light and not monitor:raise ValueError('--light requires --monitor')
if spaced:out=out/('Clear' if clear else 'Light' if light else 'Monitor' if monitor else 'Show' if show else 'Spaced')
duration=44.4 if spaced else 43.8
clock=lambda frame:frame
steam='--steam' in sys.argv
if '--39' in sys.argv:
    from Pace import clock,duration
    assert clear
    out=out.parent/('Hare' if steam else 'Cut39')
    if steam:duration=39
base=Path(__file__).parent
words=lambda x:re.sub('[^A-Z]', '',x.upper())
sub=(out/'Best-Friend.srt').read_text()
assert words(sub)==words((base/'Read.txt').read_text()+(' Play now on Steam.' if steam else ''))
print('Transcript matches,',sub.count('-->'),'cues')
def timestamps(srt):
    def seconds(txt):
        h,m,s,ms=map(int,re.split('[:,]',txt));return 3600*h+60*m+s+ms/1000
    return [(seconds(a),seconds(b)) for a,b in re.findall(r'([0-9:,]+) --> ([0-9:,]+)',srt)]
cues=timestamps(sub)
assert all(0<=a<b<=duration for a,b in cues)
assert all(y[0]>=x[1] for x,y in zip(cues,cues[1:]))
for cut in map(clock,(220,764,1274)):
    assert not any(round(a*60)<cut<round(b*60) for a,b in cues)
assert 'A PSYCHOPATH' in re.sub(r'\{[^}]*\}','',''.join((out/'Titles.ass').read_text().splitlines()))
def check_shoot(folder):
    # The lens path crosses batch boundaries. Check those boundaries as well
    # as the interiors of shots, excluding only the three editorial cuts.
    lens=np.concatenate([np.loadtxt(f,delimiter=',',ndmin=2) for f in sorted(folder.glob('lens-*.csv'))])
    cuts=[0,220,764,1274]
    if spaced:
        inserts=np.concatenate([np.loadtxt(f,delimiter=',',ndmin=2) for f in sorted((folder/'Outcomes').glob('lens-*.csv'))])
        tail=lens[lens[:,0]>=2459].copy()
        tail[:,0]+=36
        lens=np.concatenate([lens[lens[:,0]<1817],inserts,tail])
        cuts.extend([1817,1856,2022,2061,2257,2296,2413,2495])
    cuts.append(2664 if spaced else 2628)  # Lens logs always use the source clock.
    assert lens.shape==(cuts[-1],9) and np.array_equal(lens[:,0],np.arange(cuts[-1]))
    assert np.isfinite(lens).all()
    rot=lens[:,4:8]
    rot=rot/np.linalg.norm(rot,axis=1,keepdims=True)
    angle=np.rad2deg(2*np.arccos(np.clip(abs((rot[1:]*rot[:-1]).sum(axis=1)),0,1)))
    travel=np.linalg.norm(np.diff(lens[:,1:4],axis=0),axis=1)
    zoom=np.abs(np.diff(lens[:,8]))
    for a,b in zip(cuts,cuts[1:]):
        move,pan,fov=[x[a:b-1] for x in (travel,angle,zoom)]
        print(f'{a}–{b-1} peak step {move.max():.3f} m, {pan.max():.2f}° pan, {fov.max():.2f}° FOV')
        assert move.max()<.2 and fov.max()<3
        assert pan.max()<(10 if a==0 else 2)
    log=(folder/'live.txt').read_text().splitlines()
    assert log[-1]=='Finished'
    ticks=[line.split(' | ') for line in log if re.match(r'^\d+ \| ',line)]
    assert list(map(int,(row[0] for row in ticks)))==list(range(220))
    assert all(int(row[1])==int(ticks[0][1])+i for i,row in enumerate(ticks))
    assert all(s in ticks[0] for s in ['shield True','guns True','Shot Up']) and 'sound True' in ticks[0][4]
    hits=[tuple(map(int,re.findall(r'\d+',line))) for line in log if line.startswith('Hits ')]
    assert len(hits)==5 and all(a==0 for t,b,a,s in hits)
    assert any(b>0 and s>0 for t,b,a,s in hits)
    print('All 220 live frames consecutive. Hit samples (frame, bursts, active chunks, spray)',hits)

folders=[arg for arg in sys.argv[1:] if arg not in ('--spaced','--show','--monitor','--light','--clear','--39','--steam')]
if folders:check_shoot(Path(folders[0]))

def ffread(file,*args):
    return sp.check_output([ff,'-v','error','-xerror','-i',str(file),*args,'-'])
def check(file):
    a=hashlib.sha256(ffread(file,'-map','0:a','-c','copy','-f','adts')).digest()
    samples=ffread(file,'-map','0:a','-ac','1','-ar','48000','-f','s16le')
    sec=len(samples)/96000
    image=ffread(file,'-vf','scale=90:160,format=gray','-f','rawvideo')
    frames=np.frombuffer(image,np.uint8).reshape(-1,160,90)
    delta=np.abs(np.diff(frames.astype('int16'),axis=0)).mean(axis=(1,2))
    print(file.name,len(frames),'frames. Audio',round(sec,3),'s. Identical adjacent frames',int((delta==0).sum()),'Black frames',int((frames.max(axis=(1,2))<12).sum()))
    assert len(frames)==round(60*duration) and abs(sec-duration)<.025 and frames.max(axis=(1,2)).min()>12
    assert (delta==0).sum()==0
    print('Largest image changes', [int(i)+1 for i in np.argsort(delta)[-9:][::-1]])
    assert all(delta[clock(i)-1]>5 for i in (220,764,1274))
    if spaced:
        for cut in (1817,1856,2022,2061,2257,2296,2413,2495):
            assert delta[clock(cut)-1]>5, f'Missing result cut at frame {cut}'
    if steam:
        assert delta[2255]>5 and delta[2309]>1,'Check the Steam card and wishlist click'
    if monitor:
        start=clock(1074)
        rgb=ffread(file,'-ss',str(start/60),'-frames:v','60','-vf','scale=180:320,format=rgb24','-f','rawvideo')
        data=np.frombuffer(rgb,np.uint8).reshape(60,320,180,3)
        r,g,b=data[:,50:205,90:160].astype('int16').transpose(3,0,1,2)
        track=[]
        for frame in (r>185)&(g>140)&(g-b>55)&(r-b>72):
            y,x=np.where(frame)
            assert len(y)>12,'Lost the gold worm on the monitor'
            track.append(y.mean())
        assert track[0]-track[-1]>15 and np.abs(np.diff(track)).max()<8
        # Switching modes once should be the only major change on the monitor.
        scan=data.astype('int16')
        changes=np.abs(np.diff(scan[:,:208],axis=0)).mean(axis=(1,2,3))
        assert np.argmax(changes)+start+1==clock(1090)
        assert changes[clock(1118)-start-1:clock(1118)-start+1].max()<10,'Scan dropped at the capture batch boundary'
        print('Monitor checked: Skeletal to Organs, 60-frame parasite track, continuous scan at 1118')
    if show:
        # The red parasite must climb from cheek to brow in both encoded versions.
        rgb=ffread(file,'-ss','17.9','-frames:v','55','-vf','scale=180:320,format=rgb24','-f','rawvideo')
        data=np.frombuffer(rgb,np.uint8).reshape(55,320,180,3)
        r,g,b=data[:,:185].astype('int16').transpose(3,0,1,2)
        track=[]
        for frame in (r>155)&(r-g>55)&(r-b>75):
            y,x=np.where(frame)
            assert len(y)>8,'Worm lost during scan'
            track.append(y.mean())
        assert track[0]-track[-1]>32 and np.abs(np.diff(track)).max()<10
        print('Tracked parasite for',len(track),'frames, rise',round(track[0]-track[-1]),'px at 180x320')
    return a
assert check(out/'Best-Friend.mp4')==check(out/'Best-Friend-Clean.mp4')
print("Matching audio tracks")
