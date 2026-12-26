using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.BattleLib.BattlePlan;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Control;
using KingArt.BattleLib.Control.Actions;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Messages.Public;
using KingArt.BattleLib.Public.Control.Actions;
using Vectrics;

namespace Ultramar;

internal static partial class MacraggeGuard
{
    private const string Aircraft="deploy_spm_thunderhawk";
    private const int VeteranLevel=4;

    // The native strategy has already paid and selected a valid destination.
    // Reuse its reserved squad ID, source and facing; the aircraft gets its
    // own ID. Only this private action may dispatch a payload.
    private static bool Deliver(Ticket t,Vector2D point,float facing)
    {
        var s=t.Owner;
        var b=s.C.Battle;
        if(t.Entity<=0 || !float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(facing))return false;
        int rank=t.IsFirst?0:VeteranLevel;
        // These IL2CPP optional structs are boxed. Omitting them in C# binds
        // null and fails the generated wrapper's non-null unbox operation.
        var squad=new SpawnUnitAction(t.Entity,Blade,s.Side,point,facing,
            spawnedSource:EntitySpawnedSource.Stratagem,initialVeterancy:rank,
            overrideStance:new OptionalValue<CombatStance>(default,false),
            overrideStyle:new OptionalValue<CombatStyle>(default,false),
            legalizePosition:true,spawnedSourceEntityId:t.Source);
        if(squad.EntityId!=t.Entity || squad.Identifier!=Blade || squad.BattleSlotId!=s.Side ||
           squad.SpawnedSource!=EntitySpawnedSource.Stratagem || squad.SpawnedSourceEntityId!=t.Source ||
           squad.InitialVeterancy!=rank || !squad.IsSelectable ||
           squad.TryCast<ISerializableAction>() is not { } drop)
            throw new InvalidOperationException("private Bladeguard payload rejected");
        DeployEntityAction? flight=null;
        try{flight=PrepareFlight(t,point,facing,drop);}
        catch(Exception e){s.Error("flight preflight",e);}
        if(!ReferenceEquals(s.Pending,t) || !ReferenceEquals(s.Bound,t.Strategy) || !s.Local() ||
           !t.Strategy.Intact(s.Side) || !t.Strategy.Routed())return false;
        if(flight==null)
        {
            s.Note("ground","Thunderhawk transport unavailable; keeping the direct Bladeguard spawn",true);
            if(t.IsFirst)return false;
            // Keep the later squad's level even without a working aircraft.
            // Do not change an existing unit or its earned experience.
            t.Sent=true;
            squad.Execute();
            return true;
        }

        // A native Execute can enqueue a drop before reporting an exception.
        // After crossing this point never replay or also run the direct spawn.
        t.Lifetime=Math.Clamp(SimulationConversionUtil.SecondsToTicks(15f),60,1200);
        t.Carrier=flight._entityId;
        t.Sent=true;
        flight.Execute();
        bool seen=b._deploySystem.IsDeploy(t.Carrier,out _);
        s.Note(t.IsFirst?"first-flight":"later-flight",
            $"Thunderhawk entity={t.Entity} carrier={t.Carrier} registered={seen} initialLevel={rank} first={t.IsFirst}");
        return true;
    }

    private static DeployEntityAction? PrepareFlight(Ticket t,Vector2D point,float facing,ISerializableAction drop)
    {
        var s=t.Owner;
        var b=s.C.Battle;
        if(b._entitySystem==null || b._deploySystem==null || b._structureTransitSystem==null ||
           !DeploySimulationData.TryGetEntry(Aircraft,out var entry) || entry==null ||
           entry.Identifier!=Aircraft || !entry.IsThunderhawk || entry.NonDeploymentUsage ||
           entry.Faction!=Faction.SpaceMarine || entry.ExitPositions?.Length is not (>=3 and <=64) ||
           entry.ExitDirections?.Length!=entry.ExitPositions.Length ||
           !(entry.DeployTime is >0f and <10f) || !(entry.FinishTime is >0f and <12f))return null;
        var actions=new Il2CppReferenceArray<ISerializableAction>(new[]{drop});
        int carrier=b._entitySystem.NextEntityId();
        if(carrier<=0 || carrier==t.Entity || b._deploySystem.IsDeploy(carrier,out _) ||
           b._unitSystem.TryGetUnitId(carrier,out _))throw new InvalidOperationException("invalid aircraft ID");
        var flight=new DeployEntityAction(carrier,Aircraft,s.Side,point,facing,t.Entity,0f,actions);
        flight.LegalizePosition=true;
        if(flight._entityId!=carrier || flight._deployedEntityId!=t.Entity || flight._battleSlotId!=s.Side ||
           flight._deployDataIdentifier!=Aircraft || flight._dropActions?.Length!=1 ||
           flight._dropActions[0]?.Pointer!=drop.Pointer || !flight.LegalizePosition)
            throw new InvalidOperationException("private Thunderhawk payload readback failed");
        return flight;
    }

    private sealed partial class Session
    {
        private sealed record Arrival(Proof Troop,int Tick,bool Ordinary,int Carrier)
        {
            internal int Next;
            internal bool Transit;
        }
        private Arrival? arrival;

        internal void WatchArrival(Ticket ticket,Proof proof)
        {
            arrival=new Arrival(proof,C.Battle.CurrentTick,!ticket.IsFirst,ticket.Carrier);
        }

        // Observe the actual squad, not the visual effect. Reinforcing,
        // promoting or losing the first squad never awards a second guard.
        internal void ReadArrival(int tick)
        {
            if(arrival is not { } a || tick<a.Next)return;
            var p=a.Troop;
            // An unavailable readback must never block the next strategy tick.
            arrival=null;
            a.Next=tick+2;
            if(!Local() || !C.Battle._unitSystem.TryGetUnit(p.Entity,out Unit unit) || unit==null ||
               unit.Pointer!=p.Instance || unit.UnitId!=p.Unit || unit.EntityId!=p.Entity || unit.BattleSlotId!=Side ||
               unit.Identifier!=Blade || unit.Data?.Pointer!=p.Template || unit.IsMarkedForDelayedDeath)
                return;
            a.Transit|=C.Battle._unitSystem.HasMemberInTransit(p.Entity);
            int rank=-1;
            var v=C.Battle._veterancySystem;
            if(v!=null && v.HasVeterancy(p.Entity,out var id) &&
               v.TryGetLevelAndExperience(id,out var read,out _,out _))rank=read;
            bool valid=rank>=(a.Ordinary?VeteranLevel:0);
            if((!valid || !a.Transit) && unchecked((uint)(tick-a.Tick))<60u){arrival=a;return;}
            Note(a.Ordinary?"veterans":"arrival",
                $"arrival entity={p.Entity} carrier={a.Carrier} ordinary={a.Ordinary} level={rank} transit={a.Transit}",!valid);
        }
    }
}
