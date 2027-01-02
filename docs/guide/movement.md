# Groups on the move

## Turning it on

Open the world map, click the overlay button in the bottom right corner and choose **Groups on the move**. The same choice is in the settings as **World map overlay**. It carries over to your other saves.

![The list of groups at the top right, and dashed lines on the map to where each one is going](../screenshots/movement-map.png)

If the list is empty, check whether you're looking at the surface or at orbit. Switching the overlay off hides the list and the lines. The groups still travel.

## The list

1. At top right, click **+** beside a group type. The number beside the heading counts groups of that type.
2. Click a row to jump to the group. In *Merchants 2 · Outbound*, 2 is a place in the list. It can change as parties come and go. Movement alone won't reorder it.
3. Select a group on the map. If several share the tile, click **Cycle to the next group on this tile** under the count.
4. Click **key** in the title row for symbols, orders, trade ribbons and role labels. The list starts with that key folded.

Scroll with the wheel. The grey bar shows your place. Windows over the list take clicks first. If a row moved while you clicked, try again.

## What you see on the map

A group has the colour of its faction on the map. In the list, the colour tells the [kind of journey](#party-kinds). Bandit camps are orange. A group on its way home flies a pennant.

**Relation marks** identify your own groups and known allies as friendly, known hostiles as enemies. Neutral, unknown and hidden owners have no mark. An armed group may be friendly.

Choose badges, signs, underlines or off under **Group relation marks**. The button next to the overlay picker toggles your last style independently. With the overlay off or showing borders, a strip near the top explains visible marks. Hover for help or click **×** to hide the strip for this session.

### Icons

A red square with a white bar on a town means its gates are shut. Select the town to see why. A claw over a town warns of [an attack](wars.md#attacks-by-animals-insects-and-mechanoids).

Armed groups look different from faction to faction. Pirates and other permanent enemies use the last column, whatever their technology.

| Group | Industrial or higher | Tribal or medieval | Pirates and permanent enemies |
|---|---|---|---|
| War band | Two shields | Crossed spears | Paw print |
| War band led by a warlord | Helmet with antenna | Feather headdress | Wolf's head |
| Small raiding party | Axe | Bow and arrow | Claw marks |
| Raiders going home | Bandaged helmet | Quiver | Curled wolf |

A raid with fewer than three estimated fighters, or under 300 raid points, marches as a small raiding party.

| Other icons | Meaning |
|---|---|
| Bandana | Bandits on the road or in camp |
| Money bag | Merchants, between towns or on the way to you |
| Coffin on a stretcher | A hired courier. On the way home it's a money bag again. |
| Coffin with a sprig | Family collecting a body, or mourners visiting a grave |
| Parcel | Tribute from a town you hold |
| Bundle on a stick | Survivors of a fallen town |
| Two figures | Visitors, pilgrims, and riders escorting a guest heir |
| Flag | An envoy |
| Tent | Settlers on the way to found a town |
| Cyan pack animal / pale-blue wagon | In the legend: your caravans / other caravans |
| Blue pods, shuttles, gravships | Flights |

## What the dash means

A dashed line ends in a dot at a known destination. The actual path and arrival time can change. Select the party for its estimate, origin, strength and cargo when available. A camp reports where and when it was sighted and its rough strength.

Look for lines on your caravans, announced marches, hired attacks, sieges, envoys and couriers on your business, and merchants bound for a town of their faction. Flights have no line. Plans for camps and new settlement sites stay private.

In the overlay menu, **Map detail → Quiet** hides lines. **Colony-focused** keeps them for stopped groups and those heading near your colonies. **Current** restores all available lines. These choices leave news and counts unchanged.

## Party kinds

| List colour | Who's travelling |
|---|---|
| Teal / pale blue | Your caravans / other factions' caravans |
| Gold | Merchants between towns or coming to trade with you |
| Red | War bands and sieges |
| Salmon | Small raiding parties heading to your colony and raiders returning from raids of any size |
| Orange | Bandits. A war band setting up camp moves here. |
| Green | Visitors include survivors, kin collecting a body, riders escorting an heir and people [walking home](history.md#people-from-a-town). Travellers are visitors with a known destination on their way between towns. |
| Purple | Envoys carrying messages, gifts or silver, including yours |
| Yellow-green | Settlers founding a town |
| Peach | Tribute convoys from towns you hold |
| Light blue | Transport pods, Imperial and passenger shuttles, gravships and other flights |
| Grey-white | Other parties |

## Statuses

| Status | Meaning |
|---|---|
| Present | Located, with no further details. Common for other factions' caravans. |
| Outbound / Returning | Heading out / going home |
| Destination assigned | Your caravan has a route. |
| Paused / Idle | Your caravan stopped along its route / awaits orders. |
| Airborne | In flight |
| Camped / Besieging | Holding a bandit camp / surrounding a town |
| Holding | Waiting, perhaps for a courier pickup |
| Staying | Your envoy is staying abroad. |
| At a caravan | A merchant has stopped to [trade with you](trade.md#trading-with-a-merchant-on-the-road). |

## Tips

With *Towns send travellers to each other* on, travellers between towns and merchants or visitors leaving your colony may call at one more friendly town. Check the group's label. Requested traders, couriers, quest groups and invited parents skip that stop.

## Moving and resizing the list

Drag the dotted title row to move the legend. Drag the bottom-right bracket to resize it. If space runs short, use **Collapse the movement legend** to keep just the title. Click again to expand.

Positions stay on screen and carry across saves. **News → Reset legend position** restores all legends. The button appears after you move or resize one.

## In development mode

**[DEBUG] Show internal movement** adds magenta outlines and dotted lines for hidden plans, groups without positions, hidden factions and events still waiting to launch. It clears on load and when you leave this mode.
