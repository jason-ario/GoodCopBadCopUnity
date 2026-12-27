"""Verify the delivered pair after encoding. Run from the project root."""
import subprocess as sp
from pathlib import Path
import imageio_ffmpeg
import hashlib
import numpy as np
import re
ff=imageio_ffmpeg.get_ffmpeg_exe()
out=Path('Shorts/BestFriend')
base=Path(__file__).parent
words=lambda x:re.sub('[^A-Z]', '',x.upper())
sub=(out/'Best-Friend.srt').read_text()
assert words(sub)==words((base/'Read.txt').read_text())
print('Transcript matches,',len(sub.split('-->'))-1,'cues')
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
    assert len(frames)==1305 and abs(sec-43.5)<.04 and frames.max(axis=(1,2)).min()>12
    return a
assert check(out/'Best-Friend.mp4')==check(out/'Best-Friend-Clean.mp4')
print("Matching audio tracks")
