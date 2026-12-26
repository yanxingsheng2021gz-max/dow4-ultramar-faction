#nullable disable
using System;
using System.Collections.Generic;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Conditions;
using KingArt.Data;
using KingArt.ListWrapper;

namespace BepInEx
{
    internal static class Paths {internal static string PluginPath=>@"C:\Fixture\BepInEx\plugins";}
}
namespace HarmonyLib
{
    internal static class Priority {internal const int Last=0;}
    internal sealed class HarmonyMethod
    {
        internal MethodInfo Method;
        internal int priority;
        internal string[] after;
        internal HarmonyMethod(MethodInfo m)=>Method=m;
    }
    internal static class AccessTools
    {
        internal static MethodInfo Method(Type t,string method,Type[] args)=>t.GetMethod(method,args);
    }
    internal sealed class Harmony
    {
        internal Dictionary<string,HarmonyMethod> Hooks=new();
        internal void Patch(MethodInfo method,HarmonyMethod prefix=null,HarmonyMethod postfix=null)=>
            Hooks.Add(method.Name,prefix??postfix);
        internal void Run(string name,params object[] args)=>Hooks[name].Method.Invoke(null,args);
    }
}
namespace Il2CppInterop.Runtime.InteropTypes
{
    internal class Il2CppObjectBase
    {
        private static readonly Dictionary<IntPtr,Il2CppObjectBase> registry=new();
        internal IntPtr Pointer;
        internal Il2CppObjectBase(){Pointer=(IntPtr)(registry.Count+1);registry.Add(Pointer,this);}
        internal Il2CppObjectBase(IntPtr alias){Pointer=alias;}
        internal T TryCast<T>() where T:class=>registry[Pointer] as T;
        internal T Cast<T>() where T:class=>(T)(object)registry[Pointer];
        internal Il2CppObjectBase Fork()
        {
            var obj=(Il2CppObjectBase)MemberwiseClone();
            obj.Pointer=(IntPtr)(registry.Count+1);registry.Add(obj.Pointer,obj);return obj;
        }
    }
}
namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    internal class Il2CppReferenceArray<T>:Il2CppObjectBase
    {
        private T[] rows;
        internal Il2CppReferenceArray(int n)=>rows=new T[n];
        internal int Length=>rows.Length;
        internal T this[int i]{get=>rows[i];set=>rows[i]=value;}
    }
}
namespace Il2CppSystem.Collections.Generic
{
    internal sealed class List<T>:Il2CppObjectBase
    {
        private readonly System.Collections.Generic.List<T> data=new();
        internal void Add(T item)=>data.Add(item);
        internal int Count=>data.Count;
        internal T this[int i]=>data[i];
    }
}
namespace UnityEngine
{
    internal enum HideFlags {DontUnloadUnusedAsset}
    internal class Object:Il2CppObjectBase
    {
        internal string name;
        internal HideFlags hideFlags;
        internal static Object Instantiate(Object o)=>(Object)o.Fork();
        internal static void Destroy(Object o)=>o.name="released";
    }
}
namespace KingArt.BattleLib.Config
{
    internal enum Faction {SpaceMarine=1,Ork=2}
    [Flags]internal enum ScenarioModes {Singleplayer=1,Multiplayer=2,Campaign=4,Skirmish=8,Implicit=int.MinValue}
    internal sealed class BattleSetup
    {
        internal class Slot
        {
            internal int BattleSlotId=1;
            internal int ChosenTeam=1;
            internal Faction ChosenFaction=(Faction)7;
            internal Il2CppSystem.Collections.Generic.List<string> ChosenHeroIdentifiers=new();
        }
        internal ScenarioModes ScenarioModes=ScenarioModes.Skirmish|ScenarioModes.Singleplayer;
        internal List<Slot> Slots=new();
    }
    internal sealed class ScenarioConfig
    {
        internal Dictionary<Faction,Il2CppSystem.Collections.Generic.List<string>> FactionsAvailableHeroes=new();
    }
}
namespace KingArt.BattleLib.Data
{
    internal class AbstractSystemData:Il2CppObjectBase
    {
        internal string OwnerIdentifier;
        internal AbstractSystemData(){}
        internal AbstractSystemData(IntPtr p):base(p){}
    }
    internal class AbstractSimulationData<T>:Il2CppObjectBase where T:AbstractSimulationData<T>
    {
        internal static Dictionary<string,T> DataByName=new();
        internal sealed class Sorted {internal List<T> Writable=new();}
        internal static Sorted SortedData=new();
        internal static bool TryGetEntry(string id,out T entry)=>DataByName.TryGetValue(id,out entry);
        internal static bool HasEntry(string id)=>DataByName.ContainsKey(id);
        internal Il2CppSystem.Collections.Generic.List<AbstractSystemData> SystemData=new();
        internal string Identifier;
        internal void Register(string id){
            Identifier=id;
            DataByName.Add(id,(T)this);
            SortedData.Writable.Add((T)this);
            for(int i=0;i<SystemData.Count;i++){
                var part=SystemData[i].TryCast<AbstractSystemData>();
                part.OwnerIdentifier=id;
            }
            if(id==DoW4.ModKit.Data.ComponentEntry.ThrowFor)throw new InvalidOperationException("fault after publish");
        }
    }
    internal sealed class UnitSimulationData:AbstractSimulationData<UnitSimulationData>
    {
        internal Faction Faction=Faction.SpaceMarine;
        internal bool IsHeroUnit=true;
        internal float RequisitionUpkeep=0;
    }
    internal sealed class HeroSimulationData:AbstractSystemData
    {
        internal bool RevivingAllowed=true;
        internal float ReviveTime=10,ReviveRadius=10;
    }
    internal sealed class UnitBuildOptionSimulationData:AbstractSystemData
    {
        internal bool SpawnsBuildingInsteadOfUnit=false;
        internal string UnitIdentifier;
        internal object _cachedCombinedBuildCost=new();
        internal int Cost;
        internal Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<AbstractConditionData> Conditions;
    }
}
namespace KingArt.BattleLib.Data.Conditions
{
    internal abstract class AbstractConditionData:Il2CppObjectBase {internal bool Inverse=false;}
    internal sealed class IsHeroUnspawnedSimulationData:AbstractConditionData {internal string UnitIdentifier;}
    internal sealed class HasResearchFulfilledConfigSimulationData:AbstractConditionData {}
}
namespace KingArt.ListWrapper
{
    internal sealed class SystemDataList:Il2CppObjectBase
    {
        private readonly List<IAbstractSystemData> data=new();
        internal void Add(IAbstractSystemData item)=>data.Add(item);
        internal int Count=>data.Count;
        internal IAbstractSystemData this[int i]=>data[i];
    }
    internal sealed class ConditionDataList:Il2CppObjectBase
    {
        internal Il2CppSystem.Collections.Generic.List<AbstractConditionConfigData> _list=new();
    }
}
namespace KingArt.Data
{
    internal class AbstractScriptableData<T>:UnityEngine.Object
    {
        internal static Dictionary<string,T> DataByName=new();
        internal static bool TryGetData(string id,out T entry)=>DataByName.TryGetValue(id,out entry);
    }
    internal sealed class UnitData:AbstractScriptableData<UnitData>
    {
        internal UnitSimulationData SimulationData;
        internal SystemDataList UnitySystemData=new();
        internal string Identifier,DisplayName;
        internal Faction Faction=>SimulationData.Faction;
    }
    internal sealed class StructureData:AbstractScriptableData<StructureData>
    {
        internal UnitSimulationData SimulationData=new();
        internal SystemDataList UnitySystemData=new();
        internal string Identifier;
    }
    internal sealed class IAbstractSystemData:Il2CppObjectBase{internal IAbstractSystemData(IntPtr pointer):base(pointer){}}
    internal sealed class HeroData:Il2CppObjectBase{public HeroSimulationData SimulationData {get;set;}=new();}
    internal class PassivePart:Il2CppObjectBase{public AbstractSystemData SimulationData {get;set;}=new();}
    internal sealed class ReviverData:PassivePart{}
    internal sealed class UpgradeSlotsData:PassivePart{}
    internal sealed class UIEntityData:PassivePart{public string Title="original";}
    internal class UnitBuildOptionData:Il2CppObjectBase{
        internal UnitBuildOptionSimulationData SimulationData;
        internal UnitData Unit;
        internal string Id;
        internal ConditionDataList Conditions=new();
    }
    internal abstract class AbstractConditionConfigData:Il2CppObjectBase
    {
        internal abstract AbstractConditionData AbstractSimulationData {get;}
    }
    internal sealed class IsHeroUnspawnedConditionData:AbstractConditionConfigData{
        internal IsHeroUnspawnedSimulationData SimulationData;
        internal UnitData HeroUnit;
        internal override AbstractConditionData AbstractSimulationData=>SimulationData;
    }
    internal sealed class HasResearchFulfilledConfigData:AbstractConditionConfigData{
        internal HasResearchFulfilledConfigSimulationData SimulationData;
        internal override AbstractConditionData AbstractSimulationData=>SimulationData;
    }
}
namespace KingArt.Localization.Internal.Text
{
    internal sealed class LocalizationTextManager{
        public string LocalizeString(string key,string fallback,bool flag)=>fallback;
        public bool HasKey(string key,bool flag)=>false;
    }
}
namespace DoW4.ModKit.Data
{
    internal static class Factions
    {
        internal static void MakeSelectable(Faction faction,IEnumerable<string> selected,string id){}
        internal static string EnsureHeroes(ScenarioConfig s,object rule)=>"";
        internal class Rule {public Faction Faction=(Faction)7;}
    }
    internal static class StartingStructures{internal static bool Preflight(Faction f,out string reason){reason="";return true;}}
    internal static class RecruitLists
    {
        internal static List<UnitBuildOptionData> Prepare(string id,string path,bool publish)=>null;
        internal static bool DeclaresUnit(string id,string unit)=>false;
    }
    internal static class EffectTree
    {
        internal static Il2CppObjectBase AsRealType(Il2CppObjectBase o)=>o.TryCast<Il2CppObjectBase>();
        internal static Il2CppObjectBase CloneAs(Il2CppObjectBase o)=>o.Fork();
    }
    internal static class UnitClones{internal static void DropStarterTags(UnitSimulationData sim,string id){}}
    internal sealed class ComponentEntry
    {
        internal static string ThrowFor;
        internal static HashSet<IntPtr> Display=new();
        internal Il2CppObjectBase Target,Source;
        internal string Owner;
        internal ComponentEntry(Il2CppObjectBase copy,Il2CppObjectBase from,string index,string donor,string id){
            Target=copy;
            Source=from.TryCast<Il2CppObjectBase>();
            Owner=id;
            if(Source.Pointer==Target.Pointer || Source is AbstractSystemData s && s.OwnerIdentifier!=donor)
                throw new InvalidOperationException("donor alias or owner mismatch");
        }
        internal static Action SnapshotOwners(IEnumerable<ComponentEntry> entries,string donor,string key)=>()=>{
            foreach(var row in entries){
                if(row.Source is AbstractSystemData old && old.OwnerIdentifier!=donor)throw new InvalidOperationException("stock mutated");
                row.Verify();
            }
        };
        internal void Add(){if(!Display.Add(Target.Pointer))throw new InvalidOperationException("duplicate display");}
        internal void Remove()=>Display.Remove(Target.Pointer);
        internal void Verify(){
            if(Target is AbstractSystemData sim ? sim.OwnerIdentifier!=Owner : !Display.Contains(Target.Pointer))
                throw new InvalidOperationException("owner verification");
        }
    }
    internal sealed class UnitCloneStats
    {
        private readonly int cost;
        private readonly float? rate;
        internal UnitCloneStats(int? size,Dictionary<string,float> fees,float? time,float? hp,float? damage,int? pop,int? armor,float? upkeep){
            rate=upkeep;
            if(fees!=null)cost=(int)fees["Requisition"];
        }
        internal void Apply(string id,UnitSimulationData sim,UnitData card,bool publish,Stack<Action> undo)=>sim.RequisitionUpkeep=rate.Value;
        internal void ApplyRecruitCostTime(UnitBuildOptionSimulationData opt,UnitBuildOptionData card)=>opt.Cost=cost;
    }
}
namespace DoW4.ModKit.Visuals
{
    internal static class Texts{internal static void BindCloneUi(UIEntityData card,string donor,string id)=>card.Title=id;}
}
namespace Ultramar
{
    internal static class V2Kit {internal static bool Loading=true,Ready=true;}
    internal static class V2Status {
        internal static bool Chinese=false;
        internal static Rules Profile;
        internal static IReadOnlyDictionary<string,string> EnglishTitles,ChineseTitles;
    }
}
