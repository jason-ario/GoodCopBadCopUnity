"""Draw the two 4:3 broadcast cards in one texture. Requires Pillow."""
from PIL import Image,ImageDraw,ImageFont
import math
# Keep layout in 768 x 576 design units. Rasterize each card at 1024 x 768.
scale=4/3
def units(v):
    if isinstance(v, (tuple,list)):
        return tuple(units(n) for n in v)
    return round(v*scale)
im=Image.new('RGB',units((1536,576)),'#192735')
d=ImageDraw.Draw(im)
cream='#ffedbd'
red='#d13820'
blue='#233242'
def georgian(x,y,label,size,color='#352c21',anchor='mm'):
    font=ImageFont.truetype('Assets/_GoodCopBadCop/_Fonts/Fallback/NotoSansGeorgian-CondensedBold.ttf',size)
    # This project font contains only Georgian glyphs. Set digits separately.
    latin=ImageFont.truetype('/System/Library/Fonts/Supplemental/Arial Bold.ttf',round(size*.84))
    runs=[(c,font if 'ა'<=c<='ჰ' else latin) for c in label]
    width=sum(f.getlength(c) for c,f in runs)
    x-=width*{'lm':0,'mm':.5,'rm':1}[anchor]
    for c,f in runs:
        d.text((x,y+size*.31),c,fill=color,font=f,anchor='ls')
        x+=f.getlength(c)
def txt(x,y,t,h,c=cream):
    georgian(units(x),units(y),t,units(h),c)
for i in range(25):
    x=i*32
    d.line(units((x,0,x,576)),'#34475a',2)
    d.line(units((0,x,768,x)),'#34475a',2)
d.rectangle(units((0,44,768,112)),red)
txt(384,80,'საგანგებო გამოშვება',50)
d.ellipse(units((250,131,518,399)),fill=cream)
for a in (30,150,270):
    d.pieslice(units((271,152,497,378)),a,a+60,blue)
d.ellipse(units((352,233,416,297)),fill=cream)
d.ellipse(units((362,243,406,287)),fill=blue)
txt(384,455,'რადიაციული საფრთხე',50)
txt(384,524,'საფლავი  •  20 ოქტომბერი 1989',32)
news=im.crop(units((0,0,768,576)))
d.rectangle(units((768,0,1536,576)),cream)
for i in range(12):
    a=i*math.pi/6
    d.polygon(units([(1152,300)]+[(1152+700*math.cos(k),300+700*math.sin(k)) for k in (a,a+.24 )]),'#ecc88c')
d.rectangle(units((768,32,1536,109)),red)
txt(1152,73,'საფლავის საკონტროლო პუნქტი',42)
# Guard booth with illuminated windows and striped barrier
d.ellipse(units((1035,130,1269,364)),red)
d.polygon(units([(873,352),(1008,253),(1065,298),(1277,181),(1453,352)]),'#986040')
d.rectangle(units((1002,203,1137,364)),blue)
d.rectangle(units((984,186,1155,214)),blue)
for i in range(3):
    d.rectangle(units((1015+i*39,227,1044+i*39,288)),cream)
d.rectangle(units((1178,292,1210,373)),blue)
d.line(units((1193,303,1393,148)),cream,units(26))
for i in range(5):
    d.line(units((1193+40*i,303-31*i,1213+40*i,287-31*i)),red,26)
d.rectangle(units((768,350,1536,576)),blue)
txt(1152,402,'გვჭირდება ინსპექტორები',49)
d.line(units((835,445,1469,445)),red,6)
txt(1152,496,'ცვლაში 60 მანეთი',49)
im.paste(news,(0,0))
im.save('Assets/_GoodCopBadCop/Resources/SaplaviIntro/Broadcast.png')
# Saplavi rent statement, October 1989
im=Image.new('RGB',(512,700),'#e5d7b8')
d=ImageDraw.Draw(im)
ink='#352c21'
georgian(256,59,'საფლავი   •   1989',30)
georgian(256,129,'ბინის ქირა',58)
for i,(key,value) in enumerate([('თვე','ოქტომბერი'),('ბინა','27'),('გათბობა','—'),('წყალი','—'),('ელექტროენერგია','—')]):
    y=193+i*53
    d.line((44,y,468,y),ink,2)
    georgian(52,y+24,key,26,anchor='lm')
    georgian(458,y+24,value,26,anchor='rm')
d.rectangle((32,484,480,617),outline=red,width=7)
georgian(256,542,'ვალი   60 მანეთი',50,red)
im.save('Assets/_GoodCopBadCop/Resources/SaplaviIntro/Rent.png')
