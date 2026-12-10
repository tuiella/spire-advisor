// Compiled only for the stable-branch build (Sts2Target=111, game v0.111.1).
// Members that the shared sources read but v0.111.1 does not have. Each one answers the way that game version
// behaves: features it lacks report "absent", and state it does not expose is rebuilt from what it does expose.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.FoolArrows;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Dread;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireAdvisor.Compat111;

internal static class Compat
{
    private static readonly List<ArrowSlot> s_noArrows = new();

    // ---- enum members added after v0.111.1: values no v0.111.1 object can carry ----
    extension(CardTag)
    {
        public static CardTag Shoot => (CardTag)1001;
        public static CardTag Wah => (CardTag)1002;
        public static CardTag Cho => (CardTag)1003;
        public static CardTag Ki => (CardTag)1004;
    }

    extension(ValueProp)
    {
        public static ValueProp FromArrow => (ValueProp)(1 << 20);
    }

    extension(GameMode)
    {
        public static GameMode Dread => (GameMode)1001;
    }

    // ---- run / combat state ----
    extension(RunManager rm)
    {
        public bool HasRunEnded => RunStateTracker.HasRunEnded(rm);
        public bool IsChangingRooms => RunStateTracker.IsChangingRooms;
        public bool IsPotionUseLocked => RunStateTracker.IsChangingRooms || CombatManager.Instance.IsStarting;
        public MerchantSynchronizer MerchantSynchronizer => MerchantSynchronizer.Instance;
    }

    extension(CombatManager cm)
    {
        // Hook.IterateCombatHookListeners in v0.111.1 tests exactly this.
        public bool ShouldSkipCombatEffect => cm.IsOverOrEnding && !cm.IsStarting;
        // v0.111.1 UndoReadyToEndTurn has no restriction.
        public bool CanUnEndTurn(Player player) => true;
    }

    extension(RunState run)
    {
        public DominionModel? Dominion => null;
    }

    extension(CombatState cs)
    {
        public DominionModel? Dominion => null;
    }

    extension(AbstractModel m)
    {
        public decimal ModifyDamageMultiplicativeLate(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay) => 1m;
    }

    extension(EnchantmentModel e)
    {
        public bool GainsBlock => false;
    }

    extension(PlayerCombatState pcs)
    {
        public List<ArrowSlot> _arrows => s_noArrows;
    }

    extension(ExtraPlayerFields f)
    {
        public bool IsPlayingRotatingCharacter => false;
    }

    extension(PlayerChoiceContext ctx)
    {
        // v0.114 gives game-action contexts an action type; the shared code only asks whether there is one.
        public int? GameActionType => ctx is GameActionPlayerChoiceContext ? 0 : null;
    }

    // ---- shop ----
    extension(MerchantInventory inv)
    {
        public bool _purchaseInFlight => false;
    }

    extension(LordsParasol p)
    {
        public Task? LastPurchaseEverythingTask => null;
    }

    // ---- screens ----
    extension(NChooseABundleSelectionScreen s)
    {
        public bool _canSkip => false;
        public NButton? _skipButton => null;
    }

    extension(NTreasureRoom room)
    {
        /// <summary>v0.114's <c>_proceedButtonState == Proceed</c>: the relic picking is over and the button says "Proceed".</summary>
        public bool ProceedIsReady => room._hasChestBeenOpened && !room._isRelicCollectionOpen && room._proceedButton.IsEnabled && !room._proceedButton.IsSkip;
    }

    extension(NCardGrid grid)
    {
        public IReadOnlyList<CardModel> SortedCards => grid._cards;
    }

    extension(NTreasureRoomRelicCollection c)
    {
        public List<NTreasureRoomRelicHolder> HoldersInUse => c._holdersInUse;
    }

    extension(NPotionContainer c)
    {
        public List<NPotionHolder> Holders => c._holders;
    }

    extension(NTopBar bar)
    {
        public Container? RightContainer => bar.GetNodeOrNull<Container>("RightAlignedStuff") ?? bar.Pause?.GetParent() as Container;
    }

    extension(NSingleplayerSubmenu m)
    {
        public NSubmenuButton? _dreadButton => null;
    }

    extension(NHotkeyManager hk)
    {
        public void PushHotkeyPressedBinding(string hotkey, Node owner, Action action) => hk.PushHotkeyPressedBinding(hotkey, action);
        public void RemoveHotkeyPressedBinding(string hotkey, Node owner, Action action) => hk.RemoveHotkeyPressedBinding(hotkey, action);
        public void PushHotkeyReleasedBinding(string hotkey, Node owner, Action action) => hk.PushHotkeyReleasedBinding(hotkey, action);
        public void RemoveHotkeyReleasedBinding(string hotkey, Node owner, Action action) => hk.RemoveHotkeyReleasedBinding(hotkey, action);
    }

    // ---- damage preview ----
    extension(CreatureCmd)
    {
        /// <summary>
        /// v0.114 added a dry run of the damage pipeline. This repeats the v0.111.1 pipeline (CreatureCmd.Damage) without
        /// touching the creature: block, then the two HP-loss hook phases around the Osty redirect.
        /// </summary>
        public static List<DamageResult> GetDamageResultsPreview(IRunState runState, ICombatState? combatState, Creature target, decimal damage, ValueProp props, Creature? dealer, CardModel cardSource)
        {
            decimal blocked = props.HasFlag(ValueProp.Unblockable) ? 0m : Math.Min(target.Block, damage);
            decimal unblocked = Hook.ModifyHpLost(runState, combatState, target, Math.Max(damage - blocked, 0m), props, dealer, cardSource, HpLossHookPhase.BeforeOsty, out _);
            Creature receiver = combatState == null ? target : Hook.ModifyUnblockedDamageTarget(combatState, target, unblocked, props, dealer);
            unblocked = Hook.ModifyHpLost(runState, combatState, receiver, unblocked, props, dealer, cardSource, HpLossHookPhase.AfterOsty, out _);
            int loss = (int)Math.Clamp(unblocked, 0m, 999999999m);
            int hp = receiver.CurrentHp;
            bool killed = hp > 0 && loss >= hp;
            return new List<DamageResult>(1)
            {
                new DamageResult(receiver, props)
                {
                    BlockedDamage = (int)blocked,
                    UnblockedDamage = Math.Min(loss, hp),
                    WasTargetKilled = killed,
                    OverkillDamage = killed ? Math.Max(loss - hp, 0) : 0,
                }
            };
        }
    }
}

/// <summary>
/// v0.111.1 keeps no "changing rooms" or "run has ended" flag. Both are rebuilt by watching the methods that v0.114
/// sets those flags in.
/// </summary>
internal static class RunStateTracker
{
    private static int s_roomChanges;
    private static object? s_endedState;

    public static bool IsChangingRooms => s_roomChanges > 0;

    public static bool HasRunEnded(RunManager rm)
    {
        object? state = rm.State;
        return state != null && ReferenceEquals(state, s_endedState);
    }

    public static void Install(HarmonyLib.Harmony h)
    {
        var enter = new HarmonyLib.HarmonyMethod(typeof(RunStateTracker), nameof(EnterPrefix));
        var exit = new HarmonyLib.HarmonyMethod(typeof(RunStateTracker), nameof(ExitPostfix));
        foreach (string name in new[] { "EnterMapCoordInternal", "EnterRoomInternal", "EnterRoomWithoutExitingCurrentRoom" })
        {
            var m = HarmonyLib.AccessTools.Method(typeof(RunManager), name);
            if (m == null)
            {
                Log.Warn($"RunStateTracker: RunManager.{name} not found");
                continue;
            }
            h.Patch(m, prefix: enter, postfix: exit);
        }
        var ended = HarmonyLib.AccessTools.Method(typeof(RunManager), "OnEnded");
        if (ended != null)
        {
            h.Patch(ended, prefix: new HarmonyLib.HarmonyMethod(typeof(RunStateTracker), nameof(EndedPrefix)));
        }
        else
        {
            Log.Warn("RunStateTracker: RunManager.OnEnded not found");
        }
    }

    private static void EnterPrefix() => s_roomChanges++;

    private static void ExitPostfix(Task? __result)
    {
        if (__result == null || __result.IsCompleted)
        {
            Leave();
            return;
        }
        // Continuations of game tasks resume on the main thread; the counter is only ever touched there.
        __result.ContinueWith(_ => Callable.From(Leave).CallDeferred());
    }

    private static void Leave()
    {
        if (s_roomChanges > 0)
        {
            s_roomChanges--;
        }
    }

    private static void EndedPrefix(RunManager __instance) => s_endedState = __instance.State;
}
