# Living World FAQ

Questions players have asked, with answers checked against the code.

## Factions and technology

### Is there a toggle to stop factions from advancing technologically?

Yes: **Factions learn new ages** in the mod settings. Turning it off freezes every faction where it is. Nothing
advances any more: not through prosperity or trade, not by taking a town from a more advanced faction, and not by a
colonist teaching at a town (that offer then says the faction cannot learn more now). Ages already learned stay in
effect, and the economy, battles and everything else carry on. Turning it on again lets factions learn from where they
stand. The setting applies to every save.

What else you should know:
- Learning is slow. A faction gains about one age in six to seven years at ordinary prosperity, and in about three
  years if it trades a lot with a more advanced neighbour. Taking a town from a more advanced faction gives a jump
  (a fifth of an age). Famine sets it back. A faction learns at most two ages past its kind and never past Ultra.
- The Chronicle's *Factions* page shows each faction's level, for example "Neolithic → Medieval", and how far it is
  toward the next age.
- With [World Tech Level](https://steamcommunity.com/sharedfiles/filedetails/?id=3414187030) active, no faction
  learns past the world's level.

### Can I reset factions to their vanilla tech level?

Yes: **Reset faction tech levels**, next to *Prepare this save for removing the mod* in the mod settings (open from a
running game). After a confirmation it sets every faction back to its kind's tech level and clears its progress toward
the next age. A faction's kind (its FactionDef) never changes: what the mod changes is the faction's *effective*
level, which raises its towns' production, its strength in battles and diplomacy, and the weapons its raiders bring
(some raiders swap their weapon for one of the new age).

What happens:
- Towns that grew on the higher age can carry fewer people at the lower one. Each such town comes down to the size it
  can feed at once, so the change is one step and not years of famine.
- The reset does not touch the checkbox. With *Factions learn new ages* on, factions start learning again from their
  kind's level; to keep them there, turn it off too.
- Factions that split off to "keep the old ways" and new peoples stay, and a reset cannot be undone.
- With World Tech Level, factions are held to the world's level as before, never below their kind.

## Bandit camps

### Is there a bandit frequency setting?

Yes. Open **Mod settings → Living World** and look under *Bandit camps*. The *Bandit camp frequency* slider
runs from 0× to 3× in quarter steps. It changes launch chances and the limits on active bands. At the default
1×, the limits are two near colonies and six worldwide. Available towns and party slots also matter.

Choose **0×** to stop new launches while existing bands continue. Uncheck *Bandit camps* to send them home.
Neither setting changes the storyteller's raid schedule.

## Returning the war dead

### Can I avoid caravanning to return the dead?

Yes. For an open request, select the unburied, unforbidden body at your surface home. Enable *Notable people*,
*Return the war dead* and *Parties on the world map* in Living World's settings.

- **Ask kin to collect** requests a free pickup when you're at peace with the bereaved faction.
- **Hire courier** asks a visiting ground trader for a quote based on weight and distance. The trader must
  belong to a third faction at peace with both sides. Booking ends the visit. Keep silver available for loading.
  The fee is nonrefundable, and bandits can turn the trader back or take the body.

Leave the body in place until pickup. Track the party on the world map or in *Chronicle → Region*. Delivery
after the deadline earns no credit. Where goodwill or home-town fame applies, kin earn you 70% and a courier
40% of what you'd earn by bringing the body yourself.
