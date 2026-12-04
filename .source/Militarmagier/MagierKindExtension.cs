using RimWorld;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Militarmagier
{
    /// <summary>
    /// Gives a generated pawn a psylink and a random set of Militärmagier spells. Replaces VPE's
    /// PawnKindAbilityExtension_Psycasts; applied by <see cref="Patch_PawnGenerator_GenerateNewPawnInternal"/>.
    /// </summary>
    public class MagierKindExtension : DefModExtension
    {
        /// <summary>Psylink level the pawn is brought up to. Also caps which spells it can cast.</summary>
        public int psylinkLevel = 1;

        /// <summary>Spell levels to draw from. Draws above <see cref="psylinkLevel"/> are dropped.</summary>
        public IntRange spellLevelRange = new IntRange(1, 1);

        /// <summary>How many spells to draw; capped by how many qualify.</summary>
        public IntRange spellCountRange = new IntRange(1, 1);

        /// <summary>Chance to carry a field manual for one of the spells this pawn knows.</summary>
        public float manualChance;

        /// <summary>
        /// Put on any of the kind's apparelRequired the apparel generator left out, where the pawn can
        /// wear it with what she has on. The generator's overlap test is stricter than the wear check: it
        /// compares every body-part group the two pieces touch, so the magier helmet (upper head) and the
        /// stealth mask (mouth, neck) both reach the full head and the generator never gives both, though
        /// a pawn can wear them together.
        /// </summary>
        public bool completeRequiredApparel;

        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string error in base.ConfigErrors())
            {
                yield return error;
            }
            if (spellLevelRange.max > psylinkLevel)
            {
                yield return "spellLevelRange max " + spellLevelRange.max + " is above psylinkLevel "
                    + psylinkLevel + "; those spells could be learned but never cast.";
            }
        }

        public void Apply(Pawn pawn)
        {
            // Adults only: the kit stands for years of training. A magier's newborn already gets the
            // stand-in kind (FemaleKindExtension); this covers babies and children generated any other way.
            if (pawn?.abilities == null || !pawn.DevelopmentalStage.Adult() || pawn.health?.hediffSet?.GetBrain() == null)
            {
                return;
            }

            GivePsylink(pawn);

            List<AbilityDef> candidates = DefDatabase<AbilityDef>.AllDefsListForReading
                .Where(def => def.HasModExtension<MagierSpellExtension>()
                    && def.level >= spellLevelRange.min
                    && def.level <= spellLevelRange.max
                    && def.level <= psylinkLevel
                    && pawn.abilities.GetAbility(def) == null)
                .ToList();

            int count = spellCountRange.RandomInRange;
            foreach (AbilityDef def in candidates.InRandomOrder().Take(count))
            {
                pawn.abilities.GainAbility(def);
            }

            if (manualChance > 0f && Rand.Chance(manualChance))
            {
                GiveManual(pawn);
            }

            if (completeRequiredApparel)
            {
                CompleteRequiredApparel(pawn);
            }
        }

        private static void CompleteRequiredApparel(Pawn pawn)
        {
            List<ThingDef> required = pawn.kindDef?.apparelRequired;
            if (required == null || pawn.apparel == null)
            {
                return;
            }
            foreach (ThingDef def in required)
            {
                if (def?.apparel == null
                    || pawn.apparel.WornApparel.Any(a => a.def == def)
                    || !def.apparel.PawnCanWear(pawn)
                    || !pawn.apparel.WornApparel.All(a => ApparelUtility.CanWearTogether(def, a.def, pawn.RaceProps.body)))
                {
                    continue;
                }
                Apparel apparel = (Apparel)ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
                PawnApparelGenerator.PostProcessApparel(apparel, pawn);
                pawn.apparel.Wear(apparel, dropReplacedApparel: false);
            }
        }

        /// <summary>
        /// Puts a field manual for one of the pawn's spells in their inventory.
        ///
        /// The quality is set here on purpose. A book only generates its title and spell when its
        /// quality is set, and pawn kind inventoryOptions never set one - a manual given that way
        /// would have no title.
        /// </summary>
        private static void GiveManual(Pawn pawn)
        {
            AbilityDef spell = pawn.abilities.abilities
                .Select(a => a.def)
                .Where(def => def.HasModExtension<MagierSpellExtension>())
                .RandomElementWithFallback();
            if (spell == null || pawn.inventory == null)
            {
                return;
            }

            Thing thing = ThingMaker.MakeThing(MilitarmagierDefOf.DMST_FieldManual);
            BookOutcomeDoer_MagierManual doer = (thing as Book)?.BookComp?.Doers
                .OfType<BookOutcomeDoer_MagierManual>()
                .FirstOrDefault();
            CompQuality quality = thing.TryGetComp<CompQuality>();
            if (doer == null || quality == null)
            {
                thing.Destroy();
                return;
            }

            doer.fixedSpell = spell;
            quality.SetQuality(QualityUtility.GenerateQualityTraderItem(), ArtGenerationContext.Outsider);
            pawn.inventory.innerContainer.TryAdd(thing);
        }

        /// <summary>
        /// Brings the pawn's psylink up to <see cref="psylinkLevel"/> without vanilla handing out a
        /// random psycast for every level gained - an enemy magier's kit is this path only.
        /// </summary>
        private void GivePsylink(Pawn pawn)
        {
            int current = pawn.GetPsylinkLevel();
            if (current >= psylinkLevel)
            {
                return;
            }

            Patch_Hediff_Psylink_TryGiveAbilityOfLevel.suppress = true;
            try
            {
                if (current == 0)
                {
                    // ChangePsylinkLevel on a pawn with no psylink installs level 1 and ignores the offset.
                    pawn.ChangePsylinkLevel(1, sendLetter: false);
                    current = 1;
                }
                if (psylinkLevel > current)
                {
                    pawn.ChangePsylinkLevel(psylinkLevel - current, sendLetter: false);
                }
            }
            finally
            {
                Patch_Hediff_Psylink_TryGiveAbilityOfLevel.suppress = false;
            }
        }
    }
}
