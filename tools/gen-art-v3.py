#!/usr/bin/env python3
"""Draw Living World review candidates. No writes to the mod.

Run python3 tools/gen-art-v3.py (Pillow and Liberation Sans for the sheets).
If the supplied 1280x720 PC capture is present, use its command faces only
in the local before/after proofs. The icons themselves use the v2 renderer.
"""
from pathlib import Path
import os
import runpy
import shutil

from PIL import Image, ImageDraw, ImageFont, ImageOps

HERE = Path(__file__).resolve()
ROOT = next(p for p in HERE.parents if (p / 'tools/gen-art-v2.py').is_file())
OUT = ROOT / '.work/icons-v3'
V2 = runpy.run_path(str(ROOT / 'tools/gen-art-v2.py'))
INK, GOLD, HONEY, BRONZE = (V2[key] for key in ('INK', 'GOLD', 'HONEY', 'BRONZE'))
bust = V2['bust']


# Draw on the v2 128-unit grid. Most command detail sits above the label.
def coin(c, x, y, r=25):
    c.disk(x, y, r+3, INK)
    c.disk(x, y, r-3, BRONZE)
    c.disk(x-1, y-2, r-5, GOLD)
    c.line(HONEY, 5, (x-r+8,y), (x-r+8,y-10,x-8,y-r+8,x,y-r+8))
    c.fill(INK, (x,y-r*.49), (x+r*.39,y), (x,y+r*.49), (x-r*.39,y))


def arrow(c, x, y, end, size=23):
    d = 1 if end > x else -1
    k = end-d*size*1.25
    c.shape(GOLD, (x,y-9), (k,y-9), (k,y-size), (end,y),
            (k,y+size), (k,y+9), (x,y+9))
    c.fill(HONEY, (x+d*3,y-6), (k+d*3,y-6), (k+d*3,y-size+7),
           (end-d*6,y), (x+d*3,y))


def house(c, x, y, w, roof=GOLD):
    def p(a, b):
        return x+w*a, y+w*b
    c.shape(245, p(-.39,.4), p(0,.08), p(.39,.4), p(.39,.88), p(-.39,.88))
    c.fill(161, p(0,.19), p(.35,.44), p(.35,.84), p(.17,.84), p(.17,.46))
    c.fill(INK, p(-.12,.91), p(-.12,.56), p(.12,.56), p(.12,.91))
    c.shape(roof, p(-.51,.4), p(0,0), p(.51,.4), p(.42,.52), p(0,.21), p(-.42,.52))
    c.fill(HONEY if roof == GOLD else 255, p(-.43,.4), p(0,.055), p(0,.14), p(-.41,.46))


def send_abroad(c):
    # A traveller and an open teaching book. Leave daylight around the arrow.
    bust(c, 35, 34, 22, 99, 27, 247)
    arrow(c, 65, 34, 120)
    c.shape(249, (30,64), (48,62,62,65,75,73), (88,65,101,62,119,64),
            (116,106), (98,104,86,108,75,116), (60,107,48,105,33,106))
    c.fill(175, (78,76), (89,70,102,67,115,67), (113,76), (93,76), (78,83))
    c.fill(207, (37,90), (56,90,66,95,72,99), (72,110), (51,102), (36,102))
    c.line(INK, 6, (75,74), (75,112))


def hire(c):
    c.shape(240, (23,81), (79,13), (112,7), (106,40), (39,97))
    c.fill(154, (35,90), (107,13), (103,38), (39,93))
    c.fill(255, (43,65), (81,16), (104,12))
    c.line(INK, 22, (18,109), (47,80))
    c.line(174, 10, (18,109), (47,80))
    c.shape(244, (8,68), (19,58), (69,108), (57,119), (42,101), (24,81))
    coin(c, 87, 83, 33)


def diplomacy(c):
    for x, y, col, tail in [(9,13,242,24), (43,49,GOLD,99)]:
        c.shape(col, (x,y+12), (x,y+3,x+4,y,x+12,y), (x+64,y),
                (x+73,y,x+76,y+4,x+76,y+12), (x+76,y+39),
                (x+76,y+49,x+72,y+52,x+64,y+52), (tail+7,y+52),
                (tail,y+69), (tail-13,y+52), (x+12,y+52),
                (x+3,y+52,x,y+47,x,y+39))
        c.line(255 if col == 242 else HONEY, 5, (x+7,y+16), (x+7,y+7), (x+51,y+7))
        for dx in (20, 38, 56):
            c.disk(x+dx, y+28, 5.3, INK)


def ledger(c):
    c.shape(240, (17,12), (95,12), (95,102), (17,102))
    c.fill(151, (20,15), (35,15), (35,99), (20,99))
    c.line(INK, 5, (35,15), (35,99))
    c.shape(250, (17,104), (17,94,23,91,31,91), (97,91), (97,114),
            (29,114), (22,114,17,110,17,104))
    c.line(165, 5, (30,102), (82,102))
    for y, end in [(31,79),(47,70),(63,60)]:
        c.line(58, 6, (48,y), (end,y))
    house(c, 84, 55, 66)


def rate(c):
    # The slider sets a proportion, not a transaction.
    for x, y in ((37,45),(83,34)):
        for dy in (18, 8, -2):
            c.shape(GOLD, (x-25,y+dy-12), (x+25,y+dy-12), (x+25,y+dy),
                    (x+13,y+dy+8,x-13,y+dy+8,x-25,y+dy), edge=5)
        c.shape(HONEY, (x-25,y-14), (x-25,y-27,x+25,y-27,x+25,y-14),
                (x+25,y-4,x-25,y-4,x-25,y-14), edge=5)
    c.line(INK, 21, (17,93), (111,93))
    c.line(243, 9, (17,93), (111,93))
    c.shape(250, (46,77), (77,77), (77,101), (61,118), (46,101))
    c.fill(159, (61,80), (74,80), (74,100), (61,113))


def parcel(c):
    c.shape(242, (12,34), (61,14), (113,32), (113,89), (66,113), (12,92))
    c.fill(176, (66,53), (110,34), (110,87), (66,109))
    c.fill(255, (18,34), (61,18), (106,33), (65,50))
    c.line(INK, 6, (14,34), (65,53), (111,33))
    c.line(INK, 6, (65,53), (65,110))
    c.shape(205, (31,26), (45,20), (96,39), (96,68), (82,75), (82,46), edge=5)
    c.line(95, 5, (24,78), (44,86))


def goods(c):
    parcel(c)
    c.line(INK, 23, (66,87), (82,103), (112,63))
    c.line(GOLD, 11, (66,87), (82,103), (112,63))
    c.line(HONEY, 3, (65,84), (81,100), (111,60))


def gift(c):
    for d in (-1, 1):
        c.shape(GOLD, (64,44), (64+d*7,-4,64+d*49,4,64+d*39,30),
                (64+d*35,41,64+d*17,41,64,44))
        c.fill(INK, (64+d*12,36), (64+d*18,16,64+d*35,18,64+d*28,29))
    c.shape(227, (19,55), (109,55), (109,112), (19,112))
    c.fill(161, (22,58), (106,58), (106,109), (94,109), (94,74), (22,74))
    c.shape(255, (12,41), (116,41), (116,65), (12,65))
    c.shape(GOLD, (51,39), (77,39), (77,112), (51,112))
    c.fill(HONEY, (54,42), (63,42), (60,109), (54,109))


def release(c):
    # An open shackle above the town.
    for width, tone in [(23,INK),(11,GOLD)]:
        c.line(tone, width, (41,66), (41,38), (41,5,92,5,92,38))
    house(c, 64, 42, 84, 209)


def ask(c):
    house(c, 45, 50, 76, 222)
    c.shape(GOLD, (38,39), (38,0,119,-4,119,40), (119,65,101,77,76,75),
            (54,90), (58,72), (45,67,38,53,38,39))
    c.line(INK, 9, (66,31), (66,14,97,16,91,32), (89,39,78,38,78,46))
    c.disk(78, 60, 5, INK)


def introduce(c):
    bust(c, 33, 54, 19, 110, 26, 247)
    bust(c, 95, 54, 19, 110, 26, 213)
    for colour, width in [(INK, 19), (GOLD, 9)]:
        c.line(colour, width, (64,15), (64,34))
        c.line(colour, width, (54,25), (74,25))


def order(c):
    parcel(c)
    arrow(c, 116, 95, 43)


def sell(c):
    c.shape(246, (9,54), (54,10), (99,10), (99,55), (54,101))
    c.fill(176, (18,58), (54,87), (96,43), (96,54), (54,97))
    c.disk(80, 29, 9, INK)
    c.line(95, 6, (33,53), (53,33))
    coin(c, 86, 85, 32)


def coffin(c):
    c.shape(246, (37,10), (73,10), (96,37), (76,112), (36,112), (15,37))
    c.fill(165, (70,14), (92,38), (74,109), (58,109), (78,39))
    c.fill(INK, (23,36), (32,25), (88,53), (84,67))


def repatriate(c):
    coffin(c)
    house(c, 84, 55, 68)


def retry(c):
    coffin(c)
    points = [(105,58), (130,110,62,132,49,85)]
    c.line(INK, 24, *points)
    c.line(GOLD, 12, *points)
    c.shape(GOLD, (92,79), (84,39), (120,54), edge=6)
    c.fill(HONEY, (89,45), (115,55), (98,59))


def passengers(c):
    bust(c, 34, 42, 20, 107, 27, 216)
    bust(c, 75, 30, 21, 100, 30, 250)
    house(c, 82, 54, 68)


# Overlay menu. Borders and Movement already exist in the v2 library.
def off(c):
    c.shape(229, (9,44), (63,13), (119,44), (63,75))
    c.shape(155, (9,78), (26,68), (63,89), (102,68), (119,78), (63,110))
    c.line(INK, 23, (22,111), (103,16))
    c.line(GOLD, 11, (22,111), (103,16))


def fronts(c):
    c.shape(246, (12,13), (62,13), (42,54), (63,54), (12,115))
    c.shape(171, (116,115), (62,115), (87,72), (66,72), (116,13))
    c.shape(GOLD, (77,9), (99,9), (68,57), (88,57), (32,120), (57,70), (36,70))


def trade(c):
    for y, d in ((38,1),(90,-1)):
        def p(x, h):
            return 64+d*x, y+h
        c.shape(GOLD if d == 1 else 242, p(-55,11), p(-43,-9), p(15,-9),
                p(15,-27), p(55,0), p(15,27), p(15,11))
        c.fill(HONEY if d == 1 else 255, p(-48,0), p(-41,-6), p(19,-6),
               p(19,-20), p(47,0))


def prosperity(c):
    for x, y in ((13,79),(48,62),(83,47)):
        c.shape(244, (x,y), (x+24,y), (x+24,113), (x,113))
        c.fill(163, (x+12,y+3), (x+21,y+3), (x+21,110), (x+12,110))
    c.shape(GOLD, (7,55), (67,21), (58,9), (114,9), (92,49), (82,35), (14,70))


def shortage(c):
    c.shape(249, (10,57), (118,57), (109,103), (19,103))
    c.fill(159, (19,72), (112,72), (106,100), (97,100), (97,83), (23,83))
    c.shape(221, (10,57), (28,29), (100,29), (118,57), (110,72), (18,72))
    c.fill(INK, (24,55), (33,38), (95,38), (104,55))
    c.shape(GOLD, (49,10), (79,10), (73,78), (55,78))
    c.disk(64, 102, 16, INK)
    c.disk(64, 102, 10, GOLD)


def faith(c):
    # A halo and candle avoid privileging one faith.
    c.disk(64, 52, 48, INK)
    c.disk(64, 52, 41, 234)
    c.disk(64, 52, 31, INK)
    c.shape(GOLD, (64,77), (32,68,67,41,59,20), (94,49,88,68,64,77), edge=5)
    c.fill(HONEY, (64,72), (58,62,68,56,69,46), (78,61,72,69,64,72))
    c.shape(245, (43,79), (85,79), (85,114), (43,114))
    c.fill(168, (67,83), (82,83), (82,111), (67,111))


# Movement headers multiply these grey masters by MovementOverlay.Colour.
def caravan(c, player):
    if player:
        c.line(INK, 14, (47,15), (47,50))
        c.line(245, 6, (47,15), (47,50))
        c.shape(252, (48,8), (95,18), (48,31))
    top = 41 if player else 20
    c.shape(245, (15,78), (15,top+14), (15,top+7,20,top,29,top),
            (85,top), (103,top,104,top+14,104,78))
    c.fill(162, (65,74), (65,top+15,68,top+3,84,top+3), (98,top+3,101,top+17,101,74))
    c.fill(INK, (76,74), (76,top+6,91,top+6,92,74))
    c.line(INK, 7, (39,top+2), (39,74))
    c.shape(214, (9,75), (119,75), (119,86), (18,93))
    for x in (34, 86):
        c.disk(x, 100, 19, INK)
        c.disk(x, 100, 12, 244)
        c.disk(x, 100, 5, INK)


def pods(c):
    for x, d in ((21,1),(107,-1)):
        c.shape(197, (x,90), (x,71), (x+23*d,49), (x+23*d,94))
    c.shape(244, (36,74), (36,44,43,20,64,8), (85,20,92,44,92,74),
            (84,92), (44,92))
    c.fill(168, (64,13), (81,26,88,48,88,73), (82,88), (69,88), (76,59))
    c.disk(64, 51, 15, INK)
    c.disk(64, 51, 7, 255)
    c.shape(235, (48,96), (80,96), (73,110), (64,121), (55,110))


def imperial(c):
    c.shape(232, (10,34), (45,45), (64,9), (83,45), (118,34), (105,77),
            (74,86), (64,110), (54,86), (23,77))
    c.fill(147, (64,16), (79,52), (112,41), (102,74), (71,83), (64,101))
    c.line(INK, 8, (16,53), (43,62))
    c.line(INK, 8, (112,53), (85,62))
    c.fill(INK, (64,36), (77,59), (64,80), (51,59))
    c.fill(255, (64,50), (69,59), (64,67), (59,59))


def shuttle(c):
    c.shape(204, (7,91), (55,18), (73,18), (121,91), (78,78), (50,78))
    c.shape(245, (40,84), (40,49,42,19,64,9), (86,19,88,49,88,84), (78,102), (50,102))
    c.fill(163, (64,14), (82,27,84,65,84,83), (75,99), (64,99))
    c.fill(INK, (47,49), (49,28,79,28,81,49), (64,44))
    for x in (55, 73):
        c.disk(x, 68, 6, INK)
        c.line(INK, 14, (x,102), (x,114))
        c.line(240, 6, (x,104), (x,113))


def gravship(c):
    c.shape(237, (9,72), (9,40), (37,40), (37,24), (90,24), (90,40),
            (118,40), (118,72), (87,72), (79,82), (49,82), (41,72))
    c.fill(160, (65,28), (87,28), (87,43), (115,43), (115,69), (65,69))
    c.line(INK, 8, (39,45), (39,68))
    c.line(INK, 8, (88,45), (88,68))
    c.disk(64, 54, 17, INK)
    c.disk(64, 54, 9, 255)
    for x in (25, 103):
        c.shape(205, (x-12,76), (x+12,76), (x+6,109), (x-6,109))
    c.line(INK, 16, (52,103), (76,103))
    c.line(246, 6, (52,103), (76,103))


def flight(c):
    c.shape(250, (8,56), (118,11), (78,118), (55,75), (39,97), (36,66))
    c.fill(153, (55,75), (111,18), (77,110))
    c.fill(INK, (33,66), (112,15), (53,74), (40,92))


# Proposals for unmerged features.
def detail(c):
    for y, x in [(26,41),(64,87),(102,57)]:
        c.line(INK, 19, (16,y), (112,y))
        c.line(221, 8, (16,y), (112,y))
        c.disk(x, y, 19, INK)
        c.disk(x, y, 12, GOLD)
        c.disk(x-3, y-3, 6, HONEY)


def move(c):
    for d in (-1, 1):
        for vertical in (False, True):
            def p(a, b):
                return (64+b,64+a*d) if vertical else (64+a*d,64+b)
            c.shape(249, p(9,-9), p(29,-9), p(29,-22), p(57,0), p(29,22),
                    p(29,9), p(9,9))
    c.disk(64, 64, 15, INK)
    c.disk(64, 64, 9, GOLD)


def resize(c):
    for i, tone in [(99,239),(62,239),(25,GOLD)]:
        c.line(INK, 24, (113-i,113), (113,113-i))
        c.line(tone, 11, (113-i,113), (113,113-i))


def market(c):
    c.shape(175, (20,42), (108,42), (108,103), (20,103))
    c.fill(INK, (33,51), (95,51), (95,92), (33,92))
    c.shape(241, (15,86), (113,86), (113,111), (15,111))
    for i in range(5):
        x, top = 9+22*i, 24+16*i
        c.shape(GOLD if i % 2 == 0 else 255, (top,16), (top+16,16), (x+22,48),
                (x+22,69,x,69,x,48), edge=5)
        c.line(BRONZE if i % 2 == 0 else 170, 4, (x+4,48), (x+18,48))


def charter(c):
    c.shape(245, (15,26), (15,13,22,10,31,10), (94,10), (111,10,112,22,112,36),
            (95,36), (95,99), (85,113), (17,113))
    c.fill(168, (81,14), (101,14), (92,18), (92,90), (81,90))
    c.shape(205, (9,91), (83,91), (83,113), (22,113), (11,113,9,105,9,91))
    for y, x in ((29,71),(46,61),(63,48)):
        c.line(61, 6, (34,y), (x,y))
    c.shape(GOLD, (76,79), (108,79), (118,115), (96,107), (78,119))
    coin(c, 89, 69, 25)


def peace(c):
    c.shape(250, (11,40), (39,47), (56,66), (40,63), (14,96), (7,66), (23,57))
    c.shape(243, (19,94), (34,73,53,49,62,20), (67,6,95,9,95,30),
            (116,41), (92,47), (89,76,62,91,19,94))
    c.fill(174, (31,88), (79,73), (89,50), (84,72,61,86,31,88))
    c.disk(80, 29, 5, INK)
    c.shape(250, (66,65), (44,76,20,44,14,10), (47,22), (68,47))
    c.fill(169, (23,24), (54,59), (32,47))
    c.line(INK, 13, (71,113), (101,66))
    c.line(GOLD, 6, (71,113), (101,66))
    c.shape(GOLD, (85,91), (107,89), (120,73), (96,73), edge=5)
    c.shape(GOLD, (81,98), (66,88), (72,70), (84,77), edge=5)


def asylum(c):
    bust(c, 64, 60, 19, 114, 31, 246)
    c.shape(GOLD, (6,48), (64,8), (122,48), (111,63), (64,31), (17,63))
    c.fill(HONEY, (11,49), (64,13), (64,22), (16,55))


def exchange(c):
    bust(c, 32, 38, 19, 76, 24, 242)
    bust(c, 96, 65, 19, 111, 24, 217)
    arrow(c, 61, 26, 116, 18)
    arrow(c, 67, 100, 12, 18)


def pursuit(c):
    # A track with two speed strokes. Greyscale if used on a tinted layer.
    c.shape(245, (68,69), (54,57,58,27,81,15), (106,0,124,23,111,46),
            (102,62), (90,80))
    c.fill(157, (109,22), (121,36,98,57,88,75), (78,69))
    for x, y in ((67,35),(62,49),(61,62)):
        c.line(INK, 5, (x,y), (x+12,y+6))
    c.shape(224, (61,78), (83,90), (76,106), (66,125,36,109,48,92))
    for x, y in ((22,39),(11,65)):
        c.line(INK, 17, (x,y), (x+25,y))
        c.line(248, 7, (x,y), (x+25,y))


def patrol(c):
    c.shape(242, (12,23), (49,10), (91,23), (89,80,74,96,50,113),
            (22,96,14,73,12,23))
    c.fill(161, (50,14), (87,26), (82,76,76,88,50,108))
    c.line(INK, 7, (24,35), (50,26), (77,35))
    arrow(c, 46, 67, 121, 26)


def rebuild(c):
    for x, y in [(10,87),(66,87),(38,61)]:
        c.shape(221, (x,y), (x+51,y), (x+51,y+26), (x,y+26))
        c.fill(155, (x+3,y+15), (x+48,y+15), (x+48,y+23), (x+3,y+23))
    c.line(INK, 25, (42,29), (100,88))
    c.line(GOLD, 13, (42,29), (100,88))
    c.shape(249, (10,41), (39,12), (57,10), (77,29), (54,28), (26,57))
    c.fill(151, (16,42), (36,24), (41,37), (26,52))


def healer(c):
    c.shape(248, (29,37), (41,17), (87,17), (99,37), (110,37),
            (118,45), (118,101), (110,110), (18,110), (10,101), (10,45), (18,37))
    c.fill(INK, (44,37), (49,28), (79,28), (84,37))
    c.fill(155, (15,93), (100,93), (100,40), (109,40), (115,47), (115,99), (108,107), (20,107))
    c.shape(GOLD, (53,43), (75,43), (75,60), (92,60), (92,82), (75,82),
            (75,99), (53,99), (53,82), (36,82), (36,60), (53,60))


# (filename, player-facing title, drawing function, current visual)
MENU = 'Text and active check'
FUTURE = 'No control yet'
SQUARE = '11 px colour swatch'
GROUPS = {
    'Commands': [
        ('SendAbroad', 'Send abroad', send_abroad, 'Attack'),
        ('HireBand', 'Hire a war band', hire, 'Attack'),
        ('Diplomacy', 'Diplomacy', diplomacy, 'Factions'),
        ('Stewardship', 'Stewardship', ledger, 'Info'),
        ('TributeRate', 'Tribute rate', rate, 'Trade'),
        ('TributeGoods', 'Request goods', goods, 'FulfillTradeRequest'),
        ('Gift', 'Send a gift', gift, 'GatherSpotActive'),
        ('ReleaseTown', 'Release town', release, 'ClearPrioritizedWork'),
        ('AskHome', 'Ask about home', ask, 'Info'),
        ('Introduce', 'Introduce colonist', introduce, 'Info'),
        ('OrderGoods', 'Order goods', order, 'FulfillTradeRequest'),
        ('SellNow', 'Sell now', sell, 'FulfillTradeRequest'),
        ('ReturnBody', 'Return a body', repatriate, 'FulfillTradeRequest'),
        ('RetryCollection', 'Retry collection', retry, 'Corpse def icon'),
        ('BringHome', 'Bring passengers home', passengers, 'BadTex'),
    ],
    'Menu': [
        ('Off', 'Off', off, MENU),
        ('WarFronts', 'War fronts', fronts, MENU),
        ('TradeRoutes', 'Trade', trade, MENU),
        ('Prosperity', 'Prosperity', prosperity, MENU),
        ('Shortage', 'Shortage', shortage, MENU),
        ('Faiths', 'Faiths', faith, MENU),
        ('Movement', 'Movement', V2['movement'], MENU),
    ],
    'Legend': [
        ('PlayerCaravan', 'Your caravans', lambda c: caravan(c, True), SQUARE),
        ('NpcCaravan', 'Other caravans', lambda c: caravan(c, False), SQUARE),
        ('Pods', 'Transport pods', pods, SQUARE),
        ('ImperialShuttle', 'Imperial shuttles', imperial, SQUARE),
        ('PassengerShuttle', 'Passenger shuttles', shuttle, SQUARE),
        ('Gravship', 'Gravships', gravship, SQUARE),
        ('OtherFlight', 'Other flights', flight, SQUARE),
    ],
    'Queued': [
        ('MapDetail', 'Map detail', detail, 'Settings text only'),
        ('MoveLegend', 'Move legend', move, 'Fixed header'),
        ('ResizeLegend', 'Resize legend', resize, 'Fixed corner'),
        ('MarketDay', 'Market day', market, FUTURE),
        ('Charter', 'Sign charter', charter, FUTURE),
        ('PeaceTerms', 'Peace terms', peace, 'History text'),
        ('Asylum', 'Asylum', asylum, FUTURE),
        ('Exchange', 'Prisoner exchange', exchange, 'Diplomacy text'),
        ('Pursuit', 'Pursuit', pursuit, FUTURE),
        ('Patrol', 'Dispatch patrol', patrol, FUTURE),
        ('Rebuild', 'Rebuild town', rebuild, FUTURE),
        ('Healer', 'Town healer', healer, 'FulfillTradeRequest'),
    ],
}
# Top-left of the seven 75-unit gizmos in the user's capture.
FACES = {'Attack': (446,507), 'Factions': (526,507), 'Info': (686,596),
         'Trade': (766,596), 'FulfillTradeRequest': (846,596),
         'GatherSpotActive': (926,596), 'ClearPrioritizedWork': (1006,596)}
PAPER, TILE, TYPE, MUTED = '#11171d', '#25313c', '#f4f3e8', '#b3c4cf'


def size_of(group, key):
    if group == 'Commands' or key in ('Charter', 'Patrol', 'Rebuild', 'Healer'):
        return 64
    if group == 'Legend':
        return 23
    if key in ('MoveLegend', 'ResizeLegend'):
        return 16
    return 24


def tint_of(group, key):
    if group == 'Legend':
        return {'PlayerCaravan': (103,255,227), 'NpcCaravan': (200,224,255)}.get(key, (103,205,255))
    return None


def text(im, point, string, size=16, colour=TYPE, bold=False, anchor='lm'):
    face = 'Bold' if bold else 'Regular'
    font = ImageFont.truetype(f'LiberationSans-{face}.ttf', size)
    ImageDraw.Draw(im).text(point, string, fill=colour, font=font, anchor=anchor)


def place(im, centre, icon, n, tint=None):
    if tint:
        mask = icon.getchannel('A')
        icon = ImageOps.colorize(icon.convert('L'), (0,0,0), tint)
        icon.putalpha(mask)
    icon = icon.resize((n,n), Image.Resampling.LANCZOS)
    im.paste(icon, (centre[0]-n//2, centre[1]-n//2), icon)


def proof(group, key, title, old, icon, capture):
    sheet = Image.new('RGB', (840, 278), PAPER)
    draw = ImageDraw.Draw(sheet)
    text(sheet, (22,28), title, 24, bold=True)
    text(sheet, (816,28), f'LIVING WORLD   /   {group.upper()}   /   {key}', 14, GOLD, True, 'rm')
    n, tint = size_of(group, key), tint_of(group, key)
    sizes = [n, round(1.25*n), 128, 24]
    for x, label in zip((112,302,444,607,759), ('BEFORE', '100%', '125%', 'MASTER', 'SMALL')):
        text(sheet, (x,69), label, 14, MUTED, True, 'mm')
    for x, w, bg in [(20,184,TILE),(235,134,TILE),(377,134,TILE),(540,134,TILE),(699,120,'#c7c1aa')]:
        draw.rectangle((x,86,x+w-1,219), bg)
    if capture and old in FACES:
        x, y = FACES[old]
        face = capture.crop((x,y,x+75,y+75))
        sheet.paste(face, (75,116))
    elif old == SQUARE:
        draw.rectangle((107,148,117,158), fill=tint)
    else:
        text(sheet, (112,153), old, 15, anchor='mm')
    if old in FACES:
        caption = old if capture else 'Vanilla artwork'
    else:
        caption = old if old == SQUARE else 'No fixed artwork'
    text(sheet, (112,244), caption, 14, MUTED, anchor='mm')
    for x, scale in zip((302,444,607,759), sizes):
        place(sheet, (x,153), icon, scale, None if x == 607 else tint)
        text(sheet, (x,244), f'{scale} px', 15, MUTED, anchor='mm')
    sheet.save(OUT/'compare'/f'{key}.png')


def overview(icons):
    cols = 8
    height = 100 + sum(49 + 139*((len(rows)+cols-1)//cols) for rows in GROUPS.values())
    sheet = Image.new('RGB', (1280,height), PAPER)
    draw = ImageDraw.Draw(sheet)
    text(sheet, (26,36), 'Living World', 32, bold=True)
    text(sheet, (26,72), 'ICON STUDIES     /     V3', 15, GOLD, True)
    text(sheet, (1254,46), f'{len(icons)} candidates     •     Commands at 100% and 125%     /     Small icons at 64 px and 100%', 16, MUTED, anchor='rm')
    y = 93
    for group, rows in GROUPS.items():
        name = {'Menu':'Overlay menu', 'Legend':'Movement legend', 'Queued':'Queued features'}.get(group,group)
        text(sheet, (26,y+19), name, 20, bold=True)
        text(sheet, (1254,y+19), f'{len(rows):02}', 16, GOLD, True, 'rm')
        y += 46
        for i, (key, title, _, _) in enumerate(rows):
            x, top = 24 + i%cols*155, y + i//cols*139
            draw.rectangle((x,top,x+146,top+130), TILE)
            n = size_of(group, key)
            place(sheet, (x+35,top+51), icons[key], 64)
            place(sheet, (x+106,top+51), icons[key], 80 if n == 64 else n, tint_of(group,key))
            text(sheet, (x+73,top+106), title, 13 if len(title)>19 else 15, anchor='mm')
        y += 139*((len(rows)+cols-1)//cols) + 3
    sheet.save(OUT/'overview.png')


def native(icons):
    # Exact pixel samples on a 720p canvas. Include the v2 control for context.
    sheet = Image.new('RGB', (1280,720), PAPER)
    draw = ImageDraw.Draw(sheet)
    text(sheet, (28,34), 'Living World    /    UI scale proofs', 25, bold=True)
    text(sheet, (1252,34), '1280 × 720     •     static samples', 16, MUTED, anchor='rm')
    for j, scale in enumerate((1,1.25)):
        left = 28+j*630
        text(sheet, (left,85), f'{int(scale*100)}%     /     Commands', 18, GOLD, True)
        for i, (key, _, _, _) in enumerate(GROUPS['Commands']):
            step = round(80*scale)
            x, y = left+i%5*step, 110+i//5*step
            w = round(75*scale)
            draw.rectangle((x,y,x+w-1,y+w-1), TILE, outline='#465562')
            place(sheet, (x+w//2,y+w//2), icons[key], round(64*scale))
        text(sheet, (left,436), 'Overlay menu', 17, GOLD, True)
        menu = [(title,icons[k]) for k,title,_,_ in GROUPS['Menu']]
        menu.insert(1, ('Borders', Image.open(ROOT/'Mods/LivingWorld/Textures/LivingWorld/UI/Borders.png')))
        text(sheet, (left+263,436), 'Movement legend', 17, GOLD, True)
        for offset, entries in [(0,menu),(263,[(title,icons[k]) for k,title,_,_ in GROUPS['Legend']])]:
            for i,(title,icon) in enumerate(entries):
                n = round((23 if offset else 24)*scale)
                x, y = left+offset, 474+i*(n+2)
                tint = tint_of('Legend', GROUPS['Legend'][i][0]) if offset else None
                place(sheet, (x+n//2,y), icon, n, tint)
                text(sheet, (x+n+8,y), title, round(14*scale))
    sheet.save(OUT/'native.png')


def town(icons, capture):
    """Keep the seven LW commands from the PC example, in reading order."""
    sheet = Image.new('RGB', (840,475), PAPER)
    draw = ImageDraw.Draw(sheet, 'RGBA')
    text(sheet, (26,32), 'Town commands', 24, bold=True)
    text(sheet, (812,32), 'LIVING WORLD     /     V3', 15, GOLD, True, 'rm')
    labels = ['Send abroad', 'Diplomacy', 'Stewardship', 'Tribute:\nNormal',
              'Goods:\nMedicine', 'Send a gift\n(50 silver)', 'Release town']
    commands = [row for row in GROUPS['Commands'] if row[0] != 'HireBand']
    text(sheet, (26,74), 'BEFORE    /    PC capture, grouped by action', 15, MUTED, True)
    for i, old in enumerate(FACES):
        x, y = FACES[old]
        sheet.paste(capture.crop((x,y,x+75,y+85)), (26+i*80,92))
    for top, scale in [(203,1), (337,1.25)]:
        text(sheet, (26,top-5), f'PROPOSED    /    {int(scale*100)}%    /    label placement study', 15, GOLD, True)
        w = round(75*scale)
        for i, (label, (key, _, _, _)) in enumerate(zip(labels, commands)):
            x, y = 26+round(i*80*scale), top+14
            draw.rectangle((x,y,x+w-1,y+w-1), TILE, outline='#465562')
            icon = icons[key]
            if i in (0, 4):
                icon = ImageOps.grayscale(icon).convert('RGBA')
                icon.putalpha(icons[key].getchannel('A'))
            place(sheet, (x+w//2,y+w//2), icon, round(64*scale))
            lines = label.splitlines()
            for j, line in enumerate(lines):
                baseline = y+w+round((5-(len(lines)-1-j)*14)*scale)
                draw.rectangle((x+1,baseline-round(7*scale),x+w-2,baseline+round(7*scale)), fill='#15191ddd')
                text(sheet, (x+w//2,baseline), line, round(12*scale), anchor='mm')
    sheet.save(OUT/'town.png')


def main():
    source = Path(os.environ.get('GEN_ART_CAPTURE', 'pc-movement-jump.png'))  # optional 1280x720 reference capture
    capture = Image.open(source).convert('RGB') if source.exists() else None
    if capture and capture.size != (1280,720):
        raise ValueError(f'Unexpected command positions in {source}')
    (OUT/'compare').mkdir(parents=True, exist_ok=True)
    (OUT/'commands-64').mkdir(exist_ok=True)
    icons = {}
    for group, rows in GROUPS.items():
        folder = OUT/'art'/group
        folder.mkdir(parents=True, exist_ok=True)
        for key, title, draw, old in rows:
            c = V2['Brush']()
            draw(c)
            icon = Image.frombytes('RGBA', (128,128), bytes(c.finish()))
            l, t, r, b = icon.getbbox()
            if min(l,t,128-r,128-b) < 1:
                raise ValueError(f'{key} touches the edge')
            if key in icons:
                raise ValueError(f'Duplicate icon {key}')
            icon.save(folder/f'{key}.png')
            if size_of(group, key) == 64:
                icon.resize((64,64), Image.Resampling.LANCZOS).save(OUT/'commands-64'/f'{key}.png')
            icons[key] = icon
            proof(group, key, title, old, icon, capture)
    overview(icons)
    native(icons)
    if capture:
        town(icons, capture)
    if HERE.parent != OUT:
        shutil.copy2(HERE, OUT/HERE.name)
    print(f'Wrote {len(icons)} candidates and comparison sheets to {OUT}')


if __name__ == '__main__':
    main()
