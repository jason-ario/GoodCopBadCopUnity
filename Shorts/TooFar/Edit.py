"""Run with Python 3 and ffmpeg (libass and x264), after Capture.cs."""
from pathlib import Path
import os, shutil, subprocess, sys

root = Path(__file__).resolve().parent
os.chdir(root)
audio = root.parents[1] / "Assets/_GoodCopBadCop/_Audio"
frames = Path('/private/tmp/georgieRushes')
ff = os.getenv("FFMPEG") or shutil.which("ffmpeg") or "/Applications/BlueStacks.app/Contents/MacOS/ffmpeg"

def run(*args):
    subprocess.run([ff, "-hide_banner", "-loglevel", "error", "-y", *args], check=True)

# Each beat begins on a picture frame at 30 fps. Stars mark stressed words in the guide.
beats = [
 (0,"Okay, so I think"), (28,"I’ve gone a little"), (50,"*too far*"), (75,"with the symptoms"), (97,"in my game."),
 (117,"Basically, I’m making"), (145,"a game where"), (165,"you work at a *checkpoint*"),
 (204,"and you’ve gotta figure out"), (231,"who’s *infected.*"),
 (252,"I started off"), (276,"pretty tame, you know?"),
 (306,"A *fever.*"), (333,"A little *twitch.*"), (369,"Bit of *vomiting.*"),
 (408,""), (426,"Perfectly *reasonable.*"),
 (468,"Then I added"), (487,"*black eyes…*"), (510,"these massive"), (533,"fucking *tumours…*"),
 (558,"*tentacles…*"), (590,""),
 (600,"And then at some point"), (637,"I caught myself"), (662,"sitting here going,"),
 (700,"“Hang on."), (719,"That’s not how"), (748,"a *worm* would move"), (779,"under someone’s *skin.*”"),
 (819,""), (844,"*Look at that.*"), (878,""), (887,"Oh yeah."),
 (918,"And I added *eggs.*"), (957,""), (990,"I don’t actually know"),
 (1032,"what I’m gonna put"), (1063,"in those yet."), (1100,"")
]

def timestamp(frame, ass=False):
    ms = round(frame * 1000/30)
    if ass:
        return f"0:00:{ms//1000:02}.{round(ms%1000/10):02}"
    return f"00:00:{ms//1000:02},{ms%1000:03}"

guide = """[Script Info]
ScriptType: v4.00+
PlayResX: 1080
PlayResY: 1920
WrapStyle: 0
ScaledBorderAndShadow: yes
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: VO,Arial Black,84,&H00F5FAFF,&H000000FF,&H00140D0D,&H88000000,-1,0,0,0,100,100,-1,0,1,6,4,5,110,110,10,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""
srt=[]
for (start,line),(end,_) in zip(beats,beats[1:]):
    if not line: continue
    srt.append(f"{len(srt)+1}\n{timestamp(start)} --> {timestamp(end)}\n{line.replace('*','')}\n")
    text = line.replace('*',r'{\c&H4DE1FF&}',1).replace('*',r'{\c&HF5FAFF&}')
    guide+=f"Dialogue: 0,{timestamp(start,True)},{timestamp(end,True)},VO,,0,0,0,,"+r"{\pos(513,1360)\fad(35,0)}"+text+"\n"
Path('Voiceover.srt').write_text('\n'.join(srt))
guide += r"Dialogue: 1,0:00:10.20,0:00:11.10,VO,,0,0,0,,{\pos(515,363)\fs104\c&H585BFF&\frz5\fscx80\fscy80\t(0,110,\fscx100\fscy100)}45.5°C" + "\n"
Path('Guide.ass').write_text(guide)

# Project audio only. Leave room for the developer's voice, with a hard drop before the eggs.
sounds=[
 ("2026 06*shortened.wav",0,30.53,.115),
 ("Stamp click.wav",1.65,.49,.44),
 ("398281*",5.21,1.45,.28),
 ("33786*wav",10.2,.57,.27),
 ("837165*",11.19,.63,.29),
 ("568594*spit.wav",12.54,.96,.45),
 ("411749*",14.26,1.28,.19),
 ("creatorshome*",15.59,2,.21),
 ("345985*",17.01,1.17,.26),
 ("837165*",18.65,1,.3),
 ("274211*",25.9,1.25,.28),
 ("freesound*Low Radiation.wav",26.0,2.06,.22),
 ("477705*",30.56,.58,.38),
 ("room-with*",30.6,6.07,.09)]
args=[]
filters=[]
for i,(pattern,t,length,vol) in enumerate(sounds):
    files=sorted(f for f in audio.glob(pattern) if f.suffix!='.meta')
    assert files, pattern
    args+=['-i',str(files[0])]
    delay=round(t*1000)
    filters.append(f'[{i}:a]aresample=48000,aformat=channel_layouts=stereo,atrim=duration={length},asetpts=PTS-STARTPTS,afade=t=out:st={max(0,length-.09)}:d=0.09,volume={vol},adelay={delay}|{delay}[s{i}]')
filters.append(''.join(f'[s{i}]' for i in range(len(sounds)))+f'amix=inputs={len(sounds)}:normalize=0,volume=1.45,alimiter=limit=0.72:level=0,apad,atrim=end_sample=1760000[mix]')
run(*args,'-filter_complex',';'.join(filters),'-map','[mix]','-c:a','pcm_s16le','Sound.wav')
if '--audio' in sys.argv: sys.exit()
assert all((frames/f'{i:04}.jpg').stat().st_size>10000 for i in range(1100))
for guide_mode in [False,True]:
    vf='scale=1080:1920:out_range=tv:out_color_matrix=bt709,format=yuv420p,eq=brightness=0.018:contrast=1.045:saturation=1.09'
    if guide_mode: vf+=',ass=Guide.ass'
    run('-framerate','30','-i',str(frames/'%04d.jpg'),'-i','Sound.wav','-vf',vf,
        '-c:v','libx264','-preset','veryfast','-crf','17','-colorspace','bt709','-color_primaries','bt709',
        '-color_trc','bt709','-c:a','aac','-b:a','224k','-movflags','+faststart',
        'Timing Guide.mp4' if guide_mode else 'Too Far.mp4')
