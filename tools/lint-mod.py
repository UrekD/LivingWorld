#!/usr/bin/env python3
"""lint-mod.py [checkout] | --selftest: mistakes that happened once, found in the text of the mod before anything is compiled. No build, no game, a second at most.
Every rule tells how to repair the cause. A line that is right although a rule names it: end it with "// lint-ok <rule>: <why>" (in XML <!-- lint-ok <rule>: <why> -->).
A new rule: add it to RULES with a bad and a good example; --selftest proves that it finds the one and leaves the other."""
import os, pathlib, re, sys, xml.etree.ElementTree, xml.parsers.expat

SRC, KEYED = 'Mods/LivingWorld/Source/LivingWorld', 'Mods/LivingWorld/Languages/English/Keyed'
COMPONENT = SRC + '/Core/LivingWorldComponent.cs'

def holes(line):
    """The expressions inside the interpolated strings of a line."""
    for start in re.finditer(r'\$"', line):
        i, depth, cur = start.end(), 0, ''
        while i < len(line):
            c = line[i]
            if depth == 0:
                if line[i:i+2] == '{{': i += 2; continue
                if c == '\\': i += 2; continue
                if c == '"': break
                if c == '{': depth, cur = 1, ''
            else:
                if c == '"':                                  # a string inside the hole
                    end = i + 1
                    while end < len(line) and line[end] != '"': end += 2 if line[end] == '\\' else 1
                    cur += '""'; i = end + 1; continue
                if c == '{': depth += 1
                elif c == '}':
                    depth -= 1
                    if depth == 0: yield cur; i += 1; continue
                cur += c
            i += 1

def bare_choice(line):
    for hole in holes(line):
        flat = hole
        while True:
            less = re.sub(r'\([^()]*\)|\[[^\[\]]*\]', '', flat)
            if less == flat: break
            flat = less
        if re.search(r'\s\?\s.*\s?:', flat): return True
    return False

def rx(pattern): return lambda line, r=re.compile(pattern): bool(r.search(line))

AMERICAN = r'(?i)(?<![<=/\w])(honor|favor|neighbor|behavior|color|center|traveler|gray|rumor|harbor|labor)(?!\w*=)(s|ed|ing|able|ite|al|ful|hood)?\b'
# rule, where (code, tests or texts), test of one line, what to do, bad example, good example
RULES = [
 ('stuff', 'code', rx(r'ThingMaker\.MakeThing\((?!ThingDefOf\.)[^,()]+\)'),
  'the def is not known here, and a thing made of a material (a spear, a coat) logs an error without one. Write MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null).',
  'Thing t = ThingMaker.MakeThing(def);', 'Thing t = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);'),
 ('filth', 'all', rx(r'ThingMaker\.MakeThing\([^)]*Filth_|GenSpawn\.Spawn\([^)]*Filth_'),
  'filth has a thickness, not a stack count: spawning it logs an error for each cell. Use FilthMaker.TryMakeFilth(cell, map, filthDef, thickness).',
  'GenSpawn.Spawn(ThingDefOf.Filth_Ash, cell, map);', 'FilthMaker.TryMakeFilth(cell, map, ThingDefOf.Filth_Ash, 3);'),
 ('new-person', 'tests', rx(r'PawnGenerator\.GeneratePawn\((?!new\b)\s*[^,()]+(\([^()]*\))?\s*,'),
  'the short form can hand out a living world pawn again, even the leader of a faction, and can add relatives; the clean-up then destroys real people. '
  'Use PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false), in short TestPeople.New(kind, faction).',
  'Pawn p = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);', 'Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);'),
 ('exact-float', 'tests', rx(r'\b(garrison|population|strength|fame)\s*==\s*[\w.]+\s*[-+]\s*[\w.]'),
  'a sum of floats is rarely the same to the last bit, so the test fails by chance. Write Mathf.Abs(value - expected) <= 0.01f and log both values when it fails.',
  'Test(a.garrison == from + 75, "F3");', 'Test(Mathf.Abs(a.garrison - from - 75f) <= 0.01f, "F3");'),
 ('coloured-text', 'tests', rx(r'\.Text\.Resolve\(\)\s*==|==\s*\w+\??\.Text\.Resolve\(\)(?!\.StripTags)'),
  'the game puts colour codes round names, periods and factions, so the words differ although a player reads the same. Compare text.StripTags() on both sides.',
  'Expect(word.Text.Resolve() == last, "the last word");', 'Expect(word.Text.Resolve().StripTags() == last.StripTags(), "the last word");'),
 ('coloured-row', 'tests', rx(r'\brows?\.(?:Any|All|Exists|Count|Find|First\w*|Single\w*)\(.*\.text\.(?:Contains|StartsWith|EndsWith)\((?!.*StripTags)'),
  'a window draws some texts without the colour codes that the same translated text has ("3 days", names), so a row that is there is called missing. Search in row.text.StripTags() for part.StripTags().',
  'rows.Any(r => r.whole && r.text.Contains(part, StringComparison.Ordinal))', 'rows.Any(r => r.whole && r.text.StripTags().Contains(part.StripTags(), StringComparison.Ordinal))'),
 ('bare-choice', 'all', bare_choice,
  'a "? :" inside {} of a $"..." does not compile (CS8361): the colon ends the expression. Put it in brackets: {(a ? b : c)}.',
  'Log.Message($"reads \'{n > 6 ? t : ""}\'");', 'Log.Message($"reads \'{(n > 6 ? t : "")}\' {x:F1} {a?.b ?? "none"}");'),
 ('count-label', 'code', rx(r'\{[^{}]*[cC]ount\} \{[^{}]*\.label\}'),
  'reads "8 simple meal". Use GenLabel.ThingLabel(def, null, count) for a list ("steel x12"), or Commissions.Goods(def, count) in a sentence.',
  'parts.Add($"{find.count} {def.label}");', 'parts.Add(GenLabel.ThingLabel(def, null, find.count));'),
 ('raw-plural', 'code', rx(r'Pluralize\(\s*[\w.]+\.label\b'),
  'the English pluraliser adds an s to every label: "12 steels". Use GenLabel.ThingLabel(def, null, count) for a list ("steel x12"), or Commissions.Goods(def, count) in a sentence.',
  'parts.Add($"{find.count} {Find.ActiveLanguageWorker.Pluralize(def.label, find.count)}");', 'parts.Add(GenLabel.ThingLabel(def, null, find.count));'),
 ('tall-window', 'code', lambda l: any(float(h) > 576 for h in re.findall(r'InitialSize\s*=>\s*new(?:\s+Vector2)?\(\s*[\d.]+f?\s*,\s*([\d.]+)f?\s*\)', l)),
  'vanilla centres a window without shrinking it, so on a low screen its title and last rows are out of reach. Write Mathf.Min(height, UI.screenHeight).',
  'public override Vector2 InitialSize => new(640f, 660f);', 'public override Vector2 InitialSize => new(640f, Mathf.Min(660f, UI.screenHeight));'),
 ('message', 'code', rx(r'(?<![\w.])Messages\.Message\('),
  'the game draws a message on one line and never wraps it, a long one leaves the screen. Call MessageLines.Send(...) with the same arguments: it splits the text at its sentences.',
  'Messages.Message(text, target, MessageTypeDefOf.NeutralEvent);', 'MessageLines.Send(text, target, MessageTypeDefOf.NeutralEvent);'),
 ('long-name', 'code', rx(r'Widgets\.Label\((?!.*Truncate).*(?<!\w)\w+\.Name\);'),
  'a faction or person can have a 40 letter name that runs into what stands beside it. Add .Truncate(width of the rect); put the full name in a tooltip if it matters.',
  'Widgets.Label(new Rect(x, y, 330f, 30f), f.Name);', 'Widgets.Label(new Rect(x, y, 330f, 30f), f.Name.Truncate(330f));'),
 ('colon-capital', 'tests', rx(r'(?:Contains|StartsWith|EndsWith)\("[^"]*: [a-z]'),
  'the game writes a capital after a colon in every text it fills in, so the small letter is never found. Compare with the translated text itself, or say StringComparison.OrdinalIgnoreCase.',
  'if (tip.text.Contains("on the radio: a colonist")) found = true;', 'if (tip.text == "LW_Radio_StripTip".Translate(f.Name.Named("FACTION")).Resolve()) found = true;'),
 ('mute-check', 'tests', rx(r'\bout (?:(?:var|string) )?(?:why|refusal|reason)\b.*,\s*"[^"]*"\);'),
  'the check has the reason in its hand and does not tell it: a rare failure then stays a riddle. End the message with the reason: "... : " + why.',
  'Require(!TryQuote(id, out string why) && why == retry, "second ask did not defer");', 'Require(!TryQuote(id, out string why) && why == retry, "second ask did not defer: " + why);'),
 ('name-in-log', 'code', rx(r'Log\.(Warning|Error)\w*\(.*\{\s*((?=[a-z])\w*[pP]awn\w*(\??\.(Label|Name)\w*)?|[\w.?]+\.LabelShort\w*|thing)\s*\}'),
  'the report file for bug reports quotes our warnings and errors, and it must hold no name of a person. A pawn in a text reads as its name. Write the number: {pawn.thingIDNumber}.',
  'LWLog.Warning($"could not board {pawn.LabelShort}");', 'LWLog.Warning($"could not board pawn {pawn.thingIDNumber}");'),
 ('history-rand', 'history', rx(r'Rand\.PushState\(\s*[^)\s]'),
  'the game empties the random stack between two frames, and the history runs over many: a seeded push in Begin or End breaks "same seed, same history". Do each unit in Slice(() => ...), which pushes and pops inside one frame and carries the seed on.',
  'Rand.PushState(GenText.StableStringHash(Find.World.info.seedString) ^ 0x4C57);', 'Rand.PushState();'),
 ('british', 'texts', rx(AMERICAN),
  'the mod is written in British English (honour, neighbour, colour, traveller, grey). Change the word.',
  '  <LW_X>{PAWN} is honoring the agreement.</LW_X>', '  <LW_X>{PAWN} is honouring the agreement with a neighbour.</LW_X>'),
 ('conflict', 'any', rx(r'^(<{7} |>{7} )'),
  'a merge was committed with its conflict. Open the file, keep the right side, delete the three marker lines.',
  '<<<<<<< HEAD', '  <LW_X>a &lt;b&gt; c</LW_X>'),
 ('map-removal-hook', 'code', rx(r'HarmonyPatch\(typeof\((MapParent|DestroyedSettlement)\), nameof\((MapParent\.|DestroyedSettlement\.)?(CheckRemoveMapNow|ShouldRemoveMapNow)\)'),
  'the game calls this hook from MapParent.TickInterval on every map parent, all the time, so a patch here destroys the body and gear of a fallen colonist '
  'while the others still stand beside it; bodies do not keep a map open (MapPawns.AnyPawnBlockingMapRemoval looks at living pawns). Do not patch it: change the record or the map itself, '
  'or read the state in a test. The existing guards of this hook stay allowed.',
  '[HarmonyPatch(typeof(MapParent), nameof(MapParent.CheckRemoveMapNow))]',
  '[HarmonyPatch(typeof(DestroyedSettlement), nameof(DestroyedSettlement.ShouldRemoveMapNow))] // lint-ok map-removal-hook: the guard that keeps an explored ruin on the world'),
]

# The game saves the goodwill events a faction remembers by their position among all HistoryEventDefs, without a name (Verse.DefMap). This is the order of the last release;
# at a release add the new ones at the end.
EVENTS, RELEASED_EVENTS = 'Mods/LivingWorld/Defs', ['LW_SentAid', 'LW_FoughtOurEnemies', 'LW_IgnoredOurCall', 'LW_StoodWithTributary', 'LW_TaughtOurPeople', 'LW_DefendedOurTown',
  'LW_MadePeace', 'LW_DemandedTribute', 'LW_AcceptedProposal', 'LW_DeclinedProposal', 'LW_TookEnemyTown', 'LW_HiredOurBand', 'LW_ArmedOurEnemy', 'LW_BuiltOurRoad', 'LW_BrokeOurSiege']

def event_order(texts):
    """The first event that does not stand where the last release had it, or None."""
    names = [m for t in texts for m in re.findall(r'<HistoryEventDef\b[^>]*>.*?<defName>(\w+)</defName>', re.sub(r'<!--.*?-->', '', t, flags=re.S), re.S)]
    for i, name in enumerate(RELEASED_EVENTS):
        if names[i:i+1] != [name]: return f'place {i + 1} must be {name}, it is {names[i] if i < len(names) else "empty"}'

# A def with a ParentName that writes a list which its parent has too. The game copies the parent and appends the list items of the def (Verse.XmlInheritance).
INHERIT = 'the game APPENDS these items to the list of the parent, it does not replace it: a curve then holds the points of the parent first and reads wrong between them. ' \
  'Write Inherit="False" on the list or on the element round it. Is more of the same meant, as with the comps of a storyteller: <!-- lint-ok inherited-list: why --> on the line.'
INHERIT_PARENT = '<Defs><A Name="Base"><curve><points><li>0, 8</li><li>11, 0</li></points></curve></A><A Name="Mid" ParentName="Base"/></Defs>'
INHERIT_BAD = '<Defs><A ParentName="Mid"><curve><points><li>0, 8</li><li>30, 0</li></points></curve></A></Defs>'
INHERIT_GOOD = INHERIT_BAD.replace('<curve>', '<curve Inherit="False">')

def defs(text):
    """The defs of a file as (tag, attributes, line, children)."""
    root = ('', {}, 0, []); open_, p = [root], xml.parsers.expat.ParserCreate()
    def start(tag, attributes): node = (tag, attributes, p.CurrentLineNumber, []); open_[-1][3].append(node); open_.append(node)
    p.StartElementHandler, p.EndElementHandler = start, lambda tag: open_.pop()
    p.Parse(text.encode(), True)
    return [d for top in root[3] if top[0] == 'Defs' for d in top[3]]

def names(text, key): return set(re.findall(rf'\b{key}="([^"]+)"', text))

def appended(text, parents):
    """The lists of a file that the game appends to the list of a parent, as (line, path); parents: the named defs by name."""
    def fresh(node): return node[1].get('Inherit', '').lower() == 'false'
    def has_items(node): return any(c[0] == 'li' for c in node[3])
    def walk(node, above, path):
        for child in node[3]:
            if child[0] == 'li' or fresh(child): continue
            same = []
            for a in above:                                  # the nearest parent first; what replaces its own parent's hides that one
                if found := [c for c in a[3] if c[0] == child[0]]:
                    same.append(found[0])
                    if fresh(found[0]): break
            if has_items(child) and any(map(has_items, same)): yield child[2], f'{path}<{child[0]}>'
            yield from walk(child, same, f'{path}<{child[0]}>')
    lines = text.splitlines()
    for d in defs(text):
        above, name = [], d[1].get('ParentName')
        while name in parents and parents[name] not in above: above.append(parents[name]); name = parents[name][1].get('ParentName')
        for n, path in walk(d, above, ''):
            if 'lint-ok inherited-list' not in lines[n - 1]: yield n, path

def parent_defs(root, texts):
    """The named defs that the files need, from the mod and from the game beside it (as tools/rimworld-dir.sh finds it), and the names found in neither."""
    parents = {d[1]['Name']: d for t in texts if 'Name="' in t for d in defs(t) if 'Name' in d[1]}
    wanted = {n for t in texts for n in names(t, 'ParentName')} - set(parents)
    places = [pathlib.Path(os.environ['RIMWORLD_DIR'])] if os.environ.get('RIMWORLD_DIR') else [q for d in [root.resolve(), *root.resolve().parents] for q in (d, d/'RimWorld')]
    game = next((q for q in places if (q/'Data/Core/Defs').is_dir()), None)
    while wanted and game:
        more = {}
        for path in sorted(game.glob('Data/*/Defs/**/*.xml'), key=lambda q: ('/Core/' not in q.as_posix(), q)):
            text = path.read_text(encoding='utf-8-sig')
            if names(text, 'Name') & wanted: more |= {d[1]['Name']: d for d in defs(text) if d[1].get('Name') in wanted - set(more)}
            if wanted <= set(more): break
        if not more: break
        parents |= more; wanted = (wanted | {d[1]['ParentName'] for d in more.values() if 'ParentName' in d[1]}) - set(parents)
    return parents, wanted

# What the tick and the daily step may call without a guard: vanilla's own numbers, their clocks, and the lines of a slow day.
UNGUARDED = {'ReportIdFailure', 'Mark', 'MarkRest', 'Stopwatch.StartNew', 'Faiths.TakeEffectMs', 'Peoples.TakeEffectMs', 'LWLog.Message'}

def unguarded(text):
    """Calls in the tick and the daily step of the component that one failing part before them would stop."""
    code = re.sub(r'//[^\n]*', '', text)
    def end(at, left, right):
        depth = 0
        for i in range(at, len(code)):
            depth += (code[i] == left) - (code[i] == right)
            if depth == 0 and code[i] == right: return i + 1
        return len(code)
    for name in ('WorldComponentTick', 'DailyStep'):
        head = re.search(rf'public (?:override )?void {name}\(\)', code)
        if not head: yield f'{name} is not there any more'; continue
        start = code.index('{', head.end()); stop = end(start, '{', '}'); at = start
        while call := re.compile(r'(?<![\w.])(?!(?:if|foreach|for|while|void Run) ?\()[A-Z][\w.]*\(').search(code, at, stop):
            at = call.end(); what = call.group()[:-1]
            if what in ('Guard', 'Run', 'RunStep'): at = end(call.end() - 1, '(', ')')
            elif not (what.endswith('Safe') or what in UNGUARDED or re.match(r'(System|GC|Find)\.', what)): yield f'{name} calls {what}'

def applies(where, path):
    p = path.replace('\\', '/')
    if where == 'any': return True
    if where == 'texts': return p.endswith('.xml')
    if where == 'history': return p.endswith('Story/WorldHistory.cs')
    return p.endswith('.cs') and (where == 'all' or ('/Testing/' in p) == (where == 'tests'))

def check(path, text):
    for n, line in enumerate(text.splitlines(), 1):
        code = '' if line.lstrip().startswith('//') else line
        for rule, where, test, repair, _, _ in RULES:
            if rule == 'message' and path.endswith('MessageLines.cs'): continue
            if applies(where, path) and code and f'lint-ok {rule}' not in line and test(code): yield n, rule, repair, line.strip()

def selftest():
    wrong = []
    for rule, where, _, repair, bad, good in RULES:
        path = {'texts': 'Keyed/X.xml', 'any': 'Keyed/X.xml', 'tests': '/Testing/X.cs', 'history': 'Story/WorldHistory.cs'}.get(where, '/UI/X.cs')
        if rule not in [r for _, r, _, _ in check(path, bad)]: wrong.append(f'{rule}: does not find its bad example; repair the test of the rule in RULES')
        if rule in [r for _, r, _, _ in check(path, good)]: wrong.append(f'{rule}: also names its good example; make the test of the rule in RULES narrower')
        if len(repair) < 40: wrong.append(f'{rule}: the message must say what to write instead')
    event = '<HistoryEventDef><defName>{}</defName></HistoryEventDef>'.format
    if event_order([''.join(map(event, RELEASED_EVENTS + ['LW_New']))]): wrong.append('event-order: also names a new event at the end')
    if not event_order([''.join(map(event, RELEASED_EVENTS[:6] + ['LW_New'] + RELEASED_EVENTS[6:]))]): wrong.append('event-order: does not find a new event in the middle')
    parents = {d[1]['Name']: d for d in defs(INHERIT_PARENT)}
    if [path for _, path in appended(INHERIT_BAD, parents)] != ['<curve><points>']: wrong.append('inherited-list: does not find its bad example')
    if [*appended(INHERIT_GOOD, parents)]: wrong.append('inherited-list: also names its good example')
    if [*appended(INHERIT_BAD.replace('</A>', '</A><!-- lint-ok inherited-list: more of the same -->'), parents)]: wrong.append('inherited-list: does not read lint-ok')
    if 'APPENDS' not in INHERIT: wrong.append('inherited-list: the message must say that the game appends')
    tick = 'public override void WorldComponentTick()\n{{\n{}\n}}\npublic void DailyStep()\n{{\nRun("a", () => A.DailyStep(this));\n}}'.format
    if list(unguarded(tick('Guard("b", static (c, _) => { if (B.Due()) B.Tick(c); }, ticks);\nif (ticks % 250 == 0) C.TickSafe(this);'))): wrong.append('unguarded: also names calls that go through the guard')
    if not list(unguarded(tick('Guard("b", static (c, _) => B.Tick(c), ticks);\nif (ticks % 250 == 0) C.Tick(this);'))): wrong.append('unguarded: does not find a call without the guard')
    print('\n'.join(wrong) or f'lint-mod selftest: {len(RULES) + 3} rules ok'); return bool(wrong)

def main():
    if sys.argv[1:] == ['--selftest']: return selftest()
    root = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else pathlib.Path(__file__).resolve().parent.parent); found = 0; files = 0
    if not (root/SRC).is_dir(): print(f'lint-mod: no mod source in {root}: give the checkout as the argument'); return 1
    for path in [*sorted((root/SRC).rglob('*.cs')), *sorted((root/KEYED).glob('*.xml')), root/'CHANGELOG.md']:
        if '/obj/' in str(path) or '/bin/' in str(path): continue
        files += 1
        for n, rule, repair, line in check(str(path), path.read_text(encoding='utf-8-sig')):
            found += 1; print(f'{path.relative_to(root)}:{n}: [{rule}] {line[:140]}\n    repair: {repair}')
    defs_of = {}
    for path in sorted((root/'Mods/LivingWorld').rglob('*.xml')):
        if path.is_relative_to(root/KEYED): continue
        text = path.read_text(encoding='utf-8-sig')
        try:
            xml.etree.ElementTree.fromstring(text.encode())
            if '<Defs' in text: defs_of[path] = text
            continue
        except xml.etree.ElementTree.ParseError as e: why = e
        found += 1; print(f'{path.relative_to(root)}: [broken-xml] {why}\n    repair: the game drops the whole file. After a merge look for the marks <<<<<<< and >>>>>>>, keep the right side and delete the marks.')
    parents, missing = parent_defs(root, defs_of.values())
    for path, text in defs_of.items():
        for n, where in appended(text, parents): found += 1; print(f'{path.relative_to(root)}:{n}: [inherited-list] {where}\n    repair: {INHERIT}')
    if missing: print(f'lint-mod: not looked at for inherited lists, no game found beside the checkout (RIMWORLD_DIR): {", ".join(sorted(missing))}')
    if order := event_order([p.read_text(encoding='utf-8-sig') for p in sorted((root/EVENTS).rglob('*.xml'))]):
        found += 1; print(f'{EVENTS}: [event-order] {order}\n    repair: the game saves these events by position, so an old save would show wrong reasons for goodwill. Put a new HistoryEventDef behind the last one, never remove or move one.')
    for what in unguarded((root/COMPONENT).read_text(encoding='utf-8-sig')):
        found += 1; print(f'{COMPONENT}: [unguarded] {what} without a guard\n    repair: an error there would stop every part after it, the daily step too. Write Guard("name", static (c, t) => ..., ticks) in the tick, Run("name", () => ...) in the daily step.')
    print(f'lint-mod: {found} found in {files} files'); return found > 0
sys.exit(main())
