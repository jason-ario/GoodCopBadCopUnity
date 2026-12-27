"""Finish both versions, keeping story-critical contact marks on the text-free edit."""
from pathlib import Path
import sys,math,subprocess as sp
import imageio_ffmpeg
out=Path('Shorts/TwoTapsNightWatch/Pass-3')
out.mkdir(parents=True,exist_ok=True)
frames=Path(sys.argv[1])
ff=imageio_ffmpeg.get_ffmpeg_exe()
assert all((frames/f'{i:04}.jpg').is_file() for i in range(684))
def tick(i):
    # libass timestamps have centisecond precision. Never start one frame late.
    c=i*100//30
    return f"0:00:{c//100:02}.{c%100:02}"
def interval(a,b,text,z=1):
    return f'Dialogue: {z},{tick(a)},{tick(b)},VO,,0,0,0,,{text}\n'
ass="""[Script Info]
ScriptType: v4.00+
PlayResX: 1080
PlayResY: 1920
WrapStyle: 2
[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: VO,Impact,124,&H00FFFFFF,&H000000FF,&H00000000,&H65000000,0,0,0,0,108,100,0,0,1,9,5,5,40,40,0,1
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
"""
for hit in [263,294,305,465,608,624]:
    x,y=map(float,(frames/f'{hit:04}.cue').read_text().split()[:2])
    glass=hit>600
    length=10 if not glass else min(14,634-hit)
    for j in range(length):
        p=1-(1-j/length)**2
        shapes=[]
        if glass:
            for r in [24+149*p,13+103*p]:
                shapes.append([(x+r*math.cos(i*math.pi/32),y+r*math.sin(i*math.pi/32)) for i in range(65)])
        for angle in ([.08,.72,1.43,2.22,2.87,3.93,4.65,5.3] if glass else [1.1,1.82,2.48,3.18,3.81]):
            s=-1 if hit in (263,465) else 1
            shapes.append([(x+s*r*math.cos(angle),y+r*math.sin(angle)) for r in [34+106*p,102+62*p]])
        color='FFF3CE' if glass else '54EFFF'
        for pts in shapes:
            path="m "+" l ".join(f"{round(a)} {round(b)}" for a,b in pts)
            alpha=round(12+240*(j/length)**1.26)
            tags=rf"{{\an7\pos(0,0)\p1\fscx100\fscy100\1a&HFF&\3c&H{color}&\3a&H{alpha:02X}&\bord{4 if glass else 7}\shad0\blur1}}"
            ass+=interval(hit+j,hit+j+1,tags+path)
sub='--clean' not in sys.argv
if sub:
    from Type import captions
    ass+=captions(interval,out)
name='Two-Taps' if sub else 'Two-Taps-Clean'
(out/(name+'.ass')).write_text(ass)
vf="scale=1080:1920:flags=lanczos:in_range=full:out_range=tv:out_color_matrix=bt709,format=yuv420p,eq=gamma=1.086:saturation=.97:contrast=1.014,ass="+str(out/(name+'.ass'))+':fontsdir=/System/Library/Fonts/Supplemental'
sp.run([ff,'-v','error','-y','-framerate','30','-i',str(frames/'%04d.jpg'),'-i',str(out/'Mix.wav'),'-vf',vf,'-af','volume=1.78dB','-c:v','libx264','-crf','15','-preset','fast','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-movflags','+faststart','-c:a','aac','-b:a','256k','-t','22.8',str(out/(name+'.mp4'))],check=True)

