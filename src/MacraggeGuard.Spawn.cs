using System;
using System.Threading;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;
using Spawn=KingArt.BattleLib.Data.Actions.SpawnUnitActionConfigSimulationData;

namespace Ultramar;

internal static partial class MacraggeGuard
{
    // A ticket can only be issued by the copied action, never by selecting
    // a target, a cooldown change, a regular recruit or a paid promotion.
    [ThreadStatic] private static Ticket? spawning;
    private sealed record Ticket(Session Owner,Binding Strategy,int Source,int Tick,bool IsFirst)
    {
        internal int Entity,Lifetime,Carrier;
        internal UnitId Unit=UnitId.Invalid;
        internal bool Returned,Sent;
        internal bool Current(int now)=>unchecked((uint)(now-Tick))<=(uint)Lifetime;
    }
    private sealed record Proof(int Entity,UnitId Unit,IntPtr Instance,BattleSlotId Side,IntPtr Template);
    private sealed partial class Session
    {
        internal Ticket? Pending;
        internal Proof? First;
        internal bool Retired;

        internal void Confirm()
        {
            var t=Pending;
            if(t==null)return;
            if((First==null)!=t.IsFirst || !ReferenceEquals(t.Strategy,Bound) || !Local() ||
               !t.Strategy.Intact(Side) || !t.Strategy.Routed())
            {Pending=null;return;}
            if(!t.Current(C.Battle.CurrentTick))
            {Pending=null;Note("expired","no verified private spawn in time; no replay or new entitlement",true);return;}
            if(!t.Returned || t.Unit==UnitId.Invalid || t.Entity<=0)return;
            var units=C.Battle._unitSystem;
            if(units==null || !units.TryGetUnit(t.Entity,out Unit unit) || unit==null)return;
            if(unit.EntityId!=t.Entity || unit.UnitId!=t.Unit || unit.BattleSlotId!=Side ||
               unit.Pointer==IntPtr.Zero || unit.IsMarkedForDelayedDeath ||
               unit.Identifier!=Blade || unit.Data?.Identifier!=Blade ||
               unit.Data.Pointer!=t.Strategy.UnitData || unit.Data.Faction!=Faction.SpaceMarine ||
               !units.TryGetUnitId(t.Entity,out var verified) || verified!=t.Unit)
            {Pending=null;return;}
            var proof=new Proof(t.Entity,t.Unit,unit.Pointer,Side,unit.Data.Pointer);
            if(t.IsFirst && Interlocked.CompareExchange(ref First,proof,null)==null)
                Note("first",$"first successful F2: entity={t.Entity} unit={(int)t.Unit} slot={(int)Side}; subsequent drops are ordinary Bladeguard");
            Pending=null;
            WatchArrival(t,proof);
        }
    }

    private static bool Spawning(Spawn __instance,int __0,BattleSlotId __1,Vectrics.Vector2D __2,float __3,int __4,out Ticket? __state)
    {
        __state=spawning;
        spawning=null;
        var s=Volatile.Read(ref active);
        if(s==null || s.Side!=__1 || s.Bound is not { } binding)return true;
        try
        {
            if(__instance==null || binding.Action.Pointer!=__instance.Pointer || !s.Local() ||
               !binding.Intact(s.Side) || !binding.Routed() || s.C.Battle._unitSystem is not { } units ||
               s.C.Battle._stratagemSystem?.TryGetStratagemForIdentifier(s.Side,F2,out var local)!=true ||
               local?.Pointer!=binding.Skill.Pointer || __0>0 && units.TryGetUnitId(__0,out _))return true;
            int tick=s.C.Battle.CurrentTick;
            if(s.Pending is { } old && old.Current(tick))
                return !(old.Sent && __0>0 && old.Entity==__0 && old.Source==__4);
            spawning=s.Pending=new Ticket(s,binding,__4,tick,Volatile.Read(ref s.First)==null){
                Entity=__0,Lifetime=Math.Clamp(SimulationConversionUtil.SecondsToTicks(2f),1,240)};
            s.Note("spawn",$"private F2 spawn action observed, requested entity={__0}; awaiting native receipt");
            return !Deliver(spawning,__2,__3);
        }
        catch(Exception e){s.Error("spawn",e);return spawning?.Sent!=true;}
    }

    private static void SpawnReturned(Ticket? __state,Exception? __exception)
    {
        var current=spawning;
        spawning=__state;
        if(current==null || !ReferenceEquals(current,current.Owner.Pending))return;
        try
        {
            if(__exception!=null || current.Entity<=0)
            {
                current.Owner.Pending=null;
                current.Owner.Note("unconfirmed","spawn returned without a verified request ID; entitlement unchanged",true);
                return;
            }
            current.Returned=true;
            current.Owner.Confirm();
        }
        catch(Exception e){current.Owner.Error("spawn-return",e);}
    }

    private static void Spawned(UnitSystem __instance,UnitSpawnedMessage __0)
    {
        var s=Volatile.Read(ref active);
        if(s==null || __0==null || __instance==null)return;
        try
        {
            if(__instance.Pointer!=s.C.Battle._unitSystem?.Pointer)return;
            if(Volatile.Read(ref s.First) is { } first)
            {
                // Reuse of the same entity number cannot inherit this receipt.
                if(__0.EntityId==first.Entity && (__0.UnitId!=first.Unit || __0.BattleSlotId!=first.Side ||
                   __0.SpawnSource!=EntitySpawnedSource.Stratagem))Volatile.Write(ref s.Retired,true);
            }
            var t=s.Pending;
            if(t==null || __0.EntityId<=0 || !s.Local() || !t.Current(s.C.Battle.CurrentTick))return;
            // If native assigned an ID internally, only the synchronous message
            // nested in this exact private action may establish its identity.
            if(t.Entity>0 ? t.Entity!=__0.EntityId : !ReferenceEquals(spawning,t))return;
            if(__0.BattleSlotId!=s.Side || __0.SpawnSource!=EntitySpawnedSource.Stratagem ||
               __0.UnitId==UnitId.Invalid || t.Source>0 && __0.SourceEntityId!=t.Source ||
               t.Unit!=UnitId.Invalid && t.Unit!=__0.UnitId)
            {
                if(t.Entity>0)s.Pending=null;
                return;
            }
            t.Entity=__0.EntityId;
            t.Unit=__0.UnitId;
            s.Confirm();
        }
        catch(Exception e){s.Error("receipt",e);}
    }

    internal static bool IsFirstPending(Context c)
    {
        var s=Volatile.Read(ref active);
        return s!=null && s.C==c && Volatile.Read(ref s.Bound)!=null && Volatile.Read(ref s.First)==null;
    }

    internal static bool IsGuard(Context c,int entity)
    {
        var s=Volatile.Read(ref active);
        if(s==null || s.C!=c || entity<=0 || Volatile.Read(ref s.Retired) ||
           Volatile.Read(ref s.First) is not { } proof || proof.Entity!=entity)return false;
        try
        {
            return s.Local() && s.Side==proof.Side && c.Battle._unitSystem is { } units &&
                units.TryGetUnit(entity,out Unit unit) && unit!=null && unit.EntityId==entity &&
                unit.UnitId==proof.Unit && unit.Pointer==proof.Instance && unit.BattleSlotId==proof.Side &&
                !unit.IsMarkedForDelayedDeath && unit.Identifier==Blade && unit.Data?.Pointer==proof.Template;
        }
        catch(Exception e){s.Error("identity",e);return false;}
    }

    internal static bool IsReserved(Context c,int entity)
    {
        var s=Volatile.Read(ref active);
        if(s==null || s.C!=c || entity<=0)return false;
        if(Volatile.Read(ref s.First)!=null)return IsGuard(c,entity);
        var t=Volatile.Read(ref s.Pending);
        if(t==null || t.Entity!=entity)return false;
        try{return t.Current(c.Battle.CurrentTick) && ReferenceEquals(t.Strategy,s.Bound) && s.Local();}
        catch(Exception e){s.Error("reservation",e);return false;}
    }
}
