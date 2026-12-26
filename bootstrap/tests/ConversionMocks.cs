#nullable disable
using System;
using System.Collections.Generic;
using System.Reflection;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Factions;
using Assets.Code;
using Assets.Code.GameSetup;

namespace HarmonyLib
{
    public sealed class HarmonyMethod
    {
        public MethodInfo PatchMethod;
        public string owner="local";
        public int priority;
        public HarmonyMethod(MethodInfo m){PatchMethod=m;}
        public HarmonyMethod(Type t,string n):this(t.GetMethod(n,BindingFlags.Static|BindingFlags.NonPublic)){}
    }
    internal static class Priority{internal const int First=800,Last=0,Low=200;}
    public sealed class PatchSet
    {
        public List<HarmonyMethod> Prefixes=new(),Postfixes=new();
    }
    public sealed class Harmony
    {
        public string Id="local";
        public static Dictionary<MethodInfo,PatchSet> Entries=new();
        public static PatchSet GetPatchInfo(MethodInfo m)=>Entries.GetValueOrDefault(m);
        public void Patch(MethodInfo m,HarmonyMethod prefix=null,HarmonyMethod postfix=null)
        {
            var set=Entries[m]=new PatchSet();
            if(prefix!=null)set.Prefixes.Add(prefix);
            if(postfix!=null)set.Postfixes.Add(postfix);
        }
        public static bool Invoke(object owner,BattleSlotId side,int id)
        {
            var m=owner.GetType().GetMethod("Execute");
            var callback=Entries[m].Prefixes[0].PatchMethod;
            return (bool)callback.Invoke(null,new object[]{owner,side,id});
        }
    }
}
namespace Il2CppSystem.Collections.Generic
{
    public class List<T>:System.Collections.Generic.List<T>{public IntPtr Pointer=new Native().Pointer;}
}
namespace KingArt.BattleLib.Config
{
    [Flags] public enum ScenarioModes{Singleplayer=1,Multiplayer=2,Campaign=4,Skirmish=8,Implicit=128}
    public enum Faction{SpaceMarine=1,Other=2,Private=7}
    public enum FactionFlags{None=0}
    public class BattleSlotConfig:Native
    {
        public BattleSlotId BattleSlotId;
        public FactionFlags AvailableFactions;
    }
    public class OperatorConfig:Native{public int Id;public BattleSlotId BattleSlotId;}
    public class OperatorsConfig{public int LocalPlayerId;public List<OperatorConfig> Operators=new();}
    public class BattleSetup:Native
    {
        public List<Slot> Slots=new();
        public OperatorsConfig OperatorsConfig=new();
        public ScenarioModes ScenarioModes=ScenarioModes.Singleplayer|ScenarioModes.Skirmish;
        public sealed class Slot:Native
        {
            public BattleSlotId BattleSlotId;
            public OperatorConfigs.AIType AIType;
            public Faction ChosenFaction;
            public int ChosenTeam=1;
            public string SetSchemeIdentifier="",SubFactionOverride="";
            public Il2CppSystem.Collections.Generic.List<string> ChosenHeroIdentifiers=new();
        }
    }
}
namespace KingArt.BattleLib.Config.OperatorConfigs
{
    public enum AIType{None=0,Skirmish=1,Campaign=2}
    public class HumanOperatorConfig:OperatorConfig{}
    public class AIOperatorConfig:OperatorConfig{public AIType AIType=AIType.Skirmish;}
}
namespace KingArt.BattleLib.Factions
{
    public enum BattleSlotId{Local=1,Ai=3,Foreign=4}
}
public class Native
{
    static int counter;
    public IntPtr Pointer=(IntPtr)(++counter);
    public T TryCast<T>() where T:class=>this as T;
}
namespace Assets.Code.GameSetup
{
    public class GameSetupSlot
    {
        public BattleSlotConfig DefaultConfig;
        public bool IsOccupiedByLocalPlayer, IsOccupiedByAI, IsFree;
    }
    public class GameSetupConfig:Native
    {
        public bool IsMultiplayer;
        public GameSetupType SetupType=GameSetupType.Skirmish;
        public List<GameSetupSlot> SetupSlots=new();
    }
}
namespace Assets.Code
{
    public enum GameSetupType{Skirmish,Other}
    public class GameSetupService
    {
        public GameSetupSlot LocalSetupSlot;
        public GameSetupConfig CurrentSetup;
    }
}
namespace DoW4.ModKit.Gate
{
    public static class SkirmishSetupGate
    {
        public static bool Armed=true;
        public static GameSetupService _service;
        internal static bool IsLocalHumanConfig(BattleSlotConfig slot,out GameSetupConfig config,out string why)
        {config=_service.CurrentSetup;why="mock";return Armed&&_service.LocalSetupSlot.DefaultConfig==slot;}
        internal static void OnBattleSetup(GameSetupConfig config,BattleSetup setup){}
    }
}
namespace DoW4.ModKit.Data
{
    public static class Factions
    {
        internal static void AugmentPicker(BattleSlotConfig slot,Il2CppSystem.Collections.Generic.List<Faction> result){}
    }
}
namespace Ultramar
{
    internal static class V2Pack {internal const int Slot=7;}
    internal static class V2Status
    {
        internal static bool PackReady=true;
        internal static int Mode;
        internal static int ConquestMode()=>Mode;
        internal static Dictionary<string,string> Sources=new();
        internal static string SourceOf(string key)=>Sources.GetValueOrDefault(key);
    }
}
