"""Mix the 684-frame Night Watch cut at 48 kHz from the project root."""
from pathlib import Path
import wave, subprocess as sp
import numpy as np
import imageio_ffmpeg
ff=imageio_ffmpeg.get_ffmpeg_exe()
media=Path('Docs/Marketing/TikTok/TwoTaps/NightWatch')
out=Path('Shorts/TwoTapsNightWatch/Pass-3')
out.mkdir(exist_ok=True,parents=True)
rate=48000
def decode(path,fx='anull',dur=27):
    raw=sp.check_output([ff,'-loglevel','error','-i',str(path),'-af',fx,'-ac','2','-ar','48000','-t',str(dur),'-f','f32le','-'])
    return np.frombuffer(raw,'<f4').reshape(-1,2).astype(float)
mix=np.zeros((684*1600,2))
def envelope(points):
    return np.interp(np.arange(len(mix))/rate,*zip(*points))[:,None]
voice=decode(media/'Adam1.mp3','asetrate=58212,aresample=48000,highpass=f=84,acompressor=threshold=0.18:ratio=2.4:attack=4:release=62:makeup=1.18')
mix[:len(voice)]+=voice
score=decode(media/'Score.wav','highpass=f=43')
# Shorten one musical phrase. Break to room tone before the glass taps.
a=round(15.14*rate);b=round(18.14*rate);n=4500
score[a:a+n]=score[a:a+n]*np.linspace(1,0,n)[:,None]+score[b:b+n]*np.linspace(0,1,n)[:,None]
score=np.vstack((score[:a+n],score[b+n:]))[:len(mix)]
mix+=score*envelope([(0,.28),(.9,.17),(2.33,.19),(2.55,.015),(3.15,.1),(3.54,.185),(7.92,.15),(8.24,.087),(10.3,.13),(11.03,.22),(12.4,.15),(15.05,.165),(17.0,.205),(19.58,.34),(19.93,0),(20.965,0),(21.075,.35),(21.48,.24),(21.86,.115),(22.69,.15),(22.8,.0)])
def play(spec,frame,gain,dur=.6,fx='anull',pan=0,delay=0):
    path=next(Path('Assets/_GoodCopBadCop/_Audio').glob(spec)) if spec!='Shush.wav' else media/spec
    a=decode(path,fx,dur)
    a*=gain/max(.001,np.max(abs(a)))
    i=round(frame*1600-rate*delay)
    if i<0:a=a[-i:];i=0
    a=a[:len(mix)-i]
    a[-2400:]*=np.linspace(1,0,min(len(a),2400))[:,None]
    mix[i:i+len(a)]+=a*np.array([1-max(0,pan),1+min(0,pan)])
play('*bunker*.wav',0,.031,22.8)
for j,p in enumerate([1,6,11,16,23,29,36,46,55,64,375,382,389,399,406,413,420]):
    play('Outside Footsteps/Dirt Step '+str(j%5+1)+'.wav',p,.115 if p<40 else .083,.39,pan=(-1)**j*.24)
for p in [10,25,126,142,210,229,256,287,343,394,450,480,507,517,536,581,641,652]:
    play('*cloth-grab.wav',p,.068,.44,delay=.10)
for p,gain in [(53,.12),(140,.073),(310,.108),(391,.084),(553,.091),(633,.245)]:
    play('*horror-whoosh*.mp3',p,gain,1.42,delay=.11)
play('*mutant-scream.wav',44,.119,1.16,'highpass=f=200,lowpass=f=4700',-.09,.15)
play('*cloth-grab.wav',86,.063,.36,delay=.10)
play('*camera-flashing.wav',179,.086,.57,delay=.23)
play('*wood-grab*.wav',234,.18,.28,delay=.076)
play('*bell-ding.wav',268,.088,.59,delay=.02)
play('*mutant-scream.wav',307,.107,.94,'asetrate=36600,aresample=48000',.07,.22)
play('*window-hit*.wav',424,.132,.61,delay=.113)
play('Stamp.wav',494,.16,.43,delay=.175)
for p in [263,294,305,465]:
    play('Door Knock Sound.wav',p,.305,.244,'highpass=f=120,lowpass=f=2400',.07,.033)
    play('Stamp click.wav',p,.093,.09,pan=.07,delay=.009)
for p in (608,624):
    play('*glass-tap.wav',p,.452,.6,'aecho=0.8:0.71:74|151:0.25|0.13',.13,.032)
    play('Door Knock Sound.wav',p,.21,.24,'highpass=f=175',delay=.033)
    z=np.arange(16800)/rate
    ring=sum(amp*np.sin(2*np.pi*hz*z)*np.exp(-z/decay) for hz,amp,decay in [(811,.08,.077),(1458,.056,.09),(2419,.03,.045),(3918,.016,.05)])
    mix[1600*p:1600*p+len(z)]+=ring[:,None]
play('Shush.wav',660,.28,1.01,'highpass=f=260,lowpass=f=9900',delay=.115)
mix[:480]*=np.linspace(0,1,480)[:,None];mix[-2100:]*=np.linspace(1,0,2100)[:,None]
with wave.open(str(out/'Mix.wav'),'wb') as w:
    w.setparams((2,2,rate,0,'NONE','not compressed'))
    w.writeframes((np.tanh(mix*1.46)*28450).astype('<i2').tobytes())
