using System;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>What kind of party travels the world (war band, merchants, …): presentation and behaviour worker.</summary>
    public class PartyKindDef : Def
    {
        public Type workerClass = typeof(PartyWorker);
        /// <summary>Icon texture (white glyph, tinted with the faction colour).</summary>
        public string iconPath;
        /// <summary>Multiplied into the faction-coloured icon tint (default white: the plain faction colour).</summary>
        public Color iconTint = Color.white;
        /// <summary>Ticks to cross a plain tile (vanilla caravans: 3300).</summary>
        public int ticksPerTile = 3300;
        public float expandingIconPriority = 60f;
        /// <summary>Shown as a threat (red label) when heading for the player.</summary>
        public bool hostile;
        [MustTranslate] public string labelOutbound;
        [MustTranslate] public string labelReturning;

        [Unsaved] private PartyWorker workerInt;
        [Unsaved] private Texture2D iconTex;

        public PartyWorker Worker
        {
            get
            {
                if (workerInt == null)
                {
                    workerInt = (PartyWorker)Activator.CreateInstance(workerClass);
                    workerInt.def = this;
                }
                return workerInt;
            }
        }

        [Unsaved] private Type failedClass;
        [Unsaved] private bool warned;

        // Overlay reads must never instantiate a worker or report a failure.
        internal bool WorkerReady => workerInt != null && workerInt.GetType() == workerClass;

        internal bool UsableWorker
        {
            get
            {
                if (failedClass != workerClass) failedClass = null;
                if (WorkerReady) return true;
                if (workerClass != null && failedClass == workerClass) return false;
                if (workerClass != null && typeof(PartyWorker).IsAssignableFrom(workerClass))
                {
                    try
                    {
                        if (Worker.GetType() == workerClass) return true;
                    }
                    catch (Exception e)
                    {
                        failedClass = workerClass;
                        if (!warned) LWLog.Warning($"{defName}: party worker unavailable: {e.GetBaseException().Message}");
                        warned = true;
                        return false;
                    }
                }
                if (!warned) LWLog.Warning($"{defName}: unusable party worker declaration; travel unavailable");
                warned = true;
                return false;
            }
        }

        /// <summary>Main thread only (texture loading).</summary>
        public Texture2D Icon => iconTex ??= ContentFinder<Texture2D>.Get(iconPath, reportFailure: true) ?? BaseContent.BadTex;
    }

    /// <summary>Behaviour of a party kind; stateless (state lives on the <see cref="WorldParty"/>).</summary>
    public class PartyWorker
    {
        public PartyKindDef def;

        /// <summary>Reached its destination on the outbound leg. Return true when the party is done (destroyed).</summary>
        public virtual bool ArrivedAtDestination(WorldParty p) => true;

        /// <summary>Back at its home settlement.</summary>
        public virtual void ArrivedHome(WorldParty p)
        {
            if (p.Origin != null) ArrivedHomeInstant(p.Origin, p.strength, p.silver);
        }

        /// <summary>Effects of coming home (also used when a party skips the journey because the map is full).</summary>
        public virtual void ArrivedHomeInstant(RimWorld.Planet.Settlement home, float strength, float silver) { }

        /// <summary>Destination vanished or became unreachable on the way.</summary>
        public virtual void DestinationLost(WorldParty p) => p.TurnBack();

        /// <summary>A party on its way home cannot get there (its home is gone, or no path leads to it) and is removed: a chance to say what was lost.</summary>
        public virtual void ReturnFailed(WorldParty p) { }

        public virtual string InspectExtra(WorldParty p) => null;
    }

    /// <summary>The two kinds a storyteller raid can march as; behaviour meant for a raid on the move reads both.</summary>
    public static class RaidBands
    {
        /// <summary>True for a war band and for a raiding party; a missing kind (null) is neither.</summary>
        public static bool Is(PartyKindDef kind) => kind != null && (kind == LWPartyDefOf.LW_WarBand || kind == LWPartyDefOf.LW_RaidingParty);
    }

    [DefOf]
    public static class LWPartyDefOf
    {
        public static PartyKindDef LW_WarBand;
        /// <summary>A raid below the war-band bar marches as this instead.</summary>
        public static PartyKindDef LW_RaidingParty;
        /// <summary>Raid survivors of any marching size return home as this kind.</summary>
        public static PartyKindDef LW_Raiders;
        public static PartyKindDef LW_Merchants;
        public static PartyKindDef LW_Visitors;
        public static PartyKindDef LW_Survivors;
        /// <summary>One person the colony released, ransomed, freed or sent away, walking home (Story/Homeward.cs).</summary>
        public static PartyKindDef LW_Homeward;
        public static PartyKindDef LW_KinCollection;
        /// <summary>Brings the heir of a house to the colony and fetches him (Factions/Wards.cs).</summary>
        public static PartyKindDef LW_HeirRiders;
        public static PartyKindDef LW_Envoy;
        public static PartyKindDef LW_Settlers;
        public static PartyKindDef LW_Tribute;
        public static WorldObjectDef LW_Party;

        static LWPartyDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWPartyDefOf));
    }
}
