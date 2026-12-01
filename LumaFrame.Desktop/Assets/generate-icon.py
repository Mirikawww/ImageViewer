from PIL import Image, ImageDraw
from pathlib import Path
import sys
p = Path(sys.argv[1]); S = 6
im = Image.new('RGBA',(256*S,256*S)); d=ImageDraw.Draw(im)
def box(points): return tuple(round(x*S) for x in points)
def line(points, color, w): d.line([(round(x*S),round(y*S)) for x,y in points], fill=color, width=w*S, joint='curve')
d.rounded_rectangle(box((7,7,249,249)),58*S, fill='#272727',outline='#575757',width=2*S)
for pts in [[(55,105),(55,68),(68,55),(104,55)],[(152,55),(188,55),(201,68),(201,105)],[(55,152),(55,188),(68,201),(104,201)],[(152,201),(188,201),(201,188),(201,152)]]:
 line(pts,'#F2F2F2',12)
 for x,y in (pts[0],pts[-1]): d.ellipse(box((x-6,y-6,x+6,y+6)),fill='#F2F2F2')
d.polygon([tuple(int(v*S) for v in xy) for xy in [(70,163),(107,114),(131,145),(148,123),(187,163)]], fill='#F2F2F2')
d.ellipse(box((138,79,162,103)), fill='#F2F2F2')
im = im.resize((256,256),Image.Resampling.LANCZOS)
im.save(p/'LumaFrame.ico', sizes=[(16,16),(24,24),(32,32),(48,48),(64,64),(128,128),(256,256)])
im.save(p/'LumaFrame.png')
