using System.Collections.Generic;
using Verse;

namespace LivingWorld
{
    /// <summary>What a group on the map came for. Passing: the game's travellers, who cross the map and go on. Saved by name.</summary>
    public enum ContextKind : byte { Raid, Trade, Visit, Aid, Passing }

    /// <summary>
    /// Where a group on the player's map came from and what became of it: tied to the group's Lord (by loadID) when
    /// the lord is made, finished when the lord is removed (survivors travel home as a party, losses hit the home
    /// settlement, the chronicle records it).
    /// </summary>
    public class IncidentContext : IExposable
    {
        public int id;
        public ContextKind kind;
        public int originId = -1;
        public string originName;
        public int factionId = -1;
        public int lordId = -1;
        /// <summary>Party that brought the group (-1: arrived the vanilla way).</summary>
        public int partyId = -1;
        /// <summary>Strength the home settlement already paid when the party set out (0 when it did not travel).</summary>
        public float strengthPaid;
        internal bool originUnlinked, raidShareAssigned;
        /// <summary>What the raid cost its town's garrison so far; a group that is settled while others of the raid still stand passes it on to one of them.</summary>
        internal float lw_raidLost;
        /// <summary>What the world did to the raiders' resolve when they came (<see cref="RaidMorale"/>); 1 in an older save.</summary>
        internal float lw_moraleFactor = 1f;
        [Unsaved] internal System.Collections.Generic.List<(IncidentContext context, Verse.AI.Group.Lord lord)> raidLords;
        [Unsaved] internal bool awaitingRaidShare, removedBeforeShare;
        /// <summary>The group's lord while the game keeps it in memory, for a group whose lord vanished without the RemoveLord hook reaching us.
        /// Not saved: the sweep links it again on the first tick after a load; null only when the lord was already gone in the save.</summary>
        [Unsaved] internal Verse.AI.Group.Lord lordRef;
        public float points;
        public int pawnsExited;
        public float exitedPower;
        public float exitedSilver;
        /// <summary>Food sold to the group for its town, in units of the town's stock: it gets there when the group does.</summary>
        internal float lw_food;
        public int createdTicks;
        /// <summary>The faith each of a peaceful group came with (<see cref="Faiths.KeyOf"/>), by pawn id; null for other groups and for those of an older save.</summary>
        internal Dictionary<int, string> lw_faiths;
        internal bool drugPending;
        internal int greyDue = -1;
        internal int sickDue = -1; // 0 until the roster settles, then the next check
        internal int sickMap = -1, sickRemaining = -1; // a negative allowance means the first check is still due
        internal HashSet<int> sickVisitors, sickContacts;
        public string mapLabel;
        public int goodwillAtStart;
        public int silverAtStart;
        /// <summary>What is going on at home (VisitorStories.HomeStory), how often they told it, whether old friends met.</summary>
        public byte story;
        public int newsTold;
        /// <summary>Only the group that thanked the colony on arrival may pass that thanks to a listener, on its first talk.</summary>
        internal byte lw_thanksStory;
        /// <summary>This group already warned the colony of a blood feud (People/VisitorStories.WarnOfFeud).</summary>
        public bool warnedOfFeud;
        public bool reunited;
        /// <summary>A peaceful group includes a pawn reserved by an invitation quest; it settles without a nearby stop.</summary>
        public bool questGroup;
        // An invitation or an older save has no allowance for a stop on the return trip.
        internal bool mayStop;
        /// <summary>The group has made (or passed on) its plea to the colony (VisitorPleas).</summary>
        public bool pleaAsked;
        /// <summary>A colony caravan's attack on a siege camp (Sieges): the besieged town's world object id (-1: an ordinary group), and the combat power the lord's group was made with.</summary>
        public int defendedTownId = -1;
        public float generatedPower;
        /// <summary>A colony caravan's attack on a bandit camp (Parties/Camps.cs): the camp band's party id (-1: not one).</summary>
        public int campPartyId = -1;
        /// <summary>The colonist who called the aid (<see cref="MilitaryAid"/>): thingIDNumber, -1 for none (storyteller aid, other kinds).</summary>
        public int callerId = -1;
        /// <summary>
        /// The aid call that made this context (<see cref="MilitaryAid.NextCall"/>), so a call allocates its own and not those of a call nested in it. Not saved: every context is
        /// allocated, and read, before the call returns; a loaded one has 0 (no call).
        /// </summary>
        public int aidCall;
        /// <summary>The figure (Figures id) that rides with the band that brought this group (People/Riders.cs): -1 for none. Not saved: it is read only while the lord is made.</summary>
        public int lw_figureId = -1;
        // The raid's own return tag also identifies its avenger when bounty riders are off.
        [Unsaved] internal int avengerId = -1, rescuePawn = -1;

        /// <summary>A group that fights on the map (a raid, or allies come to aid), as opposed to a peaceful one.</summary>
        public bool Fights => kind == ContextKind.Raid || kind == ContextKind.Aid;

        public IncidentContext CloneForLord(int newLordId)
        {
            var c = (IncidentContext)MemberwiseClone();
            c.id = LivingWorldComponent.Instance.NextId();
            c.lordId = newLordId;
            c.raidLords = null;
            c.lordRef = null;
            c.lw_faiths = null;
            // Allocate a deferred raid only once all its lords are known.
            if (kind == ContextKind.Raid && partyId >= 0 && !raidShareAssigned && defendedTownId < 0 && campPartyId < 0)
                c.strengthPaid = 0f;
            return c;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref kind, "kind");
            Scribe_Values.Look(ref originId, "originId", -1);
            Scribe_Values.Look(ref originName, "originName");
            Scribe_Values.Look(ref factionId, "factionId", -1);
            Scribe_Values.Look(ref lordId, "lordId", -1);
            Scribe_Values.Look(ref partyId, "partyId", -1);
            Scribe_Values.Look(ref strengthPaid, "strengthPaid");
            Scribe_Values.Look(ref points, "points");
            Scribe_Values.Look(ref pawnsExited, "pawnsExited");
            Scribe_Values.Look(ref exitedPower, "exitedPower");
            Scribe_Values.Look(ref exitedSilver, "exitedSilver");
            Scribe_Values.Look(ref lw_food, "lw_food");
            Scribe_Values.Look(ref createdTicks, "created");
            if (Scribe.mode != LoadSaveMode.Saving || lw_faiths != null) Scribe_Collections.Look(ref lw_faiths, "lw_faiths", LookMode.Value, LookMode.Value);
            Scribe_Values.Look(ref drugPending, "lw_drugPending");
            Scribe_Values.Look(ref greyDue, "lw_greyDue", -1);
            Scribe_Values.Look(ref sickDue, "lw_sickDue", -1);
            if (sickDue > 0)
            {
                Scribe_Values.Look(ref sickMap, "lw_sickMap", -1);
                Scribe_Values.Look(ref sickRemaining, "lw_sickRemaining", -1);
                Scribe_Collections.Look(ref sickVisitors, "lw_sickVisitors", LookMode.Value);
                Scribe_Collections.Look(ref sickContacts, "lw_sickContacts", LookMode.Value);
            }
            Scribe_Values.Look(ref mapLabel, "mapLabel");
            Scribe_Values.Look(ref goodwillAtStart, "goodwillAtStart");
            Scribe_Values.Look(ref silverAtStart, "silverAtStart");
            Scribe_Values.Look(ref story, "story");
            Scribe_Values.Look(ref newsTold, "newsTold");
            Scribe_Values.Look(ref lw_thanksStory, "lw_thanksStory");
            Scribe_Values.Look(ref warnedOfFeud, "warnedOfFeud");
            Scribe_Values.Look(ref reunited, "reunited");
            Scribe_Values.Look(ref questGroup, "lw_questGroup", false);
            Scribe_Values.Look(ref mayStop, "lw_mayStop", false);
            Scribe_Values.Look(ref pleaAsked, "pleaAsked");
            Scribe_Values.Look(ref defendedTownId, "defendedTown", -1);
            Scribe_Values.Look(ref generatedPower, "generatedPower");
            Scribe_Values.Look(ref callerId, "caller", -1);
            Scribe_Values.Look(ref campPartyId, "campParty", -1);
            Scribe_Values.Look(ref originUnlinked, "lw_originUnlinked", false);
            Scribe_Values.Look(ref raidShareAssigned, "raidShareAssigned", false);
            Scribe_Values.Look(ref lw_raidLost, "lw_raidLost");
            Scribe_Values.Look(ref lw_moraleFactor, "lw_moraleFactor", 1f);
        }
    }
}
