# The Reeve's portraits

`LW_Reeve.svg` is the large portrait of the storyteller page (the game draws it 580 x 620), `LW_ReeveTiny.svg` the small
one in the list (122 x 130): the head and shoulders of the same drawing. Both have a transparent background.
`draw.py` writes them, with Python alone. Change the drawing there, not in the SVG files.

Render them into `Mods/LivingWorld/Textures/UI/HeroArt/Storytellers/`, at twice the size for a scaled interface:

    python3 docs/preview/reeve/draw.py --render ~/.cache/ms-playwright/chromium_headless_shell-1255/chrome-headless-shell-linux64/chrome-headless-shell

Any Chromium does. Add `--out <folder>` to look at the result before it goes into the mod. The strokes come from a fixed
seed, so the SVG files stay the same until the drawing changes.
