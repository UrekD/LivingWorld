#!/usr/bin/env python3
"""Make disposable history-start inputs from a vanilla day-zero save and a completed LW save.

Run 1 history-start -livingworld-loadsave=HL-<name> on each copy. Check
the five logs together with tools/history-start-matrix.py.
"""
import argparse
from pathlib import Path
import xml.etree.ElementTree as ET


def write(tree, name, tick):
    tree.find('game/tickManager/ticksGame').text = str(tick)
    with (args.folder / f'HL-{name}.rws').open('xb') as f:
        tree.write(f, encoding='utf-8', xml_declaration=True)


parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('vanilla', type=Path)
parser.add_argument('completed', type=Path)
parser.add_argument('folder', type=Path)
args = parser.parse_args()
args.folder.mkdir(parents=True, exist_ok=True)
clean = ET.parse(args.vanilla)
component = 'LivingWorld.LivingWorldComponent'
lookup = f'game/world/components/li[@Class="{component}"]'
if clean.find(lookup) is not None or any(x.tag.startswith('lw_') for x in clean.iter()):
    parser.error('expected a world without Living World')
# A standalone removal-probe save may contain its empty game component.
for x in clean.findall('game/components/li[@Class="RemovalProbe.ProbeGameComponent"]'):
    if len(x):
        parser.error('nonempty probe')
    clean.find('game/components').remove(x)
ids = clean.findall('meta/modIds/li')
for i, entry in reversed(list(enumerate(ids))):
    if entry.text == 'urekd.livingworldremovalprobe':
        for name in ['modIds', 'modSteamIds', 'modNames']:
            items = clean.find('meta/' + name)
            items.remove(items[i])
write(clean, 'absent', 59999)
c = ET.SubElement(clean.find('game/world/components'), 'li', Class=component)
ET.SubElement(c, 'schema').text = '1'
ET.SubElement(c, 'lw_pendingSplits')
ET.SubElement(c, 'historyDone').text = 'False'
write(clean, 'unfinished', 59999)
write(clean, 'late', 60000)
ET.SubElement(c, 'lastDailyTick').text = '7'
write(clean, 'stepped', 59999)
done = ET.parse(args.completed)
c = done.find(lookup)
if c is None or c.findtext('historyDone', '').lower() != 'true' or not c.findall('chronicle/entries/li[def="LW_StoryBegins"]'):
    parser.error('expected a completed world with a story beginning')
if c.find('lastDailyTick') is not None:
    c.remove(c.find('lastDailyTick'))
write(done, 'done', 59999)
