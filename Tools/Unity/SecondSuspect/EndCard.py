"""42-frame portrait Steam store animation. All interaction is simulated."""
from pathlib import Path
from PIL import Image,ImageDraw,ImageFont
import numpy as np
import math
art=Path('Docs/Marketing/TikTok/SecondSuspect')
fonts=Path('/System/Library/Fonts/Supplemental')
def ease(t):
    t=max(0,min(t,1))
    return t*t*(3-2*t)
def render(folder, samples=1):
    capsule=Image.open(art/'SteamCapsule.jpg').convert('RGB')
    logo=Image.open(art/'SteamLogo.png').convert('RGBA').resize((540,165),Image.Resampling.LANCZOS)
    bold=ImageFont.truetype(str(fonts/'Arial Bold.ttf'),76)
    small=ImageFont.truetype(str(fonts/'Arial Bold.ttf'),48)
    title=ImageFont.truetype(str(fonts/'Impact.ttf'),158)
    y,x=np.ogrid[:2560,:1440]
    glow=np.exp(-((y-730)**2+(x-520)**2)/850000)
    bg=Image.fromarray(np.uint8(np.array([8,17,32])+glow[:,:,None]*[32,76,105]))
    for frame_index in range(42*samples):
        i=frame_index/samples
        frame=bg.copy()
        p=ImageDraw.Draw(frame)
        pan=ease((i-5)/23)
        w=round(1370-104*pan+40*math.exp(-i/3)+i)
        h=round(w*353/616)
        left=(1440-w)//2
        top=round(600-250*pan-i*1.4)
        frame.paste(logo,(450,top-238),logo)
        p.rectangle((left-4,top-4,left+w+4,top+h+4),'#699fc2')
        frame.paste(capsule.resize((w,h),Image.Resampling.LANCZOS),(left,top))
        p.text((720,top+h+95),'FREE DEMO AVAILABLE',font=small,fill='#a6df55',anchor='mm')
        cy=top+h+285
        clicked=i>=27
        pressed=27<=i<=28
        bw=540 if pressed else 569
        bh=97 if pressed else 106
        a,b=((104,156,22),(66,112,17)) if clicked else ((35,159,224),(24,85,183))
        for j,c in enumerate(np.linspace(a,b,2*bw).astype(int)):
            p.line((720-bw+j,cy-bh,720-bw+j,cy+bh),tuple(c))
        p.text((720,cy),'On your wishlist' if clicked else 'Add to your wishlist',font=bold,fill='white',anchor='mm')
        if clicked:
            p.line([(325,cy),(353,cy+28),(407,cy-32)],'white',15)
        t=ease((i-1)/24)
        cx=round(390+750*t+55*math.sin(t*math.pi)+max(i-30,0)*4)
        py=round((top+h*.51)*(1-t)+(cy+60)*t)
        if clicked:
            r=round(28+134*ease((i-27)/12))
            p.ellipse((cx-r,py-r,cx+r,py+r),outline='white',width=max(0,round(14-(i-27))))
        scale=.81 if pressed else 1
        pts=[(cx+round(u*scale),py+round(v*scale)) for u,v in [(0,0),(13,184),(54,144),(88,214),(129,194),(94,126),(154,121),(0,0)]]
        p.polygon(pts,'white')
        p.line(pts,'#091017',12,joint='curve')
        p.text((720,2070),'PLAY NOW' if i<16 else 'ON STEAM',font=title,anchor='mm',fill='#ffdc34' if i>=16 else 'white',stroke_width=12,stroke_fill='#040710')
        frame.save(folder/f'{1206+frame_index:04}.jpg',quality=97)
if __name__=='__main__':
    import sys
    render(Path(sys.argv[1]))
