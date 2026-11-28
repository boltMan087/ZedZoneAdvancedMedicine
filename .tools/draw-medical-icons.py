"""Original 32px medical art. Run with the project-local Python (Pillow).

No extracted game pixels are used. Coordinates, palette and wear are deterministic.
Output: data/sprites; review sheet: docs/medical-icons.png.
"""
from pathlib import Path
from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'data' / 'sprites'
EDGE = '#34352e'
CLOTH = '#b6afa0'
LIGHT = '#d2cbb9'
SHADE = '#837d6e'
WOOD = '#826047'


class Icon:
    def __init__(self):
        self.im = Image.new('RGBA', (32, 32))
        self.d = ImageDraw.Draw(self.im)

    def box(self, xy, color, outline=None):
        self.d.rectangle(xy, fill=color, outline=outline)

    def line(self, xy, color, width=1):
        self.d.line(xy, fill=color, width=width)

    def poly(self, xy, color, outline=None):
        self.d.polygon(xy, fill=color, outline=outline)

    def cross(self, x, y, color='#c4bda7'):
        self.box((x+2, y, x+3, y+7), color)
        self.box((x, y+2, x+5, y+4), color)

    def wear(self, colors, seed):
        # Sparse single-pixel wear, limited to material interiors.
        px = self.im.load()
        colors = set(colors)
        for y in range(3, 29):
            for x in range(3, 29):
                c = px[x, y]
                if c[:3] in colors and (x*47+y*31+seed*13) % 53 == 0:
                    px[x, y] = tuple(max(0, v-14) for v in c[:3]) + (255,)

    def save(self, item):
        self.wear([Image.new('RGB', (1, 1), c).getpixel((0, 0))
                   for c in [CLOTH, LIGHT, WOOD, '#65694b', '#a5753d']], item)
        self.im.save(OUT / f'{item}.png')
        return self.im


def tourniquet():
    a = Icon()
    a.poly([(10,5),(19,5),(22,9),(21,24),(17,28),(9,26),(7,21),(8,10)], '#41433c', EDGE)
    a.box((10,7,18,23), '#53564a')
    a.line([(11,9),(11,22)], '#70715e')
    a.box((9,11,20,16), '#858471', EDGE)
    a.box((11,12,18,14), '#30352e')
    a.box((13,6,16,10), '#b7b3a0')
    a.line([(6,18),(24,12)], EDGE, 4)
    a.line([(6,17),(24,11)], '#7c7c68', 2)
    a.line([(8,17),(22,12)], '#9a9880')
    a.box((11,24,17,26), '#8b4940')
    a.line([(11,24),(16,24)], '#b06c52')
    return a


def sam():
    a = Icon()
    a.poly([(11,4),(20,4),(24,8),(24,24),(21,28),(11,28),(7,24),(7,9)], '#575c60', EDGE)
    a.box((10,8,21,25), '#a5753d')
    a.box((12,10,20,24), '#bb8a4b')
    a.line([(10,10),(10,23)], '#d1a262')
    a.line([(8,9),(11,6),(19,6),(22,9)], '#8c9490', 2)
    a.box((12,7,19,8), '#383f42')
    a.line([(12,11),(20,11)], '#805936')
    a.line([(22,11),(22,24),(20,26),(11,26)], '#7e694b')
    return a


def ai2():
    a = Icon()
    a.poly([(5,9),(23,7),(27,10),(27,24),(8,26),(4,23),(4,11)], '#765132', EDGE)
    a.poly([(5,10),(23,8),(25,10),(7,12)], '#bf8b4b')
    a.poly([(7,12),(25,10),(25,23),(7,25)], '#aa7038')
    a.line([(8,13),(23,11),(23,22)], '#c18a48')
    a.line([(8,24),(24,22)], '#85572f')
    a.cross(13,14, '#d4ba7f')
    a.box((10,25,13,26), '#c09459')
    a.box((20,24,22,25), '#c09459')
    return a


def army():
    a = Icon()
    a.line([(12,7),(12,4),(20,4),(20,7)], EDGE, 3)
    a.line([(13,6),(13,4),(19,4),(19,6)], '#7c7f61')
    a.poly([(6,8),(24,8),(27,11),(27,25),(24,28),(6,28),(4,25),(4,12)], '#51553f', EDGE)
    a.box((7,10,24,25), '#65694b')
    a.box((7,10,24,14), '#7b7c58')
    a.line([(7,15),(24,15)], '#3d4334')
    a.box((7,16,9,25), '#444b37')
    a.box((22,16,24,25), '#444b37')
    a.box((11,16,20,25), '#747454', '#51553f')
    a.cross(13,17)
    a.box((8,13,9,16), '#a6a083')
    a.box((22,13,23,16), '#a6a083')
    return a


def morphine():
    a = Icon()
    a.line([(7,27),(12,21)], '#74776d')
    a.line([(7,27),(9,26)], '#b9b9a9')
    a.poly([(10,21),(13,18),(16,21),(13,24)], '#8f8e76', EDGE)
    a.poly([(12,17),(20,7),(25,11),(17,22)], '#8b8b73', EDGE)
    a.poly([(13,17),(20,9),(23,11),(16,20)], '#c6c2a6')
    a.line([(15,16),(21,9)], '#e0dac0')
    a.line([(16,14),(20,17)], '#98634b', 3)
    a.line([(18,11),(21,13)], '#b8b097')
    a.poly([(19,7),(22,4),(27,8),(24,11)], '#626f68', EDGE)
    a.line([(22,5),(26,8)], '#929e8e')
    return a


def improvised_tourniquet():
    a = Icon()
    a.d.ellipse((5,9,23,25), fill=EDGE)
    a.d.ellipse((6,10,22,24), fill=SHADE)
    a.d.ellipse((7,10,21,22), fill=CLOTH)
    a.d.ellipse((10,13,18,20), fill=(0,0,0,0))
    a.line([(7,18),(8,13),(12,11),(17,11)], LIGHT)
    a.poly([(17,20),(23,24),(27,25),(25,28),(19,26),(15,22)], CLOTH, EDGE)
    a.line([(8,27),(25,5)], EDGE, 4)
    a.line([(8,26),(25,4)], WOOD, 2)
    a.line([(9,25),(24,5)], '#ad8b61')
    a.box((15,16,19,19), CLOTH)
    a.line([(15,16),(18,18)], LIGHT)
    return a


def improvised_splint():
    a = Icon()
    for x,y in [(8,5),(19,3)]:
        a.poly([(x,y),(x+3,y+1),(x+2,28),(x-1,27)], WOOD, EDGE)
        a.line([(x+1,y+2),(x,25)], '#af9064')
        a.line([(x+2,y+10),(x+1,y+13)], '#5e4938')
    for y in [10,21]:
        a.poly([(6,y),(23,y-1),(24,y+3),(6,y+4)], CLOTH, SHADE)
        a.line([(7,y),(22,y-1)], LIGHT)
        a.line([(9,y+2),(21,y+1)], '#c5beab')
    a.line([(6,16),(23,16)], '#67543a', 2)
    a.line([(6,15),(23,15)], '#a39368')
    a.box((20,15,22,17), '#baa77b')
    return a


def homemade(upgraded=False):
    a = Icon()
    base = '#77785c' if upgraded else '#938773'
    a.poly([(6,9),(9,6),(23,7),(26,11),(25,25),(21,28),(6,26),(4,22)], base, EDGE)
    a.poly([(7,10),(10,8),(22,9),(24,12),(23,24),(7,24)], '#9b9b77' if upgraded else CLOTH)
    a.line([(8,11),(8,22)], '#b9b496' if upgraded else LIGHT)
    a.line([(8,24),(22,25)], '#6a6b51' if upgraded else SHADE)
    a.box((6,12,24,15), '#6e6b53')
    a.box((6,13,24,14), '#8c8867')
    a.box((14,9,17,25), '#746b54')
    a.box((15,10,16,23), '#9c9175')
    a.box((10,16,21,22), '#c1baa2', SHADE)
    a.line([(14,17),(17,20)], '#914e40', 2)
    a.line([(17,17),(14,20)], '#914e40', 2)
    if upgraded:
        a.box((22,7,26,22), '#4b5244', EDGE)
        a.box((23,9,25,18), '#b0ac90')
        a.box((23,6,25,9), '#747964')
        a.line([(7,8),(9,6),(21,7)], '#b6af8c')
    else:
        a.line([(20,7),(23,4),(26,5)], '#697153', 2)
        a.line([(24,5),(27,4)], '#8e9670')
    return a


def dressing():
    a = Icon()
    a.poly([(7,6),(22,5),(26,9),(24,26),(8,28),(5,24)], SHADE, EDGE)
    a.poly([(8,7),(22,6),(24,9),(23,25),(9,26),(7,23)], CLOTH)
    a.box((10,10,21,23), '#c7bfab')
    for y in [12,16,20]:
        a.line([(11,y),(20,y)], '#a8a18e')
    a.line([(8,8),(8,23)], LIGHT)
    a.box((9,7,23,9), '#687055')
    a.box((8,24,22,25), '#687055')
    a.cross(13,13,'#8b5143')
    a.line([(23,11),(22,22)], '#8f8773')
    return a


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    icons = [tourniquet(), sam(), ai2(), army(), morphine(),
             improvised_tourniquet(), improvised_splint(), homemade(),
             homemade(True), dressing()]
    names = ['CAT tourniquet','SAM splint','AI-2 kit','Army medical bag','Morphine injector',
             'Cloth tourniquet','Wooden splint','Homemade kit','Improved kit','Hemostatic dressing']
    sheet = Image.new('RGB', (900, 410), '#282b26')
    d = ImageDraw.Draw(sheet)
    d.text((20,12), 'ADVANCED MEDICINE  /  32 x 32 ORIGINAL PIXEL ART', fill='#d2cbb9')
    for i, (a, name) in enumerate(zip(icons,names)):
        item = 777001+i
        im = a.save(item)
        x,y = (i%5)*180, 40+(i//5)*185
        d.rectangle((x+8,y,x+170,y+171), fill='#33372f', outline='#4b4e42')
        sheet.paste(im.resize((96,96), Image.Resampling.NEAREST),(x+42,y+7),im.resize((96,96), Image.Resampling.NEAREST))
        sheet.paste(im,(x+74,y+106),im)
        d.text((x+12,y+143),name,fill='#d2cbb9')
        d.text((x+12,y+157),str(item),fill='#939880')
    (ROOT/'docs').mkdir(exist_ok=True)
    sheet.save(ROOT/'docs'/'medical-icons.png')
    print('Wrote 10 RGBA icons and docs/medical-icons.png')


if __name__ == '__main__':
    main()
