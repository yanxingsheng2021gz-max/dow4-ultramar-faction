using KingArt.BattleLib.Config;

namespace Ultramar;

// Faction 7 is a lobby choice only. A stock data type is not evidence of local ownership.
internal static class FactionScope
{
    internal const int Slot=7;
    internal static bool IsTarget(Faction? faction)=>faction==Faction.SpaceMarine;
}
