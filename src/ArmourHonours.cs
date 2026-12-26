using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Stats;
using Vision=KingArt.BattleLib.Public.Combat.Components.VisionRange;
using Reach=KingArt.BattleLib.Public.Combat.Components.MaxRange;
using OwnerId=KingArt.BattleLib.Public.Entities.Entities.Components.EntityId;
using WeaponIds=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Combat.WeaponModelId>;

namespace Ultramar;

// Instance sight for elite scouts and promoted Executioners, plus tank cannon
// range. Neither the shared templates nor the existing armour are modified.
internal static class ArmourHonours
{
    private const string Plasma="unit_spm_repulsorexec_plasmainci_default";
    private const string Laser="unit_spm_repulsorexec_lasdestroyer";
    private const string First="upg_um_executioner", Final="upg_um_macragge";
    private const string Scout="unit_spm_infiltrat_boltcarbine_default";
    private const string Vanguard="upg_um_vanguard", Elite="upg_um_scoutelite";
    private const string Prefix="[ArmourHonours] ";
    private static Session? live;

    internal static void Begin(Context c)
    {
        if(!c.Rules.Enabled || c.Rules.AuditOnly || !c.Rules.EnablePromotions || c.Battle._isMultiplayerGame)return;
        var session=new Session(c);
        if(Interlocked.CompareExchange(ref live,session,null)!=null)return;
        c.Undo(session.Close);
    }

    internal static void Refresh(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        var s=Volatile.Read(ref live);
        if(s==null || s.C!=c || (rule.Unit,rule.Id) is not ((Plasma,First or Final) or (Scout,Elite)) ||
           entity<=0 || (int)side<=0 || !Array.Exists(c.Rules.Promotions,p=>ReferenceEquals(p,rule)))return;
        s.Check(entity,side,rule);
    }

    internal static void Tick(Context c)
    {
        var s=Volatile.Read(ref live);
        if(s!=null && s.C==c)s.Audit();
    }

    private readonly record struct Key(int Id,ushort Gen)
    {
        internal static Key Of(StatsHandle h)
        {
            var i=h.Entity._Identity_k__BackingField;
            return new(i.Id,i.Generation);
        }
    }
    private sealed record Tracked(int Entity,BattleSlotId Side,UnitId Id,PromotionRule Rank);
    private readonly record struct Values(float Base,float Value,float Flat,float Relative,float Multiplier,bool Dirty);
    private static bool Near(float a,float b)=>float.IsFinite(a)&&float.IsFinite(b)&&Math.Abs(a-b)<.001f;
    private sealed record Applied<T>(StatsHandle Handle,T Original,Values Expected,int Resets,WeaponModelId Gun,UnitId Owner) where T:unmanaged
    {
        internal float Target=>Expected.Base;
    }

    // These two ECS components have identical modifier semantics. Read and
    // write one typed value at a time; never add missing native components.
    private sealed class Channel<T> where T:unmanaged
    {
        private readonly Session s;
        private readonly Func<T,Values> read;
        private readonly Func<T,float,float,T> update;
        private readonly Dictionary<int,Applied<T>> edits=new();
        // A write may succeed before its wrapper throws. Keep that candidate
        // separate from the last verified rank until an exact readback.
        private readonly Dictionary<int,Applied<T>> pending=new();
        private readonly HashSet<int> restoring=new();
        private readonly HashSet<Key> refused=new();
        private bool skipNative;
        internal Channel(Session session,Func<T,Values> fields,Func<T,float,float,T> adjust)
        {s=session;read=fields;update=adjust;}
        // The engine may have consumed IsDirty by the time a readback succeeds.
        private static bool Committed(Values actual,Values expected)=>
            actual==expected || expected.Dirty && actual==(expected with{Dirty=false});
        private static bool Additive(Values v)=>Near(v.Value,v.Base+v.Flat) && Near(v.Relative,0) &&
            (Near(v.Multiplier,0) || Near(v.Multiplier,1));
        private bool Load(StatsHandle h,out T row,out bool native)
        {
            var stats=s.C.Battle._statsSystem;
            row=default;native=false;
            if(h.Entity.IsNone || h.Entity.IsAny || !stats.IsAlive(ref h))return false;
            if(!skipNative)
            {
                try{if(stats.TryGet<T>(ref h,out row)){native=true;return true;}}
                catch(Exception){skipNative=true;}
            }
            var world=stats.World;
            return world!=null && world.IsAlive(h.Entity) && world.TryGetComponent<T>(h.Entity,out row);
        }
        // Read-only peek for the success log; it never writes and never
        // changes which handle Apply will verify against.
        internal bool TryRead(StatsHandle h,out Values value)
        {
            value=default;
            try
            {
                if(!Load(h,out var row,out _))return false;
                value=read(row);
                return true;
            }
            catch(Exception){return false;}
        }
        private bool Write(StatsHandle h,T old,T next,out bool uncertain)
        {
            uncertain=false;
            var stats=s.C.Battle._statsSystem;
            if(!Load(h,out var before,out var native) || read(before)!=read(old))return false;
            if(native)
            {
                uncertain=true;
                try{stats.Set<T>(ref h,next);}
                catch(Exception){skipNative=true;}
                if(!Load(h,out var check,out _))return false;
                uncertain=false;
                if(Committed(read(check),read(next)))return true;
                if(read(check)!=read(old))return false;
            }
            var world=stats.World;
            if(world==null || !world.IsAlive(h.Entity) || !world.TryGetComponent<T>(h.Entity,out var fresh) ||
               read(fresh)!=read(old))return false;
            uncertain=true;
            try{world.SetComponent<T>(h.Entity,next);}
            catch(Exception){ /* Read back before deciding whether to retry. */ }
            if(!Load(h,out var saved,out _))return false;
            uncertain=false;
            return Committed(read(saved),read(next));
        }
        private bool ResolvePending(int id,bool restoring)
        {
            if(!pending.TryGetValue(id,out var candidate))return true;
            var h=candidate.Handle;
            if(s.C.Battle._statsSystem.IsAlive(ref h))
            {
                if(!Load(h,out var actual,out _))return false;
                if(Committed(read(actual),candidate.Expected))
                {
                    edits[id]=candidate;
                    if(!restoring && candidate.Gun!=WeaponModelId.Invalid)
                        s.RefreshRange(id,candidate.Gun,h);
                }
            }
            pending.Remove(id);
            return true;
        }
        internal void Restore(int id)
        {
            try
            {
                if(!ResolvePending(id,true)){s.Note(id,typeof(T).Name+" restore still pending");return;}
                if(!edits.TryGetValue(id,out var change))return;
                var h=change.Handle;
                if(!s.C.Battle._statsSystem.IsAlive(ref h)){edits.Remove(id);return;}
                if(!Load(h,out var value,out _)){s.Note(id,typeof(T).Name+" restore unreadable");return;}
                var now=read(value);
                if(Near(now.Base,change.Target))
                {
                    if(restoring.Contains(id))
                    {
                        // The squad may have been merged or the ID reused while ECS was unavailable.
                        var stillOurs=s.RestoreOwner(id,change.Owner,h,change.Gun);
                        if(stillOurs==null)return;
                        if(stillOurs!=true || !Committed(now,change.Expected))
                        {
                            edits.Remove(id);
                            s.Note(id,typeof(T).Name+" cleanup abandoned: identity or modifiers changed");
                            return;
                        }
                    }
                    if(typeof(T)==typeof(Vision) && (!Additive(now) || s.Tagged(h,out var owner) && owner.Value!=id))
                    {
                        edits.Remove(id);
                        s.Note(id,"vision restore skipped: owner or active value changed");
                        return;
                    }
                    var original=read(change.Original);
                    T undo=now.Flat==original.Flat && now.Relative==original.Relative && now.Multiplier==original.Multiplier
                        ? change.Original : update(value,original.Base,Near(now.Base+now.Flat,now.Value)?original.Base+now.Flat:now.Value);
                    if(!Write(h,value,undo,out _)){s.Note(id,typeof(T).Name+" restore not verified");return;}
                    if(change.Gun!=WeaponModelId.Invalid)s.RefreshRange(id,change.Gun,h);
                }
                edits.Remove(id);
            }
            catch(Exception e){s.Note(id,typeof(T).Name+" restore: "+e.GetBaseException().Message);}
            finally
            {
                if(edits.ContainsKey(id) || pending.ContainsKey(id))restoring.Add(id);
                else restoring.Remove(id);
            }
        }
        internal void RetryRestores()
        {
            if(restoring.Count==0)return;
            foreach(int id in restoring.ToArray())Restore(id);
        }
        internal bool Apply(int id,UnitId owner,StatsHandle h,float stock,float target,Func<Values,bool,float> observed,
            WeaponModelId gun=WeaponModelId.Invalid,bool laser=false)
        {
            var key=Key.Of(h);
            if(restoring.Contains(id))
            {
                Restore(id);
                if(restoring.Contains(id))return false;
            }
            if(refused.Contains(key) || !ResolvePending(id,false))return false;
            if(edits.TryGetValue(id,out var old) && Key.Of(old.Handle)!=key)
            {
                Restore(id);
                if(edits.ContainsKey(id))return false;
                old=null;
            }
            int duplicate=edits.FirstOrDefault(k=>k.Key!=id && Key.Of(k.Value.Handle)==key).Key;
            if(duplicate==0 && pending.Count!=0)
                duplicate=pending.FirstOrDefault(k=>k.Key!=id && Key.Of(k.Value.Handle)==key).Key;
            if(duplicate>0)
            {
                refused.Add(key);
                Restore(duplicate);
                s.Note(id,typeof(T).Name+" shared handle, skipped");return false;
            }
            if(!Load(h,out var row,out _)){s.Note(id,typeof(T).Name+" component unavailable");return false;}
            var data=read(row);
            if(old!=null && old.Gun!=gun)
            {
                // A replacement gun reusing the same ECS slot cannot inherit
                // a previous gun's baseline or receive its rollback.
                edits.Remove(id);
                if(Near(data.Base,old.Target))
                {
                    refused.Add(key);s.Note(id,"ambiguous gun replacement, skipped");return false;
                }
                old=null;
            }
            if(laser && Near(old!=null?read(old.Original).Base:data.Base,75))
            {
                target=75*(target/stock);
                stock=75;
            }
            int resets=old?.Resets??0;
            bool owned=false;
            if(old!=null && Near(data.Base,old.Target))
            {
                if(!Near(read(old.Original).Base,stock)){Restore(id);return false;}
                owned=Committed(data,old.Expected);
                if(Near(old.Target,target))
                {
                    float actual=observed(data,owned);
                    s.Note(id,$"{typeof(T).Name} stable base={data.Base} value={data.Value} live={actual} match={Near(actual,data.Value)}");
                    return false;
                }
            }
            else if(!Near(data.Base,stock) || old!=null && ++resets>2)
            {s.Note(id,$"{typeof(T).Name} unsupported base={data.Base} stock={stock}");return false;}
            if(!Near(data.Value,observed(data,owned)) || !Additive(data) ||
               data.Value<=0 || (typeof(T)==typeof(Vision)?target<stock*.9f || target>stock*2f:target<=stock || target>stock*1.5f))
            {s.Note(id,$"{typeof(T).Name} modifiers or active value not verified");return false;}
            var next=update(row,target,target+data.Flat);
            if(read(next)!=(data with{Base=target,Value=target+data.Flat,Dirty=true}))return false;
            var candidate=new Applied<T>(h,old?.Original??row,read(next),resets,gun,owner);
            bool uncertain=false;
            try
            {
                if(!Write(h,row,next,out uncertain)){s.Note(id,typeof(T).Name+" write not verified");return false;}
                edits[id]=candidate;
            }
            finally
            {
                if(uncertain)pending[id]=candidate;
            }
            s.C.Log($"{Prefix}unit={id} {typeof(T).Name} base={data.Base}->{target} handle={key.Id}:{key.Gen}");
            return true;
        }
        internal void End(){foreach(var id in edits.Keys.Concat(pending.Keys).Distinct().ToArray())Restore(id);}
    }

    private sealed class Session
    {
        internal readonly Context C;
        private readonly Dictionary<int,Tracked> tracked=new();
        private readonly HashSet<string> reports=new();
        private readonly Channel<Vision> sight;
        private readonly Channel<Reach> range;
        private int thread,next;
        private WeaponIds? ids;
        internal Session(Context c)
        {
            C=c;
            sight=new(this,v=>new(v.BaseValue,v.Value,v.AbsoluteModifier,v.RelativeModifier,v.MultiplicativeModifier,v.IsDirty),
                (v,b,x)=>{v.BaseValue=b;v.Value=x;v.IsDirty=true;return v;});
            range=new(this,v=>new(v.BaseValue,v.Value,v.AbsoluteModifier,v.RelativeModifier,v.MultiplicativeModifier,v.IsDirty),
                (v,b,x)=>{v.BaseValue=b;v.Value=x;v.IsDirty=true;return v;});
        }
        internal void Note(int id,string text)
        {
            string value=$"unit={id} {text}";
            if(reports.Count<128 && reports.Add(value))C.Log(Prefix+value);
        }
        private bool Local()
        {
            var b=C.Battle;
            return Battle.Instance?.Pointer==b.Pointer && !b._isMultiplayerGame &&
                (b.ScenarioModes&ScenarioModes.Skirmish)!=0 &&
                (b.ScenarioModes&~(ScenarioModes.Singleplayer|ScenarioModes.Skirmish|ScenarioModes.Implicit))==0;
        }
        private bool Verified(int id,BattleSlotId side,PromotionRule rule,out Unit unit,out DamageModel dm)
        {
            var b=C.Battle;
            dm=null!;unit=null!;
            if(b._battleParticipantSystem?.LocalBattleSlotId!=side ||
               !b._unitSystem.TryGetUnit(id,out unit) || unit==null || unit.EntityId!=id || unit.UnitId==UnitId.Invalid ||
               unit.BattleSlotId!=side || unit.IsMarkedForDelayedDeath || unit.Data==null || !FactionScope.IsTarget(unit.Data.Faction) ||
               unit.Data.IsHeroUnit || C.Match(unit.Identifier)?.Id!=rule.Unit ||
               unit.DamageModelId==DamageModelId.Invalid || !b._combatSystem.TryGetDamageModel(unit.DamageModelId,out dm) ||
               dm==null || dm.DamageModelId!=unit.DamageModelId || dm.EntityId!=id || dm.BattleSlotId!=side ||
               !float.IsFinite(dm.CurrentHealth) || dm.CurrentHealth<=0)return false;
            // A commander may own the combined sight. Never move a paid squad's
            // bonus to that host. BindProfile will retry once they separate.
            if(rule.Id==Elite)return unit.Identifier is Scout or "unit_spm_infiltrat_base" &&
                rule.Requires==Vanguard && !b._unitSystem.IsUnitAttachedToAnotherUnit(id,out _,out _) &&
                !b._unitSystem.IsAnotherUnitAttached(id,out _,out _) &&
                Promotions.TransferStatus(C,id,side,Vanguard)=="increased" &&
                Promotions.TransferStatus(C,id,side,Elite)=="increased";
            return unit.Identifier is Plasma or Laser &&
                Promotions.InstalledInBattle(C,id,(int)side,First)==true &&
                (rule.Id==First || rule.Requires==First && Promotions.InstalledInBattle(C,id,(int)side,Final)==true);
        }

        internal bool Tagged(StatsHandle h,out OwnerId owner)
        {
            var stats=C.Battle._statsSystem;
            try{return stats.TryGet<OwnerId>(ref h,out owner);}
            catch(Exception){return stats.World.TryGetComponent<OwnerId>(h.Entity,out owner);}
        }
        private void VisionFor(Unit unit,DamageModel dm,PromotionRule? rule)
        {
            int id=unit.EntityId;
            var combat=C.Battle._combatSystem;
            var stats=C.Battle._statsSystem;
            var h=unit.StatsHandle;
            var mapped=stats.GetHandle(id);
            bool hasMap=mapped!=null && mapped.hasValue!=0;
            // After a refit the sight consumer can have a different stats
            // handle than Unit. Accept it only with independent owner proof.
            bool viaAwareness=false;
            if(combat._entityAwareWeaponId.TryGetValue(id,out var aid))
            {
                if(aid==AwareWeaponId.Invalid || !combat._awareWeaponModels.TryGetActive(aid,out var aware) ||
                   aware==null || aware.OwnerEntityId!=id || aware.ModelId!=aid || !aware.Enabled)
                {Note(id,"vision skipped: inactive or foreign awareness model");return;}
                h=aware._ownerHandle;
                viaAwareness=true;
            }
            var key=Key.Of(h);
            if(h.Entity.IsNone || h.Entity.IsAny || !stats.IsAlive(ref h))
            {Note(id,"vision skipped: stale sight handle");return;}
            // The entity-id->handle map is evidence, not the sole ownership
            // authority. On the live 1.1.1 build it returned the same
            // implausible key for every unit while the local handles agreed.
            // It must no longer veto that consistent local proof, but a
            // conflicting OwnerId tag still rejects even when the map agrees.
            bool tagged=Tagged(h,out var owner);
            bool ownerOk=!tagged || owner.Value==id;
            var unitKey=Key.Of(unit.StatsHandle);
            var damageKey=Key.Of(dm.StatsHandle);
            bool unitAgrees=key==unitKey,damageAgrees=key==damageKey;
            bool combatKnown=false,combatAgrees=false;
            try
            {
                combatKnown=true;
                combatAgrees=key==Key.Of(combat.GetStatsHandle(dm.DamageModelId));
            }
            catch(Exception){/* An unreadable combat handle is not evidence. */}
            bool mapAgrees=hasMap && mapped!.hasValue==1 && Key.Of(mapped.value)==key;
            // Positive proof after the OwnerId veto, strongest first:
            //  * mapAgrees: the engine's own id->handle map names this handle;
            //  * local: unit, damage and combat handles all agree;
            //  * taggedLocal: OwnerId==id and the unit or damage handle agrees;
            //  * combatLocal: unit or damage handle plus combat handle agree.
            bool local=unitAgrees && damageAgrees && combatAgrees;
            bool taggedLocal=tagged && ownerOk && (unitAgrees || damageAgrees);
            bool combatLocal=(unitAgrees || damageAgrees) && combatAgrees;
            bool match=ownerOk && (mapAgrees || local || taggedLocal || combatLocal);
            float stock=rule==null?unit.Data.VisionRange:rule.Id==Elite?80:70;
            if(!float.IsFinite(stock) || stock<=0 || stock>180)return;
            if(!match || !Near(unit.Data.VisionRange,stock))
            {
                string map=hasMap?Key.Of(mapped!.value).ToString():"absent";
                string combatText=combatKnown?combatAgrees.ToString():"unreadable";
                Note(id,$"vision skipped: ownerVerified={match} ownerOk={ownerOk} tagged={tagged} unitKey={unitAgrees} damageKey={damageAgrees} combatKey={combatText} local={local} taggedLocal={taggedLocal} combatLocal={combatLocal} mapAgrees={mapAgrees} template={unit.Data.VisionRange} profile={unit.Identifier} unitHandle={unitKey} damage={damageKey} sight={key} map={map} ownerTag={(tagged?owner.Value:-1)}");
                return;
            }
            // Keep the live map anomaly visible as corroborating evidence:
            // acceptance came from the locally consistent handle set + owner.
            string mapKey=hasMap?Key.Of(mapped!.value).ToString():"absent";
            Note(id,$"vision evidence ownerOk={ownerOk} tagged={tagged} ownerTag={(tagged?owner.Value:-1)} local={local} taggedLocal={taggedLocal} combatLocal={combatLocal} mapAgrees={mapAgrees} unitKey={unitAgrees} damageKey={damageAgrees} combatKey={(combatKnown?combatAgrees.ToString():"unreadable")} unitHandle={unitKey} damage={damageKey} sight={key} aware={viaAwareness} map={mapKey}");
            float ObserveVision(Values ecs,bool owned)
            {
                float visual=unit.VisionRange, observed=combat.GetVisionRange(id);
                if(Near(visual,observed))return visual;
                // Unit may stay at template sight on Patch 2. Only trust split
                // readers for our exact previous write, never for a new handle.
                if(owned && Near(visual,stock) && Near(observed,ecs.Value) &&
                   (combatLocal || taggedLocal || mapAgrees && (unitAgrees || damageAgrees || tagged)))
                {
                    Note(id,$"vision split verified template={stock} unit={visual} combat={observed} ecs={ecs.Value} handle={key.Id}:{key.Gen}");
                    return observed;
                }
                Note(id,$"vision mismatch unit={visual} combat={observed} template={stock} ecs={ecs.Value} prior={owned}");
                return float.NaN;
            }
            float rankSight=rule?.Id switch {Elite=>stock*1.15f,Final=>95,First=>80,_=>stock};
            float target=rankSight*(C.DoctrineSquads.Contains(id)?C.DoctrineSight:1);
            if(Near(target,stock)){sight.Restore(id);return;}
            float from=stock;
            if(sight.TryRead(h,out var before) && float.IsFinite(before.Base) && before.Base>0)from=before.Base;
            if(sight.Apply(id,unit.UnitId,h,stock,target,ObserveVision))
                C.Log($"{Prefix}unit={id} vision base={from}->{target} handle={key.Id}:{key.Gen} mapAgrees={mapAgrees} local={local} taggedLocal={taggedLocal} ownerTag={(tagged?owner.Value:-1)}");
        }

        internal void Check(int id,BattleSlotId side,PromotionRule rule,bool audit=false)
        {
            if(thread!=0 && thread!=Environment.CurrentManagedThreadId || live!=this || !Local())return;
            try
            {
                if(!C.Rules.Enabled || !C.Rules.EnablePromotions || C.Rules.AuditOnly || C.RollbackFailed ||
                   !Verified(id,side,rule,out var unit,out var dm) ||
                   audit && tracked[id].Id!=unit.UnitId)
                {
                    if(audit){sight.Restore(id);range.Restore(id);tracked.Remove(id);}
                    return;
                }
                if(rule.Id==First && Promotions.InstalledInBattle(C,id,(int)side,Final)==true)return;
                if(thread==0)thread=Environment.CurrentManagedThreadId;
                tracked[id]=new(id,side,unit.UnitId,rule);
                try{VisionFor(unit,dm,rule);}
                catch(Exception e){Note(id,"vision skipped: "+e.GetBaseException().Message);}
                if(rule.Id==Elite)return;
                Note(id,"armour unchanged (Patch 2 stock cap 10)");
                MainGun(unit,dm,rule.Id==Final);
            }
            catch(Exception e){Note(id,"instance check skipped: "+e.GetBaseException().Message);}
        }

        // A delayed undo needs fresh proof, unlike an immediate write/rollback pair.
        // Unknown owner data is retried; a conflicting identity retires the receipt.
        internal bool? RestoreOwner(int id,UnitId owner,StatsHandle h,WeaponModelId gun)
        {
            var b=C.Battle;
            if(!b._unitSystem.TryGetUnit(id,out Unit u) || u==null)return null;
            if(owner==UnitId.Invalid || u.UnitId!=owner || u.EntityId!=id || u.IsMarkedForDelayedDeath ||
               u.BattleSlotId!=b._battleParticipantSystem?.LocalBattleSlotId ||
               !FactionScope.IsTarget(u.Data?.Faction) || C.Match(u.Identifier)==null)return false;
            var key=Key.Of(h);
            var combat=b._combatSystem;
            if(!combat.TryGetDamageModel(u.DamageModelId,out var dm) || dm==null)return null;
            if(dm.EntityId!=id || u.DamageModelId!=dm.DamageModelId ||
               dm.BattleSlotId!=u.BattleSlotId || !(dm.CurrentHealth>0))return false;
            if(gun!=WeaponModelId.Invalid)
                return combat._weaponModels.TryGetActive(gun,out var w) && w!=null && w.ModelId==gun &&
                       w.SourceUnitEntityId==id && w.DamageModelId==u.DamageModelId &&
                       Key.Of(w.StatsHandle)==key && Key.Of(combat.GetWeaponStatsHandle(gun))==key;
            if(Tagged(h,out var tag))return tag.Value==id;
            return Key.Of(u.StatsHandle)==key && Key.Of(dm.StatsHandle)==key &&
                   Key.Of(combat.GetStatsHandle(u.DamageModelId))==key;
        }

        internal void RefreshRange(int entity,WeaponModelId gun,StatsHandle h)
        {
            var combat=C.Battle._combatSystem;
            if(combat._weaponModels.TryGetActive(gun,out var w) && w!=null && w.ModelId==gun &&
               w.SourceUnitEntityId==entity && Key.Of(w.StatsHandle)==Key.Of(h))
                combat.MarkModifiedCombatRangesDirty(w);
        }

        private void MainGun(Unit tank,DamageModel dm,bool high)
        {
            var combat=C.Battle._combatSystem;
            int id=tank.EntityId;
            bool laser=tank.Identifier==Laser;
            string gun=laser?"wpn_spm_repulsorexec_heavylaserdestroyer":"wpn_spm_repulsorexec_plasmainci_plasmainci";
            WeaponModel? main=null;
            ids??=new WeaponIds();
            combat.FillAllWeaponIdsInto(id,WeaponIterationMode.IncludeMembers,ids,true);
            if(ids.Count>256){range.Restore(id);return;}
            for(int i=0;i<ids.Count;i++)
            {
                var wid=ids[i];
                if(wid==WeaponModelId.Invalid || !combat._weaponModels.TryGetActive(wid,out var w) ||
                   w==null || w.ModelId!=wid || w.Identifier!=gun)continue;
                if(main!=null && main.ModelId!=wid){range.Restore(id);Note(id,"ambiguous main gun");return;}
                if(!w.IsMainWeapon || w.ParentId!=WeaponModelId.Invalid || w.WeaponType!=CombatInteractionType.Ranged ||
                   w.DamageModelId!=tank.DamageModelId || w.SourceUnitEntityId!=id ||
                   w.OwningEntityId!=id && (!tank.TryGetMember(w.OwningEntityId,out var m) || m==null ||
                     m.EntityId!=w.OwningEntityId || m.UnitEntityId!=id || m.IsAttached || m.IsHero || m.IsDead || m.IsDying))continue;
                main=w;
            }
            if(main==null){range.Restore(id);Note(id,"main gun unconfirmed: "+gun);return;}
            var h=main.StatsHandle;
            var key=Key.Of(h);
            if(key==Key.Of(tank.StatsHandle) || key==Key.Of(dm.StatsHandle) || key!=Key.Of(combat.GetWeaponStatsHandle(main.ModelId)))
            {range.Restore(id);Note(id,"range handle mismatch");return;}
            for(int i=0;i<ids.Count;i++)
            {
                if(ids[i]!=main.ModelId && ids[i]!=WeaponModelId.Invalid &&
                   combat._weaponModels.TryGetActive(ids[i],out var other) && other!=null && key==Key.Of(other.StatsHandle))
                {range.Restore(id);Note(id,"shared gun handle");return;}
            }
            // Heavy laser: MaxRange 60 and a separate 75 combat-range override.
            // Do not replace the latter or the unit's global combat range.
            float stock=laser?60:65;
            if(range.Apply(id,tank.UnitId,h,stock,stock*(high?1.12f:1.05f),(_,_)=>CombatSystem.GetWeaponRange(main.ModelId),main.ModelId,laser))
                combat.MarkModifiedCombatRangesDirty(main);
        }
        private readonly HashSet<int> company=new();
        private float lastSight=1;
        internal void Audit()
        {
            if(thread==0 && C.DoctrineSquads.Count>0)thread=Environment.CurrentManagedThreadId;
            if(thread!=Environment.CurrentManagedThreadId || !Local() ||
               (C.Battle.CurrentTick<next && Near(C.DoctrineSight,lastSight)))return;
            next=C.Battle.CurrentTick+30;
            lastSight=C.DoctrineSight;
            sight.RetryRestores();
            range.RetryRestores();
            foreach(var row in tracked.Values.ToArray())Check(row.Entity,row.Side,row.Rank,true);
            foreach(int id in company.ToArray())
            {
                if(tracked.ContainsKey(id)){company.Remove(id);continue;}
                if(!C.DoctrineSquads.Contains(id) || Near(lastSight,1)){sight.Restore(id);company.Remove(id);}
            }
            if(Near(lastSight,1))return;
            var b=C.Battle;
            var side=b._battleParticipantSystem.LocalBattleSlotId;
            foreach(int id in C.DoctrineSquads)
            {
                if(tracked.ContainsKey(id))continue;
                if(!b._unitSystem.TryGetUnit(id,out Unit unit) || unit==null || unit.EntityId!=id ||
                    unit.BattleSlotId!=side || unit.IsMarkedForDelayedDeath || !FactionScope.IsTarget(unit.Data?.Faction) ||
                    b._unitSystem.IsUnitAttachedToAnotherUnit(id,out _,out _) ||
                    b._unitSystem.IsAnotherUnitAttached(id,out _,out _) ||
                    !b._combatSystem.TryGetDamageModel(unit.DamageModelId,out var dm) ||
                    dm==null || dm.EntityId!=id || dm.BattleSlotId!=side || dm.DamageModelId!=unit.DamageModelId)
                {if(company.Remove(id))sight.Restore(id);continue;}
                company.Add(id);
                try{VisionFor(unit,dm,null);}catch(Exception e){Note(id,"doctrine sight skipped: "+e.GetBaseException().Message);}
            }
        }
        internal void Close()
        {
            if(Interlocked.CompareExchange(ref live,null,this)!=this)return;
            if(thread==Environment.CurrentManagedThreadId && Local()){sight.End();range.End();}
            tracked.Clear();
        }
    }
}
