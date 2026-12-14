#!/usr/bin/env python3
"""Build the Living World Workshop covers in .work/preview/.

Run python3 tools/gen-preview.py from a checkout. Pillow 13 is a dev-only
dependency of this script. Nothing in the shipped mod depends on it.
Map art comes from the named v0.3.0 screenshots. The v4 covers use the
mod's world textures. Type uses Liberation fonts (SIL Open Font License 1.1).
Copy .work/preview/v4a.png to Mods/LivingWorld/About/Preview.png to install.
"""
import math
import random
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageEnhance, ImageFilter, ImageFont, ImageOps

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / '.work/preview'
FONTS = Path('/usr/share/fonts/truetype/liberation')
SIZE = W, H = 1280, 720
INK = '#060e1a'
CREAM = '#fff4d8'
GOLD = '#ffcb68'
SANS = 'Sans-Bold'
SERIF = 'Serif-Bold'
LANCZOS = Image.Resampling.LANCZOS


def shot(name):
    with Image.open(ROOT / 'docs/screenshots' / name) as source:
        return source.convert('RGB')


def grade(im):
    """Lift the map out of the game's dusk lighting."""
    im = ImageEnhance.Color(im).enhance(1.32)
    im = im.point(lambda p: (p - 38) * 1.25 + 38)
    return im.filter(ImageFilter.UnsharpMask(2, 54, 4))


def ramp(stops, length=H):
    strip = Image.new('L', (1, length))
    for (a, v), (b, w) in zip(stops, stops[1:]):
        for i in range(a, b):
            strip.putpixel((0, i), round(v + (w - v) * (i - a) / (b - a)))
    return strip


def wash(im, stops):
    im.paste(INK, (0, 0, W, H), ramp(stops).resize(SIZE))


def glow(im, x, y, radius, color, power=2, aspect=1):
    """Add light with a soft falloff around a point."""
    r, h = radius, max(1, round(radius * aspect))
    falloff = Image.radial_gradient('L').point(lambda p: 255 * max(0, 1 - p / 180) ** power)
    spot = ImageOps.colorize(falloff, 'black', color).resize((2*r, 2*h))
    box = x-r, y-h, x+r, y+h
    im.paste(ImageChops.screen(im.crop(box), spot), box)


def stars():
    rng = random.Random(1837)
    im = Image.new('RGB', SIZE, '#050b17')
    glow(im, 400, 180, 680, '#134360')
    glow(im, 790, 580, 600, '#253353')
    draw = ImageDraw.Draw(im)
    for _ in range(1120):
        x, y = rng.randrange(W), rng.randrange(H)
        value = int(32 + 215 * rng.random() ** 5)
        if value > 228 and not 394 < y < 424:
            glow(im, x, y, 11, '#7ea7da', 3)
            draw.ellipse((x-1, y-1, x+1, y+1), '#c3e6f5')
        else:
            draw.point((x, y), (int(value*.8), int(value*.9), value))
    return im


def text_mask(word, face, height, width=None, tracking=0):
    """Typeset at high resolution, then fit the visible ink to the box."""
    font = ImageFont.truetype(FONTS / f'Liberation{face}.ttf', height*3)
    advance = round(height * tracking * 3)
    mask = Image.new('L', (int(font.getlength(word)) + len(word)*(advance+6) + height, height*5))
    draw = ImageDraw.Draw(mask)
    x = height // 2
    for ch in word:
        draw.text((x, 0), ch, 255, font)
        x += font.getlength(ch) + advance
    mask = mask.crop(mask.getbbox())
    return mask.resize((width or round(height * mask.width/mask.height), height), LANCZOS)


def lettering(im, mask, x, y, color=CREAM, title=False):
    """Dark cast shadow and a narrow, light-catching edge on display type."""
    pad = 32
    anchor = (x-pad, y-pad)
    ink = ImageOps.expand(mask, border=pad)
    if title:
        ink = ink.filter(ImageFilter.MaxFilter(5))
    edge = ink.filter(ImageFilter.MaxFilter(7 if title else 5))
    shadow = ImageChops.offset(edge, 0, 7 if title else 3)
    im.paste('#010409', anchor, shadow.filter(ImageFilter.GaussianBlur(8 if title else 4)))
    im.paste('#040b14', anchor, edge)
    if title:
        for offset in range(6, 0, -1):
            im.paste('#63391d', (x-pad, y-pad+offset), ink)
        colors = ('#ffe39b', '#ef8e22') if color == GOLD else ('#fffef7', '#f1deb6')
        fill = ImageOps.colorize(Image.linear_gradient('L'), *colors)
        im.paste(fill.resize(ink.size), anchor, ink)
        rim = ImageChops.subtract(ink, ImageChops.offset(ink, 0, 2))
        im.paste('#fff8d8', anchor, rim)
    else:
        im.paste(color, anchor, ink)


def label(im, text, cx, top, height, color=CREAM, tracking=0):
    mask = text_mask(text, SANS, height, tracking=tracking)
    lettering(im, mask, cx - mask.width//2, top, color)


def rule(im, cx, y, width):
    """Tapered divider with a central compass star."""
    d = ImageDraw.Draw(im)
    for sign in (-1, 1):
        d.polygon([(cx+sign*30, y-1), (cx+sign*30, y+1), (cx+sign*width//2, y)], GOLD)
    d.polygon([(cx, y-17), (cx+4, y-4), (cx+22, y), (cx+4, y+4),
               (cx, y+17), (cx-4, y+4), (cx-22, y), (cx-4, y-4)], CREAM)
    glow(im, cx, y, 100, '#cd8734', 3, .45)


def triptych():
    im = Image.new('RGB', SIZE)
    # Map centre in source pixels, then the position and scale in the poster.
    panels = [
        ('workshop/01-movement.png', 496, 476, 174, 3.2, 'TRADE'),
        ('world-war-fronts.png', 647, 397, 630, 2.12, 'WAR FRONTS'),
        ('split-world-icons.png', 602, 322, 1060, 1.79, 'FACTIONS'),
    ]
    dividers = (482, 918)
    for left, (name, sx, sy, cx, scale, _) in zip((0, *dividers), panels):
        panel = shot(name).transform(
            SIZE, Image.Transform.AFFINE,
            (1/scale, 0, sx-cx/scale, 0, 1/scale, sy-389/scale),
            Image.Resampling.BICUBIC)
        cut = Image.new('L', SIZE)
        ImageDraw.Draw(cut).polygon([(left, 0), (W, 0), (W, H), (left-144, H)], 255)
        im.paste(grade(panel), mask=cut)
    d = ImageDraw.Draw(im)
    for x in dividers:
        d.line((x, 0, x-144, H), INK, 13)
        d.line((x, 0, x-144, H), GOLD, 3)
    wash(im, [(0, 255), (192, 254), (244, 157), (326, 0),
              (461, 0), (560, 155), (640, 255), (H, 255)])
    lettering(im, text_mask('LIVING WORLD', SERIF, 115, 1130, .08), 75, 58, GOLD, True)
    rule(im, W//2, 209, 900)
    for cx, (*_, caption) in zip((185, 582, 1040), panels):
        label(im, caption, cx, 571, 34, tracking=.05)
    label(im, 'AI-created mod', 640, 664, 24, '#c5d0d5')
    return im


def movement():
    # Keep the game's own dashed routes, rings, diamond and party positions.
    im = grade(shot('workshop/01-movement.png').resize(SIZE, LANCZOS, box=(108, 243, 764, 612)))
    fade = ramp([(0, 255), (500, 254), (812, 235), (1140, 0)], W+H)
    left = fade.transpose(Image.Transpose.TRANSPOSE).resize((W+H, H))
    left = left.transform(SIZE, Image.Transform.AFFINE, (1, 1, 0, 0, 1, 0))
    # Hide the sliver of toolbar at bottom left.
    side = ramp([(0, 255), (285, 255), (483, 0)], W).transpose(Image.Transpose.TRANSPOSE)
    im.paste(stars(), mask=ImageChops.lighter(left, side.resize(SIZE)))
    wash(im, [(0, 0), (520, 0), (H, 185)])
    for sx, sy, color, caption, offset in [
        (404, 525, '#ff973f', 'Bandits', 87), (496, 476, '#ffda55', 'Merchants', 87),
        (596, 395, '#5ad8ff', 'Transport pods', 111), (696, 315, '#ff6043', 'War bands', 87)
    ]:
        x, y = round((sx-108)*W/656), round((sy-243)*H/369)
        # Keep the centre of each icon crisp against the soft halo.
        spot = im.copy()
        glow(spot, x, y, 152, color, 1.7)
        hole = Image.new('L', SIZE)
        ImageDraw.Draw(hole).ellipse((x-35, y-35, x+35, y+35), fill=255)
        im = Image.composite(im, spot, hole.filter(ImageFilter.GaussianBlur(10)))
        label(im, caption, x, y + offset, 30)
    for word, y, color in [('LIVING', 69, CREAM), ('WORLD', 227, GOLD)]:
        lettering(im, text_mask(word, SANS, 131, 629, .03), 55, y, color, True)
    rule(im, 369, 403, 590)
    label(im, 'AI-created mod', 166, 655, 25, '#d6dbe0')
    return im


def draw_features(im):
    """Three small poster illustrations for trade, war and history."""
    features = [(134, 'Trade', GOLD), (315, 'Wars', '#ff9072'), (532, 'Legends', '#76deff')]
    for x, word, tint in features:
        icon = Image.new('L', (400, 400))
        d = ImageDraw.Draw(icon)
        if word == 'Trade':
            d.polygon([(112, 32), (184, 56), (272, 24), (256, 96), (148, 96)], 255)
            d.rounded_rectangle((136, 112, 264, 136), radius=12, fill=255)
            d.ellipse((48, 180, 352, 368), 255)
            d.polygon([(140, 152), (260, 152), (344, 236), (56, 236)], 255)
            d.polygon([(200, 184), (260, 260), (200, 336), (140, 260)], 0)
        elif word == 'Wars':
            d.polygon([(16, 16), (96, 36), (304, 248), (248, 304), (36, 96)], 255)
            d.line((228, 332, 332, 228), 255, 32)
            d.line((288, 288, 360, 360), 255, 40)
            d.ellipse((332, 332, 380, 380), 255)
            other = ImageOps.mirror(icon)
            gap = other.filter(ImageFilter.MaxFilter(25))
            icon = ImageChops.lighter(other, ImageChops.subtract(icon, gap))
        else:
            d.polygon([(20, 60), (120, 68), (188, 96), (188, 360), (108, 328), (20, 320)], 255)
            icon = ImageChops.lighter(icon, ImageOps.mirror(icon))
            d = ImageDraw.Draw(icon)
            d.polygon([(256, 68), (316, 56), (316, 232), (288, 208), (256, 244)], 0)
            for y in (140, 196, 252):
                d.line((56, y, 152, y+20), 0, 16)
        icon = icon.resize((80, 80), LANCZOS)
        glow(im, x, 500, 98, '#154263')
        lettering(im, icon, x-40, 464, tint)
        label(im, word.upper(), x, 562, 29, tracking=.025)


def planet_map(center, radius, focus, scale, flare, source_name='split-world-icons.png', fade=110):
    """Project a crop of the faction map onto the globe, with a bright limb."""
    im = stars()
    cx, cy = center
    fx, fy = flare
    glow(im, fx+74, fy-1, 510, '#147aa5')
    source = shot(source_name)

    # Focus is the screenshot pixel at the centre of the disc. Scale is
    # its radius in source pixels before the extra compression at the rim.
    def project(x, y):
        dx, dy = (x-cx)/radius, (y-cy)/radius
        k = scale + (scale * 55/235) * min(1, dx*dx + dy*dy)
        return focus[0] + k*dx, focus[1] + k*dy

    mesh = []
    for y in range(0, H, 16):
        for x in range(0, W, 16):
            mesh.append(((x, y, x+16, y+16), project(x, y) + project(x, y+16)
                         + project(x+16, y+16) + project(x+16, y)))
    planet = grade(source.transform(SIZE, Image.Transform.MESH, mesh, Image.Resampling.BICUBIC))
    wash(planet, [(0, 10), (266, 0), (490, 30), (H, fade)])
    disc = Image.new('L', SIZE)
    ImageDraw.Draw(disc).ellipse((cx-radius, cy-radius, cx+radius, cy+radius), fill=255)
    im.paste(planet, mask=disc)
    for blur, color in [(22, '#339cd7'), (7, '#5bd4ff'), (2, '#d1ffff')]:
        edge = ImageChops.difference(disc, disc.filter(ImageFilter.GaussianBlur(blur)))
        light = ImageOps.colorize(edge.point(lambda p: 2*p), '#000000', color)
        im = ImageChops.screen(im, light)
    glow(im, fx, fy, 240, '#fff0b2', 4)
    glow(im, fx, fy, 460, '#ffe4ad', 4, .035)
    return im


def globe():
    im = planet_map((1200, 550), 536, (695, 379), 235, (780, 217), fade=196)
    for word, y, color in [('LIVING', 87, CREAM), ('WORLD', 239, GOLD)]:
        lettering(im, text_mask(word, SANS, 127, 585, .012), 63, y, color, True)
    rule(im, 355, 413, 580)
    draw_features(im)
    label(im, 'AI-created mod', 354, 656, 25, '#c5d0d5')
    return im


# As in WorldParty and MovementOverlay, faction tints multiply the texture
# while the kind of journey determines the colour of the dashes.
# Couriers travel as merchants and kin parties as visitors.
PARTIES = {
    'WarBand': ('#ff6352', 'War band'),
    'Bandits': ('#ff984a', 'Bandits'),
    'Merchants': ('#ffd552', None),
    'Settlers': ('#e4f67a', 'Settlers'),
    'Envoy': ('#ca9eff', 'Envoy'),
    'Courier': ('#ffd552', 'Courier'),
    'Tribute': ('#ffbf83', 'Tribute'),
    'KinCollection': ('#8fef7c', 'Kin'),
}


def route(im, start, end, color):
    """Movement's 63% dash length and diamond destination, at poster scale."""
    x, y = start
    dx, dy = end[0]-x, end[1]-y
    n = max(1, round(math.hypot(dx, dy) / 30))
    # Supersample just the small rectangle enclosing this route.
    w, h = abs(dx)+24, abs(dy)+24
    left, top = min(x, end[0])-12, min(y, end[1])-12
    layer = Image.new('RGBA', (4*w, 4*h))
    draw = ImageDraw.Draw(layer)
    x, y = 4*(x-left), 4*(y-top)
    for i in range(n):
        a, b = 4*i/n, 4*(i+.63)/n
        line = x+a*dx, y+a*dy, x+b*dx, y+b*dy
        draw.line(line, INK, 36)
        draw.line(line, color, 24)
    x, y = x+4*dx, y+4*dy
    draw.polygon([(x-36, y), (x, y-36), (x+36, y), (x, y+36)], color, INK, 8)
    layer = layer.resize((w, h), LANCZOS)
    im.paste(layer, (left, top), layer)


def parties(im, placements, size, height):
    """Place routes under icons, using poster coordinates for both endpoints."""
    for name, pos, end, _ in placements:
        color, _ = PARTIES[name]
        route(im, pos, end, color)
    for name, (x, y), _, tint in placements:
        path = ROOT / 'Mods/LivingWorld/Textures/LivingWorld/World' / f'{name}.png'
        with Image.open(path) as texture:
            icon = ImageChops.multiply(texture, Image.new('RGBA', texture.size, tint))
        _, caption = PARTIES[name]
        n = size if caption else size-20
        icon = icon.resize((n, n), LANCZOS)
        glow(im, x, y, n, tint, 2.5)
        left, top = x-n//2, y-n//2
        alpha = icon.getchannel('A')
        shadow = ImageOps.expand(alpha, border=24).filter(ImageFilter.GaussianBlur(7))
        im.paste(INK, (left-24, top-17), shadow)
        im.paste(icon, (left, top), alpha)
        if caption:
            label(im, caption, x, y+n//2, height)


def side_globe():
    im = planet_map((1130, 595), 585, (659, 401), 246, (668, 236))
    parties(im, [
        ('Bandits', (1078, 95), (963, 134), '#ff9988'),
        ('Courier', (867, 194), (1070, 269), '#7defff'),
        ('Settlers', (689, 361), (737, 251), '#c1f67c'),
        ('WarBand', (1024, 388), (884, 390), '#ff624e'),
        ('Merchants', (891, 525), (850, 436), '#ffeda0'),
        ('Envoy', (706, 565), (899, 612), '#d8afff'),
        ('Tribute', (1142, 576), (1192, 473), '#ffcf63'),
    ], 108, 32)
    for word, y, color in [('LIVING', 91, CREAM), ('WORLD', 227, GOLD)]:
        lettering(im, text_mask(word, SANS, 115, 507, .012), 42, y, color, True)
    rule(im, 290, 397, 456)
    label(im, 'The world beyond', 290, 449, 36)
    label(im, 'your colony keeps living', 290, 506, 36)
    label(im, 'AI-created mod', 290, 642, 27, '#c5d0d5')
    return im


def wide_globe():
    im = planet_map((640, 1500), 1310, (500, 973), 635, (382, 216), 'world-war-fronts.png')
    wash(im, [(0, 0), (238, 0), (480, 38), (620, 104), (H, 224)])
    parties(im, [
        ('Envoy', (167, 575), (164, 476), '#d8afff'),
        ('Bandits', (351, 342), (203, 402), '#ff9b64'),
        ('Merchants', (448, 503), (212, 445), '#ffeda0'),
        ('Settlers', (626, 303), (798, 294), '#b7ff7c'),
        ('KinCollection', (642, 539), (742, 476), '#7defff'),
        ('WarBand', (1055, 347), (812, 446), '#ff614d'),
        ('Tribute', (1144, 578), (1060, 504), '#ffcf63'),
    ], 112, 35)
    lettering(im, text_mask('LIVING', SANS, 115, 515, .012), 75, 38, CREAM, True)
    lettering(im, text_mask('WORLD', SANS, 115, 562, .012), 643, 38, GOLD, True)
    label(im, 'AI-created mod', 640, 669, 26, '#d6dbe0')
    return im


if __name__ == '__main__':
    OUT.mkdir(parents=True, exist_ok=True)
    covers = {'1': triptych, '2': movement, '3': globe, '4a': side_globe, '4b': wide_globe}
    for i, render in covers.items():
        cover = render()
        path = OUT / f'v{i}.png'
        cover.save(path, optimize=True)
        cover.resize((300, 169), LANCZOS).save(OUT / f'v{i}-300.png')
        size = path.stat().st_size
        print(path.name, size)
        if size >= 1_000_000:
            raise ValueError(f'{path.name} exceeds the Workshop preview size limit')
