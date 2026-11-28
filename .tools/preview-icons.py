from PIL import Image,ImageDraw
from pathlib import Path
files=list(Path('.tools/dump/icon-reference').glob('*.png'))+list(Path('data/sprites').glob('*.png'))
a=Image.new('RGB',(len(files)*140,170),(43,44,40));d=ImageDraw.Draw(a)
for i,f in enumerate(files):
 im=Image.open(f).convert('RGBA'); im.thumbnail((110,128),Image.Resampling.NEAREST); im=Image.open(f).convert('RGBA').resize((Image.open(f).width*3,Image.open(f).height*3),Image.Resampling.NEAREST); a.paste(im,(i*140+12,5),im);d.text((i*140+5,140),f.stem,fill='white')
a.save('.tools/dump/icon-reference/contact.png')
