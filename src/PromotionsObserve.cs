using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Data.Conditions;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Upgrades;

namespace Ultramar;

// Postfixes only: no payment, validation or order method is invoked here.
internal static partial class Promotions
{
    private readonly record struct WatchedGate(IntPtr Pointer,string Id,string Building);
    private sealed class Diagnostics
    {
        internal readonly Dictionary<IntPtr,WatchedGate> Gates=new();
        internal readonly HashSet<string> Owned=new(StringComparer.Ordinal);
        internal readonly Dictionary<(int Side,string Id),bool> Last=new();
        internal readonly Action<string> Log;
        internal readonly Context Session;
        internal Diagnostics(List<WatchedGate> gates,Context c)
        {
            Session=c;
            Log=c.Logger;
            foreach(var gate in gates){ Gates[gate.Pointer]=gate; Owned.Add(gate.Id); }
        }
    }
    private static Diagnostics? diagnostics;
    static partial void RecordPayment(Context c,UpgradeProgressModel payment);
    private static void ObservePromotions(Context c,List<WatchedGate> gates)
    {
        var state=new Diagnostics(gates,c);
        void Hook(Type type,string method,string postfix,params Type[] args)
        {
            try
            {
                var m=type.GetMethod(method,BindingFlags.Instance|BindingFlags.DeclaredOnly|
                    BindingFlags.NonPublic|BindingFlags.Public,null,args,null)??throw new MissingMethodException(method);
                if(Harmony.GetPatchInfo(m)?.Postfixes.Any(x=>x.owner==c.Patches.Id)!=true)
                    c.Patches.Patch(m,postfix:new HarmonyMethod(typeof(Promotions),postfix));
                if(postfix==nameof(ReadReceipt) && Harmony.GetPatchInfo(m)?.Postfixes.Any(x=>x.owner==c.Patches.Id)!=true)
                    throw new InvalidOperationException("receipt observer not installed");
            }
            catch(Exception e) when(postfix==nameof(ReadReceipt))
            {
                throw new InvalidOperationException("Paid promotions require a working receipt observer",e);
            }
            catch(Exception e){c.Warn(Prefix+"observer "+postfix+" unavailable: "+e.GetBaseException().Message);}
        }
        Hook(typeof(UpgradeSystemActor),nameof(UpgradeSystemActor.HandleUpgradeStartedMessage),
             nameof(UpgradeBegan),typeof(UpgradeStartedMessage));
        Hook(typeof(UpgradeSystemActor),nameof(UpgradeSystemActor.HandleUpgradeFinishedMessage),
             nameof(UpgradeDone),typeof(UpgradeFinishedMessage));
        Hook(typeof(UpgradeProgressModel),nameof(UpgradeProgressModel.Setup),nameof(ReadReceipt),
             typeof(UpgradeProgressId),typeof(BattleSlotId),typeof(int),typeof(string),typeof(int),
             typeof(UpgradeOptionId),typeof(float),typeof(StartUpgradeType),typeof(ModifiedResourceCostSet));
        Hook(typeof(HasStructureConditionSimulationData),nameof(HasStructureConditionSimulationData.Validate),
             nameof(GateEvaluated),typeof(BattleSlotId),typeof(int));
        Hook(typeof(HasStructureConditionState),nameof(HasStructureConditionState.Validate),
             nameof(GateStateEvaluated),typeof(BattleSlotId),typeof(int));
        c.Undo(()=>Interlocked.CompareExchange(ref diagnostics,null,state));
        Volatile.Write(ref diagnostics,state);
    }

    private static void ReadReceipt(UpgradeProgressModel __instance)
    {
        try
        {
            var d=Volatile.Read(ref diagnostics);
            if(d==null || __instance==null || !d.Owned.Contains(__instance.UpgradeIdentifier))return;
            // Read the queue's own paid amounts. A price preview or a changing
            // wallet balance is not evidence of what this specific order cost.
            var costs=__instance.PaidResources?.ToArray();
            string paid="unknown";
            if(costs!=null && costs.Length is >0 and <=8)
            {
                var entries=new string[costs.Length];
                for(int i=0;i<entries.Length;i++)entries[i]=$"{costs[i].TypeOfResource}={costs[i].Amount}";
                paid=string.Join(",",entries);
            }
            d.Log($"{Prefix}receipt {__instance.UpgradeIdentifier} side={(int)__instance.BattleSlotId} "+
                $"entity={__instance.UpgradingEntityId} slot={__instance.UpgradeSlotId} "+
                $"progress={(int)__instance.UpgradeProgressModelId} paid=[{paid}] seconds={__instance.UpgradeTime}");
            RecordPayment(d.Session,__instance);
        }
        catch(Exception e){Volatile.Read(ref diagnostics)?.Log(Prefix+"receipt check: "+e.GetBaseException().Message);}
    }

    internal static string ReadVeterancy(Context c,int entity,out int rank)
    {
        rank=-1;
        try
        {
            if(entity<=0 || c.Battle._isMultiplayerGame)return "veterancy=?";
            var system=c.Battle._veterancySystem;
            if(system==null || !system.HasVeterancy(entity,out var id) ||
               !system.TryGetLevelAndExperience(id,out var level,out var xp,out var next))return "veterancy=?";
            rank=level;
            return FormattableString.Invariant($"veterancyId={(int)id} level={level} xp={xp:0.##} next={next:0.##}");
        }
        catch(Exception){return "veterancy=?";}
    }

    private static void UpgradeBegan(UpgradeStartedMessage __0)
    {
        try
        {
            var d=Volatile.Read(ref diagnostics);
            if(d==null || __0==null || !d.Owned.Contains(__0.UpgradeIdentifier))return;
            d.Log($"{Prefix}started {__0.UpgradeIdentifier} side={(int)__0.BattleSlotId} entity={__0.UpgradingEntityId} progress={(int)__0.UpgradeProgressModelId} "+
                  ReadVeterancy(d.Session,__0.UpgradingEntityId,out _));
        }
        catch(Exception) { /* Never interrupt the native actor. */ }
    }
    private static void UpgradeDone(UpgradeFinishedMessage __0)
    {
        try
        {
            var d=Volatile.Read(ref diagnostics);
            if(d==null || __0==null || !d.Owned.Contains(__0.UpgradeIdentifier))return;
            d.Log($"{Prefix}finished {__0.UpgradeIdentifier} side={(int)__0.BattleSlotId} entity={__0.UpgradingEntityId} progress={(int)__0.UpgradeProgressModelId} "+
                  ReadVeterancy(d.Session,__0.UpgradingEntityId,out _));
        }
        catch(Exception) { /* Never interrupt the native actor. */ }
    }
    private static void GateEvaluated(HasStructureConditionSimulationData __instance,BattleSlotId __0,bool __result)
    {
        try { if(Volatile.Read(ref diagnostics) is { } d) NoteGate(d,__instance,(int)__0,__result); }
        catch(Exception) { /* Observers never change a condition. */ }
    }
    private static void GateStateEvaluated(HasStructureConditionState __instance,BattleSlotId __0,bool __result)
    {
        try { if(Volatile.Read(ref diagnostics) is { } d) NoteGate(d,__instance._config,(int)__0,__result); }
        catch(Exception) { /* Observers never change a condition. */ }
    }
    private static void NoteGate(Diagnostics d,HasStructureConditionSimulationData condition,int side,bool value)
    {
        if(condition==null || !d.Gates.TryGetValue(condition.Pointer,out var gate))return;
        var key=(side,gate.Id);
        lock(d.Last)
        {
            if(d.Last.TryGetValue(key,out var old) && value==old)return;
            d.Last[key]=value;
        }
        d.Log($"{Prefix}gate {gate.Id} side={side} building={gate.Building} passed={value}");
    }
}
