using System;
using System.Reflection;
using KingArt.BattleLib;
namespace BepInEx { internal static class Paths { public static string PluginPath=>throw new NotSupportedException(); } }
namespace DoW4.ModKit.Core { internal static class FactionHooks { private static void PublishBattleClones(string at){} } }
namespace HarmonyLib
{
    internal class Harmony
    {
        internal int Hooks;
        public void Patch(MethodInfo m,HarmonyMethod postfix)
        {
            if(m.Name!="PublishBattleClones")throw new InvalidOperationException("unknown patch target");
            Hooks++;
        }
    }
    internal class HarmonyMethod { public int priority=0;public HarmonyMethod(Type t,string name){} }
    internal static class Priority { public const int Last=0; }
}
namespace KingArt.BattleLib.Config { internal enum Faction{SpaceMarine=1,Other=2,Ultramarines=7} }
namespace KingArt.BattleLib.Factions { internal enum BattleSlotId { None=0 } }
namespace KingArt.BattleLib
{
    internal class Battle { public static Battle? Instance=>null;public bool _isMultiplayerGame=false; }
}
namespace KingArt.BattleLib.Data
{
    using KingArt.BattleLib.Config;
    internal class UnitSimulationData
    {
        internal static readonly UnitSimulationData Live=new();
        public Faction Faction=Faction.SpaceMarine;
        public string Identifier="unit_spm_intercessor_boltrifle_default";
        internal static bool TryGetEntry(string id,out UnitSimulationData r){r=Live;return id==Live.Identifier;}
    }
    internal class StructureSimulationData
    {
        internal static readonly StructureSimulationData Live=new();
        public Faction Faction=Faction.SpaceMarine;
        public string Identifier="bdg_spm_hq_s1";
        internal static bool TryGetEntry(string id,out StructureSimulationData r){r=Live;return id==Live.Identifier;}
    }
}
namespace Ultramar
{
    internal static class Plugin {}
    internal static class Host { public static void Published(Battle b){} }
    internal static class V2Kit
    {
        internal static bool Ready;
        internal static void Arm(HarmonyLib.Harmony h,Action<string> l,Action<string> w,Action<Assembly> callback)=>callback(typeof(V2Kit).Assembly);
        internal static void Stop()=>Ready=false;
    }
    internal static partial class V2Heroes
    {
        internal static bool Ready;
        internal static bool EnsureRegistered()=>Ready;
        internal static int Installed;
        internal static void Install(Assembly k,HarmonyLib.Harmony h,Action<string> l,Action<string> w)=>Installed++;
        internal static void Stop()=>Ready=false;
    }
    internal static class V2AiSlots
    {
        internal static int Installed;
        public static void Install(Assembly k,HarmonyLib.Harmony h,Action<string> l,Action<string> w)=>Installed++;
    }
    internal static class ChapterPortraits
    {
        internal static void Install(HarmonyLib.Harmony h,Action<string> l,Action<string> w){}
        internal static void Stop(){}
    }
    internal static class SkirmishChapter {internal static void Forget(){}}
    internal static partial class Promotions
    {
        internal static bool Paid,Installed;
        internal static bool HasEntitlement(Context c,int id,KingArt.BattleLib.Factions.BattleSlotId side,string rule)=>
            Paid && (int)side==c.ChapterSlot && rule=="upg_um_victrix";
        internal static bool? InstalledInBattle(Context c,int id,int side,string rule)=>
            Installed && side==c.ChapterSlot && rule=="upg_um_victrix";
    }
    internal static class GuardArtwork
    {
        internal static void Install(HarmonyLib.Harmony h,Action<string> l,Action<string> w){}
        internal static void Stop(){}
    }
    internal static class MacraggeGuard
    {
        internal static int Begins;
        internal static void Install(HarmonyLib.Harmony h,Action<string> l,Action<string> w){}
        internal static void Begin(Context c)=>Begins++;
        internal static bool IsGuard(Context c,int entity)=>entity==721;
        internal static bool IsReserved(Context c,int entity)=>entity is 721 or 722;
    }
    internal static class ChapterProduction
    {
        public static void Install(HarmonyLib.Harmony h,Action<string> l,Action<string> w){}
        public static void Begin(Context c){}
    }
    internal static class V2HeroSkills { public static void Begin(Context c){} }
    internal static class V2Titles
    {
        internal static void Install(HarmonyLib.Harmony h,Action<string> l,Action<string> w){}
        internal static void Stop(){}
    }
}
