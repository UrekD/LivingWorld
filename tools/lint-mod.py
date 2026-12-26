#!/usr/bin/env python3
"""lint-mod.py [checkout] | --selftest: mistakes that happened once, found in the text of the mod before anything is compiled. No build, no game, a second at most.
Every rule tells how to repair the cause. A line that is right although a rule names it: end it with "// lint-ok <rule>: <why>" (in XML <!-- lint-ok <rule>: <why> -->).
A new rule: add it to RULES with a bad and a good example; --selftest proves that it finds the one and leaves the other."""
import pathlib, re, sys

SRC, KEYED = 'Mods/LivingWorld/Source/LivingWorld', 'Mods/LivingWorld/Languages/English/Keyed'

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
    print('\n'.join(wrong) or f'lint-mod selftest: {len(RULES)} rules ok'); return bool(wrong)

def main():
    if sys.argv[1:] == ['--selftest']: return selftest()
    root = pathlib.Path(sys.argv[1] if len(sys.argv) > 1 else pathlib.Path(__file__).resolve().parent.parent); found = 0; files = 0
    if not (root/SRC).is_dir(): print(f'lint-mod: no mod source in {root}: give the checkout as the argument'); return 1
    for path in [*sorted((root/SRC).rglob('*.cs')), *sorted((root/KEYED).glob('*.xml')), root/'CHANGELOG.md']:
        if '/obj/' in str(path) or '/bin/' in str(path): continue
        files += 1
        for n, rule, repair, line in check(str(path), path.read_text(encoding='utf-8-sig')):
            found += 1; print(f'{path.relative_to(root)}:{n}: [{rule}] {line[:140]}\n    repair: {repair}')
    print(f'lint-mod: {found} found in {files} files'); return found > 0
sys.exit(main())
