"""Numbered marks on the guide's screenshots: s/ in, img/ out."""
from PIL import Image,ImageDraw,ImageFont
B="/usr/share/fonts/truetype/liberation2/LiberationSans-Bold.ttf";N="/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf"
OR=(255,106,0)
def ann(src,out,crop,marks,width=1500,r=21):
    im=Image.open('s/'+src).convert('RGB');x0,y0,x1,y1=crop or (0,0,*im.size);im=im.crop((x0,y0,x1,y1));k=width/im.width
    im=im.resize((width,round(im.height*k)),Image.LANCZOS);d=ImageDraw.Draw(im);f=ImageFont.truetype(B,round(r*1.35))
    for n,(a,b,c,e),at in marks:
        a,b,c,e=[(v-o)*k for v,o in((a,x0),(b,y0),(c,x0),(e,y0))]
        d.rounded_rectangle((a-2,b-2,c+2,e+2),9,outline=(255,255,255),width=8);d.rounded_rectangle((a,b,c,e),8,outline=OR,width=4)
        p={'tl':(a,b),'tr':(c,b),'bl':(a,e),'br':(c,e),'l':(a-r-6,(b+e)/2),'r':(c+r+6,(b+e)/2),'t':((a+c)/2,b),'b':((a+c)/2,e),'u':((a+c)/2,e+r+5)}[at]
        px=min(max(p[0],r+4),im.width-r-4);py=min(max(p[1],r+4),im.height-r-4)
        d.ellipse((px-r-3,py-r-3,px+r+3,py+r+3),fill=(255,255,255));d.ellipse((px-r,py-r,px+r,py+r),fill=OR);d.text((px,py),str(n),font=f,fill='white',anchor='mm')
    im.save('img/'+out,quality=88);print(out,im.size)
ann('lobby.png','a_lobby.jpg',(480,0,1920,960),[(1,(828,448,1092,534),'u'),(2,(1098,448,1362,534),'u'),(3,(552,566,780,604),'l'),(4,(1120,566,1366,604),'r'),(5,(560,630,808,803),'l'),(6,(560,844,1360,935),'l'),(7,(1288,20,1672,80),'l'),(8,(1676,20,1894,80),'u')])
ann('drive.png','b_drive.jpg',None,[(1,(6,6,594,58),'br'),(2,(1284,2,1914,630),'l'),(3,(1420,8,1484,36),'l'),(4,(972,644,1440,936),'tr'),(5,(1646,666,1884,914),'l'),(6,(268,912,378,968),'r'),(7,(36,990,202,1070),'tr'),(8,(216,1006,598,1062),'t'),(9,(602,1006,820,1062),'r')],width=1800,r=25)
ann('velo.jpg','h_velo.jpg',(0,0,958,1232),[(1,(4,1202,414,1228),'r'),(2,(51,68,88,105),'u')],width=1000)
