#!/usr/bin/env python3
"""Alternative Living World icons and native-size comparison sheets.

Run python3 tools/gen-art-v2.py from a checkout. Only .work/art-v2 is written.
The copy in that directory also runs there, using the same checkout's original
rasterizer. Artwork uses 128-unit coordinates, lit from the upper left.
"""
import math
from pathlib import Path
import runpy
import shutil
import struct
import zlib

HERE = Path(__file__).resolve()
ROOT = next(p for p in HERE.parents if (p / 'tools/gen-art.py').is_file())
OUT = ROOT / '.work/art-v2'
TEXTURES = Path('Textures/LivingWorld')

# Share the original stdlib renderer without running its texture-writing main.
art = runpy.run_path(str(ROOT / 'tools/gen-art.py'))
Canvas, curve = art['Canvas'], art['curve']
resize, write_png = art['resize'], art['write_png']
SIZE = art['SIZE']
INK = 19
EDGE = 6
GOLD = (249, 183, 75, 255)
HONEY = (255, 227, 147, 255)
BRONZE = (169, 91, 41, 255)


class Brush(Canvas):
    def __init__(self):
        super().__init__(SIZE, SIZE, art['SS'])

    def fill(self, color, start, *segments):
        self.polygon(curve(start, *segments), color)

    def line(self, color, width, start, *segments):
        """Opaque round joins keep sharp corners as thick as straight edges."""
        points = curve(start, *segments)
        radius = width / 2
        self.disk(*start, radius, color)
        for (x, y), (u, v) in zip(points, points[1:]):
            scale = radius / (math.hypot(u-x, v-y) or 1)
            dx, dy = (y-v)*scale, (u-x)*scale
            self.polygon([(x+dx, y+dy), (u+dx, v+dy),
                          (u-dx, v-dy), (x-dx, y-dy)], color)
            self.disk(u, v, radius, color)

    def shape(self, color, start, *segments, edge=EDGE):
        self.fill(color, start, *segments)
        self.line(INK, edge, start, *segments, start)


def war_band(c):
    # Leave air between the guards, and carry the dark dividing edge across the X.
    for sign in (-1, 1):
        def blade(tone, *points, edge=0):
            coords = [(64 + sign*(x-y)/math.sqrt(2), 64 + (x+y)/math.sqrt(2))
                      for x, y in points]
            if edge:
                c.shape(tone, *coords, edge=edge)
            else:
                c.polygon(coords, tone)

        blade(236, (0,-72), (12,-51), (10,31), (-10,31), (-12,-51), edge=EDGE)
        blade(255, (0,-66), (0,27), (-7,27), (-9,-50))
        blade(160, (0,-62), (8,-48), (7,27), (0,27))
        blade(216, (0,-65), (8,-50), (0,-39))
        blade(156, (-7,31), (7,31), (7,57), (-7,57), edge=5)
        blade(245, (-4,32), (1,32), (1,54), (-4,54))
        blade(250, (-21,23), (-10,27), (10,27), (21,23), (21,35),
              (10,40), (-10,40), (-21,35), edge=EDGE)
        blade(157, (-18,32), (-10,33), (10,33), (18,30),
              (18,33), (10,37), (-10,37))
        blade(245, (-9,54), (9,54), (9,65), (0,71), (-9,65), edge=5)
        blade(150, (-6,62), (6,59), (6,64), (0,68))


def bandits(c):
    # A single hood, with a bright pair of eyes above a knotted face scarf.
    c.shape(230, (12,83), (20,62,15,20,61,8), (105,14,106,58,114,83),
            (94,104), (29,104), edge=8)
    c.fill(163, (60,12), (98,21,104,62,109,82), (90,96), (81,53))
    c.fill(255, (24,64), (28,30,39,23,59,15), (50,31))
    c.fill(INK, (24,76), (27,53,43,38,61,30), (84,38,96,55,99,76),
           (62,98))
    c.fill(255, (35,52), (57,60), (51,68,39,67,35,52))
    c.fill(255, (87,52), (65,60), (71,68,83,67,87,52))
    c.shape(215, (89,89), (118,78), (112,94), (121,107), (95,103))
    c.shape(249, (23,80), (61,68), (101,80), (91,99), (61,120),
            (32,99), edge=7)
    c.fill(163, (61,72), (96,82), (88,97), (61,116), (67,94))
    c.fill(118, (31,85), (60,91), (45,94))
    c.fill(105, (93,85), (67,100), (85,95))


def tribute(c):
    # A domed strongbox with heavy straps and an oversized keyhole.
    c.shape(220, (10,57), (10,42), (10,25,20,19,33,19), (95,19),
            (109,19,118,26,118,42), (118,57), edge=7)
    c.fill(255, (14,41), (16,26,22,23,34,23), (95,23), (108,23,114,30,114,41))
    c.shape(201, (13,57), (115,57), (115,106), (13,106), edge=7)
    c.fill(150, (16,90), (111,90), (111,102), (16,102))
    for x in (22, 89):
        c.shape(248, (x,57), (x,37), (x,26,x+3,19,x+9,19), (x+24,19),
                (x+17,24,x+17,33,x+17,37), (x+17,57), edge=5)
        c.shape(240, (x,57), (x+17,57), (x+17,106), (x,106), edge=5)
        c.disk(x+8, 92, 4, 107)
    c.line(INK, 8, (11,57), (117,57))
    c.shape(255, (44,45), (84,45), (84,78), (64,91), (44,78), edge=7)
    c.disk(64, 61, 9, INK)
    c.fill(INK, (64,56), (71,79), (57,79))


def merchants(c):
    c.shape(245, (48,40), (32,14), (47,8), (63,14), (81,8), (96,14), (80,40))
    c.fill(161, (70,37), (81,12), (91,16), (78,37))
    c.fill(107, (48,15), (59,25), (60,37), (55,37))
    c.shape(246, (47,41), (36,54,14,68,16,92), (18,112,38,116,63,116),
            (95,116,115,111,112,87), (110,66,90,54,80,41))
    c.fill(163, (78,45), (88,60,101,72,98,89), (96,104,75,111,38,111),
           (70,116,111,114,109,89), (108,70,89,56,78,45))
    c.fill(255, (48,49), (32,60,15,81,24,96), (25,81,35,67,48,61))
    c.fill(143, (47,42), (79,42), (85,51), (71,47), (55,50), (40,57))
    c.shape(247, (43,34), (57,37,73,35,84,33), (86,44),
            (75,48,54,49,41,45), edge=5)
    c.line(162, 3, (49,43), (77,41))
    # A stamped trade token, large enough to keep its diamond at map scale.
    c.disk(62, 80, 23, INK)
    c.disk(62, 80, 16, 255)
    c.fill(INK, (62,67), (72,80), (62,93), (52,80))


def bust(c, x, y, radius, base, half, tone):
    top = y + radius - 4
    c.shape(tone, (x,top), (x+half-4,top+3,x+half,base-23,x+half,base-4),
            (x+half-10,base+2,x-half+10,base+2,x-half,base-4),
            (x-half,base-23,x-half+4,top+3,x,top))
    c.fill(tone-66, (x+7,top+5),
           (x+half-4,top+10,x+half-3,base-14,x+half-3,base-6),
           (x-2,base-3), (x+half-12,base-10,x+half-13,top+14,x+7,top+5))
    c.disk(x, y, radius+3, INK)
    c.disk(x, y, radius-3, tone-60)
    c.disk(x-2, y-2, radius-5, tone)
    c.line(255, 3, (x-radius+7,y-2), (x-radius+8,y-7,x-6,y-radius+7,x-2,y-radius+7))


def visitors(c):
    for x in (29, 99):
        bust(c, x, 47, 15, 98, 21, 217)
    bust(c, 64, 34, 21, 114, 32, 243)
    c.fill(122, (45,67), (64,76), (83,67), (64,86))


def envoy(c):
    c.shape(249, (30,25), (60,5,78,43,117,21), (103,51), (117,80),
            (80,100,61,60,30,80))
    c.fill(171, (34,65), (64,48,83,87,108,70), (113,78),
           (82,92,62,58,34,75))
    c.fill(204, (56,23), (75,29,79,35,97,32), (84,39,73,33,69,69),
           (63,64,69,28,56,23))
    c.fill(255, (40,26), (47,22,57,23,61,28), (57,37,51,55,37,59))
    c.shape(246, (17,23), (31,23), (31,111), (24,119), (17,111))
    c.line(163, 4, (26,29), (26,110))
    c.disk(24, 19, 13, INK)
    c.disk(24, 19, 7, 178)
    c.disk(22, 17, 5, 255)


def settlers(c):
    c.shape(212, (46,28), (79,19), (120,97), (87,109))
    c.fill(180, (53,33), (82,42), (115,95), (89,105))
    c.fill(247, (53,30), (77,23), (83,35))
    c.line(INK, 15, (36,14), (51,33))
    c.line(INK, 15, (58,14), (43,33))
    c.line(244, 5, (36,14), (50,32))
    c.line(244, 5, (58,14), (44,32))
    c.shape(249, (47,26), (89,109), (7,109))
    c.fill(INK, (47,52), (68,109), (25,109))
    c.fill(101, (47,67), (47,105), (34,105))
    c.fill(192, (48,37), (83,105), (72,105))
    c.fill(255, (43,45), (22,100), (16,100))


def refugees(c):
    c.line(INK, 18, (15,109), (102,18))
    c.line(244, 8, (15,109), (102,18))
    c.line(255, 3, (15,106), (65,54))
    c.shape(243, (78,44), (60,59,48,75,49,90), (50,110,66,116,89,112),
            (113,108,124,91,112,73), (105,60,92,50,86,44))
    c.fill(160, (88,50), (113,72,107,98,83,103), (74,106,65,104,57,101),
           (72,120,128,105,109,74), (102,62,93,55,88,50))
    c.fill(255, (75,50), (70,69,62,70,56,93), (50,78,63,64,75,50))
    c.fill(115, (81,47), (81,63,75,77,68,81), (70,69,74,57,81,47))
    c.shape(247, (79,44), (65,44,55,34,57,16), (74,17,84,25,79,44), edge=5)
    c.shape(223, (80,44), (92,32,104,34,114,46), (105,54,93,57,80,44), edge=5)
    c.disk(80, 43, 11, INK)
    c.disk(80, 43, 6, 245)


def chronicle(c):
    # A thick cover, curved fore edges and just two lines of type.
    c.shape(118, (7,29), (121,29), (121,104), (87,101,76,108,71,112),
            (57,112), (52,108,41,101,7,104))
    c.shape(248, (15,18), (34,16,50,21,64,32), (78,21,94,16,113,18),
            (113,92), (93,90,77,95,64,104), (51,95,35,90,15,92))
    c.fill(180, (18,80), (34,79,51,85,61,92), (61,99),
           (47,91,31,88,18,89))
    c.fill(198, (67,91), (81,83,98,79,110,80), (110,89),
           (95,88,80,91,67,99))
    c.fill(220, (54,29), (64,36), (77,27), (70,90), (61,99))
    c.line(INK, 6, (64,33), (64,102))
    for y in (41, 58):
        c.line(83, 5, (27,y), (35,y,43,y+2,51,y+6))
    c.fill(194, (83,25), (104,22), (104,76), (93,70), (83,80))
    c.shape(GOLD, (81,23), (89,20,95,19,100,19), (100,70),
            (90,63), (81,74), edge=4)
    c.fill(HONEY, (84,25), (89,23), (87,62), (84,66))
    c.fill(BRONZE, (94,22), (98,22), (98,66), (94,62))


def borders(c):
    c.shape(234, (8,28), (45,14), (84,27), (120,14), (120,98),
            (84,112), (45,100), (8,114))
    c.fill(255, (11,30), (45,18), (45,97), (11,110))
    c.fill(142, (71,26), (84,30), (117,18), (117,96), (84,109), (55,97))
    c.fill(185, (84,30), (117,18), (117,96), (84,109))
    c.fill(211, (11,30), (45,18), (45,30), (11,42))
    c.fill(116, (84,97), (117,84), (117,96), (84,109))
    front = [(72,25), (72,46), (54,65), (54,100)]
    c.line(INK, 19, *front)
    for a, b in [((72,25),(72,39)), ((68,50),(58,61)), ((54,73),(54,82)),
                 ((54,94),(54,100))]:
        c.line(GOLD, 8, a, b)


def roads(c):
    # A vanishing point and painted centre marks distinguish this from a map.
    c.shape(250, (31,13), (66,13), (102,24,124,47,94,68),
            (77,80,74,92,104,115), (10,115), (8,81,39,68,65,52),
            (87,38,53,23,31,13))
    c.fill(207, (13,102), (15,81,39,72,67,55), (85,43,78,33,45,16),
           (60,16), (119,47,48,57,38,112), (13,112))
    c.fill(47, (23,112), (22,86,46,74,72,57), (96,41,71,26,50,16),
           (61,16), (96,32,108,44,84,63), (65,78,59,93,82,112))
    c.fill(GOLD, (43,112), (40,102,40,98,40,94), (54,94), (55,104,57,108,61,112))
    c.fill(GOLD, (44,84), (47,79,51,75,55,72), (65,72), (59,78,58,80,56,84))
    c.fill(GOLD, (67,64), (78,56), (85,56), (75,64))
    c.line(GOLD, 4, (88,48), (88,41))
    c.line(GOLD, 3, (82,33), (78,29))


def movement(c):
    bust(c, 31, 48, 16, 95, 22, 208)
    bust(c, 68, 34, 21, 98, 31, 250)
    c.shape(GOLD, (12,86), (83,86), (83,67), (120,94), (83,120),
            (83,102), (28,102))
    c.fill(HONEY, (20,89), (86,89), (86,74), (112,93), (24,93))


def collection(c, kin):
    # Same coffin for both services. The heart and motion lines identify pickup.
    c.shape(249, (55,11), (94,11), (117,39), (96,116), (53,116), (32,39))
    c.fill(163, (91,14), (114,40), (94,113), (56,113), (88,103), (102,42))
    c.fill(INK, (39,36), (49,24), (109,53), (105,68))
    c.fill(103, (44,34), (48,29), (105,56))
    if kin:
        c.shape(251, (40,64), (19,42,0,67,13,85), (40,110),
                (67,85), (80,67,61,42,40,64))
        c.fill(173, (40,106), (61,81), (66,65), (68,72,68,79,64,84))
    else:
        for x, y, end in [(16,62,64), (26,88,54)]:
            c.line(INK, 21, (x,y), (end,y))
            c.line(249, 10, (x,y), (end,y))


def homebound(c):
    c.shape(238, (23,55), (64,20), (105,55), (105,110), (23,110))
    c.fill(167, (26,68), (64,31), (102,68), (102,107), (91,107), (91,68),
           (64,47), (26,77))
    c.shape(GOLD, (7,57), (64,10), (121,57), (110,70), (64,32), (18,70))
    c.fill(HONEY, (12,57), (64,15), (64,22), (16,61))
    c.shape(INK, (48,110), (48,72), (80,72), (80,110))
    c.fill(GOLD, (55,110), (55,79), (73,79), (73,110))


def expansionist(c):
    for sx in (-1, 1):
        for sy in (-1, 1):
            c.shape(244, *((64+sx*x, 64+sy*y) for x, y in
                          [(6,42), (48,48), (42,6), (30,18),
                           (19,7), (7,19), (18,30)]))
    c.shape(GOLD, (64,41), (87,64), (64,87), (41,64))
    c.fill(HONEY, (64,46), (64,64), (46,64))


def migrants(c):
    # A flock travelling in formation.
    for x, y, span, tone in [(32,82,27,246), (96,82,27,246), (63,26,55,GOLD)]:
        c.shape(tone, (x-span,y), (x-span*.6,y,x-span*.25,y+2,x,y+span*.33),
                (x+span*.25,y+2,x+span*.6,y,x+span,y),
                (x+span*.45,y+span*.53), (x,y+span*.94), (x-span*.45,y+span*.53),
                edge=6 if tone == GOLD else 4)
        if tone == GOLD:
            c.fill(HONEY, (18,30), (44,32,55,43,63,53), (63,68), (41,45))


WORLD = dict(WarBand=war_band, Bandits=bandits, Merchants=merchants, Tribute=tribute,
             Visitors=visitors, KinCollection=lambda c: collection(c, True),
             Courier=lambda c: collection(c, False),
             Envoy=envoy, Settlers=settlers, Refugees=refugees)
# Keep the old side of the sheet meaningful even after installing the new art.
BORROWED = dict(Bandits='WarBand', Tribute='Merchants', KinCollection='Visitors', Courier='Merchants')
UI = dict(Chronicle=chronicle, Borders=borders, Roads=roads)
NEW = dict(Movement=movement, Homebound=homebound,
           Expansionist=expansionist, Migrants=migrants)

SIZES = (128, 64, 32, 24)
WHITE = (255, 255, 255)
FACTIONS = {'Dark red': (143, 40, 43), 'Pale yellow': (255, 235, 155),
            'Blue': (69, 144, 226), 'Grey': (159, 159, 159)}
GROUNDS = {'Dark': (48, 56, 55), 'Light': (202, 196, 171)}
PAPER = (23, 28, 33)


def original(path):
    """Read the specific single-IDAT, filter-0 format written by gen-art.py."""
    png = path.read_bytes()
    header = struct.pack('>IIBBBBB', SIZE, SIZE, 8, 6, 0, 0, 0)
    if png[16:29] != header or png[37:41] != b'IDAT':
        raise ValueError(f'Expected a gen-art.py PNG at {path}')
    raw = zlib.decompress(png[41:])
    stride = 4*SIZE + 1
    if len(raw) != stride*SIZE or any(raw[::stride]):
        raise ValueError(f'Unexpected image size or filters at {path}')
    return b''.join(raw[i+1:i+stride] for i in range(0, len(raw), stride))


def render():
    """Always reduce from the finished 128 px texture, including for v2."""
    images = {}
    for folder, designs in [(TEXTURES/'World', WORLD), (TEXTURES/'UI', UI), (Path('new'), NEW)]:
        (OUT/folder).mkdir(parents=True, exist_ok=True)
        for name, draw in designs.items():
            path = folder / (name+'.png')
            canvas = Brush()
            draw(canvas)
            data = canvas.finish()
            write_png(OUT/path, data)
            old_path = folder / (BORROWED.get(name, name)+'.png')
            versions = [data] if designs is NEW else [original(ROOT/'Mods/LivingWorld'/old_path), data]
            images[name] = {n: [resize(v, SIZE, SIZE, n, n) if n != SIZE else v
                                for v in versions] for n in SIZES}
    return images


def rect(sheet, x, y, w, h, color):
    sheet.polygon([(x,y), (x+w,y), (x+w,y+h), (x,y+h)], (*color, 255))


# Five columns per glyph, low bit at the top. Keep labels independent of host fonts.
FONT = dict(zip('ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789/-. ', (
    '7e0909097e', '7f49494936', '3e41414122', '7f4141221c', '7f49494941',
    '7f09090901', '3e4141497a', '7f0808087f', '00417f4100', '2040413f01',
    '7f08142241', '7f40404040', '7f020c027f', '7f0204087f', '3e4141413e',
    '7f09090906', '3e4151215e', '7f09192946', '2649494932', '01017f0101',
    '3f4040403f', '1f2040201f', '3f4038403f', '6314081463', '0304780403',
    '6151494543', '3e4549513e', '00427f4000', '6251494946', '2241494936',
    '1814127f10', '2745454539', '3e49494932', '0161190503', '3649494936',
    '264949493e', '6010080403', '0808080808', '0000600000', '0000000000')))


def label(sheet, x, y, text, scale=2, center=False):
    if center:
        x -= (len(text)*6-1)*scale//2
    for char in text.upper():
        for i, bits in enumerate(bytes.fromhex(FONT[char])):
            for j in range(7):
                if bits & (1 << j):
                    rect(sheet, x+i*scale, y+j*scale, scale, scale, (227, 225, 209))
        x += 6*scale


def stamp(sheet, x, y, n, data, tint):
    for i in range(0, len(data), 4):
        if data[i+3]:
            rgb = tuple(round(data[i+k]*tint[k]/255) for k in range(3))
            sheet.pixel(x+i//4 % n, y+i//4//n, (*rgb, data[i+3]))


def comparison(images, proposals=False):
    versions = ['V2'] if proposals else ['OLD', 'V2']
    sections = [('Concepts', NEW, WHITE)] if proposals else [
        ('Untinted', {**WORLD, **UI}, WHITE),
        *((name, WORLD, tint) for name, tint in FACTIONS.items())]
    panel = sum((n+16)*len(versions)+12 for n in SIZES)
    height = 64 + sum(68+len(group)*132 for _, group, _ in sections)
    sheet = Canvas(222+2*panel, height)
    rect(sheet, 0, 0, sheet.width, height, PAPER)
    title = 'PROPOSALS' if proposals else 'V0.3.0 AND V0.3.1  /  NATIVE PIXELS'
    label(sheet, 20, 22, 'LIVING WORLD  /  '+title, 3)
    y = 60
    for heading, group, tint in sections:
        rect(sheet, 18, y+5, 14, 14, tint)
        label(sheet, 40, y+5, heading)
        for row, name in enumerate(group):
            label(sheet, 18, y+116+132*row, name)
        for j, (ground, color) in enumerate(GROUNDS.items()):
            x = 200 + panel*j
            label(sheet, x, y+5, ground+' BG')
            for n in SIZES:
                for version, text in enumerate(versions):
                    center = x + n//2 + 8
                    label(sheet, center, y+32, str(n) if proposals else text, center=True)
                    for row, name in enumerate(group):
                        top = y+58+132*row
                        rect(sheet, x, top, n+16, 130, color)
                        stamp(sheet, center-n//2, top+65-n//2, n, images[name][n][version], tint)
                    x += n+16
                if not proposals:
                    label(sheet, x-(n+16), y+5, str(n), center=True)
                x += 12
        y += len(group)*132+68
    write_png(OUT/('proposals.png' if proposals else 'compare.png'),
              sheet.data, sheet.width, height)


def small(images):
    ui_top = 180+58*len(WORLD)
    sheet = Canvas(1510, ui_top+74*len(UI)+10)
    rect(sheet, 0, 0, sheet.width, sheet.height, PAPER)
    label(sheet, 18, 12, 'LIVING WORLD  /  V0.3.0 LEFT  -  V0.3.1 RIGHT', 3)
    for j, (ground, color) in enumerate(GROUNDS.items()):
        x0 = 150 + 680*j
        label(sheet, x0, 49, ground+' ground')
        for col, (title, tint) in enumerate({'Untinted': WHITE, **FACTIONS}.items()):
            x = x0+col*134
            label(sheet, x+65, 77, title, center=True)
            for row, name in enumerate(WORLD):
                y = 133+row*58
                if col == 0 and j == 0:
                    label(sheet, 18, y+22, "Kin" if name == "KinCollection" else name)
                rect(sheet, x, y, 130, 56, color)
                for k, n in enumerate((32, 24)):
                    left = x+3+69*k
                    if row == 0:
                        label(sheet, left+n+1, 105, str(n), center=True)
                    for v, data in enumerate(images[name][n]):
                        stamp(sheet, left+v*(n+2), y+28-n//2, n, data, tint)
        for row, name in enumerate(UI):
            y = ui_top+row*74
            if j == 0:
                label(sheet, 18, y+31, name)
            for n, offset in [(64,0), (32,268), (24,469)]:
                x = x0+offset
                if row == 0:
                    label(sheet, x+(132 if n == 64 else 98), ui_top-30, str(n)+' PX', center=True)
                rect(sheet, x, y, 264 if n == 64 else 197, 72, color)
                for v, data in enumerate(images[name][n]):
                    stamp(sheet, x+(132 if n == 64 else 98)-n+v*(n+12)-6,
                          y+36-n//2, n, data, WHITE)
    write_png(OUT/'small.png', sheet.data, sheet.width, sheet.height)


if __name__ == '__main__':
    images = render()
    small(images)
    comparison(images)
    comparison(images, proposals=True)
    if HERE.parent != OUT:
        shutil.copy(HERE, OUT/HERE.name)
    print(f'Wrote {len(images)} icons and three sheets to {OUT}')
