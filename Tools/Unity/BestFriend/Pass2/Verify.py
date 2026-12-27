"""Verify the delivered pair after encoding. Run from the project root."""
import subprocess as sp
from pathlib import Path
import imageio_ffmpeg
import hashlib
import numpy as np
import re
ff=imageio_ffmpeg.get_ffmpeg_exe()
out=Path('Shorts/BestFriend/Pass-2')
base=Path(__file__).parent
words=lambda x:re.sub('[^A-Z]', '',x.upper())
sub=(out/'Best-Friend.srt').read_text()
assert words(sub)==words((base/'Read.txt').read_text())
print('Transcript matches,',sub.count('-->'),'cues')
def timestamps(srt):
    def seconds(txt):
        h,m,s,ms=map(int,re.split('[:,]',txt));return 3600*h+60*m+s+ms/1000
    return [(seconds(a),seconds(b)) for a,b in re.findall(r'([0-9:,]+) --> ([0-9:,]+)',srt)]
cues=timestamps(sub)
assert all(0<=a<b<=43.8 for a,b in cues)
assert all(y[0]>=x[1] for x,y in zip(cues,cues[1:]))
assert 'A PSYCHOPATH' in re.sub(r'\{[^}]*\}','',''.join((out/'Titles.ass').read_text().splitlines()))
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
    assert len(frames)==2628 and abs(sec-43.80)<.025 and frames.max(axis=(1,2)).min()>12
    assert (delta==0).sum()==0
    print('Largest image changes', [int(i)+1 for i in np.argsort(delta)[-9:][::-1]])
    assert delta[219]>5 and delta[729]>5 and delta[1273]>5
    return a
assert check(out/'Best-Friend.mp4')==check(out/'Best-Friend-Clean.mp4')
print("Matching audio tracks")
