# Groups on the move

The *Groups on the move* overlay lists groups on the world map and lets you jump to any of them.
At the default map detail, a dashed line points to each known destination. Flights appear in the
list without a line.
Relation marks (below) say at a glance which groups are friendly and which are hostile.

The overlay only changes what you see. Nothing in the simulation depends on which overlay is showing.

## Turning it on

- In the world view, click the overlay button in the button stack at the bottom right, just above the time controls,
  and choose **Groups on the move**.
- Or open **Mod settings → Living World** and click **World map overlay** in the *News* group, then choose the mode.

The overlay button stays lit while any mode other than *Off* is on, and its tooltip names the mode that is showing.
The choice is a global setting, so it carries over to other colonies and to later saves.

Two things before you look at the map:

- The overlay follows the layer you are looking at. Switch between the surface and the orbit and both the marks and
  the list change with it; an empty layer reads "No groups on this layer".
- A group with no usable position on the map is not drawn and not counted.

## What you see on the map

- **Relation marks** sit beside every group whose owner you can place: a friendly mark for your colony or a known
  ally, an enemy mark for a known hostile. Neutral, unknown and hidden owners get no mark, and nothing is read from
  swords, a siege or cargo. The marks come in three looks — badges, signs, underlines — plus off, chosen in the mod
  settings under *Group relation marks* (the row opens a menu of the styles, the current one ticked); the small
  button beside the overlay picker on the world map switches them on and off with one click and remembers the last
  look. The marks show with the overlay on or off, and the list's key explains them. With the overlay off (or
  showing borders) and at least one marked group on screen, a one-line strip near the top of the screen names the
  friendly and enemy marks in the chosen style; hovering it says that a group without a mark is neutral or unknown,
  and its × hides the strip for the session.
- **A dashed line** runs from the group along the curve of the globe to a destination the game is willing to show,
  with a dot at the far end.
- **A ring** stays only on the one group a Region-row jump emphasises, and in the development-mode diagnostics.

Look for a sack for merchants, a chest for tribute, a masked face for bandits, figures for visitors and
travellers, a flag for envoys and a tent for settlers. The group's colour comes from its faction. Bandit
camps are tinted orange. The swatch in the list shows the colour for that kind of group.

War bands have a different icon when a warlord leads them. Small raiding parties and raiders returning
home each have their own icon too. The [picture key](../FAQ.md#what-do-the-world-map-icons-mean) shows
the three sets of icons, one for pirates and
permanent enemies, one for tribes and medieval factions, and one for more advanced factions.

## The list

The list sits at the top right of the world view, under the colonist bar and clear of the alerts column and the buttons
along the bottom. Its title is the mode's name, and beneath it reads "Dashes show known destinations."

- One header per kind: a colour swatch, the kind's name, how many groups it has, and a **+** or **−**.
- Click a header to open the kind. Each group then gets its own row — "Merchants 2 · Outbound" — with a **›** at the
  right. Click the row to jump the camera to that group; hovering it reads "Jump to group".
- When the group you selected shares its tile with others, the top of the list shows the count — for example
  "3 groups on this tile" — with a **Cycle to the next group on this tile** row under it. Clicking the row moves
  the selection to the next group on that tile, and the count follows it.
- The list starts folded: the kind headers and group rows stay visible, along with the friendly and enemy mark rows
  when relation marks are on. A **key** button on the title row reveals the rest of the key — what the group orders,
  the trade ribbon, the role labels and the other marks mean.
- The scroll wheel scrolls the list, and a grey bar on the right edge shows where you are in it.
- Clicks land on the list only where nothing else covers it: over an open window, the click goes to the window.

## Statuses

The word after a group's number says what it is doing right now.

| Word | Meaning |
| --- | --- |
| Present | On the map here; the list has nothing more to say about it. Most caravans of other factions show this. |
| Outbound / Returning | Travelling to a destination / back home. |
| Destination assigned | One of your caravans is on its way somewhere. |
| Paused / Idle | One of your caravans, stopped part-way / waiting for orders. |
| Airborne | A pod, shuttle or gravship in flight. |
| Camped | A bandit camp sitting where it is. |
| Besieging | A band laying siege to a town. |
| Holding | Waiting where it stands, for example a courier gathering something. |
| Staying | One of your envoys is staying at a town abroad. |
| At a caravan | A merchant has stopped to deal with a caravan of yours. |

## Party kinds

The kinds appear as headers in the list, each with its own colour.

| Kind | Colour | What it is |
| --- | --- | --- |
| Your caravans | teal | Caravans you control. |
| Other caravans | pale blue | Caravans belonging to another faction. |
| Merchants | gold | Traders on the road between towns. |
| War bands | red | Armed bands out on campaign. |
| Raiding parties | salmon | A raid marching on your colony with fewer than 3 estimated fighters or fewer than 300 raid points. |
| Raiders | salmon | Survivors heading home after a raid on your colony, whatever the size of the raid. |
| Sieges | red | A band that has reached a town and is besieging it. |
| Bandits | orange | War bands camping as bandits. |
| Visitors | green | Visitors, survivors, kin collecting a body and riders coming for a guest heir. |
| Travellers | green | Visitors on their way from one town to another. |
| Envoys | purple | Envoys carrying a message, a gift or silver — yours included. |
| Settlers | yellow-green | A group setting off to found a new settlement. |
| Tribute convoys | peach | The silver and goods a town you hold sends you. |
| Transport pods, Imperial shuttles, Passenger shuttles, Gravships, Other flights | light blue | Anything in flight. |
| Other parties | grey-white | A group the overlay cannot place in any other kind. |

## What the dash means

A dash is drawn only where the destination is public knowledge: your own caravans, a march a town has heard announced,
a hired band on its way to the target you chose, a siege under way, an envoy or a courier on your business, and
merchants setting off for a town of their own people. Flights show no dash.

A dash shows the destination. The route and arrival time can change. If lines are missing, check **Map detail**.
*Quiet* hides them and *Colony-focused* keeps only those for groups that have stopped or are heading near you.

Selecting a group on the map shows its own report: how strong a band is, where it is heading and where it came from, and
how long the trip will take. A camped band instead says what your colony saw, where, when, and about how many.

## Tips

- **A stop on the way home.** With *Towns send travellers to each other* on, travellers between towns and
  merchants or visitors leaving your colony may visit one more friendly town. Look for its name in the
  group's label. Requested traders, couriers, quest groups and parents you invited skip this extra stop.
- **The order is stable.** Within a kind, groups keep their place as they travel, so a group does not shuffle around
  the list. The number in front of its name is only its place in the list, so it shifts when other groups arrive or
  leave.
- **A click that does nothing.** The list redraws as the world changes, so a row you clicked may have moved on. Click
  again.
- **A kind can change under a group.** A war band that sets up camp moves from *War bands* to *Bandits*, and its
  entry turns orange.
- **Colours are shared.** Visitors and travellers share a colour, so read the word in the list.
- **Nothing to see?** You may be on the other layer, or simply between journeys. Towns send groups out on their own
  schedule, and an empty list is normal for a while.
- **Turn it off** from the same menu when you do not need it; the list disappears at once, but the relation marks
  stay on the map until you also switch them to **off** — the small button beside the overlay picker does that in
  one click.

## Moving and resizing the list

- Drag the list by its title row — the dots at its top-left mark the handle; the corner bracket at its bottom right
  resizes it. The placement is remembered in the mod settings, clamped to the screen, and carried over to other
  colonies and later saves.
- When the list is taller than the space it has, a **Collapse the movement legend** row appears; clicking it folds
  the list down to its title, and the same row brings it back.
- **Reset legend position** in the mod settings (*News* column) puts every moved or resized legend back where it
  starts. It shows only while a legend sits away from its default spot.

## In development mode

With development mode on, the list carries an extra diagnostic row. Ticking it adds magenta outlines and dotted
lines for the things the normal map leaves out: groups with a plan but no public destination, groups that have no
map position yet, groups of hidden factions, and pending events that have not become groups yet. It is meant for
spotting problems and reporting them. It starts off whenever you load, and turns itself off when you leave the mode.
