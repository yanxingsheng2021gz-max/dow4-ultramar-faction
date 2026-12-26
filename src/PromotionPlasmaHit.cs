using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Systems;

namespace Ultramar;

// Area identity and telemetry only. Never hook the global hit pipeline.
internal static partial class PromotionPlasma
{
    private const int HitWindowTicks=120;
    private const int MaxTracked=32;
    private const int MaxProbeLogs=32;
    private const string ProbePrefix="[PlasmaProbe] ";
    private const string SummaryPrefix="[PlasmaSummary] ";

    private static string Tick(float value)=>value.ToString("0.#####",CultureInfo.InvariantCulture);
    private static string KeyText(Identity id)=>id.Id+":"+id.Generation;
    private static string HandleNote(Shot shot) =>
        $"mapped.has={shot.MappedHas} mapped.key={KeyText(shot.MappedKey)} mapped.none={shot.MappedNone} mapped.any={shot.MappedAny} "+
        $"mapped.entity={(shot.MappedEntityOk?shot.MappedEntity.ToString(CultureInfo.InvariantCulture):shot.MappedTryFailed?"error":"absent")} "+
        $"shot.entity={shot.Entity} shot.handle={KeyText(shot.Handle)}";

    private sealed record CreatePending(int Serial,IntPtr System,Shot Shot,int Tick,bool Sync,int Owner,string Explosion,
        int Direct,float Hit,float Blast,float AP)
    {
        internal bool Ambiguous;
        internal IntPtr Linked;
        internal CombatAreaOfEffectId? InsideId;
    }

    private static void CreatingArea(CombatSystem __instance,int __0,string __1,BattleSlotId __4,int __5,float __8,float __9,float __10,
        string __14,string __15,bool __17,ref int __state)
    {
        __state=0;
        var s=Volatile.Read(ref current);
        if(s==null)return;
        try
        {
            Interlocked.Increment(ref s.createCalls);
            if(!s.SameThread || !s.CreateReady)return;
            __state=s.BeginCreate(__instance,__0,__1,__4,__5,__8,__9,__10,__14,__15,__17);
        }
        catch(Exception e){s.Fault("create-area",e);}
    }

    private static void CreatedArea(CombatSystem __instance,CombatAreaOfEffectId __result,int __state)
    {
        var s=Volatile.Read(ref current);
        if(s==null || !s.SameThread || __state==0)return;
        try{s.EndCreate(__state,__instance,__result);}
        catch(Exception e){s.Fault("created-area",e);}
    }

    private sealed partial class Session
    {
        internal bool CreateReady;
        internal int qualifiedCount,conflictCount,fieldWrites,ecsWrites;
        internal int areaInputCount,areaHitCount,areaCreateMatched,createCalls,createAmbiguous;
        internal int setInfoSyncCount,setInfoAsyncCount,setInfoLogs,areaResolveCount,resolveLogs,createLogs;
        internal int asyncApplied,createFailed,insideCreateWrites;
        private int createSerial;
        private readonly List<Shot> tracked=new();
        private CreatePending? creating;
        private readonly Dictionary<CombatAreaOfEffectId,Shot> areaById=new();
        private readonly Dictionary<IntPtr,(Shot Shot,int Tick)> setLinks=new();

        private void PruneTracked()
        {
            int now=c.Battle.CurrentTick;
            tracked.RemoveAll(s=>s.ImpactTick==0 || now<s.ImpactTick || now-s.ImpactTick>HitWindowTicks);
            if(tracked.Count>MaxTracked)tracked.RemoveRange(0,tracked.Count-MaxTracked);
            ExpireCreate();
            if(setLinks.Count>0)
                foreach(var k in setLinks.Where(x=>now<x.Value.Tick || now-x.Value.Tick>HitWindowTicks || !InWindow(x.Value.Shot)).Select(x=>x.Key).ToArray())
                    setLinks.Remove(k);
        }
        internal void Track(Shot shot)
        {
            PruneTracked();
            if(areaById.Count>0)
                foreach(var id in areaById.Where(pair=>!InWindow(pair.Value)).Select(pair=>pair.Key).ToArray())
                    areaById.Remove(id);
            if(!tracked.Contains(shot))tracked.Add(shot);
            if(tracked.Count>MaxTracked)tracked.RemoveRange(0,tracked.Count-MaxTracked);
        }
        private bool InWindow(Shot shot)
        {
            int now=c.Battle.CurrentTick;
            return shot.ImpactTick!=0 && now>=shot.ImpactTick && now-shot.ImpactTick<=HitWindowTicks;
        }
        private bool SameTarget(int a,int b)
        {
            if(a<=0 || b<=0)return false;
            if(a==b)return true;
            var da=TargetModel(a);
            var db=TargetModel(b);
            return da!=null && db!=null && da.DamageModelId==db.DamageModelId;
        }
        private static Shot? UniqueShot(List<Shot> matches,out bool ambiguous)
        {
            ambiguous=matches.Count>1;
            return matches.Count==1?matches[0]:null;
        }
        private bool Reauthorize(Shot shot,out string reason)
        {
            reason="";
            if(!Active(shot.Side)){reason="inactive";return false;}
            if(!Authorize(shot.Profile,shot.Parent,shot.Side,shot.Weapon,out var unit,out var weapon,out float factor,out int tier) ||
               unit.EntityId!=shot.Unit || unit.UnitId!=shot.UnitKey || weapon.OwningEntityId!=shot.WeaponOwner ||
               Identity.Of(weapon.StatsHandle)!=shot.WeaponHandle || !Near(factor,shot.Factor) || tier!=shot.Extra)
            {
                reason="reauthorize";
                return false;
            }
            return true;
        }

        private bool MatchCreateArgs(Shot shot,int owner,string identifier,BattleSlotId side,int direct,string ability,string weapon,bool shield)
        {
            if(shield || !string.IsNullOrEmpty(ability) || side!=shot.Side || identifier!=shot.Explosion ||
               weapon!=shot.Profile.Gun || !(owner==shot.Unit || owner==shot.Parent || owner==shot.WeaponOwner) ||
               !SameTarget(direct,shot.ImpactTarget))return false;
            return true;
        }

        private bool MatchSetInfoArgs(Shot shot,int owner,string explosion,BattleSlotId side,int target,string ability,string gun,bool shield)
        {
            if(shield || !string.IsNullOrEmpty(ability) || side!=shot.Side || explosion!=shot.Explosion ||
               gun!=shot.Profile.Gun || !(owner==shot.Unit || owner==shot.Parent || owner==shot.WeaponOwner) ||
               !SameTarget(target,shot.ImpactTarget))return false;
            return true;
        }

        private void AbandonCreate(CreatePending pending)
        {
            pending.Shot.AsyncConsumed=true;
            // Failed native creates do not necessarily receive Release. A
            // stale observation must never shadow the next pool allocation.
            if(pending.Linked!=IntPtr.Zero && setLinks.TryGetValue(pending.Linked,out var linked) &&
               ReferenceEquals(linked.Shot,pending.Shot))setLinks.Remove(pending.Linked);
            if(pending.Linked!=IntPtr.Zero && areas.TryGetValue(pending.Linked,out var receipt) &&
               ReferenceEquals(receipt.Shot,pending.Shot))areas.Remove(pending.Linked);
        }
        private void ExpireCreate()
        {
            if(creating is not { } old || old.Tick==c.Battle.CurrentTick)return;
            AbandonCreate(old);
            creating=null;
            createFailed++;
        }
        private bool Unclaimed(Shot shot)=>!shot.AsyncConsumed && !shot.SetInfoSeen && !shot.Blocked &&
            !shot.AreaAdjusted && InWindow(shot) && Active(shot.Side);

        private bool RejectNestedCreate()
        {
            ExpireCreate();
            if(creating is not { } outer)return false;
            // Neither another impact nor a recursive create may use the outer shot's authority.
            outer.Ambiguous=true;
            outer.Shot.AsyncConsumed=true;
            createAmbiguous++;
            return true;
        }

        internal int BeginCreate(CombatSystem system,int owner,string identifier,BattleSlotId side,int direct,float hit,float blast,float ap,
            string ability,string weapon,bool shield)
        {
            if(creating!=null && RejectNestedCreate())return 0;
            if(areaShot==null && tracked.Count==0)return 0;
            bool sameSystem=system!=null && system.Pointer!=IntPtr.Zero && system.Pointer==c.Battle._combatSystem.Pointer;
            // A synchronous scope cannot overrule conflicting native create evidence.
            if(areaShot is {Route:Mapping.Conflict} active && (!sameSystem ||
               !MatchCreateArgs(active.Shot,owner,identifier,side,direct,ability,weapon,shield) ||
               !Near(hit,active.Shot.Profile.Impact) || !Near(blast,active.Shot.Profile.Blast) ||
               !Near(ap,active.Shot.Profile.StockAP)))
            {
                active.Shot.Blocked=true;
                areaShot=null;
                return 0;
            }
            if(!sameSystem || system==null || (weapon!=TankPlasma.Gun && weapon!=TankLaser.Gun))return 0;
            Shot? shot=null;
            if(areaShot is { } scope && MatchCreateArgs(scope.Shot,owner,identifier,side,direct,ability,weapon,shield) &&
               (scope.Shot.ImpactTick==0 || InWindow(scope.Shot)))shot=scope.Shot;
            if(shot==null)
            {
                var list=tracked.Where(s=>Unclaimed(s) &&
                    MatchCreateArgs(s,owner,identifier,side,direct,ability,weapon,shield)).ToList();
                shot=UniqueShot(list,out bool ambiguous);
                if(ambiguous)createAmbiguous++;
            }
            if(shot==null && (shield || !string.IsNullOrEmpty(ability)))
            {
                foreach(var s in tracked)
                    if(InWindow(s) && Active(s.Side) && side==s.Side && identifier==s.Explosion &&
                       weapon==s.Profile.Gun && (owner==s.Unit || owner==s.Parent || owner==s.WeaponOwner) &&
                       SameTarget(direct,s.ImpactTarget))s.Blocked=true;
            }
            if(shot==null || shot.AreaCreated || shot.AsyncConsumed || shot.SetInfoSeen || shot.Blocked)return 0;
            int id=++createSerial;
            creating=new CreatePending(id,system.Pointer,shot,c.Battle.CurrentTick,ReferenceEquals(areaShot?.Shot,shot),
                owner,identifier??"",direct,hit,blast,ap);
            return id;
        }

        internal void EndCreate(int state,CombatSystem system,CombatAreaOfEffectId result)
        {
            if(creating is not { } pending || pending.Serial!=state)return;
            creating=null;
            if(pending.Ambiguous){AbandonCreate(pending);return;}
            var shot=pending.Shot;
            if(system==null || system.Pointer!=pending.System || system.Pointer!=c.Battle._combatSystem.Pointer ||
               pending.Tick!=c.Battle.CurrentTick || !InWindow(shot) || result==CombatAreaOfEffectId.Invalid ||
               result==default || pending.InsideId.HasValue && pending.InsideId.Value!=result)
            {
                AbandonCreate(pending);
                createFailed++;
                if(pending.InsideId.HasValue)
                    Note("inside-mismatch","inside-create pool ID differs from native result; no second correction");
                if(createLogs<8){createLogs++;c.Log(FormattableString.Invariant($"{ProbePrefix}create-fail unit={shot.Unit} shot={shot.Entity} result={(int)result} owner={pending.Owner} direct={pending.Direct} input={Tick(pending.Hit)}/{Tick(pending.Blast)}/{Tick(pending.AP)} tick={c.Battle.CurrentTick}"));}
                return;
            }
            if(areaById.Remove(result,out var prior))
            {
                prior.AsyncConsumed=true;
                AbandonCreate(pending);
                createAmbiguous++;
                return;
            }
            if(!pending.InsideId.HasValue)
            {
                if(shot.AsyncConsumed || shot.AreaCreated || shot.SetInfoSeen || areaById.Count>=128)
                {AbandonCreate(pending);return;}
                areaById[result]=shot;
                shot.AsyncEligible &= Near(pending.Hit,shot.Profile.Impact) && Near(pending.Blast,shot.Profile.Blast) &&
                    Near(pending.AP,shot.Profile.StockAP);
            }
            shot.AreaCreated=true;
            shot.AreaId=result;
            areaCreateMatched++;
            if(createLogs<MaxProbeLogs)
            {
                createLogs++;
                c.Log(FormattableString.Invariant($"{ProbePrefix}create-area unit={shot.Unit} shot={shot.Entity} areaId={(int)result} owner={pending.Owner} side={(int)shot.Side} direct={pending.Direct} target={shot.ImpactTarget} explosion={pending.Explosion} input={Tick(pending.Hit)}/{Tick(pending.Blast)}/{Tick(pending.AP)} goal={Tick(shot.Profile.Impact*shot.Factor)}/{Tick(shot.Profile.Blast*shot.Factor)}/{shot.Profile.TargetAP(shot.Extra)} sync={(pending.Sync?1:0)} tick={pending.Tick} tickDelta={c.Battle.CurrentTick-shot.ImpactTick} route={shot.Route}"));
            }
        }

        internal void ObserveSetInfo(CombatAreaOfEffect area,CombatAreaOfEffectId id,int owner,string explosion,BattleSlotId side,
            int target,float hit,float blast,float ap,string ability,string gun,bool shield)
        {
            if(area==null)return;
            ExpireCreate();
            if(creating is {Sync:false} frame && (setLinks.ContainsKey(area.Pointer) || areas.ContainsKey(area.Pointer)))
            {
                frame.Shot.AsyncConsumed=true;
                createAmbiguous++;
            }
            setLinks.Remove(area.Pointer);
            Shot? shot=null;string link="";
            if(areaShot is { } scope && MatchSetInfoArgs(scope.Shot,owner,explosion,side,target,ability,gun,shield))
            {shot=scope.Shot;link="scope";}
            if(shot==null && areaById.TryGetValue(id,out var byId) && MatchSetInfoArgs(byId,owner,explosion,side,target,ability,gun,shield))
            {shot=byId;link="create-id";}
            if(shot==null)
            {
                var list=tracked.Where(s=>Unclaimed(s) &&
                    MatchSetInfoArgs(s,owner,explosion,side,target,ability,gun,shield)).ToList();
                shot=UniqueShot(list,out _);
                if(shot!=null)link=ReferenceEquals(creating?.Shot,shot)?"create-scope":"ticket";
            }
            if(shot==null && (shield || !string.IsNullOrEmpty(ability)))
            {
                foreach(var s in tracked)
                    if(InWindow(s) && Active(s.Side) && side==s.Side && explosion==s.Explosion &&
                       gun==s.Profile.Gun && (owner==s.Unit || owner==s.Parent || owner==s.WeaponOwner) &&
                       SameTarget(target,s.ImpactTarget))s.Blocked=true;
            }
            bool sync=shot!=null && areaShot!=null && ReferenceEquals(areaShot.Shot,shot);
            if(shot!=null)
            {
                if(shot.SetInfoSeen)shot.AsyncConsumed=true;
                shot.SetInfoSeen=true;
                if(creating is {Sync:false} open && ReferenceEquals(open.Shot,shot))open.Linked=area.Pointer;
                if(area.Pointer!=IntPtr.Zero){if(setLinks.Count>=128)PruneTracked();if(setLinks.Count<128)setLinks[area.Pointer]=(shot,c.Battle.CurrentTick);}
                if(sync)setInfoSyncCount++;else setInfoAsyncCount++;
                if(setInfoLogs<MaxProbeLogs)
                {
                    setInfoLogs++;
                    c.Log(FormattableString.Invariant($"{ProbePrefix}set-info unit={shot.Unit} shot={shot.Entity} areaId={(int)id} owner={owner} side={(int)side} direct={target} target={shot.ImpactTarget} input={Tick(hit)}/{Tick(blast)}/{Tick(ap)} goal={Tick(shot.Profile.Impact*shot.Factor)}/{Tick(shot.Profile.Blast*shot.Factor)}/{shot.Profile.TargetAP(shot.Extra)} sync={(sync?1:0)} tickDelta={c.Battle.CurrentTick-shot.ImpactTick} link={link} gun={gun} explosion={explosion} shield={shield} tick={c.Battle.CurrentTick}"));
                }
            }
            else if(areaShot!=null && setInfoLogs<MaxProbeLogs)
            {
                setInfoLogs++;
                c.Log(FormattableString.Invariant($"{ProbePrefix}set-info match=none areaId={(int)id} owner={owner} side={(int)side} direct={target} input={Tick(hit)}/{Tick(blast)}/{Tick(ap)} sync=1 gun={gun} explosion={explosion} shield={shield} tick={c.Battle.CurrentTick}"));
            }
        }

        internal void BeginResolve(CombatSystem system,DamageModel target,CombatAreaOfEffect area,float ap)
        {
            if(system==null || target==null || area==null || !SameThread ||
               system.Pointer!=c.Battle._combatSystem.Pointer)return;
            if(area.DirectShieldHit || !string.IsNullOrEmpty(area.SourceAbilityIdentifier))
            {
                foreach(var s in tracked)
                    if(InWindow(s) && Active(s.Side) && area.BattleSlotId==s.Side &&
                       (area.OwnerEntityId==s.Unit || area.OwnerEntityId==s.Parent || area.OwnerEntityId==s.WeaponOwner) &&
                       (string.IsNullOrEmpty(area.SourceWeaponIdentifier) || area.SourceWeaponIdentifier==s.Profile.Gun) &&
                       SameTarget(area.DirectHitEntityId,s.ImpactTarget))s.Blocked=true;
            }
            if(!float.IsFinite(ap) || MatchingArea(area,target) is not { } receipt ||
               receipt.ResolutionAP.HasValue)return;
            receipt.ResolutionAP=ap;
            areaResolveCount++;
            if(resolveLogs>=MaxProbeLogs)return;
            resolveLogs++;
            var shot=receipt.Shot;
            string link=receipt.Async?"async-receipt":"area-receipt";
            c.Log(FormattableString.Invariant($"{ProbePrefix}area-resolve unit={shot.Unit} shot={shot.Entity} areaId={(int)area.Id} link={link} targetEntity={target.EntityId} targetDm={(int)target.DamageModelId} targetArmor={Tick(target.Armor)} apArg={Tick(ap)} areaAP={Tick(area.ArmorPenetration)} areaHit={Tick(area.DirectHitDamage)} areaBlast={Tick(area.SplashDamage)} tick={c.Battle.CurrentTick}"));
        }

        internal void Summary()
        {
            c.Log(FormattableString.Invariant($"{SummaryPrefix}globalDamageHooks=off qualified={qualifiedCount} conflict={conflictCount} field={fieldWrites} ecs={ecsWrites} areaCreate={areaCreateMatched} areaInput={areaInputCount} setSync={setInfoSyncCount} setAsync={setInfoAsyncCount} areaResolve={areaResolveCount} areaHit={areaHitCount} asyncAreaWrites={asyncApplied} createCalls={createCalls} createAmbiguous={createAmbiguous} createFailed={createFailed} insideCreateWrites={insideCreateWrites}"));
            if(conflictCount>0 && asyncApplied==0 && areaInputCount==0)
                c.Warn($"{SummaryPrefix}conflict with no verified area write; unproven damage left unchanged.");
        }

        internal void ResetAreaProbes()
        {
            tracked.Clear();
            creating=null;
            areaById.Clear();
            setLinks.Clear();
        }
    }
}
