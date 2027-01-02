#!/usr/bin/env python3
"""lint-docs.py [page or folder ..] | --selftest: do the public pages keep to docs/STYLE.md, as far as a machine can tell?
Without a page it reads README.md, docs/*.md and docs/guide/*.md, without what tools/export-public.sh leaves out. CHANGELOG.md is history and only read when named.
  long     a sentence of more than 30 words
  habit    words we looked for too often (HABITS): a person decides, a match can be right
  label    a button or setting under a name the game does not show (LABELS)
  link     a link to a file or heading that is not there, or to a file that is not published
  doubled  the same paragraph twice; table cells may repeat
Exit 1 when there is a label, link or doubled; long and habit alone are only told. tools/release-checklist.py calls texts() under its point 5."""
import collections, fnmatch, pathlib, posixpath, re, sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
LONGEST, SAME = 30, 12   # words in a sentence; words from which on a paragraph counts as doubled
TESTS = ('docs/HOW-IT-WAS-MADE.md',)   # the page where test results belong
HABITS = [
 (r'\ba people\b|\btwo peoples\b|\bof (their|another|that) people\b|\bof its own people\b', 'say faction, town or colonist'),
 (r'\bmany (smaller|repairs)\b|\bproperly\b|\bwhen possible\b|\bif available\b|\bwhere (known|applicable)\b|\bas appropriate\b', 'name the condition, or give an example'),
 (r'\b(seamless|robust|leverage|delve|comprehensive|immersive|rich tapestry|dive into|game-chang)\w*', 'say what it does'),
 (r"\b(it is|it's|this is) (important|worth) (to note|noting)\b|\bplease note\b|\bnote that\b", 'just say it'),
]
LOGS = (r'\brc\d+\b|\b\d+ of \d+\b|\bp95\b|\bcallbacks?\b|\bdispatcher\b|\bsavedata\b|\bharness\b', 'test results belong in docs/HOW-IT-WAS-MADE.md')
LABELS = [
 (r'Sell them now', 'Sell now'), (r'Take the order', 'Accept'), (r'\*\*Call off\*\*', 'Call off pickup'), (r'Parties on the map at most', 'Party limit'),
 (r'Mods\*{0,2} ?→ ?\*{0,2}Mod settings|Options\*{0,2} ?→ ?\*{0,2}Mod settings', 'Options → Mod options'),
]
Finding = collections.namedtuple('Finding', 'page line kind text')

def anchors(text):
    """The anchors GitHub makes of the headings of a page, and those set by hand."""
    seen, found = collections.Counter(), set(re.findall(r'<a (?:id|name)="([^"]+)"', text))
    for head in re.findall(r'(?m)^#{1,6} +(.+?)\s*#*$', re.sub(r'(?ms)^```.*?^```', '', text)):
        slug = re.sub(r'[^\w\- ]', '', re.sub(r'\[(.*?)\]\(.*?\)', r'\1', head).lower()).replace(' ', '-')
        found.add(slug + (f'-{seen[slug]}' if seen[slug] else '')); seen[slug] += 1
    return found

def kept_back(script):
    """What tools/export-public.sh leaves out of the public repository."""
    return (re.search(r'(?s)exclude=\((.*?)\)', script) or ['', ''])[1].split()
def is_public(path, kept): return not any(fnmatch.fnmatchcase(path, e) or path.startswith(e + '/') for e in kept)

def blank(pattern, text):
    """Empties what the pattern finds and keeps the line numbers."""
    return re.sub(pattern, lambda m: '\n' * m[0].count('\n'), text)

def pieces(page, text):
    """Line, text and "is it a table cell" of every paragraph, list item and table cell, without code, comments and pictures. The README's table of mods is a copy of another page."""
    if page == 'README.md': text = blank(r'(?s)<!-- mods -->.*?<!-- /mods -->', text)
    text = re.sub(r'!\[[^\]]*\]\([^)]*\)', '', blank(r'(?s)<!--.*?-->', blank(r'(?ms)^```.*?^```', text)))
    start, held = 0, []
    for n, line in enumerate(text.split('\n') + [''], 1):
        bare = re.sub(r'^[\s>]*([-*] |\d+\. |#+ )?', '', line).strip()
        fresh = not bare or re.match(r'[\s>]*([-*] |\d+\. |#|\||<)', line)
        if fresh and held: yield start, ' '.join(held), False; held = []
        if line.lstrip().startswith('|'): yield from ((n, cell.strip(), True) for cell in line.strip().strip('|').split('|') if re.search(r'\w', cell))
        elif bare:
            if not held: start = n
            held.append(bare)
            if line.startswith('#'): yield start, ' '.join(held), False; held = []

def plain(text): return re.sub(r'<[^>]+>', ' ', re.sub(r'\[([^\]]*)\]\([^)]*\)', r'\1', text))
def size(text): return len(re.findall(r'\S*\w\S*', text))

def texts(pages):
    """What is wrong in the words of these pages: {path: text}."""
    where = collections.defaultdict(list)
    for page, text in pages.items():
        for line, piece, cell in pieces(page, text):
            said = plain(piece)
            for sentence in re.split(r'(?<=[.!?])[*_"”)]*\s+(?=\W*[A-Z0-9])', said):
                if size(sentence) > LONGEST: yield Finding(page, line, 'long', f'{size(sentence)} words: {" ".join(sentence.split()[:9])} …')
            own = re.sub(r'`[^`]*`|“[^”]*”', '', said)   # what the game says stays as it is
            for pattern, instead in HABITS + ([] if page in TESTS else [LOGS]):
                for m in re.finditer(pattern, own, re.I): yield Finding(page, line, 'habit', f'"{m[0]}": {instead}')
            for pattern, shown in LABELS:
                if m := re.search(pattern, piece): yield Finding(page, line, 'label', f'"{m[0]}": the game shows "{shown}"')
            if not cell and size(said) >= SAME: where[re.sub(r'\W+', ' ', said).strip().lower()].append((page, line))
    for same in where.values():
        for page, line in same[1:]: yield Finding(page, line, 'doubled', f'the same paragraph as {same[0][0]}:{same[0][1]}')

def links(pages, exists, read, kept=()):
    """Links of these pages to files and headings of this repository that are not there."""
    for page, text in pages.items():
        for m in re.finditer(r'\]\(([^)\s]+)\)', blank(r'(?ms)^```.*?^```', text)):
            line = text.count('\n', 0, m.start()) + 1; own = re.match(r'https://github\.com/UrekD/LivingWorld/(?:blob|tree)/main/(.+)', m[1])
            if not own and re.match(r'[a-z]+:', m[1]): continue
            target, _, anchor = (own[1] if own else page + m[1] if m[1].startswith('#') else posixpath.join(posixpath.dirname(page), m[1])).partition('#'); target = posixpath.normpath(target)
            if not exists(target): yield Finding(page, line, 'link', f'{m[1]} leads nowhere')
            elif not is_public(target, kept): yield Finding(page, line, 'link', f'{m[1]} leads to a file that is not published')
            elif anchor and target.endswith('.md') and anchor not in anchors(read(target)): yield Finding(page, line, 'link', f'{m[1]} names a heading that is not there')

def selftest():
    same = 'The town pays for what you bring and it remembers who came to help it.'
    good = f'# Trade\n\nSell food where it is scarce. Choose **Sell now**.\n\n| A town | “a people of two peoples” |\n|---|---|\n| {same} | {same} |\n\n```\nrc3 callback\n```\n\n[up](#trade) ![x](a.png)\n'
    bad = {'long': 'You ' + 'go ' * 30 + 'home.', 'habit': 'They are a people of the hills.', 'label': 'Choose **Sell them now**.', 'doubled': f'{same}\n\n{same}', 'link': '[x](gone.md)'}
    more = [('habit', 'It passed 12 of 13 plans.'), ('link', '[x](#markets)'), ('link', '[x](secret/a.md)'), ('long', '| a | You ' + 'go ' * 30 + 'home. |'), ('long', 'You\n' + 'go\n' * 30 + 'home.')]
    def find(text, page='docs/x.md'):
        files = {page: text, 'docs/secret/a.md': ''}; page = {page: text}
        return {f.kind for f in [*texts(page), *links(page, lambda p: p in files or p == 'docs/a.png', lambda p: files.get(p, ''), ['docs/secret'])]}
    wrong = [f'the good example has {sorted(find(good))}'] if find(good) else []
    wrong += [f'{kind}: does not find its bad example, it finds {sorted(find(good + chr(10) + text))}' for kind, text in [*bad.items(), *more] if find(good + '\n' + text) != {kind}]
    if find('It passed 12 of 13 plans.', TESTS[0]): wrong.append('the page about the tests may name their results')
    print('\n'.join(wrong) or f'lint-docs selftest: {len(bad) + len(more)} bad examples ok'); return bool(wrong)

def main():
    if sys.argv[1:] == ['--selftest']: return selftest()
    if any(a.startswith('-') for a in sys.argv[1:]): print(__doc__); return 2
    script = ROOT/'tools/export-public.sh'; kept = kept_back(script.read_text(encoding='utf-8')) if script.is_file() else []
    if sys.argv[1:]: files = [f for a in map(pathlib.Path, sys.argv[1:]) for f in (sorted(a.rglob('*.md')) if a.is_dir() else [a])]
    else: files = [f for f in [ROOT/'README.md', *sorted((ROOT/'docs').glob('*.md')), *sorted((ROOT/'docs/guide').glob('*.md'))] if is_public(f.relative_to(ROOT).as_posix(), kept)]
    if lost := [str(f) for f in files if not f.is_file() or not f.resolve().is_relative_to(ROOT)]: print(f'lint-docs: no page of this checkout: {", ".join(lost)}'); return 2
    pages = {f.resolve().relative_to(ROOT).as_posix(): f.read_text(encoding='utf-8') for f in files}
    found = sorted([*texts(pages), *links(pages, lambda p: (ROOT/p).exists(), lambda p: (ROOT/p).read_text(encoding='utf-8'), kept)])
    for f in found: print(f'{f.page}:{f.line}: {f.kind}: {f.text}')
    count = collections.Counter(f.kind for f in found)
    print(f'lint-docs: {len(pages)} pages, ' + (', '.join(f'{n} {kind}' for kind, n in count.most_common()) or 'nothing found'))
    return int(any(count[k] for k in ('label', 'link', 'doubled')))

if __name__ == '__main__': sys.exit(main())
