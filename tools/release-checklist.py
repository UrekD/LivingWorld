#!/usr/bin/env python3
"""release-checklist.py <version> [--since <last released tag>] [--rc] [--mod ContactTracing] [--root <checkout>] | --selftest: is everything round the code ready for this release?
Texts, pictures, proof of the tests and git; no build, no game, a few seconds. The one question to the network: whether the Steam pages we link are still there. The same points for people: docs/RELEASE-CHECKLIST.md.
Every point is OK, MISSING (blocks) or LOOK (a machine cannot judge it, so a person confirms it). Exit 0 when nothing is MISSING and no LOOK is open, 1 otherwise, 2 for a wrong call.
  --since          default: the last release tag before HEAD
  --rc             a release candidate (also when the version ends in -rcN): what only the release itself can settle (date, version number) is told and does not count
  --confirm KEY..  [--who NAME] [--note TEXT]: you looked at these LOOK points and they are right. A point is open again as soon as a file it speaks of changes.
  --prove GATE --commit SHA [--who NAME] --note TEXT: this gate passed on that commit; the note is the last line of the run.
Both are kept in small files per version (STATE below). Commit them.
A new point: add the check to CHECKS and a bad example to BAD; --selftest proves that it finds the one and leaves the good example alone."""
import argparse, collections, datetime, fnmatch, hashlib, importlib.util, json, pathlib, posixpath, re, subprocess, sys, urllib.parse, urllib.request

HERE = pathlib.Path(__file__).resolve().parent.parent
POINTS = {1: 'Changelog', 2: 'About.xml', 3: 'Roadmap', 4: 'Steam texts and news', 5: 'README, FAQ and guide', 6: 'How it was made', 7: 'Screenshots', 8: 'Proof of the tests', 9: 'Git'}
SRC, STEAM_LIMIT = 'Mods/LivingWorld/Source/LivingWorld/', 8000
Mod = collections.namedtuple('Mod', 'title points folder about keyed steam docs pictures state gates')
MODS = {
 'LivingWorld': Mod('Living World', range(1, 10), ['Mods/LivingWorld'], 'Mods/LivingWorld/About/About.xml', 'Mods/LivingWorld/Languages/English/Keyed/', 'docs/workshop-description.bbcode',
  ['README.md', 'CHANGELOG.md', 'docs/*.md', 'docs/*.bbcode'], 'docs/screenshots/', 'specs/release/',
  {'regression': 'the full set, tools/regression.sh', 'upgrade': 'saves of {0} load and play, tools/upgrade-check.sh', 'removal': 'tools/removal-check.sh', 'tour': 'tools/uitour.sh, and a person or a reviewer looked at every picture'}),
 'ContactTracing': Mod('Contact Tracing', (1, 2, 4, 5, 7, 8, 9), ['About', 'Defs', 'Languages', 'Patches', 'Source'], 'About/About.xml', 'Languages/English/Keyed/', 'workshop-description.bbcode',
  ['README.md', 'CHANGELOG.md', 'docs/*.md', '*.bbcode'], 'docs/pictures/', 'docs/release/',
  {'autotest': '-quicktest -tracing-test ends with PASS', 'tour': '-quicktest -tracing-tour, and a person or a reviewer looked at every picture'}),
}
STATE = '{state}{version}-confirmed.json and {state}{version}-proof.json'
GAME = '1.7'
sys.dont_write_bytecode = True
def tool(name):
    spec = importlib.util.spec_from_file_location(name.replace('-', '_'), HERE/f'tools/{name}.py'); module = importlib.util.module_from_spec(spec); spec.loader.exec_module(module); return module
mods, lint = tool('compat-table'), tool('lint-docs')   # the table of other mods; the words of the pages

# Who gave an idea is thanked where it ships: name, the idea, how the changelog speaks of it.
CREDITS = [('Chris_::;[NOR]', 'attacks by animals, insects and mechanoids on the towns of others', r'(?i)\b(manhunt|infest|insect|mechanoid)')]
PLAYERS = 'Players whose feedback changed the mod'   # the README part that names them

# Phrases of the descriptions. NEED: must stand in About.xml and on the Steam page. WRONG: was true once or never; why, and what to write.
NEED = [(r'(?i)\bAI[- ](created|generated)\b|\bmade with AI\b', 'the notice that the mod is made by AI', 'AI-created mod'), (r'(?i)use a copy of your save', 'the advice to use a copy of the save', 'Use a copy of your save')]
WRONG = [
 (r'(?i)every (subsystem|part) can be switched off', 'rulers and basic prisoner tracking have no switch', 'Most parts have a switch of their own'),
 (r'(?i)raids, caravans and visitors travel\b', 'quest raids, drop pods and the guests of Hospitality do not', 'Raids, caravans and visitors can travel'),
]
PLACEHOLDER = r'\bLW_\w+|\{\w*\}|\b(TODO|TBD|FIXME|XXX)\b|(?i:lorem ipsum|placeholder)|<[a-z][a-z ]*>'
ATTRIBUTION = r'(?i)co-authored-by:.*(claude|anthropic|openai|chatgpt|codex|copilot|gemini|\bai\b)|(generated|created|written|made) (with|by) (\[?claude|chatgpt|codex|copilot|gemini|an ai\b)|noreply@anthropic|\U0001F916'
PRIVATE = r'(?<![\d.])(?!10\.0\.0\.0)(10\.\d{1,3}\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3}|172\.(1[6-9]|2\d|3[01])\.\d{1,3}\.\d{1,3})(?![\d.])|(?<![\w/:.])[\w+-][\w.+-]*@(?!github\.com|example\.)[\w-]+(\.[\w-]+)*\.[a-z]{2,}\b'

# Which files draw what a picture shows (the first line that fits). A picture that fits none is measured against every file of the UI folder.
PICTURES = [
 (r'chronicle-news', 'UI/MainTabWindow_Chronicle.cs'), (r'landing-anniversary', 'UI/Page_Region.Anniversary.cs'), (r'chronicle-region', 'UI/Page_Region*.cs'),
 (r'chronicle-legends', 'UI/Page_Legends*.cs UI/LegendsList.cs'), (r'chronicle-markets|wars-reasons|war-focus', 'UI/Page_Wars*.cs'),
 (r'chronicle-factions|faction-profile|split-factions', 'UI/Page_Factions*.cs UI/Page_Relations.cs UI/Dialog_FactionProfile.cs'), (r'settings-', 'Core/LivingWorldMod.cs UI/SettingsSearch.cs'),
 (r'comms-|diplomacy-dialog', 'UI/Dialog_Diplomacy*.cs UI/CommsRegionalDesk.cs'), (r'aid-call', 'Incidents/MilitaryAid.cs'), (r'request-trader', 'Incidents/RequestedTraders.cs'), (r'arrival-hold', 'Incidents/ArrivalHolds.cs'),
 (r'abroad-menu|call-home', 'Story/Abroad.cs'), (r'bounty-letter', 'Story/Bounties.cs'), (r'hostage-letter', 'Story/Hostages.cs'), (r'tribute-goods', 'Story/TributeGoods.cs'), (r'war-dead', 'Story/WarDead.cs'),
 (r'commission-', 'People/Commissions.cs People/GoodsOffers.cs'), (r'order-from-town|purchase-order', 'People/PurchaseOrders.cs People/MerchantOrders.cs'), (r'invite', 'People/Invitations.cs'), (r'courier-', 'UI/CourierOffers.cs'),
 (r'road-upkeep|place-resettled', 'UI/WITab_LocalTraces*.cs'), (r'town-memory|settlement-tab|town-peoples|world-tributary|friends-inside', 'UI/WITab_SettlementLife*.cs'), (r'town-command-icons', 'UI/LWIcons.cs'),
 (r'world-|movement-map|legend-|map-detail|relation-marks', 'UI/WorldOverlay.cs UI/Overlay*.cs UI/MovementOverlay.cs UI/RelationMarks.cs UI/WorldDrawLayer_*.cs UI/PartyInspect.cs'),
]

# How the code asks for another mod, and the classes of Compat/ that speak of no mod in particular.
ASKS = r'(?:IsActive|ActiveModWithIdentifier)\("([^"]+)"|PackageId = "([^"]+)"|packageIds = new\[\] \{([^}]*)\}'
HELPERS = {'DuplicateInstall', 'ExactMethod', 'ModRaids', 'VanillaFixes'}
STEAM_PAGE = r'steamcommunity\.com/(?:sharedfiles|workshop)/filedetails/\?id=(\d+)'

# LINES: merges between branches of whole versions, not compared. SILENT: merges that sound like tests, tools or texts, only counted when the changelog has no line.
SILENT = r'(?i)\d+\.\d+\.\d+-rc|\b(tests?|tours?|plans?|lint|trials?|fixtures?|probes?|harness|witness|hook guard|measurements?|reviews?|documents?|docs|texts|guide|changelog|change note|news from|upgrade-check|spikes|log|audit|repairs|playtest|playthrough)\b'
LINES = r'^((prep|fix|cand|tools|_sefk\w*)/|v?\d|main\b)'
DULL = set('merge draft branch into with from that this what when they them their there which while next more only also have does into onto fut port living world together slice both back what where whose says said'.split())

Item = collections.namedtuple('Item', 'key status file text repair files extra', defaults=((), ''))
def missing(key, file, text, repair): return Item(key, 'MISSING', file, text, repair)
def look(key, file, text, repair, files=None, extra=''): return Item(key, 'LOOK', file, text, repair, tuple(files or [file]), extra)
def later(key, file, text): return Item(key, 'OK', file, text, '')

def words(text): return {w[:5] for w in re.findall(r'[a-z]{4,}', text.lower()) if w not in DULL}
def number(version): return tuple(map(int, version.split('.')))
def cut(text, n=110): return text if len(text) <= n else text[:n - 1] + '…'

class Tree:
    """What the checks ask of a checkout. The self test fills it by hand, Repo from git."""
    def __init__(t, mod, version, since, rc):
        t.mod, t.version, t.since, t.rc = MODS[mod], version, since, rc
        t.short = version[:-2] if version.endswith('.0') else version
        t.today = datetime.date.today()
    def has(t, path): return path in t.files or any(f.startswith(path.rstrip('/') + '/') for f in t.files)
    def names(t, text): return re.search(rf'(?<![\d.])({re.escape(t.version)}|{re.escape(t.short)})(?!\.?\d)', text) is not None
    def glob(t, *patterns): return sorted(f for f in t.files if any(fnmatch.fnmatch(f, p) for p in patterns))
    def sections(t):
        """The sections of the changelog down to the last release: version, heading, body."""
        found = []
        for part in re.split(r'(?m)^(?=## )', t.read('CHANGELOG.md'))[1:]:
            head, _, body = part.partition('\n'); m = re.match(r'## \[?([\d.]+)', head)
            if m and t.since and m[1] == t.since.lstrip('v'): break
            found.append((m[1] if m else '', head, body))
        return found
    def state(t, kind):
        path = f'{t.mod.state}{t.version}-{kind}.json'
        try: return json.loads(t.read(path) or '{}')
        except ValueError: return {'': f'{path} is no JSON'}
    def digest(t, path):
        """What a confirmation remembers of a file. The day and the number that the release itself writes do not open it again."""
        raw = t.raw(path)
        if path in ('CHANGELOG.md', t.mod.about): raw = re.sub(rb'<modVersion>.*?</modVersion>|(?m:^(## \[[\d.]+\]) - [\d-]+$)', rb'\1', raw)
        return hashlib.sha256(raw).hexdigest()
    def seen(t, item): return hashlib.sha256('\n'.join([t.digest(f) for f in item.files] + [item.extra]).encode()).hexdigest()[:16]

class Repo(Tree):
    def __init__(t, root, mod, version, since, rc):
        t.root = pathlib.Path(root)
        if not since: since = t.git('describe', '--tags', '--abbrev=0', '--match', 'v[0-9]*', '--exclude', f'v{version}', check=False).strip()
        elif not t.git('rev-parse', '-q', '--verify', f'{since}^{{commit}}', check=False): raise SystemExit(f'release-checklist: there is no commit {since} here: git fetch --tags, or give another --since')
        super().__init__(mod, version, since, rc)
        t.range = [f'{since}..HEAD'] if since else ['HEAD']; t.base = since or t.git('hash-object', '-t', 'tree', '/dev/null').strip()
        t.files = set(t.git('ls-files', '-z').split('\0')) - {''}
        t.tags = t.git('tag', '--list', 'v*').split()
        t.merges = t.git('log', '--merges', '--format=%s', *t.range).splitlines()
        t.messages = [m.strip('\n').split('\x1f') for m in t.git('log', '--format=%h%x1f%an <%ae>%x1f%B%x00', *t.range).split('\0') if m.strip()]
        t.dirty = [l[3:] for l in t.git('status', '--porcelain', '--untracked-files=no').splitlines()] + [l[3:] for l in t.git('status', '--porcelain', '--untracked-files=all', '--', t.mod.state).splitlines() if l.startswith('??')]
        t.pushed = bool(t.git('branch', '-r', '--contains', 'HEAD').strip())
        t.leaks = t.main_file('tools/export-public.sh'); t.last, t.added, t.cache = {}, [], {}
        time = 0
        for line in t.git('-c', 'core.quotePath=off', 'log', '--format=%x01%ct', '--name-only').splitlines():
            if line.startswith('\x01'): time = int(line[1:])
            elif line: t.last[line] = max(time, t.last.get(line, 0))
        path = ''
        for line in t.git('-c', 'core.quotePath=off', 'diff', '--no-ext-diff', '--no-textconv', '--no-renames', '--no-color', '--no-prefix', '-U0', t.base, 'HEAD').splitlines():
            if line.startswith('+++ '): path = line[4:].rstrip('\t')
            elif line.startswith('+'): t.added.append((path, line[1:]))
        t.added_files = t.git('diff', '--name-only', '--diff-filter=A', '--no-renames', t.base, 'HEAD').splitlines()
        saves = main_checkout()/'.work/golden-saves/user'
        t.saves = sorted({p.stem for p in saves.rglob('*.rws') if len(p.stem) > 4}) if saves.is_dir() else None
        t.profiles = profiles(t.main_file('tools/regression.sh'))
    def git(t, *args, check=True):
        run = subprocess.run(['git', '-C', str(t.root), *args], capture_output=True, encoding='utf-8', errors='replace')
        if check and run.returncode: raise SystemExit(f'release-checklist: git {args[0]} failed in {t.root}: {run.stderr.strip()}')
        return run.stdout if not run.returncode else ''
    def main_file(t, path): return (HERE/path).read_text(encoding='utf-8') if (HERE/path).is_file() else ''
    def read(t, path):
        if path not in t.cache: t.cache[path] = (t.root/path).read_text(encoding='utf-8-sig') if (t.root/path).is_file() else ''
        return t.cache[path]
    def raw(t, path): return (t.root/path).read_bytes() if (t.root/path).is_file() else b''
    def old(t, folder): return ''.join(t.git('show', f'{t.since}:{f}') for f in t.git('ls-tree', '-r', '--name-only', t.since, '--', folder).splitlines()) if t.since else ''
    def dead(t, pages):
        """Those of these Steam pages that are gone or hidden; None when Steam does not answer."""
        ask = urllib.parse.urlencode({'itemcount': len(pages), **{f'publishedfileids[{i}]': p for i, p in enumerate(pages)}}).encode()
        try: told = json.load(urllib.request.urlopen('https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/', ask, 30))['response']['publishedfiledetails']
        except (OSError, ValueError, KeyError): return None
        return {d['publishedfileid'] for d in told if d.get('result') != 1}
    def changed(t, commit):
        """The files of the mod that differ between a commit and HEAD, without About.xml; None when there is no such commit."""
        if not re.fullmatch(r'[0-9a-f]{7,40}', commit) or not t.git('rev-parse', '-q', '--verify', f'{commit}^{{commit}}', check=False): return None
        return t.git('diff', '--name-only', commit, 'HEAD', '--', *t.mod.folder, f':(exclude){t.mod.about}').splitlines()

def main_checkout():
    """The Living World checkout that holds .work: a worktree shares its .git."""
    common = subprocess.run(['git', '-C', str(HERE), 'rev-parse', '--path-format=absolute', '--git-common-dir'], capture_output=True, text=True).stdout.strip()
    return pathlib.Path(common).parent if common else HERE

def profiles(suite):
    """The mods the test line plays with: of the second computer, and of the save-data folders that tools/regression.sh names. None without .work."""
    work = main_checkout()/'.work'; line = work/'scripts-next/workers/pc2-compat.sh'
    if not line.is_file(): return None
    found = set(re.findall(r'\[\w+\]=([\w.]+)', (re.search(r'(?s)\bID=\((.*?)\)', line.read_text(encoding='utf-8')) or ['', ''])[1]))
    for folder in set(re.findall(r'savedata-[a-z0-9]+', suite)):
        if (config := work/folder/'Config/ModsConfig.xml').is_file(): found |= set(re.findall(r'<li>([^<]+)</li>', (re.search(r'(?s)<activeMods>(.*?)</activeMods>', config.read_text(encoding='utf-8-sig')) or ['', ''])[1]))
    return {i.lower() for i in found} - {'ludeon.rimworld', 'brrainz.harmony', 'urekd.livingworld'}

def wrong_phrases(t, key, *paths):
    for path in paths:
        flat = re.sub(r'\s+', ' ', t.read(path))
        for i, (pattern, why, instead) in enumerate(WRONG):
            if m := re.search(pattern, flat): yield missing(f'{key}.phrase{i + 1}', path, f'says "{m[0]}", but {why}', f'write "{instead}".')

def thanks(t, key, *paths):
    news = ''.join(body for _, _, body in t.sections())
    for name, idea, pattern in CREDITS:
        if re.search(pattern, news):
            for path in paths:
                if name not in t.read(path): yield missing(key, path, f'{name} had the idea ({idea}) and is not thanked', f'add "Idea by {name}." where it speaks of it.')

def players(t):
    """The names in bold in the README part about the players. One without a name is not bold."""
    part = re.search(rf'(?s){PLAYERS}[^\n]*\n\n(.*?)(?=\n\n|\n#|\Z)', t.read('README.md'))
    return re.findall(r'\*\*(.+?)\*\*', part[1]) if part else None

def changelog(t):
    path, sections = 'CHANGELOG.md', t.sections(); mine = [s for s in sections if s[0] == t.version]
    if not mine or not mine[0][2].strip():
        yield missing('1.section', path, f'has no section [{t.version}] with content', f'write "## [{t.version}]" at the top and what is new under it. tools/release.sh makes the Steam and GitHub notes from it.'); return
    _, head, body = mine[0]; date = re.search(r'\d{4}-\d\d-\d\d', head)
    if not date:
        repair = f'write "## [{t.version}] - {t.today}" on the day of the release.'
        yield later('1.date', path, 'at the release: ' + repair) if t.rc else missing('1.date', path, f'the section [{t.version}] has no date', repair)
    elif not 0 <= (t.today - datetime.date.fromisoformat(date[0])).days <= 1:
        yield look('1.date', path, f'the date of [{t.version}] is {date[0]}, today is {t.today}', f'write the day of the release: "## [{t.version}] - {t.today}".', extra=date[0])
    for name, h, b in sections:
        for line in [h] + (b.splitlines() if name == t.version else []):
            if re.search(r'(?i)\bunreleased\b|\bplanned\b(?! merchant travel)|\bTBD\b|\bTODO\b', line): yield missing('1.words', path, f'still says "{cut(line.strip())}"', 'say what is in this version; what comes later belongs in docs/ROADMAP.md.')
    bullets = [words(b) for _, _, body in sections for b in re.split(r'\n(?=- |#|\n)', body)]
    lost, quiet = [], 0
    for subject in dict.fromkeys(t.merges):
        branch = re.match(r"Merge (?:branch )?'?([\w.]+/[\w./-]+)'?", subject)
        what = branch[1].split('/', 1)[1] if branch else subject
        if branch and re.match(LINES, branch[1]) and not re.search(r'/v\d+-\w', branch[1]) or re.match(r'Merge (main|cand)\b', subject): continue
        ask = words(re.sub(r'\bv\d+\b', '', what))
        if ask and max((len(ask & b) for b in bullets), default=0) < max(1, len(ask) * 0.5):
            if re.search(SILENT, subject.replace('-', ' ')): quiet += 1
            else: lost.append(subject)
    if quiet: yield later('1.quiet', path, f'{quiet} more merges have no line and sound like tests, tools, texts or repairs (SILENT in tools/release-checklist.py)')
    if lost: yield look('1.merges', path, f'{len(lost)} merges since {t.since or "the start"} have no line that fits:' + ''.join(f'\n        {cut(s)}' for s in lost), 'write a line for each that a player can notice. A repair of something never released needs none.', extra='\n'.join(lost))
    yield from thanks(t, '1.credit', path)

def about(t):
    path = t.mod.about; text = t.read(path); version = re.search(r'<modVersion>\s*([^<\s]*)\s*</modVersion>', text); version = version[1] if version else ''
    base, _, suffix = version.partition('-')
    if not re.fullmatch(r'\d+\.\d+\.\d+', base) or number(base) > number(t.version) or suffix and base != t.version or t.rc and base != t.version:
        yield missing('2.version', path, f'<modVersion> is "{version}"', f'set it to {t.version}{"-rc and its number" if t.rc else ""}.')
    elif suffix:
        repair = f'set <modVersion> to {t.version} and release with --retag: tools/release.sh takes no "{suffix}".'
        yield later('2.version', path, 'at the release: ' + repair) if t.rc else missing('2.version', path, f'<modVersion> is still "{version}"', repair)
    games = re.findall(r'<li>\s*([\d.]+)\s*</li>', (re.search(r'<supportedVersions>.*?</supportedVersions>', text, re.S) or [''])[0])
    if games != [GAME]: yield missing('2.game', path, f'<supportedVersions> says {", ".join(games) or "nothing"}', f'write <li>{GAME}</li>. When the mod moves to another game version, change GAME in tools/release-checklist.py too.')
    said = (re.search(r'<description>(.*?)</description>', text, re.S) or ['', ''])[1]
    for i, (pattern, what, write) in enumerate(NEED):
        if not re.search(pattern, said): yield missing(f'2.need{i + 1}', path, f'the description lacks {what}', f'write "{write}".')
    yield from wrong_phrases(t, '2', path)
    yield look('2.description', path, f'is every sentence of the <description> true for {t.version}, and is the best of it there?', 'read it next to the changelog; correct it, or confirm it.', extra=t.version)

def roadmap(t):
    path = 'docs/ROADMAP.md'; parts = [(p.partition('\n')[0], p) for p in re.split(r'(?m)^(?=## )', t.read(path))[1:]]
    if not t.names(t.read(path)): yield missing('3.version', path, f'does not name {t.short}', f'add "**{t.short} · Title.**" and one sentence.')
    for head, _ in parts:
        if re.search(r'(?i)candidate|in the works|in progress', head) and t.names(head):
            repair = f'call the heading "In {t.short}" or move its lines under "Shipped".'
            yield later('3.heading', path, 'at the release: ' + repair) if t.rc else missing('3.heading', path, f'still says "{head}"', repair)
    coming = ''.join(p for h, p in parts if re.search(r'(?i)planned|ideas|next|coming', h) and not re.search(r'(?i)not planned', h))
    for title in re.findall(r'\*\*(.+?)\*\*', coming):
        plain = re.sub(r'\[(.*?)\]\(.*?\)', r'\1', title); name = re.sub(r'^[\d.]+ · ', '', plain); v = re.match(r'(\d+\.\d+(?:\.\d+)?)(?= · )', plain); ask = words(name)
        if v and number(v[1]) <= number(t.version): yield missing('3.coming', path, f'"{plain}" is listed as coming', f'{t.version} is that version or a later one: move the line to what is in.')
        lines = []   # one point per title: a confirmation is kept by its key
        for _, _, body in t.sections():
            for line in re.split(r'\n(?=- |#|\n)', body):
                line = re.sub(r'\s+', ' ', line).strip(); hit = len(ask & words(line))
                if not ask or hit < len(ask): continue
                if line.startswith('#'): yield missing('3.coming', path, f'"{name}" is listed as coming, the changelog has it as "{line.lstrip("# ")}"', 'move the line to what is in, or say what is still to come.')
                elif len(ask) > 1: lines.append(line)
        if lines: yield look(f'3.coming.{re.sub(r"[^a-z]+", "-", name.lower()).strip("-")}', path, f'"{name}" is listed as coming, the changelog says ' + ', '.join(f'"{cut(l)}"' for l in lines), 'move the line to what is in, or confirm that it is another thing.', [path], '\n'.join(lines))
    ahead = [number(v) for v in re.findall(r'(?<![\d.])(\d+\.\d+(?:\.\d+)?) ·', coming) if number(v) > number(t.version)]; major, minor = number(t.version)[:2]
    if not ahead: yield missing('3.next', path, 'names no version after this one', 'add "**x.y · Title.**" for the next versions under "Planned".')
    elif (major, minor + 1) not in [v[:2] for v in ahead]: yield look('3.next', path, f'the next version it names is {".".join(map(str, min(ahead)))}, nothing about {major}.{minor + 1}', f'add "**{major}.{minor + 1} · Title.**" under "Planned", or confirm that nothing is decided.')

def steam(t):
    def fits(key, path, text, what):
        size = len(text.encode())
        if size >= STEAM_LIMIT: yield missing(key + '.length', path, f'{what} has {size} bytes, Steam takes {STEAM_LIMIT - 1}', 'shorten it; the changelog has the details.')
        if m := re.search(PLACEHOLDER, text): yield missing(key + '.placeholder', path, f'{what} holds "{m[0]}"', 'write the words a player reads.')
    page = t.read(t.mod.steam)
    if not page: yield missing('4.page', t.mod.steam, 'does not exist', 'write the text of the Steam page there; tools/publish-workshop.sh sends it.')
    else:
        yield from fits('4.page', t.mod.steam, page, 'the page')
        for i, (pattern, what, write) in enumerate(NEED):
            if not re.search(pattern, page): yield missing(f'4.need{i + 1}', t.mod.steam, f'lacks {what}', f'write "{write}".')
        yield from wrong_phrases(t, '4', t.mod.steam)
        yield look('4.description', t.mod.steam, f'is every sentence of the Steam page true for {t.version}, and do the page and its pictures show the mod as a whole, not this release?', 'read it as a stranger, then next to the changelog; replace a line rather than add one, or confirm it.', extra=t.version)
    path = next((p for p in (f'docs/workshop-{t.version}-news.md', f'docs/workshop-{t.short}-news.md') if t.has(p)), None) if t.mod is MODS['LivingWorld'] else None
    for name, _, body in t.sections():
        if name == t.version and not path: yield from fits('4.note', 'CHANGELOG.md', body, f'the section [{t.version}], which tools/release.sh sends as the change note when there is no news file,')
    if t.mod is not MODS['LivingWorld']: return
    if not path: yield missing('4.news', f'docs/workshop-{t.short}-news.md', 'does not exist', 'write the Steam news there: a heading, and the text in a ```bbcode block.')
    else:
        blocks = re.findall(r'(?s)```bbcode\n(.*?)```', t.read(path))
        if not blocks: yield missing('4.news', path, 'has no ```bbcode block', 'put the text for Steam into one.')
        elif not t.names(blocks[0]): yield missing('4.news', path, f'the text for Steam does not name {t.short}', f'name it in the first heading: [h2]Living World {t.short}: ...[/h2].')
        for block in blocks: yield from fits('4.news', path, block, 'the text for Steam')
        yield from thanks(t, '4.credit', path)
    path = 'Mods/LivingWorld/News/UpdateNews.xml'
    if f'<assemblyVersion>{t.version}</assemblyVersion>' not in t.read(path): yield missing('4.ingame', path, f'has no entry for {t.version} (the news players with HugsLib see in the game)', f'copy the first entry, name it LivingWorld_News_{t.version.replace(".", "_")} and write its content.')

ONES = 'zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen twenty'.split()
def amounts(text):
    """The days and percents a text names: {'days': {15}, '%': {20}}."""
    one = r'(\d+(?:\.\d+)?|' + '|'.join(ONES[::-1]) + '|thirty|sixty)'; found = {'days': set(), '%': set()}
    for a, b, unit in re.findall(rf'(?i)(?<![\w.]){one}(?:\s?(?:[–-]|to|or)\s?{one})?[\s-]*(%|percent\b|days?\b)', text):
        for n in filter(None, (a.lower(), b.lower())): found['days' if unit.lower().startswith('day') else '%'].add(float({'thirty': 30, 'sixty': 60}.get(n) or (ONES.index(n) if n in ONES else n)))
    return found

def settings(text): return {k: re.sub(r'\s+', ' ', v).strip() for k, v in re.findall(r'(?s)<(LW_Settings_\w+)>(.*?)</\1>', text)}
def label(text): return re.sub(r'\s*(\([^)]*\)|:.*)$', '', re.sub(r':? \{\d\}.*$' if text.count('{') == 1 and re.search(r': \{', text) else r'$^', '', text)).replace('{0}', '…').strip()

def kept_back(t):
    """What tools/export-public.sh leaves out of the public repository."""
    return lint.kept_back(t.leaks) if t.mod is MODS['LivingWorld'] else []
def is_public(t, path): return lint.is_public(path, kept_back(t))

def links(t):
    for path in filter(lambda p: is_public(t, p), t.glob(*t.mod.docs)):
        text = re.sub(r'(?ms)^```(?!bbcode).*?^```', '', t.read(path))
        for link in dict.fromkeys(re.findall(r'\]\(([^)\s]+)\)|\[url=([^\]]+)\]', text)):
            link = link[0] or link[1]; own = re.match(r'https://github\.com/UrekD/(\w+)/(?:blob|tree)/main/(.+)', link)
            if own and own[1] == t.mod.title.replace(' ', ''): target = own[2]
            elif re.match(r'[a-z]+:', link): continue
            else: target = posixpath.join(posixpath.dirname(path), link) if not link.startswith('#') else path + link
            target, _, anchor = target.partition('#'); target = posixpath.normpath(target)
            if not t.has(target): yield missing('5.link', path, f'the link {link} leads nowhere', 'correct it, or add the file.')
            elif not is_public(t, target): yield missing('5.unpublished', path, f'the link {link} leads to a file that is not published', 'take the link out: tools/export-public.sh leaves that file out.')
            elif anchor and target.endswith('.md') and anchor not in lint.anchors(t.read(target)): yield missing('5.link', path, f'the link {link} names a heading that is not there', 'take the heading as GitHub writes it: small letters, "-" for a space, no other signs.')

def style(t):
    """What tools/lint-docs.py sees of docs/STYLE.md in the public pages."""
    found = list(lint.texts({p: t.read(p) for p in t.glob(*t.mod.docs) if p.endswith('.md') and p != 'CHANGELOG.md' and is_public(t, p)}))
    for f in found:
        if f.kind == 'label': yield missing('5.label', f.page, f'line {f.line} says {f.text}', 'write the name the game shows.')
        if f.kind == 'doubled': yield missing('5.doubled', f.page, f'line {f.line} is {f.text}', 'keep it in one place and link there.')
    soft = collections.Counter(f.page for f in found if f.kind in ('long', 'habit'))
    if soft: yield look('5.style', min(soft), f'{soft.total()} long sentences or worn words in ' + ', '.join(f'{p} ({n})' for p, n in sorted(soft.items())), 'python3 tools/lint-docs.py shows them; rewrite them after docs/STYLE.md, or confirm that they are right.', sorted(soft))

def compat(t):
    """The table of other mods: every mod we test with or write code for has a row, the pages say what the rows say, and no row is out of date in silence."""
    living, rows, bad = t.mod is MODS['LivingWorld'], mods.rows(t.read(mods.DATA)), False
    for said in mods.faults(rows): bad = True; yield missing('5.mods', mods.DATA, said, 'correct the row; tools/compat-table.py explains the columns.')
    if bad: return
    for path, front in ((mods.PAGE, False), (mods.FRONT, True)):
        text = t.read(path)
        if (living or not front) and not mods.MARKS.search(text) or mods.fill(text, rows, front) != text: yield missing('5.mods.page', path, f'does not show the table as {mods.DATA} has it', 'keep the lines <!-- mods --> and <!-- /mods --> in the page and run tools/compat-table.py.')
    old = sorted((number(v[1:]) for v in t.tags if re.fullmatch(r'v\d+\.\d+\.\d+', v) and number(v[1:]) < number(t.version)), reverse=True)[:2]
    for r in rows:
        if not r['last']: continue
        if mods.number(r['last']) > number(t.version) and not r['why']: yield missing('5.mods.last', mods.DATA, f'{r["mod"]}: last tried with {r["last"]}, which is later than {t.version}', 'write the version it was played with, or under "why" that it was a test build.')
        elif r['how'] == 'played' and not r['why'] and old and mods.number(r['last']) < old[-1]: yield missing('5.mods.last', mods.DATA, f'{r["mod"]}: last played with {r["last"]}, two releases ago or more', 'play it again and write the version under "last", or say under "why" why it was not.')
    pages = {r['steam']: mods.DATA for r in rows if r['steam']}
    for path in filter(lambda p: is_public(t, p), t.glob(*t.mod.docs)): pages.update({p: path for p in re.findall(STEAM_PAGE, t.read(path)) if p not in pages})
    if (dead := t.dead(sorted(pages))) is None: yield look('5.mods.steam', mods.DATA, 'Steam does not answer, so nobody knows whether the pages we link are still there', 'run it again with a network, or open the links.')
    for page in sorted(dead or ()): yield missing('5.mods.steam', pages[page], f'the Steam page {page} is gone or hidden', 'link the page that took its place, or say that it is gone and take the link out.')
    if not living: return
    known = {i for r in rows for i in r['ids'].split()}; code = {c for r in rows for c in r['code'].split()}; row = f'add a row to {mods.DATA}, or the id to the row it has, and run tools/compat-table.py.'
    if t.profiles is None: yield look('5.mods.profiles', mods.DATA, 'the profiles of the test line are not on this machine', 'run it on the machine that has them, or confirm that every mod we test with has a row.')
    for i in sorted((t.profiles or set()) - known): yield missing('5.mods.profiles', mods.DATA, f'has no row for {i}, which we test with', row)
    asked = {i.lower(): f for f in t.glob(SRC + '*.cs') if '/Testing/' not in f for one, two, more in re.findall(ASKS, t.read(f)) for i in [one or two] * bool(one or two) + re.findall(r'"([^"]+)"', more)}
    for i in sorted(asked.keys() - known - {'urekd.livingworld'}): yield missing('5.mods.code', mods.DATA, f'has no row for {i}, which {asked[i].rsplit("/", 1)[1]} asks for', row)
    for name in sorted({f.rsplit('/', 1)[1][:-3] for f in t.glob(SRC + 'Compat/*.cs')} - code - HELPERS): yield missing('5.mods.code', mods.DATA, f'no row names the class {name}', 'write it under "code" in the row of its mod, or into HELPERS in tools/release-checklist.py when it speaks of none.')

def docs(t):
    yield from links(t); yield from style(t); yield from compat(t)
    yield from wrong_phrases(t, '5', *[p for p in t.glob('README.md', 'docs/FAQ.md', 'docs/guide/*.md') if t.has(p)])
    if m := re.search(r"What's new in (\d+\.\d+(?:\.\d+)?)", t.read('README.md')):
        if not t.names(m[1]): yield missing('5.whatsnew', 'README.md', f'has "{m[0]}"', f'make it "What\'s new in {t.short}" and tell what is new since {t.since or "the last release"}.')
    if t.mod is not MODS['LivingWorld']: return
    yield from thanks(t, '5.credit', 'README.md')
    if (named := players(t)) is None: yield missing('5.players', 'README.md', f'has no part "{PLAYERS}"', 'put it back under "Sources and credits", with one line per player.')
    for name in named or []:
        if name not in t.read('CHANGELOG.md'): yield missing('5.players', 'CHANGELOG.md', f'does not thank {name}, whom README names under "{PLAYERS}"', f'add "Thanks to {name}." to the version that README gives, or correct the name.')
    path = 'docs/guide/settings.md'; guide = t.read(path); now = settings(''.join(t.read(f) for f in t.glob(t.mod.keyed + '*.xml'))); before = settings(t.old(t.mod.keyed))
    blocks = [(p, b) for p in t.glob('README.md', 'docs/FAQ.md', 'docs/guide/*.md') for b in re.split(r'\n(?=- |#|\n)', t.read(p))]
    for key, text in now.items():
        if re.search(r'(Desc|Confirm)$', key) or not re.match(r'[A-Z]', text) or text.endswith('.') or len(text.split()) > 12: continue   # not the name of a row
        name = label(text)
        if key not in before and not re.search(r'\*' + re.escape(name) + r'\b[^*]*\*', guide, re.I):
            yield missing('5.setting', path, f'does not explain the setting "{name}" ({key}), new since {t.since}', f'add "- **{name}** — what it does, its default, what it needs".')
        told = amounts(now.get(key + 'Desc', ''))
        for file, block in blocks:
            if not re.match(r'- \*+' + re.escape(name) + r'\b', block, re.I): continue
            here = amounts(block)
            for unit in told:
                if here[unit] and told[unit] - here[unit]:
                    say = lambda s: ', '.join(f'{n:g}' for n in sorted(s))
                    yield look(f'5.numbers.{key[12:]}', file, f'"{name}": the tip in the game says {say(told[unit])} {unit}, the guide {say(here[unit])}', 'make the two agree, or confirm that they speak of different things.', [file], now[key + 'Desc'])

def made(t):
    path = 'docs/HOW-IT-WAS-MADE.md'
    if not t.names(t.read(path)): yield missing('6.version', path, f'does not name {t.short}', f'say what was tested for {t.short} and what was not.')
    yield from wrong_phrases(t, '6', path)

def screenshots(t):
    living = t.mod is MODS['LivingWorld']
    shown = {shot: 'README.md' for shot in re.findall(re.escape(t.mod.pictures) + r'[\w./-]+\.(?:png|jpg)', t.read('README.md'))}
    for page in t.glob(*t.mod.docs):
        if page.endswith('.md') and is_public(t, page):
            for path in re.findall(r'!\[[^\]]*\]\(([\w./-]+\.(?:png|jpg))\)', t.read(page)):
                if (shot := posixpath.normpath(posixpath.join(posixpath.dirname(page), path))).startswith(t.mod.pictures): shown.setdefault(shot, page)
    for shot, page in shown.items():
        name = shot.rsplit('/', 1)[1]
        if not t.has(shot): yield missing('7.exists', page, f'shows {shot}, which does not exist', 'take the picture (tools/uitour.sh) or take the line out.'); continue
        want = next((files for pattern, files in PICTURES if re.match(pattern, name) or re.search(pattern, name) and not pattern.startswith('world')), 'UI/*.cs').split() if living else ['*.cs']
        drawn = [f for f in t.glob(*[(SRC if living else 'Source/') + w for w in want]) if '/Testing/' not in f]
        if not drawn: yield missing('7.map', 'tools/release-checklist.py', f'PICTURES says {name} shows {" ".join(want)}, which is gone', 'name the file that draws it now.'); continue
        newest = max(drawn, key=lambda f: t.last.get(f, 0))
        if t.last.get(newest, 0) > t.last.get(shot, 0): yield look(f'7.{name}', shot, f'is older than {newest.rsplit("/", 1)[1]}', 'compare it with the last tour; take it again, or confirm that it still looks like that.', [shot, *drawn])

def gates(t):
    for gate, what in t.mod.gates.items():
        if gate != 'upgrade': yield gate, what; continue
        line = (t.since or '').rpartition('.')[0]
        for tag in t.tags:
            if line and tag.rpartition('.')[0] == line and tag != f'v{t.version}': yield f'upgrade-{tag[1:]}', what.format(tag[1:])

def proof(t):
    path, known = f'{t.mod.state}{t.version}-proof.json', t.state('proof')
    if '' in known: yield missing('8.file', path, known[''], 'repair it by hand.'); return
    for gate, what in gates(t):
        p = known.get(gate); again = f'run it, then: tools/release-checklist.py {t.version} --prove <gate> --commit <its commit> --who <you> --note "<last line of the run>"'
        if not isinstance(p, dict) or not all(p.get(k) for k in ('commit', 'who', 'when', 'note')): yield missing(f'8.{gate}', path, f'no proof of {gate} ({what})', again); continue
        changed = t.changed(p['commit'])
        if changed is None: yield missing(f'8.{gate}', path, f'{gate} ran on {p["commit"]}, which is no commit here', again)
        elif changed: yield missing(f'8.{gate}', path, f'{gate} ran on {p["commit"][:8]}, and {len(changed)} files of the mod changed after it ({changed[0]})', again)

def git(t):
    if t.dirty: yield missing('9.clean', t.dirty[0], f'{len(t.dirty)} changed files are not committed', 'commit them or put them back.')
    if not t.pushed: yield missing('9.pushed', 'HEAD', 'is on no branch of the remote', 'git push.')
    for sha, author, text in t.messages:
        if m := re.search(ATTRIBUTION, text): yield missing('9.attribution', sha, f'the message says "{cut(m[0])}"', 'rewrite the message before it is pushed or published (ask before you rewrite a pushed branch).')
    people = collections.Counter(a for _, a, _ in t.messages); others = [f'{a} ({n})' for a, n in people.most_common()[1:]]
    if others: yield look('9.authors', 'git log', 'commits by ' + ', '.join(others), 'is that a person who helped? Thank them in README. A tool is no author: set user.name in its checkout.', ['README.md'], ', '.join(sorted(a for a in people)))
    words = re.search(r"grep -rnI -i -E '([^']+)'", t.leaks)
    if not words: yield missing('9.words', 'tools/export-public.sh', 'the list of private words cannot be read', 'keep it as grep -rnI -i -E \'...\' in one line, or correct git() here.')
    private = {}
    for path, line in t.added:
        hit = re.search(PRIVATE, line) or words and is_public(t, path) and re.search(words[1], line, re.I)
        if hit and path in t.files and not (hit[0] in t.files and is_public(t, hit[0])): private.setdefault(path, []).append(cut(hit[0]))
        if path in t.files and t.saves and any(s in line for s in t.saves): yield missing('9.saves', path, 'names the save of a player', 'take the name out.')
    for path, hits in private.items(): yield missing('9.private', path, f'holds a private address, path or tool: {", ".join(list(dict.fromkeys(hits))[:3])}', 'take it out, or leave the file out in tools/export-public.sh.')
    for path in t.added_files:
        if path in t.files and re.search(r'(^|/)\.work/|golden-saves/|\.rws$', path): yield missing('9.saves', path, 'is a save or a private work file', 'git rm --cached it; saves of players never leave the machine they came to.')
    if t.saves is None: yield look('9.saves', '.work/golden-saves/user', 'is not on this machine, so nobody compared the names of the saves', 'run it on the machine that has them, or confirm that no save of a player is in the diff.', ['CHANGELOG.md'], t.version)

CHECKS = {1: changelog, 2: about, 3: roadmap, 4: steam, 5: docs, 6: made, 7: screenshots, 8: proof, 9: git}

def judge(t):
    """Every item of every point, and the open ones: a LOOK that was confirmed counts as OK until what was looked at changes."""
    known, found = t.state('confirmed'), []
    for point in t.mod.points:
        for item in dict.fromkeys(CHECKS[point](t)):
            ok = known.get(item.key) if item.status == 'LOOK' else None
            if isinstance(ok, dict) and ok.get('seen') == t.seen(item): item = item._replace(status='OK', text=f'confirmed by {ok.get("who")} on {ok.get("when")}')
            found.append((point, item))
    return found

def report(t, found):
    print(f'release checklist: {t.mod.title} {t.version}, since {t.since or "the start"}{", as a release candidate" if t.rc else ""}')
    for point in t.mod.points:
        mine = [i for p, i in found if p == point]; bad = [i for i in mine if i.status != 'OK']; count = collections.Counter(i.status for i in bad); sure = sum(i.text.startswith('confirmed by') for i in mine if i.status == 'OK')
        print(f'{point} {POINTS[point]}: ' + (', '.join(f'{n} {s}' for s, n in sorted(count.items(), reverse=True)) or 'OK') + (f' ({sure} confirmed)' if sure else ''))
        for i in mine:
            if i.status == 'OK' and not i.text.startswith('confirmed by'): print(f'    {i.file}: {i.text}')
        bad.sort(key=lambda i: i.status != 'MISSING')
        for n, i in enumerate(bad):
            print(f'    {i.status} {f"[{i.key}] " if i.status == "LOOK" else ""}{i.file}: {i.text}')
            if n + 1 == len(bad) or bad[n + 1].repair != i.repair: print(f'      {"repair" if i.status == "MISSING" else "look"}: {i.repair}')
    total = collections.Counter(i.status for _, i in found)
    print(f'release-checklist: {total["MISSING"]} missing, {total["LOOK"]} to look at')
    if total['LOOK']: print(f'  looked and right? tools/release-checklist.py {t.version} --confirm <key in the brackets> --who <you>, then commit {t.mod.state}')
    return total['MISSING'] + total['LOOK'] > 0

def write(t, kind, entries):
    path = t.root/f'{t.mod.state}{t.version}-{kind}.json'; path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps({**t.state(kind), **entries}, indent=1, ensure_ascii=False, sort_keys=True) + '\n', encoding='utf-8')
    print(f'{kind}: {", ".join(entries)}. Commit {path.relative_to(t.root)}.')

class Sample(Tree):
    """A small checkout in which everything is right; BAD breaks one thing at a time."""
    def __init__(t, mod='LivingWorld', rc=False):
        super().__init__(mod, '0.2.0', 'v0.1.1', rc); t.today = datetime.date(2026, 3, 2); m = t.mod
        t.texts = {
          'CHANGELOG.md': '# Changelog\n\n## [0.2.0] - 2026-03-02\n\n### Bandit tolls\n- A camp of bandits asks your caravan for a toll. An idea about insects by Chris_::;[NOR].\n\n## [0.1.1] - 2026-01-01\n- unreleased things\n- Thanks to Ann [X].\n',
          m.about: '<modVersion>0.2.0</modVersion><supportedVersions>\n<li>1.7</li></supportedVersions><description>AI-created mod: use a copy of your save. Raids can travel.</description>',
          'docs/ROADMAP.md': '# Roadmap\n## In 0.2\n- **0.2 · Bandit tolls.** Pay.\n## Planned\n- **0.3 · Town threats.** Later.\n## Ideas being looked at\n- **Treaties.** Terms.\n## Not planned\n- **Bandit tolls** for all\n',
          m.steam: '[b]AI-created mod.[/b] Use a copy of your save. [url=https://github.com/UrekD/' + m.title.replace(' ', '') + '/blob/main/docs/ROADMAP.md]Roadmap[/url]',
          'docs/workshop-0.2-news.md': '# 0.2\n```bbcode\n[h2]Living World 0.2: tolls[/h2] Idea by Chris_::;[NOR].\n```\n| LW_Key | {0} |\n',
          'Mods/LivingWorld/News/UpdateNews.xml': '<assemblyVersion>0.2.0</assemblyVersion>',
          'README.md': f"# Mod\n## What's new in 0.2\nIdea by Chris_::;[NOR]. [Guide](docs/guide/settings.md#bandits--tolls) ![News]({m.pictures}chronicle-news.png)\n\n{PLAYERS}:\n\n- **Ann [X]** (Steam) asked (0.1.1).\n- A player asked (0.1.0).\n\n**No player**\n",
          'docs/FAQ.md': '# FAQ\n[above](#faq)\n', 'docs/HOW-IT-WAS-MADE.md': '# Made\nTested for 0.2.\n',
          'docs/guide/settings.md': '# Settings\n## Bandits & tolls\n- **Bandit tolls** (default on) — After fifteen days, at most 20% of your silver.\n',
          m.keyed + 'X.xml': '<LW_Settings_Tolls>Bandit tolls ({0}×)</LW_Settings_Tolls><LW_Settings_TollsDesc>From day one? No: after 15 days, at most 20 %.</LW_Settings_TollsDesc><LW_Settings_Kept>Your choice is kept.</LW_Settings_Kept>',
          m.pictures + 'chronicle-news.png': 'picture', SRC + 'UI/MainTabWindow_Chronicle.cs': 'code', 'Source/ContactTracing/Letter.cs': 'code', '.work': '',
          SRC + 'Compat/FriendCompat.cs': 'PackageId = "A.Friend"; new[] { }', mods.DATA: ','.join(mods.COLUMNS) + '\nmod,Friend,12,a.friend,FriendCompat,yes,played,0.1.0,,Nothing to set.,x\n', mods.PAGE: '# Mods\n<!-- mods -->\n<!-- /mods -->\n',
        }
        t.texts['README.md'] += '\n<!-- mods -->\n<!-- /mods -->\n'; t.profiles, t.gone = {'a.friend'}, set()
        for path in (mods.PAGE, mods.FRONT): t.texts[path] = mods.fill(t.texts[path], mods.rows(t.texts[mods.DATA]), path == mods.FRONT)
        t.tags = ['v0.1.0', 'v0.1.1']; t.merges = ['Merge: the toll of a bandit camp', 'Merge draft/tolls into prep/v02', 'Merge fix/v01 into fix/v02', 'Merge 0.2.0-rc1', 'Merge the repaired UI tour']
        t.messages = [['a1', 'P <p>', 'Ask for a toll'], ['a2', 'P <p>', 'Merge the AI storyteller, written by hand']]
        t.dirty, t.pushed, t.saves, t.added_files = [], True, ['Colony Nine'], ['README.md']
        t.last = {m.pictures + 'chronicle-news.png': 9, SRC + 'UI/MainTabWindow_Chronicle.cs': 8, 'Source/ContactTracing/Letter.cs': 8}
        t.added = [('README.md', 'version 10.0.0.0, 1.2.3.4, git@github.com'), ('specs/x.md', 'an innerword')]
        t.leaks = "exclude=(\n  specs CLAUDE.md\n)\nif grep -rnI -i -E '(^|[^a-z])/secret/|innerword' x"
        t.texts[f'{m.state}0.2.0-proof.json'] = json.dumps({g: {'commit': 'good', 'who': 'p', 'when': 'd', 'note': 'PASS'} for g, _ in gates(t)})
    files = property(lambda t: set(t.texts))
    def read(t, path): return t.texts.get(path, '')
    def raw(t, path): return t.read(path).encode()
    def old(t, folder): return '<LW_Settings_Old>Old one</LW_Settings_Old>'
    def dead(t, pages): return None if t.gone is None else t.gone & set(pages)
    def changed(t, commit): return {'good': [], 'stale': ['Defs/X.xml']}.get(commit)
    def confirm(t): t.texts[f'{t.mod.state}0.2.0-confirmed.json'] = json.dumps({i.key: {'who': 'p', 'when': 'd', 'seen': t.seen(i)} for _, i in judge(t) if i.status == 'LOOK'})
    def put(t, path, old, new):
        path = {'about': t.mod.about, 'steam': t.mod.steam, 'proof': f'{t.mod.state}0.2.0-proof.json', 'keyed': t.mod.keyed + 'X.xml', 'shot': t.mod.pictures + 'chronicle-news.png'}.get(path, path)
        if old not in t.texts[path]: raise SystemExit(f'selftest: {path} of the sample does not hold {old!r}')
        t.texts[path] = t.texts[path].replace(old, new, 1)

def text(path, old, new): return lambda t: t.put(path, old, new)
def put(**facts): return lambda t: vars(t).update(facts)
def gone(path): return lambda t: t.texts.pop({'steam': t.mod.steam, 'shot': t.mod.pictures + 'chronicle-news.png'}.get(path, path))
LOG, ROAD, NEWS, GUIDE, TIP = 'CHANGELOG.md', 'docs/ROADMAP.md', 'docs/workshop-0.2-news.md', 'docs/guide/settings.md', 'Mods/LivingWorld/News/UpdateNews.xml'
# key, status, what is done to the sample. Those that also speak of Contact Tracing are tried there too.
BAD = [
 ('1.section', 'MISSING', text(LOG, '[0.2.0]', '[0.2.1]')), ('1.date', 'MISSING', text(LOG, ' - 2026-03-02', '')), ('1.date', 'LOOK', text(LOG, '2026-03-02', '2026-02-20')), ('1.words', 'MISSING', text(LOG, 'A camp of', 'Planned: a camp of')),
 ('1.merges', 'LOOK', put(merges=['Merge the great whale hunt'])), ('1.merges', 'LOOK', put(merges=['Merge draft/whales into prep/v02'])), ('1.credit', 'MISSING', text(LOG, ' by Chris_::;[NOR]', '')),
 ('2.version', 'MISSING', text('about', '0.2.0', '0.2.0-rc3')), ('2.version', 'MISSING', text('about', '0.2.0', '0.3.0')), ('2.game', 'MISSING', text('about', '1.7', '1.6')), ('2.need1', 'MISSING', text('about', 'AI-created', 'Great')),
 ('2.need2', 'MISSING', text('about', 'use a copy of your save', 'play')), ('2.phrase1', 'MISSING', text('about', 'Raids', 'Every subsystem can be\n switched off. Raids')), ('2.description', 'LOOK', text('about', 'Raids', 'Whales')),
 ('3.version', 'MISSING', text(ROAD, '## In 0.2\n- **0.2 ·', '## In\n- **')), ('3.heading', 'MISSING', text(ROAD, 'In 0.2', 'In the 0.2 release candidate')), ('3.coming', 'MISSING', text(ROAD, 'Treaties', 'Bandit tolls')),
 ('3.coming', 'MISSING', text(ROAD, '**Treaties', '**0.2 · Treaties')), ('3.coming.caravan-camp', 'LOOK', text(ROAD, 'Treaties', 'Caravan camp')), ('3.next', 'MISSING', text(ROAD, '**0.3 ·', '**')), ('3.next', 'LOOK', text(ROAD, '**0.3 ·', '**1.0 ·')),
 ('4.page', 'MISSING', gone('steam')), ('4.page.length', 'MISSING', text('steam', 'Use', 'é' * 4000 + 'Use')), ('4.page.placeholder', 'MISSING', text('steam', 'Use', 'TODO Use')), ('4.need1', 'MISSING', text('steam', 'AI-created', 'Great')),
 ('4.phrase2', 'MISSING', text('steam', 'Use', 'Raids, caravans and visitors travel far. Use')), ('4.description', 'LOOK', text('steam', 'Use', 'Whales. Use')), ('4.note.length', 'MISSING', lambda t: (text(LOG, 'A camp', 'x' * 8000)(t), t.texts.pop(NEWS, None))),
 ('4.news', 'MISSING', gone(NEWS)), ('4.news', 'MISSING', text(NEWS, 'World 0.2:', 'World 0.1:')), ('4.news', 'MISSING', text(NEWS, '```bbcode', '```')), ('4.news.placeholder', 'MISSING', text(NEWS, 'tolls', 'LW_Tolls')), ('4.news.length', 'MISSING', text(NEWS, 'tolls', 'x' * 8000)),
 ('4.credit', 'MISSING', text(NEWS, 'Chris_::;[NOR]', 'somebody')), ('4.ingame', 'MISSING', text(TIP, '0.2.0', '0.1.1')),
 ('5.link', 'MISSING', text('README.md', '#bandits--tolls', '#bandits-tolls')), ('5.link', 'MISSING', text('README.md', 'settings.md', 'none.md')), ('5.link', 'MISSING', text('steam', 'ROADMAP.md', 'ROAD.md')), ('5.unpublished', 'MISSING', lambda t: (t.texts.update({'specs/x.md': 'x'}), t.put('docs/FAQ.md', '#faq', '../specs/x.md'))),
 ('5.whatsnew', 'MISSING', text('README.md', 'in 0.2', 'in 0.1')), ('5.credit', 'MISSING', text('README.md', 'Chris_::;[NOR]', 'somebody')), ('5.players', 'MISSING', text(LOG, 'Ann [X]', 'a player')), ('5.players', 'MISSING', text('README.md', PLAYERS, 'Players')), ('5.phrase1', 'MISSING', text('docs/FAQ.md', '[above]', 'Every part can be switched off. [above]')),
 ('5.setting', 'MISSING', text(GUIDE, '**Bandit tolls**', '**Tolls**')), ('5.numbers.Tolls', 'LOOK', text(GUIDE, 'fifteen', 'ten')), ('5.numbers.Tolls', 'LOOK', text('keyed', '20 %', '25 %')),
 ('5.label', 'MISSING', text('docs/FAQ.md', '[above]', 'Choose **Sell them now**. [above]')), ('5.style', 'LOOK', text('docs/FAQ.md', '[above]', 'It goes off when possible. [above]')), ('5.style', 'LOOK', text('docs/FAQ.md', '[above]', 'You ' + 'go ' * 30 + 'home. [above]')),
 ('5.doubled', 'MISSING', text('docs/FAQ.md', '[above]', 'The town pays for what you bring and it remembers who came to help it.\n\n' * 2 + '[above]')),
 ('5.mods', 'MISSING', gone(mods.DATA)), ('5.mods', 'MISSING', text(mods.DATA, 'yes,played', 'yes,read')), ('5.mods.page', 'MISSING', text(mods.PAGE, 'Nothing to set', 'Nothing')), ('5.mods.page', 'MISSING', text('README.md', 'Nothing to set', 'Nothing')), ('5.mods.page', 'MISSING', text(mods.PAGE, '<!-- mods -->', '')),
 ('5.mods.last', 'MISSING', text(mods.DATA, '0.1.0', '<0.1.0')), ('5.mods.last', 'MISSING', text(mods.DATA, '0.1.0', '0.3.0')), ('5.mods.steam', 'MISSING', put(gone={'12'})), ('5.mods.steam', 'MISSING', lambda t: (text('docs/FAQ.md', '[above]', '[x](https://steamcommunity.com/sharedfiles/filedetails/?id=34) [above]')(t), vars(t).update(gone={'34'}))), ('5.mods.steam', 'LOOK', put(gone=None)),
 ('5.mods.profiles', 'MISSING', put(profiles={'a.friend', 'b.stranger'})), ('5.mods.profiles', 'LOOK', put(profiles=None)), ('5.mods.code', 'MISSING', text(mods.DATA, 'FriendCompat', '')), ('5.mods.code', 'MISSING', text(SRC + 'Compat/FriendCompat.cs', '{ }', '{ }; packageIds = new[] { "b.one", "b.two" }')),
 ('6.version', 'MISSING', text('docs/HOW-IT-WAS-MADE.md', '0.2', '0.20')), ('6.phrase1', 'MISSING', text('docs/HOW-IT-WAS-MADE.md', 'Tested', 'Every subsystem can be switched off. Tested')),
 ('7.exists', 'MISSING', gone('shot')), ('7.exists', 'MISSING', lambda t: t.put('docs/FAQ.md', '[above]', f'![x]({posixpath.relpath(t.mod.pictures, "docs")}/none.png) [above]')), ('7.chronicle-news.png', 'LOOK', lambda t: t.last.update({k: 10 for k in t.last if k.endswith('.cs')})), ('7.map', 'MISSING', lambda t: [t.texts.pop(f) for f in list(t.texts) if f.endswith('.cs')]),
 ('8.tour', 'MISSING', text('proof', '"tour"', '"other"')), ('8.tour', 'MISSING', lambda t: t.texts.update({f'{t.mod.state}0.2.0-proof.json': t.read(f'{t.mod.state}0.2.0-proof.json').replace('good', 'stale')})), ('8.upgrade-0.1.0', 'MISSING', text('proof', '"upgrade-0.1.0"', '"other"')),
 ('8.tour', 'MISSING', lambda t: t.texts.update({f'{t.mod.state}0.2.0-proof.json': t.read(f'{t.mod.state}0.2.0-proof.json').replace('good', 'nowhere')})), ('8.file', 'MISSING', text('proof', '{', '')),
 ('9.clean', 'MISSING', put(dirty=['README.md'])), ('9.pushed', 'MISSING', put(pushed=False)), ('9.attribution', 'MISSING', put(messages=[['a', 'P <p>', 'x\n\nCo-Authored-By: Claude <x>']])), ('9.attribution', 'MISSING', put(messages=[['a', 'P <p>', 'Generated with [Claude Code]']])),
 ('9.authors', 'LOOK', put(messages=[['a', 'P <p>', 'x'], ['b', 'P <p>', 'x'], ['c', 'bot <b>', 'x']])), ('9.private', 'MISSING', put(added=[('README.md', 'see /secret/x')])), ('9.private', 'MISSING', put(added=[('README.md', 'http://192.168' + '.1.7:80')])),
 ('9.private', 'MISSING', put(added=[('README.md', 'write to some.one' + '@firm.net')])), ('9.saves', 'MISSING', put(added=[('README.md', 'as in Colony Nine')])), ('9.saves', 'MISSING', lambda t: (t.texts.update({'x/A.rws': ''}), t.added_files.append('x/A.rws'))),
 ('9.saves', 'LOOK', put(saves=None)), ('9.words', 'MISSING', put(leaks='')),
]
ONLY_LIVING = {'5.unpublished', '2.phrase1', '4.news', '4.news.placeholder', '4.news.length', '4.credit', '4.ingame', '5.credit', '5.players', '5.setting', '5.numbers.Tolls', '5.mods.profiles', '5.mods.code', '8.upgrade-0.1.0'}

def selftest():
    wrong = []; tried = {mod: set() for mod in MODS}
    for mod in MODS:
        good = Sample(mod); first = {i.key for _, i in judge(good) if i.status != 'OK'}
        if first != {'2.description', '4.description'}: wrong.append(f'{mod}: the good example must leave the two descriptions to look at, it leaves {sorted(first)}')
        good.confirm()
        if left := [i for _, i in judge(good) if i.status != 'OK']: wrong.append(f'{mod}: still open after the confirmation: {left[0].key}')
        for key, status, spoil in BAD:
            if int(key[0]) not in good.mod.points or mod != 'LivingWorld' and key in ONLY_LIVING: continue
            t = Sample(mod); t.confirm(); spoil(t); hits = [i for _, i in judge(t) if i.key == key and i.status == status]; tried[mod].add(int(key[0]))
            if not hits: wrong.append(f'{mod} {key}: does not find its bad example ({status}); repair the check of point {key[0]}')
            elif len(hits[0].repair) < 9: wrong.append(f'{mod} {key}: the message must say what to do')
        for point in set(good.mod.points) - tried[mod]: wrong.append(f'{mod}: point {point} has no bad example in BAD')
        if mod == 'LivingWorld':
            long = Sample(mod); text(LOG, 'A camp', 'x' * 8000)(long); long.confirm()
            if any(i.key == '4.note.length' for _, i in judge(long)): wrong.append('LivingWorld 4.note.length: tools/release.sh sends the news file when there is one, so the length of the changelog must not count then')
            twice = Sample(mod); text(ROAD, 'Treaties', 'Caravan camp')(twice); text(LOG, 'A camp', 'A caravan camp has a fire.\n- A caravan camp')(twice); twice.confirm()
            if left := [i.key for _, i in judge(twice) if i.status != 'OK']: wrong.append(f'LivingWorld: a title that fits two lines of the changelog must close with one confirmation, open: {left}')
        rc = Sample(mod, rc=True); rc.put(LOG, ' - 2026-03-02', ''); rc.put('about', '0.2.0', '0.2.0-rc3'); rc.confirm()
        if left := [i.key for _, i in judge(rc) if i.status != 'OK']: wrong.append(f'{mod}: --rc must not count {left}')
    page = HERE/'docs/RELEASE-CHECKLIST.md'
    told = re.findall(r'(?m)^## (\d) (.+)$', page.read_text(encoding='utf-8')) if page.is_file() else []
    if told != [(str(n), title) for n, title in POINTS.items()]: wrong.append('docs/RELEASE-CHECKLIST.md must have one heading "## number title" per point of POINTS, in this order')
    print('\n'.join(wrong) or f'release-checklist selftest: {len(BAD)} bad examples ok'); return bool(wrong)

def main():
    if sys.argv[1:] == ['--selftest']: return selftest()
    ask = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for name, more in {'version': {}, '--since': {}, '--rc': {'action': 'store_true'}, '--mod': {'choices': list(MODS), 'default': 'LivingWorld'}, '--root': {}, '--confirm': {'nargs': '+', 'metavar': 'KEY'}, '--prove': {'metavar': 'GATE'}, '--commit': {}, '--who': {}, '--note': {}}.items(): ask.add_argument(name, **more)
    a = ask.parse_args(); m = re.fullmatch(r'v?(\d+\.\d+\.\d+)(-rc\d*)?', a.version)
    if not m: ask.error('the version is x.y.z')
    root = pathlib.Path(a.root) if a.root else HERE if a.mod == 'LivingWorld' else main_checkout().parent/'contact-tracing'
    if not (root/MODS[a.mod].about).is_file(): ask.error(f'no {a.mod} in {root}: give its checkout with --root')
    t = Repo(root, a.mod, m[1], a.since, a.rc or bool(m[2])); who = a.who or t.git('config', 'user.name', check=False).strip(); now = f'{datetime.datetime.now():%Y-%m-%d %H:%M}'
    if a.confirm:
        looks = {i.key: i for _, i in judge(t) if i.status == 'LOOK'}
        if unknown := [k for k in a.confirm if k not in looks]: ask.error(f'nothing to look at under {", ".join(unknown)}; open are: {", ".join(looks) or "none"}')
        write(t, 'confirmed', {k: {'who': who, 'when': now, 'files': list(looks[k].files), 'seen': t.seen(looks[k]), **({'note': a.note} if a.note else {})} for k in a.confirm}); return 0
    if a.prove:
        if a.prove not in dict(gates(t)): ask.error(f'the gates are {", ".join(g for g, _ in gates(t))}')
        if not a.commit or t.changed(a.commit) is None: ask.error('--commit must name the commit the gate ran on, by its number')
        if not a.note: ask.error('--note: the last line of the run, for example "75 PASS, 0 FAIL"')
        write(t, 'proof', {a.prove: {'commit': a.commit, 'who': who, 'when': now, 'note': a.note}}); return 0
    return report(t, judge(t))
if __name__ == '__main__': sys.exit(main())
