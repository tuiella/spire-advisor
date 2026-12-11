// Compiled only with Sts2Target=115. Game v0.115.0 renamed or reshaped a few members the shared source (written for
// v0.114.0) uses; these extension members keep the old spellings working so the shared source stays unchanged.
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireAdvisor.Compat115;

internal static class Compat
{
    extension(CreatureCmd)
    {
        /// <summary>v0.115.0 added a <c>DamagePreviewTiming</c> argument; card and attack previews are "Immediate".</summary>
        public static List<DamageResult> GetDamageResultsPreview(IRunState runState, ICombatState? combatState, Creature target, decimal damage, ValueProp props, Creature? dealer, CardModel cardSource)
            => CreatureCmd.GetDamageResultsPreview(runState, combatState, target, damage, props, dealer, cardSource, DamagePreviewTiming.Immediate);
    }

    extension(MelodyCmd)
    {
        // v0.115.0: melodies are held until all three are completed instead of being "played this turn".
        public static bool PlayedThisTurn(Player player, CardTag cardTag) => MelodyCmd.HasMelody(player, cardTag);
        public static bool PlayedChoThisTurn(Player player) => MelodyCmd.HasChoMelody(player);
        public static bool PlayedKiThisTurn(Player player) => MelodyCmd.HasKiMelody(player);
    }

    extension(ConductorsBaton baton)
    {
        /// <summary>v0.115.0 triggers once per completed set of three melodies; "already triggered" means the set
        /// that is complete right now has been paid out.</summary>
        public bool _triggeredThisTurn
        {
            get
            {
                Player? owner = baton.Owner;
                if (owner == null)
                    return false;
                int? completion = MelodyCmd.AllMelodiesCompletion(owner);
                return completion.HasValue && baton._triggeredCompletions.Contains(completion.Value);
            }
        }
    }
}
