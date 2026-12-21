"""Run after Breach.Main with a full render."""
from pathlib import Path
import os, subprocess, shutil
here = Path(__file__).resolve().parent
sound = here.parents[1]/"Assets/_GoodCopBadCop/_Audio"
ff = os.getenv("FFMPEG") or shutil.which("ffmpeg") or "/Applications/BlueStacks.app/Contents/MacOS/ffmpeg"
args = [ff,"-y","-loglevel","error"]
filters = []
def cue(frame, path, duration, gain, rate=1):
    file = next(sound.glob(path))
    args.extend(["-i",str(file)])
    n = len(filters)
    delay = round(frame*1000/30)
    filters.append(f"[{n}:a]aresample=48000,asetrate={int(48000*rate)},aresample=48000,aformat=channel_layouts=stereo,atrim=duration={duration},asetpts=PTS-STARTPTS,volume={gain},afade=t=out:st={duration*.78}:d={duration*.22},adelay={delay}|{delay}[a{n}]")
cue(0,"2026*Ambient*.wav",12,.33)
cue(0,"PaperSlap.wav",.35,.3)
cue(8,"Stamp.wav",.53,1.3)
cue(10,"Stamp click.wav",.32,.6)
cue(24,"212602*.ogg",.79,.73)
cue(31,"837165*.wav",.7,.48)
cue(50,"Hurt 2.wav",.59,.39)
cue(56,"274211*.wav",1.4,.48,.8)
cue(65,"345985*.wav",1.17,.44,.74)
cue(94,"396797*.wav",1.5,.36,.9)
for j in range(5):
    cue(99+10*j,f"Outside Footsteps/Dirt Step {j+1}.wav",.48,.35)
for frame in (120,146):
    cue(frame,"427595*.wav",1,.95)
    cue(frame+2,"837165*.wav",.55,.56)
cue(130,"Shotgun Reload.wav",.52,.74,1.2)
cue(158,"Hurt 3.wav",.85,.7)
cue(179,"Hurt 4.wav",.8,.52,.94)
for j in range(6):
    cue(155+j*9,f"Footsteps/Footstep {j+1}.wav",.54,.55,.94)
cue(214,"33786*.wav",.36,.45)
cue(222,"396797*.wav",1.22,.68,1.19)
cue(227,"448004*.wav",1,.92)
cue(228,"219847*.flac",1.18,.55)
cue(234,"Hurt_1.wav",.63,.58)
cue(244,"Pound On Door.wav",.4,.36,1.33)
cue(251,"837165*.wav",.48,.32,.78)
cue(263,"Light Flicker.wav",1.34,.65)
for j in range(4):
    cue(263+j*11,f"Footsteps/Footstep {j+2}.wav",.52,.68,.96)
cue(299,"726640*.wav",2,.28)
cue(305,"Mutant Hurt 2.wav",1.96,.7,.54)
cue(325,"Hit Fence.wav",1.1,1.35,.84)
cue(326,"732993*.wav",1.15,.72,.82)
cue(330,"396797*.wav",1,.56,.53)
inputs = "".join(f"[a{i}]" for i in range(len(filters)))
filters.append(f"{inputs}amix=inputs={len(filters)}:normalize=0,alimiter=limit=0.92:level=0,volume=0.74,apad,atrim=duration=12,afade=t=out:st=11.88:d=0.12[out]")
subprocess.run(args+["-filter_complex",";".join(filters),"-map","[out]",str(here/"Effects.wav")],check=True)
subprocess.run([ff,"-y","-loglevel","error","-framerate","30","-i","/private/tmp/breach/%04d.jpg","-i",str(here/"Effects.wav"),"-vf","format=yuv420p","-c:v","libx264","-preset","fast","-crf","15","-c:a","aac","-b:a","256k","-movflags","+faststart","-t","12",str(here/"Breach.mp4")],check=True)
