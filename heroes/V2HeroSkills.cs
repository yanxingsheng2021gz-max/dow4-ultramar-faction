using System;
using System.Collections.Generic;
using System.Threading;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Systems;

namespace Ultramar;

// The hero inherits read-only ability definitions. The only mutable targets
// below are fields of a verified, idle, battle-local ability state. No cast,
// recharge progress, projectile, global ability, buff or stratagem is edited.
internal static class V2HeroSkills
{
    private sealed record Setting(string Unit,string Name,string Native,AbilityType Kind,
        int Cooldown,int NextCooldown,int Duration,int NextDuration);
    private static readonly Setting[] Supported={
        new("unit_spm_termcptuniq_default","BattleCry","abi_spm_termcptuniq_battlecry",AbilityType.Buff,30,30,10,11),
        new("unit_spm_chflibruniq_default","Smite","abi_spm_chflibruniq_smite",AbilityType.MultiStep,25,23,0,0),
        new("unit_spm_chflibruniq_default","TelekineDome","abi_spm_chflibruniq_shield",AbilityType.MultiStep,100,90,20,22)
    };
    private readonly record struct Proof(int Entity,UnitId Unit,IntPtr Owner,DamageModelId Damage,IntPtr Model,
        AbilityId Ability,IntPtr Instance,IntPtr Definition,AbilityType Kind,string Name);
    private readonly record struct Values(float Base,float Maximum,float Duration);
    private sealed record Receipt(Setting Rule,Values Before,Values After);
    private static Session? current;

    internal static void Begin(Context c)
    {
        if(!c.PrivateRoster || c.Conquest || !c.Rules.Enabled || !c.Rules.EnableSkills ||
           !c.Rules.ReviewedBinary || c.Rules.AuditOnly || c.Battle._isMultiplayerGame)return;
        var session=new Session(c);
        if(Interlocked.CompareExchange(ref current,session,null)!=null)return;
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref current,null,session)==session)session.Close();
        });
        c.Log($"[UM Skills] {session.Count} eligible native skills; local commander instances only, no template edits");
    }

    internal static void Check(Context c,int entity)
    {
        var session=Volatile.Read(ref current);
        if(session==null || session.Context!=c || entity<=0 || !c.DoctrineSquads.Contains(entity))return;
        try{session.Visit(entity);}
        catch(Exception e){session.Fault(e);}
    }

    private static bool Same(float x,float y)=>float.IsFinite(x) && Math.Abs(x-y)<.0001f;

    private static bool Profile(Context c,Setting s)
    {
        bool Match(string name,int before,int after)
        {
            if(before==after)return true;
            int matches=0;
            foreach(var row in c.Rules.Skills)
            {
                if(row.Id!=s.Name || row.Unit!=s.Unit || row.Stat!=name)continue;
                if(!Same(row.Before,before) || !Same(row.After,after))return false;
                matches++;
            }
            return matches==1;
        }
        return Match("Cooldown",s.Cooldown,s.NextCooldown) && Match("Duration",s.Duration,s.NextDuration);
    }

    private sealed class Session
    {
        internal readonly Context Context;
        private readonly List<Setting> rules=new();
        private readonly Dictionary<Proof,Receipt> edits=new();
        private readonly HashSet<Proof> refused=new();
        private readonly HashSet<string> notices=new(StringComparer.Ordinal);
        private int thread,faults;
        private readonly record struct Failure(UnitId Unit,IntPtr Pointer,DamageModelId Model,int Count,int Tick);
        private readonly Dictionary<(int,string),Failure> failures=new();
        internal int Count=>rules.Count;

        internal Session(Context c)
        {
            Context=c;
            foreach(var rule in Supported)if(Profile(c,rule))rules.Add(rule);
        }

        internal void Fault(Exception e)
        {
            if(++faults<=2)Context.Warn("[UM Skills] instance skipped: "+e.GetBaseException().Message);
        }

        private bool Live()
        {
            var c=Context;
            return thread==Environment.CurrentManagedThreadId && c.PrivateRoster && !c.Conquest &&
                !c.RollbackFailed && c.Rules.Enabled && c.Rules.EnableSkills && !c.Rules.AuditOnly &&
                c.Rules.ReviewedBinary && V2Heroes.Ready && !c.Battle._isMultiplayerGame &&
                Battle.Instance?.Pointer==c.Battle.Pointer;
        }

        private bool Resolve(int entity,Setting rule,out Proof proof,out AbstractAbilityState state)
        {
            var battle=Context.Battle;
            proof=default;state=null!;
            if(!Live() || !Context.DoctrineSquads.Contains(entity) || Context.ChapterHero!=rule.Unit)return false;
            var side=battle._battleParticipantSystem?.LocalBattleSlotId;
            var units=battle._unitSystem;
            if(side==null || (int)side.Value<=0 || (int)side.Value!=Context.ChapterSlot || units==null ||
               !units.TryGetUnit(entity,out Unit unit) || unit==null || unit.EntityId!=entity ||
               unit.BattleSlotId!=side || unit.Identifier!=rule.Unit || unit.IsMarkedForDelayedDeath ||
               unit.UnitId==UnitId.Invalid || unit.Pointer==IntPtr.Zero ||
               !units.TryGetUnitId(entity,out var ownerId) || ownerId!=unit.UnitId ||
               unit.Data?.Identifier!=rule.Unit || !unit.Data.IsHeroUnit ||
               unit.Data.Faction!=KingArt.BattleLib.Config.Faction.SpaceMarine || V2Heroes.PrivateId(rule.Unit)==null ||
               !UnitSimulationData.TryGetEntry(rule.Unit,out var registered) ||
               registered==null || registered.Pointer!=unit.Data.Pointer ||
               units.IsUnitAttachedToAnotherUnit(entity,out _,out _) ||
               units.IsAnotherUnitAttached(entity,out _,out _))return false;
            var combat=battle._combatSystem;
            if(combat==null || unit.DamageModelId==DamageModelId.Invalid ||
               !combat.TryGetDamageModel(unit.DamageModelId,out var dm) || dm==null ||
               dm.Pointer==IntPtr.Zero || dm.DamageModelId!=unit.DamageModelId || dm.EntityId!=entity || dm.BattleSlotId!=side ||
               !float.IsFinite(dm.CurrentHealth) || dm.CurrentHealth<=0)return false;
            var system=battle._abilitySystem;
            if(system==null || !system.HasAbility(rule.Kind,entity,rule.Native,out var id,true) ||
               id==AbilityId.Invalid || !system.TryGetAbility(rule.Kind,id,out state) || state==null ||
               state.Pointer==IntPtr.Zero || state.OwnerEntityId!=entity || state.Identifier!=rule.Native ||
               state.IsAttached || !state.Enabled || state.State!=AbilityState.ReadyToExecute ||
               !Same(state.CurrentCooldown,0) || !Same(state.MaxCooldownRandomness,0) ||
               !Same(state.AbilityCooldownSpeedMultiplier,1))return false;
            var data=state.SimulationData;
            if(data==null || data.Identifier!=rule.Native || data.Type!=rule.Kind ||
               !Same(data.Cooldown,rule.Cooldown) || !Same(data.CooldownRandomness,0))return false;
            // Optional ECS handles on hero ability states can point to a
            // different world. Use the actual owner and both ability indexes.
            if(data.Pointer==IntPtr.Zero || system.IsExecutingAbility(rule.Kind,id,true) ||
               !system.TryGetAbilitySubSystem(rule.Kind,out var sub) || sub==null ||
               !sub.HasAbility(entity,rule.Native,out var reverse,true) || reverse!=id ||
               !sub.TryGetAbility(id,out var current) || current==null || current.Pointer!=state.Pointer ||
               current.SimulationData?.Pointer!=data.Pointer || current.OwnerEntityId!=entity ||
               sub.IsExecutingAbility(id,true))return false;
            proof=new(entity,unit.UnitId,unit.Pointer,dm.DamageModelId,dm.Pointer,id,state.Pointer,
                      data.Pointer,rule.Kind,rule.Native);
            return true;
        }

        private static bool Read(AbstractAbilityState state,Setting rule,out Values result)
        {
            result=default;
            float duration;
            if(rule.Kind==AbilityType.Buff)
            {
                var buff=state.TryCast<BuffAbilityState>();
                var data=state.SimulationData.TryCast<BuffAbilitySimulationData>();
                if(buff==null || data==null || !Same(data.Duration,rule.Duration) ||
                   buff.CurrentDuration!=0 || buff.MaxDurationBaseValue!=buff.MaxDuration)return false;
                duration=buff.MaxDurationBaseValue;
            }
            else
            {
                var multi=state.TryCast<MultiStepAbilityState>();
                var data=state.SimulationData.TryCast<MultiStepAbilitySimulationData>();
                if(multi==null || data==null || !Same(data.ActiveDuration,rule.Duration) ||
                   !Same(multi.CurrentDuration,0))return false;
                duration=multi.ActiveDuration;
            }
            result=new(state.MaxCooldownBaseValue,state.MaxCooldown,duration);
            return true;
        }

        private static bool Scale(float observed,int from,int to,out float target)
        {
            target=observed;
            if(Same(observed,from)){target=to;return true;}
            if(from<=0 || !Same(observed,SimulationConversionUtil.SecondsToTicks(from)))return false;
            target=SimulationConversionUtil.SecondsToTicks(to);
            return target>0;
        }

        private static void Put(AbstractAbilityState state,Setting rule,Values before,Values after)
        {
            if(before.Duration!=after.Duration)
            {
                if(rule.Kind==AbilityType.Buff)
                    state.Cast<BuffAbilityState>().MaxDurationBaseValue=checked((int)after.Duration);
                else state.Cast<MultiStepAbilityState>().ActiveDuration=after.Duration;
            }
            if(before.Base!=after.Base)state.MaxCooldownBaseValue=after.Base;
            if(before.Maximum!=after.Maximum)state.MaxCooldown=after.Maximum;
        }

        private bool Write(Proof key,Setting rule,Values before,Values after)
        {
            if(!Resolve(key.Entity,rule,out var found,out var state) || found!=key ||
               !Read(state,rule,out var same) || same!=before)return false;
            bool verified=false;
            try
            {
                Put(state,rule,before,after);
                verified=Resolve(key.Entity,rule,out found,out var check) && found==key &&
                    Read(check,rule,out var result) && result==after;
                return verified;
            }
            finally
            {
                // A later native setter may throw after an earlier field was
                // committed. Restore only fields still showing our own value.
                if(!verified && Resolve(key.Entity,rule,out found,out var undo) && found==key)
                {
                    if(before.Base!=after.Base && Same(undo.MaxCooldownBaseValue,after.Base))undo.MaxCooldownBaseValue=before.Base;
                    if(before.Maximum!=after.Maximum && Same(undo.MaxCooldown,after.Maximum))undo.MaxCooldown=before.Maximum;
                    if(before.Duration!=after.Duration)
                    {
                        if(rule.Kind==AbilityType.Buff && undo.TryCast<BuffAbilityState>() is { } buff &&
                           Same(buff.MaxDurationBaseValue,after.Duration))buff.MaxDurationBaseValue=(int)before.Duration;
                        else if(rule.Kind==AbilityType.MultiStep && undo.TryCast<MultiStepAbilityState>() is { } multi &&
                                Same(multi.ActiveDuration,after.Duration))multi.ActiveDuration=before.Duration;
                    }
                }
            }
        }

        internal void Visit(int entity)
        {
            if(thread==0)Interlocked.CompareExchange(ref thread,Environment.CurrentManagedThreadId,0);
            if(!Live() || edits.Count+refused.Count>=128 ||
               !Context.Battle._unitSystem.TryGetUnit(entity,out Unit owner) || owner==null ||
               owner.EntityId!=entity || owner.Pointer==IntPtr.Zero || owner.UnitId==UnitId.Invalid)return;
            foreach(var rule in rules)
            {
                if(owner.Identifier!=rule.Unit)continue;
                var id=(entity,rule.Native);
                int tick=Context.Battle.CurrentTick;
                bool same=failures.TryGetValue(id,out var prior) && prior.Unit==owner.UnitId &&
                    prior.Pointer==owner.Pointer && prior.Model==owner.DamageModelId;
                // A temporarily unready subsystem may recover, and a revived hero
                // may reuse an entity number. Never retry a rejected write.
                if(same && prior.Count>=2 && unchecked((uint)(tick-prior.Tick))<
                    (uint)Math.Max(1,SimulationConversionUtil.SecondsToTicks(4f)))continue;
                try{VisitOne(entity,rule);failures.Remove(id);}
                catch(Exception e)
                {
                    if(failures.Count<128 || failures.ContainsKey(id))
                        failures[id]=new Failure(owner.UnitId,owner.Pointer,owner.DamageModelId,same?prior.Count+1:1,tick);
                    Fault(e);
                }
            }
        }

        private void VisitOne(int entity,Setting rule)
        {
            if(!Resolve(entity,rule,out var key,out var state) || refused.Contains(key) ||
               !Read(state,rule,out var before))return;
            if(edits.TryGetValue(key,out var prior))
            {
                if(before!=prior.After && notices.Add("drift:"+rule.Native))
                    Context.Log($"[UM Skills] changed externally: {rule.Native}, no repeated writes");
                return;
            }
            if(before.Base!=before.Maximum ||
               !Scale(before.Base,rule.Cooldown,rule.NextCooldown,out var cooldown) ||
               !Scale(before.Duration,rule.Duration,rule.NextDuration,out var duration))return;
            var after=new Values(cooldown,cooldown,duration);
            if(before==after)return;
            bool accepted=false;
            try{accepted=Write(key,rule,before,after);}
            finally{if(!accepted)refused.Add(key);}
            if(!accepted)return;
            edits.Add(key,new Receipt(rule,before,after));
            if(notices.Add("written:"+rule.Native))
                Context.Log($"[UM Skills] entity={entity} {rule.Native} cooldown={before.Base}->{cooldown} duration={before.Duration}->{duration}, verified instance only");
        }

        internal void Close()
        {
            int restored=0;
            // Never touch the simulation from Unity teardown. Outstanding
            // receipt values belong to this battle's ability instances only.
            if(Live())
                foreach(var row in edits)
                    try{if(Write(row.Key,row.Value.Rule,row.Value.After,row.Value.Before))restored++;}
                    catch(Exception e){Fault(e);}
            Context.Log($"[UM Skills] private instances={edits.Count} restored={restored} refused={refused.Count} faults={faults}");
            edits.Clear();
            refused.Clear();
        }
    }
}
