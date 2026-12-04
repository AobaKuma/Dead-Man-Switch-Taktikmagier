using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using System;
using System.Linq;
using Verse;

namespace Militarmagier
{
    /// <summary>
    /// Royalty's shuttle mission against a bandit camp (Mission_BanditCamp), ordered by the fleet: the
    /// asker is the fleet's leader instead of an Empire noble. The shuttle, the time limit and the rewards
    /// (goodwill and honor from the asker's faction) are vanilla's.
    ///
    /// A fleet pawn preset in the slate as "asker" is kept, as <see cref="ScenPart_FleetMissions"/> does.
    ///
    /// Small colonies can be called up too. Vanilla only asks for a squad whose share of the threat points
    /// makes a camp of at least 200 points, and never for the whole colony, so a colony of three is never
    /// asked below about 860 threat points. Here the fleet then asks for half of the colony's fighters and
    /// builds the camp to at least 200 points.
    /// </summary>
    public class QuestNode_Root_Mission_FleetStrike : QuestNode_Root_Mission_BanditCamp
    {
        public FactionDef fleetFaction;

        // QuestNode_Root_Mission_BanditCamp's private constants.
        private const float MinSiteThreatPoints = 200f;

        private static readonly SimpleCurve PawnCountToSitePointsFactorCurve = new SimpleCurve
        {
            new CurvePoint(1f, 0.33f),
            new CurvePoint(3f, 0.37f),
            new CurvePoint(5f, 0.45f),
            new CurvePoint(10f, 0.5f)
        };

        private Faction Fleet => fleetFaction == null ? null : Find.FactionManager.FirstFactionOfDef(fleetFaction);

        protected override Pawn GetAsker(Quest quest)
        {
            Faction fleet = Fleet;
            if (QuestGen.slate.TryGet("asker", out Pawn preset) && preset != null && !preset.Dead && preset.Faction == fleet)
            {
                return preset;
            }
            return fleet?.leader;
        }

        protected override bool CanGetAsker()
        {
            Faction fleet = Fleet;
            return fleet != null
                && !fleet.defeated
                && !fleet.HostileTo(Faction.OfPlayer)
                && fleet.leader != null
                && !fleet.leader.Dead;
        }

        protected override int GetRequiredPawnCount(int population, float threatPoints)
        {
            int count = base.GetRequiredPawnCount(population, threatPoints);
            if (count > 0 || population < 2)
            {
                return count;
            }
            // Half the fighters, rounded up, and always one left at home.
            return Math.Min((population + 1) / 2, population - 1);
        }

        protected override Site GenerateSite(Pawn asker, float threatPoints, int pawnCount, int population, PlanetTile tile)
        {
            float sitePoints = Math.Max(MinSiteThreatPoints,
                threatPoints * ((float)pawnCount / population) * PawnCountToSitePointsFactorCurve.Evaluate(pawnCount));
            Find.FactionManager.AllFactions
                .Where(f => !f.temporary && siteFactions.Contains(f.def))
                .TryRandomElement(out Faction faction);
            Site site = QuestGen_Sites.GenerateSite(new SitePartDefWithParams[]
            {
                new SitePartDefWithParams(SitePartDefOf.BanditCamp, new SitePartParams { threatPoints = sitePoints })
            }, tile, faction);
            site.factionMustRemainHostile = true;
            site.desiredThreatPoints = site.ActualThreatPoints;
            site.preventGravshipLanding = true;
            return site;
        }
    }
}
