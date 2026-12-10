// Compiled only for the stable-branch build (Sts2Target=111, game v0.111.1).
// v0.111.1 has no Fool character, no Dread mode and none of the content added with them. These empty stand-ins let
// the shared sources compile unchanged: no instance of any of these types can exist in that game version, so every
// `x is Stub` test is false and every stub lookup finds nothing.
#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Rewards;

namespace MegaCrit.Sts2.Core.Entities.FoolArrows
{
    public enum ArrowStatus { Retrieved, Away }

    public abstract class ArrowSlot
    {
        public bool IsAvailable => false;
        public ArrowStatus Status => ArrowStatus.Retrieved;
    }
}

namespace MegaCrit.Sts2.Core.Commands
{
    public static class ArrowCmd
    {
        public static bool PlayerHasAnyArrows(Player player) => false;
        public static bool CreatureIsImpaledByArrow(Creature creature) => false;
    }

    public static class MelodyCmd
    {
        public static bool PlayedChoThisTurn(Player player) => false;
        public static bool PlayedKiThisTurn(Player player) => false;
        public static bool PlayedThisTurn(Player player, CardTag cardTag) => false;
    }
}

namespace MegaCrit.Sts2.Core.Localization.DynamicVars
{
    public abstract class HitCountVar : DynamicVar { protected HitCountVar() : base("", 0m) { } }
    public abstract class CalculatedHitCountVar : CalculatedVar { protected CalculatedHitCountVar() : base("") { } }
}

namespace MegaCrit.Sts2.Core.Models.Cards
{
    public abstract class Bounce : CardModel { protected Bounce() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class BowSmack : CardModel { protected BowSmack() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class ChoFirm : CardModel { protected ChoFirm() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class ChoKi : CardModel { protected ChoKi() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class ChoLimbs : CardModel { protected ChoLimbs() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Encore : CardModel { protected Encore() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class EpicRetrieval : CardModel { protected EpicRetrieval() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class HeavyShot : CardModel { protected HeavyShot() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Joy : CardModel { protected Joy() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Judgement : CardModel { protected Judgement() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Nail : CardModel { protected Nail() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Recall : CardModel { protected Recall() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class TheMoon : CardModel { protected TheMoon() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Uproot : CardModel { protected Uproot() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class WahBlast : CardModel { protected WahBlast() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
    public abstract class Wrest : CardModel { protected Wrest() : base(0, CardType.Skill, CardRarity.Common, TargetType.None, false) { } }
}

namespace MegaCrit.Sts2.Core.Models.Characters
{
    public abstract class RotatingCharacter : CharacterModel { }
}

namespace MegaCrit.Sts2.Core.Models.Dread
{
    public abstract class DominionModel : AbstractModel { }
}

namespace MegaCrit.Sts2.Core.Models.Dread.Dominions
{
    public abstract class AeonglassDominion : DominionModel { }
    public abstract class CeremonialBeastDominion : DominionModel { }
    public abstract class InsatiableDominion : DominionModel { }
    public abstract class KaiserCrabDominion : DominionModel { }
    public abstract class KinDominion : DominionModel { }
    public abstract class KnowledgeDemonDominion : DominionModel { }
    public abstract class LagavulinMatriarchDominion : DominionModel { }
    public abstract class QueenDominion : DominionModel { }
    public abstract class SoulFyshDominion : DominionModel { }
    public abstract class TestSubjectDominion : DominionModel { }
    public abstract class VantomDominion : DominionModel { }
    public abstract class WaterfallGiantDominion : DominionModel { }
}

namespace MegaCrit.Sts2.Core.Models.Events
{
    public abstract class ThermaeNonupeipe : EventModel { public RelicModel? _drinkRelic; }
    public abstract class WuppyInTrouble : EventModel { }
}

namespace MegaCrit.Sts2.Core.Models.Potions
{
    public abstract class BottledSong : PotionModel { }
    public abstract class CrystallineEuphoria : PotionModel { }
    public abstract class PrecisionPotion : PotionModel { }
}

namespace MegaCrit.Sts2.Core.Models.Powers
{
    public abstract class AimPower : PowerModel { }
    public abstract class CompostPower : PowerModel { }
    public abstract class ExplosivePower : PowerModel { }
    public abstract class GodByrdPower : PowerModel { }
    public abstract class QuietusPower : PowerModel { }
    public abstract class StretchPower : PowerModel { }
    public abstract class ImpaledPower : PowerModel
    {
        public IReadOnlyList<MegaCrit.Sts2.Core.Entities.FoolArrows.ArrowSlot> Arrows => Array.Empty<MegaCrit.Sts2.Core.Entities.FoolArrows.ArrowSlot>();
        public int HitCounter => 0;
    }
    public abstract class YahPower : PowerModel
    {
        public class Data { public bool triggeredThisTurn; }
    }
}

namespace MegaCrit.Sts2.Core.Models.Relics
{
    public abstract class ConductorsBaton : RelicModel { public bool _triggeredThisTurn; }
    public abstract class ObsidianVice : RelicModel { }
}

namespace MegaCrit.Sts2.Core.Multiplayer.Game
{
    /// <summary>v0.111.1 has no shop synchronizer: the open merchant room owns the inventories and a purchase goes straight to the entry.</summary>
    public sealed class MerchantSynchronizer
    {
        public static readonly MerchantSynchronizer Instance = new();

        public MerchantInventory GetInventoryFor(Player player)
        {
            MegaCrit.Sts2.Core.Rooms.MerchantRoom? room = MegaCrit.Sts2.Core.Runs.RunManager.Instance?.State?.CurrentRoom as MegaCrit.Sts2.Core.Rooms.MerchantRoom;
            if (room != null)
            {
                foreach (MerchantInventory inv in room.Inventories)
                {
                    if (ReferenceEquals(inv.Player, player))
                    {
                        return inv;
                    }
                }
            }
            return (room != null && room.Inventories.Count > 0 ? room.GetLocalInventory() : null)!;
        }

        public Task<bool> PurchaseLocalEntry(MerchantEntry entry)
        {
            Player? me = MegaCrit.Sts2.Core.Context.LocalContext.GetMe(MegaCrit.Sts2.Core.Runs.RunManager.Instance?.State);
            return entry.OnTryPurchaseWrapper(me != null ? GetInventoryFor(me) : null);
        }
    }
}

namespace MegaCrit.Sts2.Core.Rewards
{
    public abstract class CardUpgradeReward : Reward { protected CardUpgradeReward(Player p) : base(p) { } }
}

namespace MegaCrit.Sts2.Core.Nodes.Screens.Dread
{
    public abstract class NDreadBeginRotationTickbox : NTickbox { }
    public abstract class NDreadDisclaimerConfirmButton : NButton { }
    public abstract class NDreadInfoDisclaimer : Godot.Control
    {
        public NDreadDisclaimerConfirmButton? _confirmButton;
    }
    public abstract class NDreadScreen : NSubmenu
    {
        public Godot.Control? _charButtonContainer;
        public bool _doingChainAnimation;
        public NButton? _embarkButton;
        public object? _lobby;
        public MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectButton? _rotatingCharacterButton;
        public MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectButton? _selectedButton;
        public NDreadBeginRotationTickbox? _startRotationTickbox;
        public List<MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectButton> _charSelectButtons = new();
    }
}
