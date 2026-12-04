using RimWorld;
using RimWorld.QuestGen;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Militarmagier
{
    /// <summary>One quest the fleet can hand out as a mission (<see cref="FleetMissionsExtension.missions"/>).</summary>
    public class FleetMissionOption
    {
        public QuestScriptDef quest;

        public float weight = 1f;

        /// <summary>
        /// Put the fleet's leader in the slate as "asker" before generating, so the mission comes from the
        /// fleet. Only for scripts that keep a preset asker: vanilla's QuestNode_GetPawn keeps one that
        /// qualifies (OpportunitySite_BanditCamp), DMS_PirateAssemblyRaid checks QuestNode_IsSet first.
        /// Scripts that always pick the fleet themselves ignore it.
        /// </summary>
        public bool leaderAsks = true;
    }

    /// <summary>
    /// The settings of <see cref="ScenPart_FleetMissions"/>. They live on the ScenPartDef rather than on
    /// the part, so a part added in the scenario editor has them too, and changes to them reach saves.
    /// </summary>
    public class FleetMissionsExtension : DefModExtension
    {
        public FactionDef fleetFaction;

        /// <summary>Days between mission slots.</summary>
        public FloatRange intervalDays = new FloatRange(7f, 15f);

        /// <summary>When a slot comes up and no mission can run (no site found, no fleet leader to ask), try again after this many days.</summary>
        public float retryDays = 1f;

        /// <summary>Goodwill change for declining: dismissing the offer or letting it lapse.</summary>
        public int declinedGoodwill = -10;

        /// <summary>Goodwill change for failing an accepted mission.</summary>
        public int failedGoodwill = -15;

        public HistoryEventDef declinedEvent;

        public HistoryEventDef failedEvent;

        public List<FleetMissionOption> missions = new List<FleetMissionOption>();

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors())
            {
                yield return error;
            }
            if (fleetFaction == null)
            {
                yield return "fleetFaction is null.";
            }
            if (intervalDays.min <= 0f || intervalDays.max < intervalDays.min)
            {
                yield return "intervalDays " + intervalDays + " is not a valid range of days.";
            }
            if (retryDays <= 0f)
            {
                yield return "retryDays must be above 0.";
            }
            if (missions.NullOrEmpty())
            {
                yield return "missions is empty.";
            }
        }
    }

    /// <summary>
    /// The fleet gives the player a mission every <see cref="FleetMissionsExtension.intervalDays"/> days.
    ///
    /// A slot passes without a mission while the fleet is hostile (or gone) or while the last mission is
    /// still offered or under way. Declining a mission - dismissing the offer, or letting it lapse - and
    /// failing one that was accepted both cost goodwill with the fleet. Nothing is taken while the fleet
    /// is already hostile: by then the standing is gone, and a mission whose asker turns hostile fails on
    /// its own.
    ///
    /// Vanilla's dismiss button only hides a quest and can be undone, so a dismissed offer is ended here
    /// once it is counted as declined: it cannot be taken up again after the goodwill is gone.
    /// </summary>
    public class ScenPart_FleetMissions : ScenPart
    {
        private const int CheckIntervalTicks = 250;

        private int nextMissionTick = -1;

        private Quest mission;

        private FleetMissionsExtension Props => def?.GetModExtension<FleetMissionsExtension>();

        private Faction Fleet
        {
            get
            {
                FactionDef fleetDef = Props?.fleetFaction;
                return fleetDef == null ? null : Find.FactionManager.FirstFactionOfDef(fleetDef);
            }
        }

        private bool MissionOutstanding
        {
            get
            {
                if (mission == null)
                {
                    return false;
                }
                QuestState state = mission.State;
                return state == QuestState.NotYetAccepted || state == QuestState.Ongoing;
            }
        }

        public override string Summary(Scenario scen)
        {
            FleetMissionsExtension props = Props;
            if (props?.fleetFaction == null)
            {
                return base.Summary(scen);
            }
            return "DMST_FleetMissionsSummary".Translate(
                props.fleetFaction.label.Named("FLEET"),
                props.intervalDays.min.ToString("0.#").Named("MIN"),
                props.intervalDays.max.ToString("0.#").Named("MAX"),
                (-props.declinedGoodwill).Named("DECLINED"),
                (-props.failedGoodwill).Named("FAILED"));
        }

        public override void PostGameStart()
        {
            base.PostGameStart();
            ScheduleNextSlot();
        }

        public override void Tick()
        {
            base.Tick();
            if (Find.TickManager.TicksGame % CheckIntervalTicks != 0 || Props == null)
            {
                return;
            }

            CheckMission();

            if (nextMissionTick < 0)
            {
                ScheduleNextSlot();
            }
            else if (Find.TickManager.TicksGame >= nextMissionTick)
            {
                MissionSlot();
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref nextMissionTick, "nextMissionTick", -1);
            Scribe_References.Look(ref mission, "mission");
        }

        private void ScheduleNextSlot()
        {
            nextMissionTick = Find.TickManager.TicksGame + (int)(Props.intervalDays.RandomInRange * GenDate.TicksPerDay);
        }

        private void MissionSlot()
        {
            Faction fleet = Fleet;
            if (fleet == null || fleet.defeated || fleet.HostileTo(Faction.OfPlayer) || MissionOutstanding)
            {
                // The fleet gives no orders now: this slot passes.
                ScheduleNextSlot();
                return;
            }

            if (TryIssueMission(fleet))
            {
                ScheduleNextSlot();
            }
            else
            {
                nextMissionTick = Find.TickManager.TicksGame + (int)(Props.retryDays * GenDate.TicksPerDay);
            }
        }

        /// <summary>
        /// Issues the first mission that can run here. Missions the colony's threat points cover come
        /// first, in weighted random order, as the storyteller would pick them. The fleet does not wait for
        /// the colony to grow, though: when none of those can run, the least demanding of the others is
        /// given at its own minimum points (a new colony has well under the 300-500 these missions need).
        /// </summary>
        private bool TryIssueMission(Faction fleet)
        {
            Map map = Find.RandomPlayerHomeMap;
            if (map == null)
            {
                return false;
            }

            float points = StorytellerUtility.DefaultThreatPointsNow(map);
            List<FleetMissionOption> options = Props.missions.Where(o => o?.quest != null && o.weight > 0f).ToList();

            List<FleetMissionOption> fitting = options.Where(o => points >= o.quest.rootMinPoints).ToList();
            while (fitting.TryRandomElementByWeight(o => o.weight, out FleetMissionOption option))
            {
                fitting.Remove(option);
                if (TryIssue(option, points, map, fleet))
                {
                    return true;
                }
            }

            foreach (FleetMissionOption option in options
                .Where(o => points < o.quest.rootMinPoints)
                .OrderBy(o => o.quest.rootMinPoints)
                .ThenBy(o => Rand.Value))
            {
                if (TryIssue(option, option.quest.rootMinPoints, map, fleet))
                {
                    return true;
                }
            }
            return false;
        }

        private bool TryIssue(FleetMissionOption option, float points, Map map, Faction fleet)
        {
            Slate slate = new Slate();
            slate.Set("points", points);
            if (option.leaderAsks && fleet.leader != null && !fleet.leader.Dead)
            {
                slate.Set("asker", fleet.leader);
            }
            if (!option.quest.CanRun(slate, map))
            {
                return false;
            }

            Quest quest = QuestUtility.GenerateQuestAndMakeAvailable(option.quest, slate);
            if (quest == null)
            {
                return false;
            }

            MarkAsFleetMission(quest, fleet);
            mission = quest;
            SendMissionLetter(quest, fleet);
            return true;
        }

        /// <summary>
        /// Lists the fleet among the quest's factions and adds the terms to its description.
        /// QuestNode_GetPawn only records the asker's faction when it picks the asker itself, not when it
        /// keeps one from the slate.
        /// </summary>
        private void MarkAsFleetMission(Quest quest, Faction fleet)
        {
            if (!quest.InvolvedFactions.Contains(fleet))
            {
                QuestPart_InvolvedFactions part = new QuestPart_InvolvedFactions();
                part.factions.Add(fleet);
                quest.AddPart(part);
            }
            quest.description += "\n\n" + TermsText(fleet);
        }

        private TaggedString TermsText(Faction fleet)
        {
            return "DMST_FleetMissionTerms".Translate(
                fleet.Named("FLEET"),
                (-Props.declinedGoodwill).Named("DECLINED"),
                (-Props.failedGoodwill).Named("FAILED"));
        }

        /// <summary>Vanilla's new-quest letter (QuestUtility.SendLetterQuestAvailable), worded as orders from the fleet.</summary>
        private void SendMissionLetter(Quest quest, Faction fleet)
        {
            TaggedString text = "DMST_FleetMissionLetterText".Translate(fleet.Named("FLEET"), quest.name.Named("QUEST"));
            if (!quest.initiallyAccepted && quest.TicksUntilExpiry >= 0)
            {
                text += "\n\n" + "LetterQuestRequiresAcceptance".Translate(
                    quest.TicksUntilExpiry.ToStringTicksToPeriod(allowSeconds: false, shortForm: false, canUseDecimals: false));
            }
            text += "\n\n" + TermsText(fleet);

            ChoiceLetter letter = LetterMaker.MakeLetter(
                "DMST_FleetMissionLetterLabel".Translate(quest.name.Named("QUEST")),
                text,
                quest.root?.questAvailableLetterDef ?? IncidentDefOf.GiveQuest_Random.letterDef,
                LookTargets.Invalid,
                fleet,
                quest,
                null);
            letter.title = quest.name;
            Find.LetterStack.ReceiveLetter(letter);
        }

        /// <summary>Settles the current mission once the player has declined, failed or finished it.</summary>
        private void CheckMission()
        {
            if (mission == null)
            {
                return;
            }

            Quest quest = mission;
            switch (quest.State)
            {
                case QuestState.NotYetAccepted:
                    if (quest.dismissed)
                    {
                        mission = null;
                        ChangeGoodwill(Props.declinedGoodwill, Props.declinedEvent);
                        quest.End(QuestEndOutcome.Fail, sendLetter: false, playSound: false);
                    }
                    return;

                case QuestState.Ongoing:
                    return;

                case QuestState.EndedOfferExpired:
                    ChangeGoodwill(Props.declinedGoodwill, Props.declinedEvent);
                    break;

                case QuestState.EndedFailed:
                    // A quest that broke down before it was ever accepted is nobody's failure.
                    if (quest.EverAccepted)
                    {
                        ChangeGoodwill(Props.failedGoodwill, Props.failedEvent);
                    }
                    break;
            }
            mission = null;
        }

        private void ChangeGoodwill(int change, HistoryEventDef reason)
        {
            Faction fleet = Fleet;
            if (change == 0 || fleet == null || fleet.defeated || fleet.HostileTo(Faction.OfPlayer))
            {
                return;
            }
            fleet.TryAffectGoodwillWith(Faction.OfPlayer, change, canSendMessage: true, canSendHostilityLetter: true, reason: reason);
        }
    }
}
