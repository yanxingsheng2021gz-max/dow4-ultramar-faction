using System;
using System.Collections.Generic;
using System.Threading;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Factions;

namespace Ultramar;

internal static partial class PromotionPlasma
{
    private static void SettingArea(CombatAreaOfEffect __instance,CombatAreaOfEffectId __0,int __1,
        string __2,BattleSlotId __5,int __6,ref float __9,ref float __10,ref float __11,
        string __16,string __17,bool __19)
    {
        var s=Volatile.Read(ref current);
        if(s==null || !s.SameThread || !s.AreaReady || __instance==null)return;
        try{s.ObserveSetInfo(__instance,__0,__1,__2,__5,__6,__9,__10,__11,__16,__17,__19);}
        catch(Exception e){s.Fault("set-info",e);return;}
        try{s.SetArea(__instance,__0,__1,__2,__5,__6,ref __9,ref __10,ref __11,__16,__17,__19);}
        catch(Exception e){s.Fault("area input",e);}
    }

    private static void AreaDamage(CombatAreaOfEffect __0,DamageModel __1,float __2,float __3,bool __4)
    {
        var s=Volatile.Read(ref current);
        if(s==null || !s.SameThread || !s.AreaReady || __0==null || __1==null)return;
        try{s.RecordArea(__0,__1,__2,__3,__4);}
        catch(Exception e){s.Fault("area damage",e);}
    }

    private static void AreaResolving(CombatSystem __instance,DamageModel __0,CombatAreaOfEffect __1,float __2)
    {
        var s=Volatile.Read(ref current);
        if(s==null || !s.SameThread || !s.AreaReady || __instance==null || __0==null || __1==null)return;
        try{s.BeginResolve(__instance,__0,__1,__2);}
        catch(Exception e){s.Fault("area resolve",e);}
    }

    private static void ReleasingArea(CombatAreaOfEffect __instance)
    {
        var s=Volatile.Read(ref current);
        if(s==null || !s.SameThread || __instance==null)return;
        try{s.ForgetArea(__instance.Pointer);}
        catch(Exception e){s.Fault("area release",e);}
    }

    private sealed record AreaShot(Shot Shot,int Tick,int Target,string Explosion,Mapping Route,bool StockShell);
    private sealed record AreaReceipt(Shot Shot,CombatAreaOfEffectId Id,int Owner,int Direct,
        int Victim,DamageModelId Model,bool Adjusted,bool Async=false)
    {
        internal float? ResolutionAP;
    }

    private sealed partial class Session
    {
        internal bool AreaReady;
        private AreaShot? areaShot;
        private readonly Dictionary<IntPtr,AreaReceipt> areas=new();
        private readonly Dictionary<(Cannon,int,bool),int> hitReports=new();
        internal void ForgetArea(IntPtr pointer)
        {
            areas.Remove(pointer);
            if(setLinks.Remove(pointer,out var linked) && linked.Shot.AreaCreated &&
               areaById.TryGetValue(linked.Shot.AreaId,out var current) && ReferenceEquals(current,linked.Shot))
                areaById.Remove(linked.Shot.AreaId);
        }

        private bool LiveEnemy(Shot shot,DamageModel victim)=>
            (int)victim.BattleSlotId>0 && victim.BattleSlotId!=shot.Side &&
            float.IsFinite(victim.CurrentHealth) && victim.CurrentHealth>0 &&
            c.Battle._battleParticipantSystem?.IsEnemy(shot.Side,victim.BattleSlotId)==true;

        private bool CaptureTarget(Shot shot,DamageModel? victim)
        {
            // A verified private shell can have a ground target. A contested
            // handle never authorizes a repair without a known enemy model.
            if(shot.Route==Mapping.Conflict && !c.Rules.ReviewedBinary)return false;
            if(victim==null)return shot.Route!=Mapping.Conflict;
            if(!LiveEnemy(shot,victim))return false;
            var h=victim.StatsHandle;
            if(h.Entity.IsNone || h.Entity.IsAny)return false;
            shot.TargetEntity=victim.EntityId;
            shot.TargetSide=victim.BattleSlotId;
            shot.TargetHandle=Identity.Of(h);
            return true;
        }

        private bool VerifiedTarget(Shot shot,int direct,out DamageModel? victim)
        {
            victim=TargetModel(shot.ImpactTarget);
            if(shot.CombatKey==IntPtr.Zero || shot.CombatKey!=c.Battle._combatSystem.Pointer ||
               shot.PoolKey==IntPtr.Zero || shot.PoolKey!=shot.PoolOwner.Pointer)return false;
            if(shot.Route==Mapping.Conflict && !c.Rules.ReviewedBinary)return false;
            if(!shot.TargetHandle.HasValue)
                return shot.Route!=Mapping.Conflict && victim==null && direct==shot.ImpactTarget;
            if(victim==null || (int)victim.DamageModelId!=shot.TargetModelId ||
               victim.EntityId!=shot.TargetEntity || victim.BattleSlotId!=shot.TargetSide ||
               Identity.Of(victim.StatsHandle)!=shot.TargetHandle.Value || !LiveEnemy(shot,victim))return false;
            if(direct==shot.ImpactTarget)return true;
            // Only a direct member <-> squad alias is acceptable, not siblings.
            return (victim.EntityId==direct || victim.EntityId==shot.ImpactTarget) &&
                TargetModel(direct)?.DamageModelId==victim.DamageModelId;
        }

        // SetInfo sometimes runs inside a later CreateAreaOfEffect, before its
        // result exists. Require the engine's live ID -> object binding instead.
        private bool VerifiedInsideCreate(CreatePending frame,CombatAreaOfEffect area,CombatAreaOfEffectId id,
            int owner,string explosion,int target)
        {
            var shot=frame.Shot;
            var combat=c.Battle._combatSystem;
            if(!c.Rules.ReviewedBinary || frame.Sync || frame.Ambiguous || frame.InsideId.HasValue || shot.AreaCreated ||
               frame.System!=combat.Pointer || frame.Tick!=c.Battle.CurrentTick ||
               id==default || id==CombatAreaOfEffectId.Invalid || owner!=frame.Owner ||
               frame.Explosion!=explosion || target!=frame.Direct ||
               !Near(frame.Hit,shot.Profile.Impact) || !Near(frame.Blast,shot.Profile.Blast) ||
               !Near(frame.AP,shot.Profile.StockAP))return false;
            var pool=combat._combatAreaOfEffects;
            if(pool==null || !pool.TryGetActive(id,out var allocated) || allocated==null || allocated.Pointer!=area.Pointer)
            {
                Note("area-pool:"+shot.Trace,$"inside-create area ID/pointer unverified unit={shot.Unit} shot={shot.Entity} area={(int)id}");
                return false;
            }
            return ReferenceEquals(creating,frame) && !frame.Ambiguous;
        }

        // One native create result or an active pool-backed scope, one set.
        // A tracked time/target match alone is never write authority.
        private void ApplyDelayedArea(CombatAreaOfEffect area,CombatAreaOfEffectId id,int owner,string explosion,
            BattleSlotId side,int target,ref float hit,ref float blast,ref float ap,string ability,string gun,bool shield)
        {
            var frame=creating;
            Shot shot;
            if(frame==null)
            {
                if(!areaById.Remove(id,out var confirmed) || !confirmed.AreaCreated || confirmed.AreaId!=id)return;
                shot=confirmed;
            }
            else
            {
                shot=frame.Shot;
                if(areaById.Remove(id,out var prior))
                {
                    prior.AsyncConsumed=shot.AsyncConsumed=true;
                    createAmbiguous++;
                    return;
                }
            }
            if(shot.AsyncConsumed)return;
            shot.AsyncConsumed=true;
            if(!shot.AsyncEligible || !shot.ImpactDone || shot.Blocked || shot.AreaAdjusted ||
               shot.Profile==Walker || shot.Route!=Mapping.Conflict ||
               area.Pointer==IntPtr.Zero || !setLinks.TryGetValue(area.Pointer,out var linked) ||
               !ReferenceEquals(shot,linked.Shot) || !InWindow(shot) || !tracked.Contains(shot) ||
               !MatchSetInfoArgs(shot,owner,explosion,side,target,ability,gun,shield) ||
               !Reauthorize(shot,out _))return;
            if(!VerifiedTarget(shot,target,out var victim) || victim==null || !VerifiedDelayedShell(shot))return;
            var profile=shot.Profile;
            if(!Near(hit,profile.Impact) || !Near(blast,profile.Blast) || !Near(ap,profile.StockAP))return;
            if(frame!=null)
            {
                if(!VerifiedInsideCreate(frame,area,id,owner,explosion,target))return;
                frame.InsideId=id;
                insideCreateWrites++;
            }
            hit=profile.Impact*shot.Factor;
            blast=profile.Blast*shot.Factor;
            ap=profile.TargetAP(shot.Extra);
            if(areas.Count<128)
                areas[area.Pointer]=new AreaReceipt(shot,id,owner,target,victim.EntityId,victim.DamageModelId,true,true);
            shot.AreaAdjusted=true;
            asyncApplied++;
            areaInputCount++;
            if(asyncApplied<=MaxProbeLogs)
                c.Log(FormattableString.Invariant($"{Prefix}area-input unit={shot.Unit} shot={shot.Entity} area={(int)id} target={target} result=async-corrected impact={hit} blast={blast} ap={ap} link={(frame==null?"create-id":"create-scope")}"));
        }

        // The projectile can target a member while the damage event names its
        // squad. Resolve the model now, not by guessing from the first splash.
        private DamageModel? TargetModel(int entity)
        {
            var combat=c.Battle._combatSystem;
            bool direct=combat.TryGetDamageModelId(entity,out var id) && id!=DamageModelId.Invalid;
            if(!direct)
            {
                if(!combat.TryGetDamageModelMemberId(entity,out var member) || member==DamageModelMemberId.Invalid)return null;
                id=combat.GetDamageModelIdForMemberId(member);
            }
            if(id==DamageModelId.Invalid || !combat.TryGetDamageModel(id,out var victim) || victim==null ||
               victim.DamageModelId!=id || victim.EntityId<=0 || (direct && victim.EntityId!=entity))return null;
            return victim;
        }

        // Never write the contested ECS handle or multiply a downstream value
        // blindly. SetInfo can receive stock fields even after an ECS write.
        internal void SetArea(CombatAreaOfEffect area,CombatAreaOfEffectId id,int owner,string explosion,
            BattleSlotId side,int target,ref float hit,ref float blast,ref float ap,string ability,string gun,bool shield)
        {
            areas.Remove(area.Pointer);
            var scope=areaShot;
            if(scope==null)
            {
                ApplyDelayedArea(area,id,owner,explosion,side,target,ref hit,ref blast,ref ap,ability,gun,shield);
                return;
            }
            areaShot=null;
            var shot=scope.Shot;
            var profile=shot.Profile;
            if(creating is {Ambiguous:true})return;
            if(scope.Route==Mapping.Conflict && (shot.Blocked || id==default))return;
            if(scope.Route==Mapping.Conflict && areaById.Remove(id,out var prior) && !ReferenceEquals(prior,shot))
            {
                prior.AsyncConsumed=shot.AsyncConsumed=true;
                createAmbiguous++;
                return;
            }
            if(scope.Tick!=c.Battle.CurrentTick || !Active(shot.Side) || profile==Walker ||
               !shots.TryGetValue(shot.Pointer,out var live) || !ReferenceEquals(live,shot))return;
            if(area.Pointer==IntPtr.Zero || id==CombatAreaOfEffectId.Invalid || shield || side!=shot.Side ||
               (owner!=shot.Unit && owner!=shot.Parent) || target<=0 ||
               string.IsNullOrEmpty(explosion) || explosion!=scope.Explosion ||
               !string.IsNullOrEmpty(ability) || gun!=profile.Gun)
            {
                Note("area-skip:"+shot.Trace,$"area rejected unit={shot.Unit} shot={shot.Entity} owner={owner} target={target}/{scope.Target} gun={gun} explosion={explosion}/{scope.Explosion} shield={shield}");
                return;
            }
            if(shot.PoolOwner.Pointer!=c.Battle._projectileSystem.Pointer ||
               !shot.PoolOwner.IsProjectile(shot.Entity,out var projectileId) || projectileId!=shot.Id ||
               !shot.PoolOwner._projectiles.TryGet(shot.Id,out var p) || p==null ||
               !SameShot(p,shot) || !Ordinary(p,profile) || p.TargetId!=scope.Target ||
               p.Config.ExplosionIdentifier!=explosion ||
               !Authorize(profile,shot.Parent,side,shot.Weapon,out var unit,out var weapon,out var factor,out var tier) ||
               unit.EntityId!=shot.Unit || unit.UnitId!=shot.UnitKey || weapon.OwningEntityId!=shot.WeaponOwner ||
               Identity.Of(weapon.StatsHandle)!=shot.WeaponHandle || !Near(factor,shot.Factor) || tier!=shot.Extra)return;

            if(!VerifiedTarget(shot,target,out var victim))return;
            float goalHit=profile.Impact*factor,goalBlast=profile.Blast*factor,goalAP=profile.TargetAP(tier);
            // A verified readback can include veterancy. Preserve that exact
            // value; repair only an unscaled stock channel. If an upstream
            // write was refused, do not override that decision here.
            bool Known(float value,float stock,float goal,float? applied)
            {
                if(scope.Route==Mapping.Conflict || Near(stock,goal))return Near(value,stock);
                return applied.HasValue && (Near(value,stock) || Near(value,goal) || Near(value,applied.Value));
            }
            bool eligible=scope.StockShell &&
                Near(p.Config.ImpactDamage,profile.Impact) && Near(p.Config.BlastDamage,profile.Blast) &&
                Near(p.Config.ArmorPenetration,profile.StockAP) &&
                Known(p.BaseImpactDamage,profile.Impact,goalHit,shot.ImpactApplied) &&
                Known(p.BaseBlastDamage,profile.Blast,goalBlast,shot.BlastApplied) &&
                Known(p.ArmorPenetration,profile.StockAP,goalAP,shot.APApplied) &&
                Known(hit,profile.Impact,goalHit,shot.ImpactApplied) &&
                Known(blast,profile.Blast,goalBlast,shot.BlastApplied) && Known(ap,profile.StockAP,goalAP,shot.APApplied);
            // A debuff can bring a correctly boosted round back to stock.
            // Its measured effective value wins over a guessed lost handoff.
            static bool Missing(float value,float stock,float? applied)=>
                Near(value,stock) && (!applied.HasValue || !Near(value,applied.Value));
            bool repairHit=Missing(hit,profile.Impact,shot.ImpactApplied);
            bool repairBlast=Missing(blast,profile.Blast,shot.BlastApplied);
            bool adjust=eligible && (repairHit || repairBlast || !Near(ap,goalAP));
            if(areas.Count<128)
                areas[area.Pointer]=new AreaReceipt(shot,id,owner,target,victim?.EntityId??target,
                    victim?.DamageModelId??DamageModelId.Invalid,adjust);
            areaInputCount++;
            shot.SetInfoSeen=true;
            if(adjust)shot.AreaAdjusted=true;
            string result=adjust?"corrected":eligible?"forwarded":"unrecognized";
            Note("area-input:"+shot.Trace+result,$"area-input unit={shot.Unit} shot={shot.Entity} target={target} route={scope.Route} input={hit}/{blast}/{ap} goal={goalHit}/{goalBlast}/{goalAP} result={result}");
            if(!adjust)return;
            if(repairHit)hit=goalHit;
            if(repairBlast)blast=goalBlast;
            ap=goalAP;
        }

        // A splash or a duplicate notification must not replace the AP or hit
        // of the primary victim. The direct hit itself may have killed it.
        private AreaReceipt? MatchingArea(CombatAreaOfEffect area,DamageModel target)
        {
            if(!areas.TryGetValue(area.Pointer,out var receipt))return null;
            var shot=receipt.Shot;
            if(shot.HitRecorded || !InWindow(shot) || shot.CombatKey!=c.Battle._combatSystem.Pointer ||
               area.Id!=receipt.Id || area.OwnerEntityId!=receipt.Owner || area.BattleSlotId!=shot.Side ||
               area.DirectShieldHit || area.DirectHitEntityId!=receipt.Direct || target.EntityId!=receipt.Victim ||
               (receipt.Model!=DamageModelId.Invalid && target.DamageModelId!=receipt.Model) ||
               (shot.TargetHandle.HasValue && (target.BattleSlotId!=shot.TargetSide ||
                shot.TargetHandle.Value!=Identity.Of(target.StatsHandle))) ||
               (int)target.BattleSlotId<=0 || target.BattleSlotId==shot.Side || !string.IsNullOrEmpty(area.SourceAbilityIdentifier) ||
               area.SourceWeaponIdentifier!=shot.Profile.Gun || !Active(shot.Side) ||
               c.Battle._battleParticipantSystem?.IsEnemy(shot.Side,target.BattleSlotId)!=true)return null;
            return receipt;
        }

        internal void RecordArea(CombatAreaOfEffect area,DamageModel target,float incoming,float applied,bool save)
        {
            if(!float.IsFinite(incoming) || !float.IsFinite(applied))return;
            if(MatchingArea(area,target) is not { } receipt)return;
            var shot=receipt.Shot;
            shot.HitRecorded=true;
            areas.Remove(area.Pointer);
            setLinks.Remove(area.Pointer);
            areaHitCount++;
            var key=(shot.Profile,shot.Extra,receipt.Adjusted);
            if(hitReports.GetValueOrDefault(key)>=16)return;
            hitReports[key]=hitReports.GetValueOrDefault(key)+1;
            string resolved=receipt.ResolutionAP?.ToString(System.Globalization.CultureInfo.InvariantCulture)??"?";
            var eventName=receipt.Async?"area-hit-async":"area-hit";
            c.Log(FormattableString.Invariant($"{Prefix}{eventName} unit={shot.Unit} shot={shot.Entity} target={target.EntityId} targetDm={(int)target.DamageModelId} direct={receipt.Direct} ammo={shot.Profile.Ammo} tier={shot.Extra} adjustedAtArea={receipt.Adjusted} impact={area.DirectHitDamage} blast={area.SplashDamage} ap={area.ArmorPenetration} resolverAP={resolved} expectedAP={shot.Profile.TargetAP(shot.Extra)} armor={target.Armor} incoming={incoming} applied={applied} save={save} tick={c.Battle.CurrentTick}"));
        }
    }
}
