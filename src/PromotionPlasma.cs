using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Combat.Components;
using KingArt.BattleLib.Public.Stats;
using KingArt.BattleLib.Systems;
using NativeEntityId=KingArt.BattleLib.Public.Entities.Entities.Components.EntityId;
using Projectile=Assets.Code.Combat.Projectiles.Projectile;
using ProjectileSystem=Assets.Code.Gameplay.Projectiles.ProjectileSystem;

namespace Ultramar;

// A shot is qualified twice: at launch and on the synchronous normal-impact
// path. Neither shared projectile/weapon config nor shield/ability paths change.
internal static partial class PromotionPlasma
{
    // Effective Patch 2 projectile values, not the weapon-card data. The two
    // Executioner profiles have different ammunition even on the same hull.
    private sealed record Cannon(string Ammo,string Gun,string Vehicle,int Impact,int Blast,int StockAP,
        int FirstAP,int SecondAP)
    {
        internal int TargetAP(int extra)=>extra switch {1=>FirstAP,2=>SecondAP,_=>StockAP};
        internal bool Matches(string id)=>id==Vehicle || (this==TankPlasma && id=="unit_spm_repulsorexec_base");
    }
    private static readonly Cannon Walker=new("prjctl_spm_dreadnoughtrdm_macroplasmainci",
        "wpn_spm_dreadnoughtrdm_plasmainci_macroplasmainci","unit_spm_dreadnoughtrdm_plasmainci",
        300,25,7,PromotionRule.HonouredPlasmaAP,PromotionRule.HonouredPlasmaAP);
    private static readonly Cannon TankPlasma=new("prjctl_spm_repulsorexec_plasmainci",
        "wpn_spm_repulsorexec_plasmainci_plasmainci","unit_spm_repulsorexec_plasmainci_default",300,20,7,8,10);
    private static readonly Cannon TankLaser=new("prjctl_spm_repulsorexec_heavylaserdestroyer",
        "wpn_spm_repulsorexec_heavylaserdestroyer","unit_spm_repulsorexec_lasdestroyer",400,15,10,10,10);
    private static Cannon? Identify(string ammo)=>ammo==Walker.Ammo?Walker:
        ammo==TankPlasma.Ammo?TankPlasma:ammo==TankLaser.Ammo?TankLaser:null;
    private const string Prefix="[PromotionPlasma] ";
    private static Session? current;
    private enum Mapping { Verified,Absent,Conflict }

    private readonly record struct Identity(int Id,ushort Generation)
    {
        internal static Identity Of(StatsHandle h)
        {
            var data=h.Entity._Identity_k__BackingField;
            return new(data.Id,data.Generation);
        }
    }
    private readonly record struct Values(float Base,float Value,float Flat,float Mult,float Relative,
        float Volatile=0,float VolatileMult=0,float VolatileRelative=0);
    private sealed record Shot(int Serial,int Entity,ProjectileId Id,IntPtr Pointer,Identity Handle,
        int Unit,UnitId UnitKey,BattleSlotId Side,int Parent,int WeaponOwner,WeaponModelId Weapon,Identity WeaponHandle,
        Cannon Profile,float Factor,int Extra,ProjectileSystem PoolOwner)
    {
        internal readonly string Trace=$"{Unit}:{Profile.Ammo}:{Extra}";
        internal readonly IntPtr PoolKey=PoolOwner.Pointer;
        internal IntPtr CombatKey;
        internal bool Used;
        internal bool FieldsOnly;
        internal float? ImpactApplied,BlastApplied,APApplied;
        // Attribution for tank areas only. No global DamageModel interception.
        internal Mapping Route;
        internal int ImpactTick;
        internal int ImpactTarget;
        internal int TargetModelId;
        internal int TargetEntity;
        internal BattleSlotId TargetSide;
        internal Identity? TargetHandle;
        internal string Explosion="";
        internal bool ImpactDone;
        internal bool RetiredConfirmed;
        internal bool AreaAdjusted;
        internal bool Blocked;
        internal bool AreaCreated;
        internal bool SetInfoSeen;
        internal bool HitRecorded;
        internal CombatAreaOfEffectId AreaId;
        internal bool AsyncEligible,AsyncConsumed;
        internal byte MappedHas=255;
        internal Identity MappedKey;
        internal bool MappedNone,MappedAny,MappedEntityOk,MappedTryFailed;
        internal int MappedEntity;
        internal void Applied(string channel,float effective)
        {
            switch(channel)
            {
                case "impact":ImpactApplied=effective;break;
                case "blast":BlastApplied=effective;break;
                case "ap":APApplied=effective;break;
            }
        }
        internal readonly Stack<Func<bool>> Undo=new();
    }

    internal static void Begin(Context c)
    {
        if (c.Rules.AuditOnly || !c.Rules.EnablePromotions || !c.Rules.Enabled ||
            c.Battle._isMultiplayerGame || Volatile.Read(ref current)!=null) return;
        string stage="initialization";
        void Hook(Type type,string method,Type result,Type[] parameters,string? before,string? after)
        {
            if(type==typeof(DamageModel) || parameters.Any(p=>p.IsByRef))
                throw new InvalidOperationException("RC3 forbids global damage and by-ref interop targets");
            stage=type.Name+"."+method+"/"+parameters.Length;
            var scope=type==typeof(CombatSystem) && method=="NotifyAreaEffectDamageDealt"
                ?BindingFlags.Static:BindingFlags.Instance;
            var target=type.GetMethods(scope|BindingFlags.DeclaredOnly|BindingFlags.Public|BindingFlags.NonPublic)
                .Single(m=>m.Name==method && !m.IsGenericMethod && !m.ContainsGenericParameters &&
                    m.ReturnType==result && m.GetParameters().Select(p=>p.ParameterType).SequenceEqual(parameters));
            var state=Harmony.GetPatchInfo(target);
            if (state?.Owners.Any(id=>id!=c.Patches.Id)==true)
                throw new InvalidOperationException("another patch owns "+method);
            HarmonyMethod? HookFor(string? name)=>name==null?null:new HarmonyMethod(typeof(PromotionPlasma),name);
            if (before!=null && state?.Prefixes.Any(x=>x.owner==c.Patches.Id)==true) before=null;
            if (after!=null && state?.Postfixes.Any(x=>x.owner==c.Patches.Id)==true) after=null;
            if (before!=null || after!=null) c.Patches.Patch(target,HookFor(before),HookFor(after));
        }
        try
        {
            Hook(typeof(Projectile),"Destroy",typeof(void),Type.EmptyTypes,nameof(Destroying),null);
            Hook(typeof(Projectile),"ProcessNormalImpact",typeof(void),Type.EmptyTypes,nameof(BeforeImpact),nameof(AfterImpact));
            // Patch 2 also exposes CreateProjectile<T>/12. Its open MethodInfo
            // cannot be patched and must never be passed to the IL2CPP backend.
            Hook(typeof(ProjectileSystem),"CreateProjectile",typeof(ProjectileId),new[]{
                typeof(int),typeof(ProjectileType),typeof(string),typeof(BattleSlotId),typeof(int),
                typeof(WeaponModelId),typeof(int),typeof(Vectrics.Vector2D),typeof(Vectrics.Vector2D),
                typeof(int),typeof(bool),typeof(string),typeof(string)
            },null,nameof(CreatedTyped));
            stage="session";
            var s=new Session(c);
            if (Interlocked.CompareExchange(ref current,s,null)!=null) return;
            c.Undo(s.End);
            c.Log(Prefix+"armed CreateProjectile/13, ProcessNormalImpact, Destroy; awaiting verified shots.");
            // RC2 logged repeated global damage trampoline errors before a crash.
            // Even a no-op callback changes that ABI; do not patch it.
            c.Log(Prefix+"RC3: global damage hooks off; projectile/area path only.");
            try
            {
                Hook(typeof(CombatAreaOfEffect),"Release",typeof(void),Type.EmptyTypes,nameof(ReleasingArea),null);
                Hook(typeof(CombatSystem),"NotifyAreaEffectDamageDealt",typeof(void),
                    new[]{typeof(CombatAreaOfEffect),typeof(DamageModel),typeof(float),typeof(float),typeof(bool)},
                    null,nameof(AreaDamage));
                Hook(typeof(CombatAreaOfEffect),"SetInfo",typeof(void),new[]{
                    typeof(CombatAreaOfEffectId),typeof(int),typeof(string),typeof(Vectrics.Vector2D),typeof(Vectrics.Vector2D),
                    typeof(BattleSlotId),typeof(int),typeof(float),typeof(float),typeof(float),typeof(float),typeof(float),
                    typeof(float),typeof(float),typeof(float),typeof(CombatAreaOfEffect.AffiliationType),
                    typeof(string),typeof(string),typeof(Shieldable),typeof(bool)
                },nameof(SettingArea),null);
                s.AreaReady=true;
                c.Log(Prefix+"tank area input and applied damage observers armed");
            }
            catch(Exception e){c.Warn(Prefix+"tank area path unavailable at "+stage+": "+e.GetBaseException().Message);}
            if(s.AreaReady)
            {
                try
                {
                    Hook(typeof(CombatSystem),"ApplyAreaEffectDamage",typeof(void),new[]{
                        typeof(DamageModel),typeof(CombatAreaOfEffect),typeof(float),typeof(float),
                        typeof(KingArt.Utils.MultiDictionary<DamageModelId,DamageModelMember>),typeof(Vectrics.Vector2D)
                    },nameof(AreaResolving),null);
                    c.Log(Prefix+"read-only area resolution AP observer armed");
                }
                catch(Exception e){c.Warn(Prefix+"area resolution probe unavailable: "+e.GetBaseException().Message);}
            }
            try
            {
                Hook(typeof(CombatSystem),"CreateAreaOfEffect",typeof(CombatAreaOfEffectId),new[]{
                    typeof(int),typeof(string),typeof(Vectrics.Vector2D),typeof(Vectrics.Vector2D),
                    typeof(BattleSlotId),typeof(int),typeof(float),typeof(float),typeof(float),typeof(float),
                    typeof(float),typeof(float),typeof(CombatAreaOfEffect.AffiliationType),typeof(bool),
                    typeof(string),typeof(string),typeof(KingArt.BattleLib.Shieldable),typeof(bool)
                },nameof(CreatingArea),nameof(CreatedArea));
                s.CreateReady=true;
                c.Log(Prefix+"CreateAreaOfEffect/18 scope armed; verified tank areas only.");
            }
            catch(Exception e){c.Warn(Prefix+"CreateAreaOfEffect observer unavailable: "+e.GetBaseException().Message);}
        }
        catch(Exception e) { c.Warn(Prefix+"disabled at "+stage+": "+e.GetBaseException().Message); }
    }

    private static void CreatedTyped(ProjectileSystem __instance,ProjectileId __result,int __0,string __2,BattleSlotId __3,
        int __4,WeaponModelId __5,bool __10,string __11,string __12) =>
        Launch(__instance,__result,__0,__2,__3,__4,__5,__10,__11,__12);

    private static void Launch(ProjectileSystem system,ProjectileId id,int entity,string ammo,BattleSlotId side,int parent,
        WeaponModelId weapon,bool miss,string? ability,string? source)
    {
        var s=Volatile.Read(ref current);
        if(s==null || miss || (int)side<=0 || Identify(ammo) is not { } profile)return;
        try
        {
            if(weapon==WeaponModelId.Invalid || id==ProjectileId.Invalid || entity<=0 || parent<=0 || !Plain(profile,ability,source))
            {
                s.SkipLaunch(side,"source","invalid owner or skill source",parent,weapon);
                return;
            }
            s.Launch(system,id,entity,side,parent,weapon,profile);
        }
        catch(Exception e) { s.Fault("launch",e); }
    }

    private static bool Plain(Cannon profile,string? ability,string? source) =>
        string.IsNullOrEmpty(ability) && (string.IsNullOrEmpty(source) || source==profile.Gun);

    private static void BeforeImpact(Projectile __instance,ref int __state)
    {
        __state=0;
        var s=Volatile.Read(ref current);
        if(s==null || !s.HasShots) return;
        try { s.Impact(__instance,ref __state); }
        catch(Exception e)
        {
            AfterImpact(__instance,__state);
            __state=0;
            s.Fault("impact",e);
        }
    }
    private static void AfterImpact(Projectile __instance,int __state)
    {
        var s=Volatile.Read(ref current);
        if(s==null || __state==0 || !s.SameThread) return;
        try { s.Finish(__instance,__state,false); }
        catch(Exception e) { s.Fault("restore",e); }
    }
    private static void Destroying(Projectile __instance)
    {
        var s=Volatile.Read(ref current);
        if(s==null || !s.HasShots) return;
        try { s.Finish(__instance,0,true); }
        catch(Exception e) { s.Fault("destroy",e); }
    }

    private static bool Near(float x,float y) => float.IsFinite(x) && float.IsFinite(y) &&
        Math.Abs(x-y)<=Math.Max(.00001f,Math.Abs(y)*.00001f);

    private sealed partial class Session
    {
        internal readonly Context c;
        private readonly Dictionary<IntPtr,Shot> shots=new();
        private readonly HashSet<string> seen=new(StringComparer.Ordinal);
        private int thread,serial;
        private bool disabled;
        internal Session(Context context)=>c=context;
        internal bool SameThread=>thread==Environment.CurrentManagedThreadId;
        internal bool HasShots=>SameThread && shots.Count!=0;
        internal void Fault(string operation,Exception e)
        {
            if(seen.Add("error:"+operation)) c.Warn(Prefix+operation+": "+e.GetBaseException().Message);
        }
        private void Note(string key,string message)
        {
            if(seen.Count<96 && seen.Add(key)) c.Log(Prefix+message);
        }
        private bool Active(BattleSlotId side)
        {
            var b=c.Battle;
            return !disabled && current==this && !c.RollbackFailed && !b._isMultiplayerGame &&
                c.Rules.Enabled && c.Rules.EnablePromotions && !c.Rules.AuditOnly &&
                b.Pointer==Battle.Instance?.Pointer && b._battleParticipantSystem?.LocalBattleSlotId==side &&
                (b.ScenarioModes&ScenarioModes.Skirmish)!=0 &&
                (b.ScenarioModes&~(ScenarioModes.Skirmish|ScenarioModes.Singleplayer|ScenarioModes.Implicit))==0;
        }

        internal void SkipLaunch(BattleSlotId side,string code,string reason,int parent,WeaponModelId weapon)
        {
            if((thread==0 || SameThread) && Active(side) && seen.Count<96 && seen.Add("skip:"+code))
                c.Log($"{Prefix}ignored normal shot: {reason}; parent={parent} weapon={(int)weapon}");
        }

        // Reject stale model IDs, replaced units, acquired weapons, foreign
        // members, and anything which is not the profile's specific gun.
        private bool Authorize(Cannon profile,int parent,BattleSlotId side,WeaponModelId wid,out Unit unit,out WeaponModel w,
            out float factor,out int ap)
        {
            var b=c.Battle;
            unit=null!; w=null!; factor=1; ap=0;
            if (!Active(side) || !b._combatSystem._weaponModels.TryGetActive(wid,out w) ||
                w==null || w.ModelId!=wid || w.Identifier!=profile.Gun || w.ParentId!=WeaponModelId.Invalid ||
                w.WeaponType is not (CombatInteractionType.Ranged or CombatInteractionType.SecondaryRanged) ||
                w.SourceUnitEntityId<=0 || !b._unitSystem.TryGetUnit(w.SourceUnitEntityId,out unit) ||
                unit==null || unit.EntityId!=w.SourceUnitEntityId || unit.BattleSlotId!=side ||
                !profile.Matches(unit.Identifier) || !FactionScope.IsTarget(unit.Data?.Faction) || unit.IsMarkedForDelayedDeath ||
                unit.UnitId==UnitId.Invalid || unit.DamageModelId==DamageModelId.Invalid ||
                w.DamageModelId!=unit.DamageModelId || parent!=unit.EntityId && parent!=w.OwningEntityId) return false;
            if (!b._combatSystem.TryGetDamageModel(unit.DamageModelId,out var dm) || dm==null ||
                dm.EntityId!=unit.EntityId || dm.DamageModelId!=unit.DamageModelId ||
                dm.BattleSlotId!=side || !float.IsFinite(dm.CurrentHealth) || !(dm.CurrentHealth>0)) return false;
            if (w.OwningEntityId!=unit.EntityId &&
                (!unit.TryGetMember(w.OwningEntityId,out var m) || m==null || m.IsAttached || m.IsDead || m.IsDying ||
                 m.UnitEntityId!=unit.EntityId || m.EntityId!=w.OwningEntityId)) return false;
            if (parent!=unit.EntityId && Projectile.GetSourceUnitEntityId(parent)!=unit.EntityId) return false;
            return PromotionWeapons.PlasmaBonus(c,unit.EntityId,side,wid,out factor,out ap) &&
                float.IsFinite(factor) && factor>=1 && factor<=2 &&
                (ap is 0 or 2 || ap==1 && profile!=Walker) && (factor>1 || ap>0);
        }

        private static bool Ordinary(Projectile p,Cannon profile) =>
            !p.IsMiss && Plain(profile,p.SourceAbilityIdentifier,p.SourceWeaponIdentifier) &&
            p.Identifier==profile.Ammo && p.Config?.Identifier==profile.Ammo;

        internal void Launch(ProjectileSystem system,ProjectileId id,int entity,BattleSlotId side,int parent,WeaponModelId weapon,Cannon profile)
        {
            if (thread!=0 && !SameThread || c.Battle._projectileSystem?.Pointer!=system.Pointer)return;
            if(!Authorize(profile,parent,side,weapon,out var unit,out var w,out float factor,out int ap))
            {
                SkipLaunch(side,"authority","no verified promoted weapon",parent,weapon);
                return;
            }
            if (!system._projectiles.TryGet(id,out var p) || p==null || p.Id!=id || p.EntityId!=entity ||
                p.BattleSlotId!=side || p.ParentEntityId!=parent || p.WeaponId!=weapon || !Ordinary(p,profile))
            {
                Note("not-normal","unconfirmed projectile identity or alternate ammunition; unchanged");
                return;
            }
            if(thread==0) thread=Environment.CurrentManagedThreadId;
            if(shots.ContainsKey(p.Pointer) || shots.Count>=256) return;
            var shot=new Shot(++serial,entity,id,p.Pointer,Identity.Of(p._statsHandle),unit.EntityId,unit.UnitId,
                side,parent,w.OwningEntityId,weapon,Identity.Of(w.StatsHandle),profile,factor,ap,system);
            shot.CombatKey=c.Battle._combatSystem.Pointer;
            shot.Explosion=p.Config.ExplosionIdentifier;
            shots.Add(p.Pointer,shot);
            qualifiedCount++;
            Note("launch:"+shot.Trace,$"qualified unit={unit.EntityId} shot={entity} weapon={(int)weapon} ammo={p.Identifier} handle={shot.Handle} factor={factor:F5} targetAP={profile.TargetAP(ap)}");
        }

        private static bool SameShot(Projectile p,Shot t) => p.Pointer==t.Pointer && p.Id==t.Id &&
            p.EntityId==t.Entity && p.BattleSlotId==t.Side && p.Identifier==t.Profile.Ammo &&
            p.ParentEntityId==t.Parent && p.WeaponId==t.Weapon && Identity.Of(p._statsHandle)==t.Handle;

        private static bool SameConflictShell(Shot shot,Projectile p)
        {
            var profile=shot.Profile;
            return SameShot(p,shot) && Ordinary(p,profile) && p.TargetId==shot.ImpactTarget &&
                p.Config.ExplosionIdentifier==shot.Explosion && Near(p.BaseImpactDamage,profile.Impact) &&
                Near(p.BaseBlastDamage,profile.Blast) && Near(p.ArmorPenetration,profile.StockAP) &&
                Near(p.Config.ImpactDamage,profile.Impact) && Near(p.Config.BlastDamage,profile.Blast) &&
                Near(p.Config.ArmorPenetration,profile.StockAP);
        }

        private bool VerifiedDelayedShell(Shot shot)
        {
            var pool=shot.PoolOwner;
            if(shot.PoolKey==IntPtr.Zero || pool.Pointer!=shot.PoolKey || shot.PoolKey!=c.Battle._projectileSystem.Pointer)return false;
            bool registered=shots.TryGetValue(shot.Pointer,out var live);
            bool pooled=pool._projectiles.TryGet(shot.Id,out var p);
            bool mapped=pool.IsProjectile(shot.Entity,out var id);
            // Absence alone is not retirement. Destroy must have observed this
            // exact shell, and neither its ID nor entity may have been reused.
            if(!registered)return shot.RetiredConfirmed && !pooled && !mapped;
            return ReferenceEquals(shot,live) && mapped && id==shot.Id && pooled &&
                p!=null && SameConflictShell(shot,p);
        }

        internal void Impact(Projectile p,ref int token)
        {
            // Discard ambiguous nested observations rather than crediting an unrelated hit.
            areaShot=null;
            if(creating!=null)RejectNestedCreate();
            if(!shots.TryGetValue(p.Pointer,out var shot) || shot.Used || !SameShot(p,shot) || !Ordinary(p,shot.Profile)) return;
            shot.Used=true;
            if (!Authorize(shot.Profile,shot.Parent,shot.Side,shot.Weapon,out var unit,out var w,out float factor,out int ap) ||
                unit.EntityId!=shot.Unit || unit.UnitId!=shot.UnitKey || w.OwningEntityId!=shot.WeaponOwner ||
                Identity.Of(w.StatsHandle)!=shot.WeaponHandle ||
                !Near(factor,shot.Factor) || ap!=shot.Extra ||
                !c.Battle._projectileSystem.IsProjectile(p.EntityId,out var id) || id!=p.Id) return;
            var stats=c.Battle._statsSystem;
            var h=p._statsHandle;
            var profile=shot.Profile;
            Note("probe:"+shot.Trace,$"probe unit={shot.Unit} shot={shot.Entity} base={p.BaseImpactDamage}/{p.BaseBlastDamage}/{p.ArmorPenetration} cfg={p.Config.ImpactDamage}/{p.Config.BlastDamage}/{p.Config.ArmorPenetration} ammo={profile.Ammo}");
            if(!Near(p.Config.ArmorPenetration,profile.StockAP) || !Near(p.Config.ImpactDamage,profile.Impact) ||
               !Near(p.Config.BlastDamage,profile.Blast))
            {
                Note("config:"+shot.Trace,$"unrecognized projectile configuration for {profile.Ammo}; unchanged");
                return;
            }
            if (p.EntityId==unit.EntityId || p.EntityId==shot.Parent || p.EntityId==w.OwningEntityId ||
                h.Entity.IsNone || h.Entity.IsAny || !stats.IsAlive(ref h) || shot.Handle==shot.WeaponHandle ||
                shot.Handle==Identity.Of(unit.StatsHandle))
            {
                Note("not-private","no independent projectile stats identity; observation only");
                return;
            }
            var ownership=PrivateHandle(stats,shot,h);
            shot.Route=ownership;
            shot.ImpactTick=c.Battle.CurrentTick;
            shot.ImpactTarget=p.TargetId;
            var victim=p.TargetId>0?TargetModel(p.TargetId):null;
            shot.TargetModelId=(int)(victim?.DamageModelId??DamageModelId.Invalid);
            if(profile!=Walker && !CaptureTarget(shot,victim))
            {
                if(ownership==Mapping.Conflict)
                {
                    conflictCount++;
                    token=shot.Serial;
                }
                Note("target:"+shot.Trace,$"no verified enemy target or unreviewed build unit={shot.Unit} shot={shot.Entity} target={p.TargetId}; unchanged");
                return;
            }
            if(ownership==Mapping.Conflict && (profile==Walker || !AreaReady))
            {
                if(profile!=Walker)conflictCount++;
                Note("conflict:"+shot.Trace,$"stats conflict unit={shot.Unit} shot={shot.Entity} ammo={profile.Ammo} handle={shot.Handle} {HandleNote(shot)}; observation only");
                return;
            }
            if(ownership!=Mapping.Verified)
            {
                // On Patch 2 a normal shell may have no independent stats map.
                // Never write through an unproven stats handle. The pool and
                // entity index must both point back to this exact live shot.
                if(shot.PoolOwner.Pointer!=c.Battle._projectileSystem.Pointer ||
                   !shot.PoolOwner._projectiles.TryGet(id,out var pooled) ||
                   pooled==null || !SameShot(pooled,shot) || !Ordinary(pooled,profile))
                {
                    Note("pool-rejected","unverified shell pool or skirmish configuration; unchanged");
                    return;
                }
                if(ownership==Mapping.Absent)
                {
                    shot.FieldsOnly=true;
                    Note("field-only:"+shot.Trace,$"pool verified unit={shot.Unit} shot={shot.Entity}; private projectile fields only");
                }
            }
            if(profile!=Walker && AreaReady && p.TargetId>0)
            {
                shot.AsyncEligible=ownership==Mapping.Conflict && !string.IsNullOrEmpty(shot.Explosion) &&
                    shot.Explosion==p.Config.ExplosionIdentifier && shot.TargetModelId!=(int)DamageModelId.Invalid &&
                    Near(p.BaseImpactDamage,profile.Impact) && Near(p.BaseBlastDamage,profile.Blast) &&
                    Near(p.ArmorPenetration,profile.StockAP);
                Track(shot);
            }
            token=shot.Serial;
            if(AreaReady && profile!=Walker && p.TargetId>0)
                areaShot=new AreaShot(shot,c.Battle.CurrentTick,p.TargetId,p.Config.ExplosionIdentifier,ownership,
                    Near(p.BaseImpactDamage,profile.Impact) && Near(p.BaseBlastDamage,profile.Blast) &&
                    Near(p.ArmorPenetration,profile.StockAP));
            if(ownership==Mapping.Conflict)
            {
                conflictCount++;
                Note("area-only:"+shot.Trace,$"stats conflict unit={shot.Unit} shot={shot.Entity} {HandleNote(shot)}; no projectile writes, awaiting verified area");
                return;
            }
            Part<ImpactDamage>(shot,p,"impact",p.Config.ImpactDamage,()=>p.BaseImpactDamage,x=>p.BaseImpactDamage=x,
                d=>new Values(d.BaseValue,d.Value,d.AbsoluteModifier,d.MultiplicativeModifier,d.RelativeModifier,
                    d.VolatileAbsoluteModifier,d.VolatileMultiplicativeModifier,d.VolatileRelativeModifier),
                (d,b,v)=>{d.BaseValue=b;d.Value=v;d.IsDirty=true;return d;});
            Part<BlastDamage>(shot,p,"blast",p.Config.BlastDamage,()=>p.BaseBlastDamage,x=>p.BaseBlastDamage=x,
                d=>new Values(d.BaseValue,d.Value,d.AbsoluteModifier,d.MultiplicativeModifier,d.RelativeModifier,
                    d.VolatileAbsoluteModifier,d.VolatileMultiplicativeModifier,d.VolatileRelativeModifier),
                (d,b,v)=>{d.BaseValue=b;d.Value=v;d.IsDirty=true;return d;});
            Part<ArmorPenetration>(shot,p,"ap",p.Config.ArmorPenetration,()=>p.ArmorPenetration,x=>p.ArmorPenetration=x,
                d=>new Values(d.BaseValue,d.Value,d.AbsoluteModifier,d.MultiplicativeModifier,d.RelativeModifier),
                (d,b,v)=>{d.BaseValue=b;d.Value=v;d.IsDirty=true;return d;});
        }

        // A handle on a projectile is not by itself proof that the stats belong
        // to this projectile. Never supersede a conflicting entity map.
        private static Mapping PrivateHandle(StatsSystem stats,Shot shot,StatsHandle handle)
        {
            var mapped=stats.GetHandle(shot.Entity);
            shot.MappedHas=mapped?.hasValue??255;
            if(mapped!=null && mapped.hasValue==1)
            {
                shot.MappedKey=Identity.Of(mapped.value);
                shot.MappedNone=mapped.value.Entity.IsNone;
                shot.MappedAny=mapped.value.Entity.IsAny;
            }
            try
            {
                if(stats.TryGet<NativeEntityId>(ref handle,out var tagged))
                {
                    shot.MappedEntityOk=true;
                    shot.MappedEntity=tagged.Value;
                }
            }
            catch(Exception){shot.MappedTryFailed=true;}
            if (mapped!=null && mapped.hasValue!=0)
                return mapped.hasValue==1 && Identity.Of(mapped.value)==shot.Handle?Mapping.Verified:Mapping.Conflict;
            if(!shot.MappedEntityOk)return Mapping.Absent;
            return shot.MappedEntity==shot.Entity?Mapping.Verified:Mapping.Conflict;
        }

        // Change exactly one representation per channel for the duration of
        // normal impact. A failed runtime read is *not* absence of a component.
        private void Part<T>(Shot shot,Projectile p,string name,float config,Func<float> field,Action<float> writeField,
            Func<T,Values> read,Func<T,float,float,T> copy) where T:unmanaged
        {
            var h=p._statsHandle;
            var stats=c.Battle._statsSystem;
            bool armor=name=="ap";
            int targetAP=shot.Profile.TargetAP(shot.Extra);
            float Adjust(float value)=>armor?targetAP:value*shot.Factor;
            if (!float.IsFinite(config) || config<=0 || !SameShot(p,shot) ||
                (armor?targetAP<=config:shot.Factor<=1)) return;
            bool native=false, failed=false;
            T old=default;
            var world=shot.FieldsOnly?null:stats.World;
            bool hasValue=false;
            if(!shot.FieldsOnly)
            {
                try { native=stats.TryGet<T>(ref h,out old); }
                catch(Exception e){ failed=true;Fault(name+"-read",e); }
                hasValue=native;
                if(!native)
                {
                    if(world==null || !world.IsAlive(h.Entity))return;
                    try { hasValue=world.TryGetComponent<T>(h.Entity,out old); }
                    catch(Exception e){ Fault(name+"-world",e); return; }
                }
            }
            if(!hasValue)
            {
                if(failed) return;
                float original=field();
                if(!Near(original,config)) {Note("skip-field:"+name,$"{name} field disagrees with config; unchanged");return;}
                float changed=Adjust(original);
                if(!float.IsFinite(changed) || changed<=original) return;
                shot.Undo.Push(()=>{
                    if(!SameShot(p,shot))return false;
                    if(Near(field(),original))return true;
                    if(!Near(field(),changed))return false;
                    writeField(original);
                    if(!Near(field(),original)) throw new InvalidOperationException(name+" field restore failed");
                    return true;
                });
                writeField(changed);
                if(!Near(field(),changed)) throw new InvalidOperationException(name+" field readback failed");
                shot.Applied(name,changed);
                fieldWrites++;
                Note("field:"+shot.Trace+name,$"{name} unit={shot.Unit} shot={shot.Entity} field {original}->{changed}");
                return;
            }
            var before=read(old);
            if(!Near(before.Base,config) || before.Value<=0 || !Near(before.Flat,0) ||
                !Near(before.Volatile,0) || armor && !Near(before.Value,before.Base))
            {
                Note("skip-ecs:"+name,$"{name} component {before.Base}/{before.Value} differs from expected {config}; unchanged");
                return;
            }
            float basis=Adjust(before.Base), value=Adjust(before.Value);
            if(!float.IsFinite(value) || !float.IsFinite(basis) || basis<=before.Base || value<=before.Value) return;
            T next=copy(old,basis,value);
            bool Read(out T d)=>native?stats.TryGet<T>(ref h,out d):world!.TryGetComponent<T>(h.Entity,out d);
            bool Write(T d)
            {
                if(native)return stats.Set<T>(ref h,d);
                world!.SetComponent<T>(h.Entity,d);
                return true;
            }
            if(read(next)!=(before with { Base=basis, Value=value }) ||
                !Read(out var originalCopy) || !read(originalCopy).Equals(before))return;
            shot.Undo.Push(()=>{
                if(!SameShot(p,shot) || !stats.IsAlive(ref h) || !Read(out var currentValue))return false;
                if(read(currentValue)==before)return true;
                if(read(currentValue)!=read(next))return false;
                if(!Write(old) || !Read(out var restored) || !read(restored).Equals(before))
                    throw new InvalidOperationException(name+" restore failed");
                return true;
            });
            if(!Write(next) || !Read(out var actual) || !read(actual).Equals(read(next)))
                throw new InvalidOperationException(name+" component readback failed");
            shot.Applied(name,value);
            ecsWrites++;
            Note("ecs:"+shot.Trace+name,$"{name} unit={shot.Unit} shot={shot.Entity} component {before.Base}->{basis} effective {before.Value}->{value}");
        }

        internal void Finish(Projectile p,int token,bool destroying)
        {
            if (!shots.TryGetValue(p.Pointer,out var shot) || (!destroying && shot.Serial!=token)) return;
            bool missed=ReferenceEquals(areaShot?.Shot,shot);
            if(missed)areaShot=null;
            shot.ImpactDone=true;
            if(destroying)
            {
                shots.Remove(p.Pointer);
                if(shot.AsyncEligible)shot.RetiredConfirmed=SameConflictShell(shot,p);
            }
            if (shot.Undo.Count!=0 && SameShot(p,shot) && Battle.Instance?.Pointer==c.Battle.Pointer) Restore(shot);
            if(missed)Note("no-area:"+shot.Trace,$"no synchronous area observed unit={shot.Unit} shot={shot.Entity} ammo={shot.Profile.Ammo}");
        }
        private void Restore(Shot shot)
        {
            int total=shot.Undo.Count,restored=0;
            while(shot.Undo.Count>0)
            {
                try { if(shot.Undo.Pop()()) restored++; }
                catch(Exception e){ disabled=true; Fault("rollback",e); }
            }
            if(total>0) Note("rollback:"+shot.Trace+":"+restored+"/"+total,
                $"restore unit={shot.Unit} shot={shot.Entity} restored={restored}/{total} (changed or retired values left untouched)");
        }
        internal void End()
        {
            if (Interlocked.CompareExchange(ref current,null,this)!=this)return;
            if(SameThread && Battle.Instance?.Pointer==c.Battle.Pointer)
                foreach(var s in shots.Values) Restore(s);
            shots.Clear();
            areaShot=null;
            areas.Clear();
            Summary();
            ResetAreaProbes();
        }
    }
}
