#!/usr/bin/env python3
"""compat-table.py [--check] | --selftest: the table of other mods, written from docs/compatibility.csv into docs/COMPATIBILITY.md, and the short one into README.md.
One row per mod, in the csv only. The words round the tables stand in the pages themselves; what is between <!-- mods --> and <!-- /mods --> is written here.
Contact Tracing has the same two files under Mods/ContactTracing/. tools/release-checklist.py (point 5) asks whether the rows still hold.
The columns:
  group  dlc | mod
  mod    the name, as Steam has it
  steam  the number of its Steam page; empty for a DLC
  ids    its package ids, with a space between
  code   the classes of Source/LivingWorld/Compat/ that speak of it
  works  yes | note | no | untried
  how    played | read | player; empty when nobody tried. read: only its code was read, which is no test
  last   our version when it was last played or read; <0.1.0 for a build before the first release
  why    a few words why that is old, once two releases have passed without it
  note   what a player should know or set: a sentence, two at most. Links as seen from docs/
  readme x when the row also stands in the README"""
import csv, io, pathlib, re, sys

HERE = pathlib.Path(__file__).resolve().parent.parent
HOMES = ['', 'Mods/ContactTracing/']
DATA, PAGE, FRONT = 'docs/compatibility.csv', 'docs/COMPATIBILITY.md', 'README.md'
COLUMNS = 'group mod steam ids code works how last why note readme'.split()
WORKS = {'yes': 'Works', 'note': 'Works, with a note', 'no': 'Not together', 'untried': 'Not tried'}
HOW = {'played': 'Played in test games', 'read': 'Read in its code only', 'player': 'Reported by a player', '': '–'}
PARTS = [
 ('DLCs', lambda r: r['group'] == 'dlc'),
 ('Works, and we played it', lambda r: r['works'] == 'yes'),
 ('Works, with a note', lambda r: r['works'] == 'note'),
 ('Better not together', lambda r: r['works'] == 'no'),
 ('Only read, not played', lambda r: r['how'] == 'read'),
 ('Not tried yet', lambda r: True),
]
MARKS = re.compile(r'(?s)(<!-- mods -->\n).*?(<!-- /mods -->)')

def number(version): return (0, 0, 0) if version.startswith('<') else tuple(map(int, version.split('.')))

def rows(text): return [{k: (v or '').strip() for k, v in r.items() if k} for r in csv.DictReader(io.StringIO(text))]

def faults(found):
    """What is wrong with the rows themselves, in words."""
    if not found or list(found[0]) != COLUMNS: yield f'the columns must be {",".join(COLUMNS)}'; return
    seen = set()
    for r in found:
        name = r['mod']
        if not name or name.lower() in seen: yield f'"{name}" has no name or stands there twice'
        seen.add(name.lower())
        if r['group'] not in ('dlc', 'mod') or r['works'] not in WORKS or r['how'] not in HOW: yield f'{name}: group, works or how is none of the words allowed'
        if r['group'] == 'mod' and not re.fullmatch(r'\d+', r['steam']): yield f'{name}: no number of a Steam page'
        if r['works'] in ('yes', 'note') and r['how'] not in ('played', 'player'): yield f'{name}: "works" needs somebody who played it; what was only read is "untried"'
        if r['how'] and not re.fullmatch(r'<?\d+\.\d+\.\d+', r['last']): yield f'{name}: last must be one of our versions, as x.y.z'
        if not r['note']: yield f'{name}: no sentence for the player'

def section(row): return next(title for title, fits in PARTS if fits(row))
def cell(text): return text.replace('|', r'\|')
def link(row): return f'[{cell(row["mod"])}](https://steamcommunity.com/sharedfiles/filedetails/?id={row["steam"]})' if row['steam'] else cell(row['mod'])
def last(row): return (row['last'].replace('<', 'before ') or '–') + (f' ({row["why"]})' if row['why'] else '')
def sort(found): return sorted(found, key=lambda r: r['mod'].casefold())

def table(found):
    """All rows, a part for each kind."""
    out = []
    for title, _ in PARTS:
        if mine := [r for r in sort(found) if section(r) == title]:
            out += [f'## {title}', '', '| Mod | Does it work? | How we know | Last with our version | What to know |', '|---|---|---|---|---|']
            out += [f'| {link(r)} | {WORKS[r["works"]]} | {HOW[r["how"]]} | {last(r)} | {cell(r["note"])} |' for r in mine] + ['']
    return '\n'.join(out) + '\n'

def short(found):
    """The rows for the README, whose links start one folder higher."""
    return '\n'.join(['| Mod | Does it work? | What to know |', '|---|---|---|'] + [f'| {link(r)} | {WORKS[r["works"]]} | ' + re.sub(r'\]\((?!https?:)', '](docs/', cell(r['note']).replace('](#', '](COMPATIBILITY.md#')) + ' |' for r in sort(found) if r['readme']]) + '\n'

def fill(text, found, front=False):
    """The page with its table as the rows have it now."""
    return MARKS.sub(lambda m: m[1] + (short if front else table)(found) + m[2], text)

def selftest():
    good = dict(zip(COLUMNS, ['mod', 'A | B', '12', 'a.b', '', 'yes', 'played', '0.2.0', '', 'See [war](guide/wars.md) and [below](#more).', 'x']))
    wrong = [f'the good row is refused: {f}' for f in faults([good])]
    for change in ({'steam': ''}, {'works': 'maybe'}, {'how': 'read'}, {'last': ''}, {'note': ''}, {'mod': ''}):
        if not list(faults([{**good, **change}])): wrong.append(f'a row with {change} passes')
    page = fill('top\n<!-- mods -->\nold\n<!-- /mods -->\nend', [good]); front = fill('<!-- mods -->\n<!-- /mods -->', [good], True)
    if 'old' in page or not page.startswith('top\n') or not page.endswith('end') or r'A \| B' not in page or fill(page, [good]) != page: wrong.append('the page is not written as it should be')
    if '](docs/guide/wars.md)' not in front or '](docs/COMPATIBILITY.md#more)' not in front: wrong.append('a link in the README does not start at docs/')
    print('\n'.join(wrong) or 'compat-table selftest: ok'); return bool(wrong)

def main():
    if sys.argv[1:] == ['--selftest']: return selftest()
    if sys.argv[1:] not in ([], ['--check']): raise SystemExit(__doc__)
    bad = False
    for home in HOMES:
        if not (HERE/home/DATA).is_file(): continue
        found = rows((HERE/home/DATA).read_text(encoding='utf-8'))
        if said := list(faults(found)): print('\n'.join(f'{home}{DATA}: {s}' for s in said)); bad = True; continue
        for path in (PAGE, FRONT):
            file = HERE/home/path; old = file.read_text(encoding='utf-8'); new = fill(old, found, path == FRONT)
            if path == PAGE and not MARKS.search(old): print(f'{home}{path}: has no <!-- mods --> and <!-- /mods -->'); bad = True
            if new == old: continue
            if sys.argv[1:]: print(f'{home}{path}: is not what {home}{DATA} says; run tools/compat-table.py'); bad = True
            else: file.write_text(new, encoding='utf-8'); print(f'{home}{path}: written')
        print(f'{home}{DATA}: {len(found)} rows: ' + ', '.join(f'{n} {title}' for title, _ in PARTS if (n := sum(section(r) == title for r in found))))
    return bad
if __name__ == '__main__': sys.exit(main())
