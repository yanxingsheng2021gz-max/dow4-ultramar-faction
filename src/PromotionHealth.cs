using System;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Stats;
using KingArt.BattleLib.Public.Entities.Entities.Systems;
using Health=KingArt.BattleLib.Entities.Entities.Components.Health;
using Unit=KingArt.BattleLib.Entities.Unit;

namespace Ultramar;

// Simulation thread only. Work on a value copy of the actual squad's Health,
// never a shared member template, a HUD cache, or a borrowed native reference.
internal sealed partial class PromotionHealth
{
    internal enum State { Unavailable, Waiting, Eligible, Changed, Applied }
    private readonly Context c;
    private bool statsRead=true,worldRead=true,statsWrite=true,worldWrite=true;
    internal PromotionHealth(Context c){this.c=c;}

    private static bool Near(float a,float b)=>float.IsFinite(a) && float.IsFinite(b) && Math.Abs(a-b)<.51f;
    private static bool Same(StatsHandle a,StatsHandle b)
    {
        var x=a.Entity._Identity_k__BackingField;
        var y=b.Entity._Identity_k__BackingField;
        return x.Id==y.Id && x.Generation==y.Generation;
    }
    private void Disable(ref bool path,string name,Exception e)
    {
        path=false;
        c.Warn($"[PromotionHP] {name} disabled for this match: {e.GetBaseException().Message}");
    }
    private bool Read(StatsSystem stats,StatsHandle handle,out Health hp)
    {
        hp=default;
        if(statsRead)
        {
            try { if(stats.TryGet<Health>(ref handle,out hp))return true; }
            catch(Exception e){Disable(ref statsRead,"Stats.TryGet",e);}
        }
        if(worldRead)
        {
            try
            {
                var world=stats.World;
                if(world!=null && world.IsAlive(handle.Entity) &&
                   world.TryGetComponent<Health>(handle.Entity,out hp))return true;
            }
            catch(Exception e){Disable(ref worldRead,"World.TryGetComponent",e);}
        }
        return false;
    }

    private static bool SameModifiers(Health a,Health b)=>
        a._AbsoluteModifier_k__BackingField==b._AbsoluteModifier_k__BackingField &&
        a._RelativeModifier_k__BackingField==b._RelativeModifier_k__BackingField &&
        a._MultiplicativeModifier_k__BackingField==b._MultiplicativeModifier_k__BackingField &&
        a._VolatileAbsoluteModifier_k__BackingField==b._VolatileAbsoluteModifier_k__BackingField &&
        a._VolatileRelativeModifier_k__BackingField==b._VolatileRelativeModifier_k__BackingField &&
        a._VolatileMultiplicativeModifier_k__BackingField==b._VolatileMultiplicativeModifier_k__BackingField;

    private static bool SameHealth(Health a,Health b)=>
        a._baseMax==b._baseMax && Near(a.Max,b.Max) && Near(a.Current,b.Current) && SameModifiers(a,b);

    private bool Write(StatsSystem stats,StatsHandle h,bool world,Health candidate)
    {
        if(world)
        {
            var w=stats.World;
            if(w==null || !w.IsAlive(h.Entity))return false;
            w.SetComponent<Health>(h.Entity,candidate);
            return true;
        }
        return stats.Set<Health>(ref h,candidate);
    }

    // Armour of Contempt temporarily scales this one verified Health base.
    // Keep the permanent base separate so a promotion during the ability
    // survives expiry, and repeated scans cannot stack health or heal wounds.
    private readonly record struct Owner(BattleSlotId Side,int UnitKey,int Vet,string Profile,string Origin,int Stock);
    private sealed record Guard(StatsHandle Handle,Owner Owner,int Permanent,int Boosted)
    {
        internal int MissingSince=-1;
        internal bool Reported;
    }
    private readonly System.Collections.Generic.Dictionary<int,Guard> guards=new();
    private static int Boost(int hp)=>(int)MathF.Round(hp*1.15f);
    internal bool HasGuard(int id)=>guards.ContainsKey(id);
    internal bool Attached(int id)=>c.Battle._unitSystem.IsUnitAttachedToAnotherUnit(id,out _,out _) ||
        c.Battle._unitSystem.IsAnotherUnitAttached(id,out _,out _);

    private const string Blade="unit_spm_bladeguard_default";
    private bool FirstGuard(Unit unit,int stock)=>
        c.PrivateStats && c.ChapterSlot>0 && (int)unit.BattleSlotId==c.ChapterSlot && !c.Conquest &&
        unit.Identifier==Blade && stock==2400 && unit.Data?.IsHeroUnit==false &&
        c.Match(Blade) is {BaseHp:2400,Hp:2640,Members:3} && c.FirstGuard(unit.EntityId) &&
        !Promotions.HasEntitlement(c,unit.EntityId,unit.BattleSlotId,"upg_um_victrix") &&
        Promotions.InstalledInBattle(c,unit.EntityId,c.ChapterSlot,"upg_um_victrix")!=true;

    internal void RetireGuards(int tick)
    {
        foreach(var (id,g) in guards)
        {
            if(c.DoctrineSquads.Contains(id)){g.MissingSince=-1;continue;}
            // The roster may disappear briefly during a conversion. A dead
            // or foreign owner, however, can never inherit the old record.
            if(c.Battle._unitSystem.TryGetUnit(id,out Unit unit) && unit!=null)
            {
                if(unit.IsMarkedForDelayedDeath || unit.EntityId!=id || unit.BattleSlotId!=g.Owner.Side)
                    guards.Remove(id);
                else g.MissingSince=-1;
            }
            else if(g.MissingSince<0)g.MissingSince=tick;
            else if(tick-g.MissingSince>=90)guards.Remove(id);
        }
    }

    // Settlement may inspect a rebuilt component before the next doctrine
    // scan. Both paths must authenticate the very same carried guard.
    private bool ResolveGuard(DamageModel dm,out Owner owner,out Health hp,out Guard? guard)
    {
        owner=default;hp=default;guard=null;
        var b=c.Battle;
        var units=b._unitSystem;
        int id=dm.EntityId;
        var side=dm.BattleSlotId;
        var h=dm.StatsHandle;
        var stats=b._statsSystem;
        if(id<=0 || (int)side<=0 || b._isMultiplayerGame || !c.DoctrineSquads.Contains(id) ||
           side!=b._battleParticipantSystem?.LocalBattleSlotId ||
           !units.TryGetUnit(id,out Unit u) || u==null || u.EntityId!=id || u.BattleSlotId!=side ||
           (int)u.UnitId==(int)UnitId.Invalid || u.IsMarkedForDelayedDeath || Attached(id) ||
           u.DamageModelId==DamageModelId.Invalid || u.DamageModelId!=dm.DamageModelId ||
           h.Entity.IsNone || h.Entity.IsAny || !stats.IsAlive(ref h) ||
           !Same(h,b._combatSystem.GetStatsHandle(u.DamageModelId)) || !Read(stats,h,out hp) ||
           !float.IsFinite(hp.Current) || hp.Current<=0 || !(dm.CurrentHealth>0))return false;
        var data=u.Data;
        string profile=u.Identifier;
        if(data==null || !FactionScope.IsTarget(data.Faction) || data.Identifier!=profile || c.Match(profile)==null)return false;
        var veterans=b._veterancySystem;
        int vet=veterans!=null && veterans.HasVeterancy(id,out var v)?(int)v:-1;
        int stock=data.GetMaxHealth();
        bool special=FirstGuard(u,stock);
        if(!special && profile==Blade && c.GuardReserved(id) && !guards.ContainsKey(id))return false;
        int basis=special?Context.GuardHealth:TerminatorKit.Baseline(c,data,stock);
        owner=new Owner(side,(int)u.UnitId,vet,profile,u.OriginalIdentifier??"",basis);
        if(!guards.TryGetValue(id,out var prior))return true;
        var old=prior.Owner;
        bool moved=!Same(h,prior.Handle) || old.Profile!=owner.Profile || old.UnitKey!=owner.UnitKey;
        if(old.Side!=side || (vet>=0 && vet!=old.Vet) ||
           (old.UnitKey!=owner.UnitKey && old.Profile==owner.Profile) ||
           (old.Origin!="" && owner.Origin!="" && old.Origin!=owner.Origin))
        {
            guards.Remove(id);
            return false;
        }
        // A clean engine reset needs no transfer, even if the rebuilt unit
        // has not yet reacquired its veteran identity.
        if(hp._baseMax!=prior.Boosted && hp._baseMax==owner.Stock)
        {
            guards.Remove(id);
            return true;
        }
        int permanent=prior.Permanent;
        if(vet<0 || (moved && !Promotions.GuardBase(c,id,side,old.Profile,old.Stock,prior.Permanent,
               owner.Profile,owner.Stock,out permanent)))
        {
            if(!prior.Reported)c.Log($"[CodexGuard] pending unit={id} vet={old.Vet}/{vet} {old.Profile}->{profile}; unverified carry, no write");
            prior.Reported=true;
            return false;
        }
        if(hp._baseMax!=prior.Boosted && (!moved || hp._baseMax!=Boost(permanent)))
        {
            // An equipment change can remove or return a 100 HP member
            // difference while Armour of Contempt is active. Keep the signed
            // live value separate from the permanent unmodified base.
            if(!moved && TerminatorKit.Known(profile) && Math.Abs((long)hp._baseMax-prior.Boosted)==100)
            {
                if(!ChangedKit(dm,hp._baseMax,prior.Boosted,out var kit))return false;
                terminators[id]=kit;
                guard=guards[id]=prior with {Boosted=hp._baseMax};
                return true;
            }
            // A reset to the ordinary or paid baseline is not a carried buff.
            guards.Remove(id);
            return true;
        }
        guard=prior;
        if(moved)
        {
            guard=guards[id]=new Guard(h,owner,permanent,hp._baseMax);
            c.Log($"[CodexGuard] carried unit={id} vet={vet} {old.Profile}->{owner.Profile} base={hp._baseMax} permanent={permanent}");
        }
        return true;
    }

    private readonly System.Collections.Generic.HashSet<string> baseLog=new();
    internal void ApplyPrivateBase(DamageModel dm,Unit unit)
    {
        // Clone roots can still share their members' stock model data. Touch
        // only the exact live combat component, never a donor or a merged hero.
        if(!c.PrivateStats || !c.DoctrineSquads.Contains(unit.EntityId) || HasGuard(unit.EntityId) ||
           unit.IsMarkedForDelayedDeath || Attached(unit.EntityId) ||
           unit.EntityId!=dm.EntityId || unit.DamageModelId!=dm.DamageModelId ||
           unit.BattleSlotId!=c.Battle._battleParticipantSystem?.LocalBattleSlotId ||
           unit.BattleSlotId!=dm.BattleSlotId || !FactionScope.IsTarget(unit.Data?.Faction) ||
           unit.Data==null || unit.Data.Identifier!=unit.Identifier)return;
        int stock=unit.Data.GetMaxHealth();
        bool first=FirstGuard(unit,stock);
        if(!first && unit.Identifier==Blade && c.GuardReserved(unit.EntityId))return;
        int target=first?Context.GuardHealth:TerminatorKit.Baseline(c,unit.Data,stock);
        if(target<=stock)return;
        var h=dm.StatsHandle;
        if(h.Entity.IsNone || h.Entity.IsAny || !c.Battle._statsSystem.IsAlive(ref h) ||
           !Same(h,c.Battle._combatSystem.GetStatsHandle(dm.DamageModelId)) ||
           !Read(c.Battle._statsSystem,h,out var hp))return;
        bool terminator=TerminatorKit.Known(unit.Identifier) && target==3600;
        if(terminator)
        {
            if(hp._baseMax is 3600 or 4500){RememberKit(dm);return;}
            if(hp._baseMax is 3500 or 3700)
            {
                SettleSwap(dm,hp._baseMax,target,target,true,out _);
                return;
            }
            // The weapon can already be mounted by the first doctrine tick.
            if(stock==3100 && hp._baseMax==3000 && ReadKit(dm,out var loadout) && loadout.Heavy)stock=3000;
        }
        if(first && hp._baseMax==2640)stock=2640;
        if(hp._baseMax!=stock)return;
        var result=Resize(dm,stock,target,true,false,out _);
        if(terminator && result==State.Changed)RememberKit(dm);
        if(result==State.Changed && baseLog.Add(unit.Identifier))
            c.Log($"[V2Stats] private unit={unit.EntityId} {unit.Identifier} base={stock}->{target}");
    }

    internal void SetGuard(DamageModel dm,bool enabled)
    {
        int id=dm.EntityId;
        if((!enabled && !HasGuard(id)) || !ResolveGuard(dm,out var owner,out var hp,out var guard))return;
        if(guard!=null)
        {
            int permanent=owner.Profile==Blade && owner.Stock==Context.GuardHealth && guard.Permanent is 2400 or 2640
                ? Context.GuardHealth:guard.Permanent;
            int goal=enabled?Boost(permanent):permanent;
            if(goal==guard.Boosted ||
               Resize(dm,guard.Boosted,goal,true,goal<guard.Boosted,out _)!=State.Changed)return;
            if(enabled)guards[id]=guard with {Owner=owner,Permanent=permanent,Boosted=goal};
            else
            {
                guards.Remove(id);
                c.Log($"[CodexGuard] restored unit={id} base={permanent}");
            }
            return;
        }
        // Do not start an effect we could not later authenticate on a refit.
        // A future scan may find the ID; ordinary promotions need no guard.
        if(!enabled || owner.Vet<0 || hp._baseMax is <100 or >50000 ||
           !Promotions.GuardBase(c,id,owner.Side,owner.Profile,owner.Stock,hp._baseMax,owner.Profile,owner.Stock,out _))return;
        int target=Boost(hp._baseMax);
        if(Resize(dm,hp._baseMax,target,true,false,out _)==State.Changed)
        {
            guards[id]=new Guard(dm.StatsHandle,owner,hp._baseMax,target);
            c.Log($"[CodexGuard] applied unit={id} base={hp._baseMax}->{target}");
        }
    }

    internal float BeforeGrant(DamageModel dm)
    {
        float live=dm.MaxHealth;
        if(!HasGuard(dm.EntityId) || !ResolveGuard(dm,out _,out var hp,out var guard) ||
           guard==null || !Near(live,hp.Max))return live;
        // Calculate a comparison value on a copy. Keep veterancy and other
        // modifiers intact and never heal or remove the actual guard here.
        var clean=hp;
        clean.BaseMax=guard.Permanent;
        clean.IsDirty=true;
        new FinalizeHealthSystem.UpdateValueProcess(1f).Execute(ref clean);
        return clean._baseMax==guard.Permanent && SameModifiers(hp,clean) && clean.Max>0 &&
            clean.Max<live ? clean.Max : live;
    }

    internal State Inspect(DamageModel dm,int baseline,int target,bool commit,out string reason)
    {
        if(HasGuard(dm.EntityId))
        {
            if(!ResolveGuard(dm,out _,out var hp,out var guard)){reason="guard pending";return State.Waiting;}
            if(guard!=null)
            {
                if(!Near(hp.Max,dm.MaxHealth) || !Near(hp.Max,dm.SyncMaxHealth))
                {reason="guard sync pending";return State.Waiting;}
                if(target==guard.Permanent){reason="guarded promotion";return State.Applied;}
                if(baseline!=guard.Permanent){reason="guarded baseline mismatch";return State.Unavailable;}
                var state=Resize(dm,guard.Boosted,Boost(target),commit,false,out reason);
                if(state==State.Changed)guards[dm.EntityId]=guard with {Permanent=target,Boosted=Boost(target)};
                return state;
            }
        }
        return Resize(dm,baseline,target,commit,false,out reason);
    }

    private State Resize(DamageModel dm,int baseline,int target,bool commit,bool restoring,out string reason,
        Loadout? transition=null)
    {
        reason="inactive";
        if(c.Rules.AuditOnly || !c.Rules.EnablePromotions || c.Battle._isMultiplayerGame ||
           baseline<=0 || target<=0 || (restoring?target>=baseline:target<=baseline) ||
           target>baseline*2 || dm.EntityId<=0)return State.Unavailable;
        var stats=c.Battle._statsSystem;
        var h=dm.StatsHandle;
        // Only a proven return of the 700 HP sergeant, or an authenticated
        // temporary guard, may explain a downward adjustment.
        if(transition!=null && (!ReadKit(dm,out var current) || current!=transition.Value))return State.Waiting;
        bool returned=transition is {Heavy:false} && target is 3600 or 4500 && baseline==target+100 &&
            ChangedKit(dm,baseline,target,out var restored) && restored==transition.Value;
        if(restoring && !returned && (!guards.TryGetValue(dm.EntityId,out var g) || !Same(h,g.Handle) ||
           g.Boosted!=baseline || (target!=g.Permanent && target!=Boost(g.Permanent))))return State.Unavailable;
        reason="invalid or stale combat handle";
        if(stats==null || h.Entity.IsNone || h.Entity.IsAny || !stats.IsAlive(ref h) ||
           !Same(h,c.Battle._combatSystem.GetStatsHandle(dm.DamageModelId)))return State.Waiting;
        if(!Read(stats,h,out var old))
        {
            reason="no readable Health component";
            return statsRead||worldRead?State.Waiting:State.Unavailable;
        }
        float max=old.Max;
        reason=$"entity={dm.EntityId} base={old._baseMax} max={max:0.##} current={old.Current:0.##} "+
            $"combat={dm.MaxHealth:0.##} sync={dm.SyncMaxHealth:0.##}";
        if(!float.IsFinite(max) || !float.IsFinite(old.Current) || max<=0 || old.Current<=0 ||
           old.Current>max+.5f || !Near(max,dm.MaxHealth) || !Near(max,dm.SyncMaxHealth) ||
           !Near(max,stats.GetMaxHealth(ref h)) || !Near(old.Current,dm.CurrentHealth) ||
           !Near(old.Current,stats.GetCurrentHealth(ref h)))return State.Waiting;
        if(old._baseMax==target)return State.Applied;
        if(old._baseMax!=baseline || (!statsWrite && !worldWrite))return State.Unavailable;

        // Let the engine calculate the new effective limit using the existing
        // permanent and volatile modifiers. Preserve wound percentage, not a
        // stale amount of HP captured when training started.
        var proposed=old;
        proposed.BaseMax=target;
        proposed.IsDirty=true;
        var finalize=new FinalizeHealthSystem.UpdateValueProcess(1f);
        finalize.Execute(ref proposed);
        var newMax=proposed.Max;
        reason+=$" targetBase={target} calculated={newMax:0.##}";
        if(proposed._baseMax!=target || !float.IsFinite(newMax) || (restoring?newMax<=0 || newMax>=max:newMax<=max) ||
           newMax>max*2+.5f || !SameModifiers(old,proposed))return State.Unavailable;
        float ratio=Math.Min(1f,old.Current/max);
        proposed.Current=newMax*ratio;
        proposed.IsDirty=true;
        if(!float.IsFinite(proposed.Current) || proposed.Current<=0 ||
           Math.Abs(proposed.Current/proposed.Max-ratio)>.0001f)return State.Unavailable;
        if(!commit)return State.Eligible;

        for(int pass=0;pass<2;pass++)
        {
            bool world=pass==1;
            if(world?!worldWrite:!statsWrite)continue;
            if(!Same(h,dm.StatsHandle) || !stats.IsAlive(ref h) ||
               !Read(stats,h,out var last) || !SameHealth(last,old))return State.Waiting;
            try { Write(stats,h,world,proposed); }
            catch(Exception e)
            {
                if(world)Disable(ref worldWrite,"World.SetComponent",e);
                else Disable(ref statsWrite,"Stats.Set",e);
            }
            // A thrown wrapper can still have completed the native write.
            // Only try the other entry point if the exact old value remains.
            if(!Read(stats,h,out var actual))return State.Unavailable;
            if(SameHealth(actual,proposed))
            {
                reason+=$" route={(world?"world":"stats")} verifiedBase={actual._baseMax} "+
                    $"verifiedMax={actual.Max:0.##} woundRatio={ratio:0.0000}";
                return State.Changed;
            }
            if(!SameHealth(actual,old))
            {
                if(actual._baseMax==target && SameModifiers(actual,old) &&
                   Same(h,dm.StatsHandle) && stats.IsAlive(ref h))
                {
                    Write(stats,h,world,old);
                    if(!Read(stats,h,out var back) || !SameHealth(back,old))
                        c.Warn($"[PromotionHP] restore not confirmed for {dm.EntityId}");
                }
                reason+=" rejected unexpected component readback";
                return State.Unavailable;
            }
        }
        reason+=" no write accepted";
        return State.Unavailable;
    }
}
