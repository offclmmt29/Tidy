from PIL import Image, ImageDraw, ImageFilter
import sys, os
S=2048
img=Image.new("RGBA",(S,S),(0,0,0,0))
# shadow
sh=Image.new("RGBA",(S,S),(0,0,0,0)); d=ImageDraw.Draw(sh)
m=200; d.rounded_rectangle([m,m+24,S-m,S-m+24],radius=370,fill=(0,0,0,150))
sh=sh.filter(ImageFilter.GaussianBlur(40)); img.alpha_composite(sh)
# body gradient
body=Image.new("RGBA",(S,S),(0,0,0,0)); bd=ImageDraw.Draw(body)
for y in range(m,S-m):
    t=(y-m)/(S-2*m); c=(int(52-22*t),int(54-24*t),int(62-26*t),255)
    bd.line([(m,y),(S-m,y)],fill=c)
mask=Image.new("L",(S,S),0); ImageDraw.Draw(mask).rounded_rectangle([m,m,S-m,S-m],radius=370,fill=255)
img.paste(body,(0,0),mask)
d=ImageDraw.Draw(img)
cols=[(61,139,255),(46,158,91),(245,159,0)]
x0,x1=470,1578; h=300; gap=70; top=560
for i,c in enumerate(cols):
    y=top+i*(h+gap)
    dark=tuple(int(v*0.72) for v in c)
    d.rounded_rectangle([x0+40,y-46,x0+400,y+60],radius=36,fill=dark+(255,))
    d.rounded_rectangle([x0,y,x1,y+h],radius=52,fill=c+(255,))
    d.rounded_rectangle([(x0+x1)//2-150,y+h//2-26,(x0+x1)//2+150,y+h//2+26],radius=26,fill=(255,255,255,215))
out=sys.argv[1]; os.makedirs(out,exist_ok=True)
for s in [16,32,128,256,512]:
    img.resize((s,s),Image.LANCZOS).save(f"{out}/icon_{s}x{s}.png")
    img.resize((s*2,s*2),Image.LANCZOS).save(f"{out}/icon_{s}x{s}@2x.png")
img.resize((512,512),Image.LANCZOS).save("/tmp/icon-preview.png")
