#!/usr/bin/env python3
"""Draws the two portraits of The Reeve: writes the SVG sources beside this file and, with --render, the game's PNGs.

  python3 docs/preview/reeve/draw.py                      only the SVGs
  python3 docs/preview/reeve/draw.py --render <chrome>    also the PNGs, with a headless Chromium

The figure is one drawing on the large portrait's 580 x 620 canvas: flat shapes under many short brush strokes, lit by the lantern.
The tiny portrait is the head and shoulders of it. The strokes come from a fixed seed, so a run gives the same files.
"""
import math
import random
import re
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
TEXTURES = HERE.parents[2] / "Mods/LivingWorld/Textures/UI/HeroArt/Storytellers"
LARGE = (0, 0, 580, 620)
TINY = (207, 34, 210, 224)  # 122:130, the game's small portrait
LAMP = (128, 418)  # where the light comes from

rng = random.Random(20)
defs, body = [], []


def rgb(c):
    return [int(c[i:i + 2], 16) for i in (1, 3, 5)]


def mix(palette, t):
    t = max(0.0, min(1.0, t)) * (len(palette) - 1)
    i = min(int(t), len(palette) - 2)
    a, b = rgb(palette[i]), rgb(palette[i + 1])
    return "#%02x%02x%02x" % tuple(round(x + (y - x) * (t - i)) for x, y in zip(a, b))


def bounds(d):
    n = [float(v) for v in re.findall(r"-?\d+\.?\d*", d)]
    return min(n[0::2]), min(n[1::2]), max(n[0::2]), max(n[1::2])


def lamp(x, y, reach=430.0):
    return max(0.0, 1.0 - math.hypot(x - LAMP[0], y - LAMP[1]) / reach)


def painted(name, d, palette, light, angle, n, width, length, rough="rough", opacity=(0.45, 0.9)):
    """A shape (absolute M, L, C and Z only) filled flat and then worked over with brush strokes."""
    x0, y0, x1, y1 = bounds(d)
    defs.append(f'<clipPath id="{name}"><path d="{d}"/></clipPath>')
    out = [f'<g id="{name}-paint" filter="url(#{rough})"><path d="{d}" fill="{mix(palette, 0.35)}"/><g clip-path="url(#{name})" fill="none" stroke-linecap="round">']
    for i in range(n):
        x, y = rng.uniform(x0, x1), rng.uniform(y0, y1)
        a = math.radians(angle(x, y) + rng.gauss(0, 9))
        fine = i / n  # broad strokes first, finer ones on top
        w = rng.uniform(*width) * (1.25 - 0.7 * fine)
        h = rng.uniform(*length) * (1.2 - 0.5 * fine) / 2
        dx, dy = math.cos(a) * h, math.sin(a) * h
        bend = rng.uniform(-0.22, 0.22)
        c = mix(palette, light(x, y) + rng.gauss(0, 0.07))
        out.append(f'<path d="M{x - dx:.0f},{y - dy:.0f}Q{x - dy * bend:.0f},{y + dx * bend:.0f} {x + dx:.0f},{y + dy:.0f}" stroke="{c}" '
                   f'stroke-width="{w:.1f}" opacity="{rng.uniform(*opacity):.2f}"/>')
    out.append("</g></g>")
    body.append("".join(out))


def flat(d, fill, opacity=1.0, rough="fine", extra=""):
    body.append(f'<path d="{d}" fill="{fill}" opacity="{opacity}" filter="url(#{rough})" {extra}/>')


def line(d, color, width, opacity=1.0, rough="fine"):
    body.append(f'<path d="{d}" fill="none" stroke="{color}" stroke-width="{width}" stroke-linecap="round" stroke-linejoin="round" opacity="{opacity}" filter="url(#{rough})"/>')


def hairs(points, angle, colors, n, spread, length, width):
    """Loose strokes round a polyline: beard, hair, wool."""
    out = ['<g fill="none" stroke-linecap="round" filter="url(#fine)">']
    for _ in range(n):
        k = rng.uniform(0, len(points) - 1.001)
        (ax, ay), (bx, by) = points[int(k)], points[int(k) + 1]
        x, y = ax + (bx - ax) * (k % 1) + rng.gauss(0, spread), ay + (by - ay) * (k % 1) + rng.gauss(0, spread)
        a = math.radians(angle(x, y) + rng.gauss(0, 12))
        h = rng.uniform(*length)
        ex, ey = x + math.cos(a) * h, y + math.sin(a) * h
        out.append(f'<path d="M{x:.0f},{y:.0f}Q{(x + ex) / 2 + rng.uniform(-3, 3):.0f},{(y + ey) / 2 + rng.uniform(-2, 2):.0f} {ex:.0f},{ey:.0f}" '
                   f'stroke="{rng.choice(colors)}" stroke-width="{rng.uniform(*width):.1f}" opacity="{rng.uniform(0.5, 0.95):.2f}"/>')
    out.append("</g>")
    body.append("".join(out))


COAT = ["#17191a", "#262a29", "#3a3f39", "#59584a", "#8a7a58", "#c29a5e"]
WOOL = ["#2c2621", "#4b4036", "#74634f", "#a58d6c", "#d3b585"]
SKIN = ["#4a2f27", "#7a4f3d", "#a87152", "#cb9268", "#e8b983"]
GREY = ["#3f3d3b", "#66625d", "#928c82", "#bdb4a3", "#e6d9bd"]
FELT = ["#1b1614", "#2f2621", "#4a3a2e", "#6d5540", "#9c7a53"]
LEATHER = ["#2a120f", "#4a1f19", "#6f3024", "#944733", "#bd6b48"]
SCARF = ["#3a1a17", "#5f2a22", "#853d2c", "#ad5a3b", "#d08150"]
VEST = ["#2b2417", "#4a3d23", "#6f5a30", "#96793f", "#c09c54"]


def figure():
    # The back of the coat and the far shoulder.
    painted("coat", "M232,262 C190,276 150,292 134,330 C116,380 108,450 104,520 L98,622 L520,622 C524,540 512,430 486,350 C474,308 432,284 384,266 C340,250 270,250 232,262 Z",
            COAT, lambda x, y: 0.12 + 0.55 * lamp(x, y) + 0.10 * (y < 320), lambda x, y: 82 + (x - 310) * 0.09, 420, (9, 20), (40, 95))
    # The waistcoat between the open fronts.
    painted("vest", "M276,300 L352,300 L372,622 L262,622 Z", VEST, lambda x, y: 0.10 + 0.62 * lamp(x, y), lambda x, y: 88, 110, (6, 13), (24, 60))
    for y in (372, 418, 464, 510, 556, 602):
        flat(f"M302,{y} C302,{y - 6} 314,{y - 6} 314,{y} C314,{y + 7} 302,{y + 7} 302,{y} Z", "#c9a259", 0.9)
        flat(f"M307,{y + 1} C308,{y - 3} 314,{y - 4} 314,{y} C314,{y + 6} 306,{y + 6} 307,{y + 1} Z", "#3f3018", 0.7)
    # The coat's fronts and wide wool collar.
    painted("frontL", "M236,290 C254,340 272,430 278,622 L190,622 C196,520 200,380 208,300 Z", COAT,
            lambda x, y: 0.30 + 0.62 * lamp(x, y), lambda x, y: 80, 120, (8, 16), (40, 90))
    painted("frontR", "M388,290 C376,350 362,440 358,622 L452,622 C448,520 436,370 420,300 Z", COAT,
            lambda x, y: 0.10 + 0.40 * lamp(x, y), lambda x, y: 98, 120, (8, 16), (40, 90))
    line("M277,470 C279,520 279,570 279,620", "#0f1112", 4, 0.7)
    line("M360,470 C358,520 358,570 358,620", "#0f1112", 4, 0.7)
    for d in ("M222,470 C218,520 222,570 218,620", "M166,540 C172,570 168,600 172,620", "M404,580 C410,600 406,610 410,620", "M250,440 C256,490 256,560 252,620"):
        line(d, "#101213", 5, 0.4, "soft")
    painted("collarL", "M254,238 C222,250 196,274 190,306 C212,336 246,368 286,398 C284,350 276,300 262,262 Z", WOOL,
            lambda x, y: 0.28 + 0.75 * lamp(x, y), lambda x, y: 50, 150, (6, 12), (14, 30))
    painted("collarR", "M372,238 C408,250 434,274 440,308 C414,340 380,372 342,400 C344,350 352,300 364,262 Z", WOOL,
            lambda x, y: 0.12 + 0.42 * lamp(x, y), lambda x, y: 130, 150, (6, 12), (14, 30))
    # The scarf.
    painted("scarf", "M256,232 C250,262 262,292 294,306 C326,314 356,300 372,268 C378,250 374,236 368,228 Z", SCARF,
            lambda x, y: 0.62 - (x - 256) / 230 + 0.1 * lamp(x, y), lambda x, y: 18 - (x - 256) * 0.3, 90, (6, 12), (24, 50))
    painted("scarfend", "M288,296 C280,330 282,362 290,392 L322,386 C316,356 318,328 322,300 Z", SCARF,
            lambda x, y: 0.55 - (x - 280) / 110, lambda x, y: 88, 50, (4, 9), (18, 40))


def head():
    painted("neck", "M272,200 L352,196 L362,256 L270,262 Z", SKIN, lambda x, y: 0.32 - (x - 272) / 400, lambda x, y: 80, 40, (6, 12), (18, 34))
    # Turned a little towards the lantern: the far cheek on the left, the near one falls into shadow.
    face = "M252,134 C247,152 246,168 251,184 C255,206 266,226 286,238 C310,248 338,238 354,216 C368,196 374,164 372,128 C350,108 276,108 252,134 Z"
    painted("face", face, SKIN, lambda x, y: 0.86 - (x - 250) / 165 + (y - 150) / 520, lambda x, y: 70 + (x - 300) * 0.35, 190, (5, 11), (12, 28))
    # The ear and the hair over it.
    painted("ear", "M362,150 C372,142 384,150 382,166 C380,182 370,190 362,184 Z", SKIN, lambda x, y: 0.30, lambda x, y: 80, 16, (3, 6), (8, 16))
    line("M368,156 C376,158 376,172 369,178", "#4a2f27", 2.4, 0.8)
    # The sockets, the hat's shadow on the brow.
    flat("M250,124 C280,112 344,110 374,124 L372,158 C340,146 282,148 249,156 Z", "#3a231d", 0.5, "soft")
    flat("M256,150 C264,142 280,143 286,152 C282,162 264,164 256,150 Z", "#4a2c23", 0.6, "soft")
    flat("M306,152 C316,142 338,143 346,154 C338,166 314,166 306,152 Z", "#40261f", 0.7, "soft")
    flat("M256,168 C262,162 272,164 276,172 C272,184 262,190 255,186 Z", "#edbd8a", 0.45, "soft")
    flat("M322,172 C334,166 346,168 354,174 C348,184 332,188 322,182 Z", "#c98a62", 0.5, "soft")
    line("M268,133 C290,128 330,128 356,134", "#4a2c23", 2, 0.5)
    line("M291,140 C290,146 291,150 292,154", "#4a2c23", 2.2, 0.6)
    # The nose: a lit plane, its shadow side and wing.
    flat("M294,138 C287,162 272,178 270,188 C274,197 290,199 300,194 C304,178 301,158 297,138 Z", "#cf9468", 0.95)
    flat("M297,139 C302,160 306,178 305,190 C300,198 290,199 284,197 C294,190 298,170 296,142 Z", "#8a5641", 0.85)
    flat("M272,184 C276,180 284,182 285,188 C282,194 274,194 272,184 Z", "#edc18c", 0.8)
    flat("M279,196 C283,193 290,194 292,197 C288,200 282,200 279,196 Z", "#3a1f19", 0.85)
    # The eyes, narrow under heavy lids.
    for x, y, w in ((272, 153, 10), (325, 154, 12)):
        flat(f"M{x - w},{y + 1} C{x - w / 2},{y - 3} {x + w / 2},{y - 3} {x + w},{y + 2} C{x + w / 2},{y + 5} {x - w / 2},{y + 5} {x - w},{y + 1} Z", "#a98d6d", 0.95, "none")
        flat(f"M{x - 6},{y - 2} C{x - 5},{y + 5} {x + 2},{y + 5} {x + 3},{y - 2} Z", "#241814", 1, "none")
        flat(f"M{x - 5},{y} L{x - 3.4},{y} L{x - 3.4},{y + 1.6} L{x - 5},{y + 1.6} Z", "#ffe2a8", 0.9, "none")
        # A heavy lid, its fold and the lashes' shadow.
        line(f"M{x - w - 1},{y} C{x - w / 2},{y - 5} {x + w / 2},{y - 5} {x + w + 2},{y + 3}", "#5e3a2d", 5, 0.9)
        line(f"M{x - w - 1},{y + 1} C{x - w / 2},{y - 3} {x + w / 2},{y - 3} {x + w + 2},{y + 3}", "#2a1814", 2.2, 0.95)
        line(f"M{x - w + 1},{y + 8} C{x - w / 2},{y + 11} {x + w / 2},{y + 11} {x + w - 2},{y + 8}", "#6b4030", 1.8, 0.7)
    line("M340,150 L350,146 M341,155 L352,155 M340,160 L350,164", "#5a372b", 1.6, 0.7)
    line("M262,186 C258,194 258,202 262,208", "#8a5641", 2.2, 0.6)
    line("M306,190 C314,196 318,204 318,212", "#5a372b", 2.6, 0.7)


def beard():
    painted("beard", "M252,196 C258,192 270,198 284,200 C300,198 318,200 332,190 C348,178 360,160 368,146 C378,168 374,204 362,230 C348,262 320,286 296,288 C272,284 254,250 252,196 Z", GREY,
            lambda x, y: 0.92 - (x - 252) / 150 - (y - 200) / 420, lambda x, y: 96 + (x - 300) * -0.28, 210, (4, 9), (16, 36))
    hairs([(254, 226), (272, 266), (298, 286), (330, 268), (358, 232)], lambda x, y: 95 + (x - 300) * -0.4, GREY[0:3], 60, 4, (7, 15), (1.5, 3))
    # The mouth, almost lost, under the moustache.
    line("M276,217 C284,221 294,221 302,217", "#4a2f28", 4, 0.8, "soft")
    painted("moustache", "M286,196 C272,196 260,204 254,216 C268,214 280,214 289,210 C300,216 318,218 332,214 C322,202 304,195 286,196 Z", GREY,
            lambda x, y: 1.02 - (x - 254) / 130, lambda x, y: 150 if x < 287 else 24, 60, (3, 6), (12, 24))
    # Brows.
    hairs([(259, 144), (270, 140), (283, 144)], lambda x, y: 190, GREY[2:], 26, 1.6, (6, 12), (2, 3.6))
    hairs([(308, 143), (326, 137), (346, 144)], lambda x, y: 8, GREY[1:4], 34, 1.8, (7, 14), (2, 3.8))
    # Hair at the temple, down into the beard.
    hairs([(362, 118), (368, 138), (370, 160)], lambda x, y: 88, GREY[1:4], 46, 4, (12, 24), (2, 4))
    hairs([(254, 122), (252, 136)], lambda x, y: 95, GREY[2:], 12, 2, (8, 14), (2, 3.4))


def hat():
    # The underside of the brim catches the lantern.
    painted("brim", "M206,134 C214,110 262,92 316,92 C372,92 414,102 420,120 C414,134 392,134 366,128 C330,120 284,122 254,132 C232,140 212,146 206,134 Z", FELT,
            lambda x, y: 0.80 - (x - 206) / 260, lambda x, y: -8 + (x - 310) * 0.1, 110, (5, 10), (24, 54))
    painted("crown", "M254,108 C252,80 258,52 276,42 C292,50 316,48 332,38 C354,42 370,70 374,104 C340,92 286,94 254,108 Z", FELT,
            lambda x, y: 0.62 - (x - 254) / 210 + (y - 80) / 500, lambda x, y: 82 + (x - 312) * 0.12, 100, (6, 12), (20, 44))
    line("M290,48 C296,60 296,72 292,84", "#1b1614", 5, 0.45, "soft")
    painted("band", "M253,106 C284,90 344,88 375,102 L376,114 C344,100 284,102 254,117 Z", LEATHER, lambda x, y: 0.62 - (x - 253) / 230, lambda x, y: 0, 30, (3, 6), (14, 30))
    line("M208,136 C222,146 240,138 256,132", "#c99a62", 2.6, 0.7)


def book():
    # The account book, under the arm: boards, page edge, corners, a clasp and a ribbon.
    painted("pages", "M372,398 L470,384 L488,538 L388,552 Z", ["#6f5a3c", "#a08457", "#cdb07a", "#e9d3a0"], lambda x, y: 0.25 + 0.6 * (x < 392) + 0.25 * lamp(x, y), lambda x, y: 84, 60, (3, 7), (30, 70))
    painted("board", "M382,392 L478,379 L497,532 L399,546 Z", LEATHER, lambda x, y: 0.62 - (x - 382) / 260 - (y - 390) / 700, lambda x, y: 82, 130, (7, 14), (26, 60))
    line("M392,402 L470,391 L486,524 L407,535 Z", "#c08a45", 2, 0.6)
    for d in ("M382,392 L408,388 L386,416 Z", "M399,546 L396,518 L424,542 Z"):
        flat(d, "#b88b45", 0.95)
    flat("M382,392 L396,390 L385,405 Z", "#f0cd80", 0.8)
    flat("M372,400 L388,552 L402,560 L380,590 C366,540 360,460 372,400 Z", "#0f1112", 0.4, "soft")
    # The near sleeve comes down over it, the hand holds its lower edge.
    flat("M424,300 C440,400 454,470 450,512 C440,524 420,520 404,514 L400,528 C430,540 462,532 466,512 C470,440 452,360 424,300 Z", "#0f1112", 0.6, "soft")
    painted("armR", "M430,300 C474,318 498,372 512,440 C524,500 520,548 498,566 C474,582 430,572 398,556 L404,520 C430,530 452,528 458,512 C462,470 446,400 430,300 Z", COAT,
            lambda x, y: 0.16 + 0.34 * lamp(x, y, 520) + (0.16 if y > 520 else 0), lambda x, y: 78 if y < 510 else 12, 190, (8, 17), (34, 74))
    for d in ("M470,392 C482,410 494,420 506,424", "M462,470 C478,486 494,492 514,490", "M460,508 C474,518 490,520 506,516", "M440,546 C452,540 462,540 474,546"):
        line(d, "#121415", 4, 0.5, "soft")
    for d in ("M462,344 C478,370 488,400 494,432", "M430,532 C450,538 470,536 490,528"):
        line(d, "#6c6b58", 4, 0.45, "soft")
    painted("cuffR", "M408,514 L392,552 C400,562 414,566 424,566 L434,526 Z", WOOL, lambda x, y: 0.42, lambda x, y: 100, 40, (4, 8), (12, 24))
    painted("handR", "M412,520 C394,512 372,510 362,518 C356,526 358,534 366,536 C360,542 364,550 372,551 C370,558 378,563 386,561 C396,564 404,560 406,552 Z", SKIN,
            lambda x, y: 0.72 - (x - 360) / 110, lambda x, y: 14, 46, (4, 8), (12, 24))
    line("M366,536 C378,533 388,534 396,538", "#5a372b", 2.2, 0.8)
    line("M372,551 C382,547 390,547 398,550", "#5a372b", 2.2, 0.8)


def warmth():
    """The lantern's light along the edges turned to it."""
    for d, w, o in (("M254,176 C256,192 255,206 259,224", 4, 0.45), ("M256,238 C264,262 280,280 296,286", 5, 0.45), ("M193,306 C214,336 246,366 280,392", 5, 0.45),
                    ("M212,137 C224,142 240,136 252,131", 3, 0.6), ("M273,186 C276,190 278,192 282,193", 4, 0.5), ("M362,524 C358,530 364,536 368,538", 4, 0.4)):
        line(d, "#ffc06a", w, o, "soft")


def lantern():
    defs.append(f'<radialGradient id="glow" cx="{LAMP[0]}" cy="{LAMP[1]}" r="125" gradientUnits="userSpaceOnUse">'
                '<stop offset="0" stop-color="#ffd98a" stop-opacity="0.75"/><stop offset="0.35" stop-color="#ffb655" stop-opacity="0.28"/><stop offset="1" stop-color="#ff9a3c" stop-opacity="0"/></radialGradient>')
    # The lit sleeve, bent at the elbow and raised.
    flat("M214,318 C206,360 202,420 196,444 C192,486 172,512 150,504 L170,540 C206,520 226,470 230,400 C232,360 226,330 214,318 Z", "#0f1112", 0.55, "soft")
    painted("armL", "M206,296 C166,300 140,330 134,386 C126,440 128,486 150,498 C172,506 190,480 192,440 C200,420 206,360 214,320 Z", COAT,
            lambda x, y: 0.34 + 0.62 * lamp(x, y, 330) - max(0, x - 176) / 110, lambda x, y: 98, 170, (8, 16), (34, 70))
    painted("forearmL", "M150,498 C128,470 112,410 108,356 L148,344 C156,386 170,420 190,446 C192,476 174,506 150,498 Z", COAT,
            lambda x, y: 0.42 + 0.55 * lamp(x, y, 260), lambda x, y: 72, 90, (7, 14), (30, 60))
    for d in ("M190,350 C182,372 180,392 184,412", "M178,430 C168,444 160,452 146,456", "M186,452 C176,470 164,478 148,478"):
        line(d, "#1d201e", 4, 0.45, "soft")
    line("M126,470 C132,492 146,502 160,500 C178,494 190,474 193,446", "#131516", 4, 0.6, "soft")
    painted("cuffL", "M100,362 C98,350 100,340 104,334 L148,322 C154,332 156,344 154,352 Z", WOOL, lambda x, y: 0.55 + 0.2 * (y > 344), lambda x, y: 80, 44, (4, 8), (12, 22))
    # The fist from the front: four fingers over the ring, the thumb closing it on the right.
    painted("handL", "M106,334 C102,322 101,308 105,299 C110,291 119,290 124,293 C130,288 138,291 142,296 C152,296 156,308 153,322 L148,336 Z", SKIN,
            lambda x, y: 0.30 + (y - 290) / 75 - (x - 104) / 260, lambda x, y: 82, 50, (4, 7), (12, 24))
    for x, y in ((116, 297), (127, 297), (138, 300)):
        line(f"M{x},{y} C{x - 2},{y + 8} {x - 2},{y + 16} {x},{y + 25}", "#4a2f27", 2.4, 0.8)
    for x in (110, 121, 132):
        line(f"M{x - 2},{306} L{x + 3},{306}", "#e8b983", 2, 0.6)
    line("M150,318 C142,322 134,326 128,328", "#cb9268", 7, 0.95)
    line("M150,324 C142,328 136,331 129,332", "#4a2f27", 2, 0.7)
    # The lantern.
    body.append(f'<circle cx="{LAMP[0]}" cy="{LAMP[1]}" r="125" fill="url(#glow)"/>')
    line("M101,372 C100,350 110,336 120,331 M135,331 C146,336 156,350 155,372", "#2a2622", 4.4)
    line("M100,370 C99,350 109,336 119,331", "#a98550", 1.6, 0.8)
    painted("glass", "M98,384 L158,384 L164,452 L92,452 Z", ["#c9731f", "#f0a13c", "#ffcf70", "#fff1c0"], lambda x, y: 1.1 - math.hypot(x - 128, (y - 424) * 0.8) / 38, lambda x, y: 88, 70, (5, 10), (14, 34), "fine")
    flat("M128,394 C138,412 142,424 138,436 C134,444 122,444 118,436 C114,424 122,412 128,394 Z", "#fffbe6", 0.95, "soft")
    painted("lid", "M104,364 L152,364 L168,386 L88,386 Z", FELT, lambda x, y: 0.35 + 0.4 * (y > 378), lambda x, y: 0, 22, (3, 7), (16, 34), "fine")
    painted("foot", "M88,450 L168,450 L172,470 L84,470 Z", FELT, lambda x, y: 0.75 - (y - 450) / 30, lambda x, y: 0, 22, (3, 7), (16, 34), "fine")
    for d in ("M98,384 L92,452", "M158,384 L164,452", "M113,385 L110,451", "M143,385 L146,451", "M95,418 L161,418"):
        line(d, "#2a2320", 3.4)
    line("M90,386 L166,386", "#e0b063", 1.8, 0.8)


def svg(box, size):
    x, y, w, h = box
    filters = "".join(
        f'<filter id="{name}" filterUnits="userSpaceOnUse" x="0" y="0" width="580" height="620"><feTurbulence type="fractalNoise" baseFrequency="{freq}" numOctaves="2" seed="{seed}" result="n"/>'
        f'<feDisplacementMap in="SourceGraphic" in2="n" scale="{move}" xChannelSelector="R" yChannelSelector="G"/>{blur}</filter>'
        for name, freq, seed, move, blur in (("rough", 0.045, 3, 7, ""), ("fine", 0.06, 5, 3, ""), ("soft", 0.05, 7, 4, '<feGaussianBlur stdDeviation="2.2"/>'), ("none", 0.05, 9, 0, "")))
    return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{x} {y} {w} {h}" width="{size[0]}" height="{size[1]}">\n<defs>{filters}\n'
            + "\n".join(defs) + "\n</defs>\n" + "\n".join(body) + "\n</svg>\n")


def render(chrome, name, size, out):
    w, h = size
    with tempfile.TemporaryDirectory(dir=HERE) as tmp:
        page = Path(tmp) / "page.html"
        page.write_text(f'<html><body style="margin:0;background:transparent"><img src="../{name}.svg" width="{w}" height="{h}" style="display:block"></body></html>')
        subprocess.run([chrome, "--headless", "--no-sandbox", "--disable-gpu", "--hide-scrollbars", "--allow-file-access-from-files", "--default-background-color=00000000",
                        f"--window-size={w},{h}", f"--user-data-dir={tmp}/profile", f"--screenshot={out}", page.as_uri()], check=True, timeout=120, capture_output=True)


def main():
    figure()
    head()
    beard()
    hat()
    book()
    warmth()
    lantern()
    # Twice the size the game draws them at, for a scaled interface.
    pictures = (("LW_Reeve", LARGE, (1160, 1240)), ("LW_ReeveTiny", TINY, (244, 260)))
    for name, box, size in pictures:
        (HERE / f"{name}.svg").write_text(svg(box, size), encoding="utf-8")
    if "--render" in sys.argv:
        chrome = sys.argv[sys.argv.index("--render") + 1]
        out = Path(sys.argv[sys.argv.index("--out") + 1]).resolve() if "--out" in sys.argv else TEXTURES
        for name, _, size in pictures:
            render(chrome, name, size, out / f"{name}.png")


main()
