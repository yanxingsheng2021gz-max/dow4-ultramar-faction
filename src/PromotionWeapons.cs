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
using Damage = KingArt.BattleLib.Public.Combat.Components.Damage;
using WeaponIds = Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Combat.WeaponModelId>;

namespace Ultramar;

// Track is called only by the paid, completed promotion consumer. Adjust the
// instance's Damage component, never the shared weapon or unit definitions.
internal sealed partial class PromotionWeapons
{
    private sealed record Grant(int Entity, BattleSlotId Side, UnitId UnitId, PromotionRule Rule,
        float Ranged, float Melee);
    private sealed record Weapon(Grant Grant, WeaponModelId Id, int Owner, string Identifier,
        CombatInteractionType Type, float Factor, StatsHandle Handle);
    private sealed record Applied(Weapon Weapon,Damage Original,float Promoted,int Tick,int Resets)
    {
        internal float Basis=>Original.BaseValue;
    }
    private readonly record struct Key(int Id, ushort Generation)
    {
        internal static Key Of(StatsHandle handle)
        {
            var identity=handle.Entity._Identity_k__BackingField;
            return new Key(identity.Id,identity.Generation);
        }
    }

    private const string Prefix="[PromotionWeapons] ";
    private static PromotionWeapons? live;
    private readonly Context c;
    private readonly Dictionary<int,Grant> grants=new();
    private readonly HashSet<string> notices=new(StringComparer.Ordinal);
    private readonly Dictionary<Key,Weapon> indexed=new();
    private readonly HashSet<Key> rejected=new();
    private readonly HashSet<Key> retired=new();
    private readonly Dictionary<Key,Applied> changes=new();
    private readonly Dictionary<int,int> retryAt=new();
    private readonly Dictionary<int,int> unboundAttempts=new();
    private WeaponIds? ids;
    private int thread, nextScan, lastTick=-1;
    private bool noStatsRead,noWorldRead,noStatsWrite,noWorldWrite;

    private PromotionWeapons(Context context)=>c=context;

    internal static void Begin(Context c)
    {
        if (!c.Rules.Enabled || c.Rules.AuditOnly || !c.Rules.EnablePromotions ||
            c.Battle._isMultiplayerGame || Volatile.Read(ref live)!=null) return;
        var s=new PromotionWeapons(c);
        if (Interlocked.CompareExchange(ref live,s,null)!=null) return;
        c.Undo(s.End);
        c.Log(Prefix+"instance Damage and ArmorPenetration readback armed; no global multiplier hook.");
    }

    private void Warn(string key,string message)
    {
        if (notices.Count<64 && notices.Add(key)) c.Warn(Prefix+message);
    }

    private bool Active()
    {
        if (!ReferenceEquals(this,Volatile.Read(ref live)) || c.RollbackFailed || !c.Rules.Enabled ||
            c.Rules.AuditOnly || !c.Rules.EnablePromotions || !LocalBattle()) return false;
        return true;
    }

    private bool LocalBattle()
    {
        if (Battle.Instance?.Pointer!=c.Battle.Pointer || c.Battle._isMultiplayerGame) return false;
        var mode=c.Battle.ScenarioModes;
        return (mode&ScenarioModes.Skirmish)!=0 &&
            (mode&~(ScenarioModes.Singleplayer|ScenarioModes.Skirmish|ScenarioModes.Implicit))==0;
    }

    private Unit? Current(int entity,BattleSlotId side,PromotionRule rule)
    {
        var b=c.Battle;
        if ((int)side<=0 || b._battleParticipantSystem?.LocalBattleSlotId!=side ||
            b._unitSystem==null || !b._unitSystem.TryGetUnit(entity,out Unit u) || u==null ||
            u.EntityId!=entity || u.BattleSlotId!=side || u.UnitId==UnitId.Invalid ||
            u.IsMarkedForDelayedDeath || !FactionScope.IsTarget(u.Data?.Faction) ||
            c.Match(u.Identifier)?.Id!=rule.Unit ||
            Promotions.InstalledInBattle(c,entity,(int)side,rule.Id)!=true) return null;
        return u;
    }

    internal static bool IsTracked(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        var s=Volatile.Read(ref live);
        return s!=null && s.c==c && s.grants.TryGetValue(entity,out var g) &&
            g.Side==side && g.Rule==rule && c.Battle._unitSystem.TryGetUnit(entity,out Unit u) &&
            u!=null && u.UnitId==g.UnitId;
    }

    internal static void Track(Context c,int entity,BattleSlotId side,PromotionRule rule,
        float rangedDelta,float meleeDelta)
    {
        var s=Volatile.Read(ref live);
        if (s==null || s.c!=c || entity<=0 || rule==null || rule.Req<=0 ||
            !rule.Id.StartsWith("upg_um_",StringComparison.Ordinal) ||
            !Array.Exists(c.Rules.Promotions,r=>ReferenceEquals(r,rule)) ||
            !float.IsFinite(rangedDelta) || !float.IsFinite(meleeDelta) ||
            rangedDelta is <0 or >1 || meleeDelta is <0 or >1 || rangedDelta+meleeDelta<=0) return;
        try
        {
            if (!s.Active() || (s.thread!=0 && s.thread!=Environment.CurrentManagedThreadId)) return;
            var unit=s.Current(entity,side,rule);
            if (unit==null)
            {
                s.Warn("owner:"+entity,$"ignored entity={entity} {rule.Id}: local owner or installation not confirmed");
                return;
            }
            if (s.grants.TryGetValue(entity,out var prior))
            {
                if (prior.Side!=side || prior.Rule.Unit!=rule.Unit) return;
                if (prior.Rule!=rule)
                {
                    // A receipt for the next rank replaces the old grant. Reconcile
                    // restores its exact pre-rank values before applying the new
                    // TOTAL multiplier. Late lower-rank receipts cannot downgrade it.
                    if (rule.Requires!=prior.Rule.Id || prior.Rule.Requires.Length!=0) return;
                    s.grants[entity]=new Grant(entity,side,unit.UnitId,rule,rangedDelta,meleeDelta);
                    c.Log(FormattableString.Invariant($"{Prefix}advanced entity={entity} {prior.Rule.Id}->{rule.Id} ranged={rangedDelta:F5} melee={meleeDelta:F5}"));
                }
                else if (prior.UnitId!=unit.UnitId)
                {
                    s.grants[entity]=prior with { UnitId=unit.UnitId };
                    c.Log($"{Prefix}rebound entity={entity} {rule.Id} model={unit.Identifier}");
                }
                s.nextScan=0;
                return;
            }
            s.grants.Add(entity,new Grant(entity,side,unit.UnitId,rule,rangedDelta,meleeDelta));
            s.nextScan=0;
            c.Log(FormattableString.Invariant($"{Prefix}tracked entity={entity} side={(int)side} {rule.Id} ranged={rangedDelta:F5} melee={meleeDelta:F5}"));
        }
        catch(Exception e) { s.Warn("track","track failed: "+e.GetBaseException().Message); }
    }

    private const string MacroPlasma="wpn_spm_dreadnoughtrdm_plasmainci_macroplasmainci";
    private const string Executioner="unit_spm_repulsorexec_plasmainci_default";
    private const string TankPlasma="wpn_spm_repulsorexec_plasmainci_plasmainci";
    private const string TankLaser="wpn_spm_repulsorexec_heavylaserdestroyer";
    private static bool Ballistic(string id)=>id is MacroPlasma or TankPlasma or TankLaser;

    // These three guns deal damage via their own projectiles. They must
    // never receive both a weapon multiplier and a projectile multiplier.
    internal static bool PlasmaBonus(Context c,int entity,BattleSlotId side,WeaponModelId weaponId,
        out float damageFactor,out int penetration)
    {
        damageFactor=1;penetration=0;
        var s=Volatile.Read(ref live);
        if(s==null || s.c!=c || s.thread!=Environment.CurrentManagedThreadId ||
           weaponId==WeaponModelId.Invalid || !s.Active() ||
           !s.grants.TryGetValue(entity,out var grant) || grant.Side!=side ||
           grant.Rule.Id is not ("upg_um_honoured" or "upg_um_executioner" or "upg_um_macragge") ||
           grant.Ranged<=0 || grant.Ranged>1 ||
           grant.Rule.Penetration is <0 or >2)return false;
        var u=s.Current(entity,side,grant.Rule);
        var combat=c.Battle._combatSystem;
        if(u==null || u.UnitId!=grant.UnitId ||
           !combat._weaponModels.TryGetActive(weaponId,out var w) || w==null ||
           w.ModelId!=weaponId || (w.WeaponType!=CombatInteractionType.Ranged &&
              !(w.WeaponType==CombatInteractionType.SecondaryRanged && w.Identifier is TankPlasma or TankLaser)) ||
           !Ballistic(w.Identifier) || !Own(u,w) || !Physical(grant,u,w) ||
           !combat.TryGetDamageModel(u.DamageModelId,out var dm) || dm==null ||
           dm.EntityId!=entity || dm.BattleSlotId!=side)return false;
        if(w.Identifier==MacroPlasma && u.Identifier!="unit_spm_dreadnoughtrdm_plasmainci")return false;
        var h=w.StatsHandle;
        if(h.Entity.IsNone || h.Entity.IsAny || !c.Battle._statsSystem.IsAlive(ref h) ||
           Key.Of(h)!=Key.Of(combat.GetWeaponStatsHandle(weaponId)) ||
           Key.Of(h)==Key.Of(u.StatsHandle) || Key.Of(h)==Key.Of(dm.StatsHandle))return false;
        damageFactor=1+grant.Ranged;
        penetration=grant.Rule.Penetration;
        return true;
    }

    // The trace contains both squad weapons and separate sergeant models.
    // Only allow identified physical weapons, not ability or grenade payloads.
    private static bool Physical(Grant grant,Unit u,WeaponModel w)
    {
        var id=w.Identifier;
        bool melee=w.WeaponType==CombatInteractionType.Melee;
        // These are the actual Patch 2 links, not family prefix matches. The
        // nonstandard "infiltrator_melee" spelling is intentional. The marksman
        // and fusilier routes have no promotion bonus to their melee weapon.
        switch(grant.Rule.Id)
        {
            case "upg_um_vanguard":
            case "upg_um_scoutelite":
                return grant.Rule.Unit=="unit_spm_infiltrat_boltcarbine_default" &&
                    (melee ? id=="wpn_spm_infiltrator_melee" :
                        id is "wpn_spm_infiltrat_boltcarbine" or "wpn_spm_infiltrat_boltcarbine_moving" or
                              "wpn_spm_infiltratsgt_boltcarbine" or "wpn_spm_infiltratsgt_boltcarbine_moving");
            case "upg_um_marksman":
                // The native rifle is also linked by the one-shot skill model.
                if (u.Identifier.Contains("_one_shot",StringComparison.OrdinalIgnoreCase) ||
                    w.OwnerIdentifier?.Contains("_one_shot",StringComparison.OrdinalIgnoreCase)==true ||
                    (w.OwningEntityId!=u.EntityId && u.TryGetMember(w.OwningEntityId,out var bearer) &&
                     bearer?.Identifier?.Contains("_one_shot",StringComparison.OrdinalIgnoreCase)==true)) return false;
                return !melee && grant.Rule.Unit=="unit_spm_eliminator_boltsniper_default" &&
                    id is "wpn_spm_eliminator_boltsniper" or "wpn_spm_eliminatorsgt_boltsniper" or
                          "wpn_spm_eliminator_lasfusil" or "wpn_spm_eliminatorsgt_lasfusil" or
                          "wpn_spm_eliminatorsgt_instigatorboltrifle";
            case "upg_um_fusilier":
                return !melee && grant.Rule.Unit=="unit_spm_eradic_meltarifle_default" &&
                    id is "wpn_spm_eradic_meltarifle" or "wpn_spm_eradicsgt_meltarifle" or
                          "wpn_spm_eradic_hvymeltarifle" or "wpn_spm_eradicsgt_hvymeltarifle";
            case "upg_um_executioner":
            case "upg_um_macragge":
                if(melee || grant.Rule.Unit!=Executioner ||
                   u.Identifier is not (Executioner or "unit_spm_repulsorexec_base" or "unit_spm_repulsorexec_lasdestroyer"))return false;
                return id switch
                {
                    TankPlasma=>u.Identifier is Executioner or "unit_spm_repulsorexec_base",
                    TankLaser=>u.Identifier=="unit_spm_repulsorexec_lasdestroyer",
                    "wpn_spm_repulsorexec_twinheavybolter" or "wpn_spm_repulsorexec_stormbolter" or
                    "wpn_spm_repulsorexec_twinIcarusirontailheavystubber" or
                    "wpn_spm_repulsorexec_heavyonslaughtgatlingcannon"=>true,
                    _=>false
                };
            case "upg_um_honoured":
                return grant.Rule.Unit=="unit_spm_dreadnoughtrdm_onsgatling_default" &&
                    (melee ? id is "wpn_spm_dreadnoughtrdm_onsgatling_melee_codi" or
                                   "wpn_spm_dreadnoughtrdm_plasmainci_melee_codi" :
                       id is "wpn_spm_dreadnoughtrdm_onsgatling_hvyonslaughtgatling" or
                             MacroPlasma or
                             "wpn_spm_dreadnoughtrdm_plasmainci_onslaughtgatling" or
                             "wpn_spm_dreadnoughtrdm_plasmainci_stormbolter");
        }
        return grant.Rule.Id switch
        {
            "upg_um_line" or "upg_um_sternguard"=>!melee && id is
                "wpn_spm_intercessor_boltrifle" or "wpn_spm_intercessor_boltrifle_aux" or
                "wpn_spm_intercessor_autoboltrifle" or "wpn_spm_intercessor_autoboltrifle_aux" or
                "wpn_spm_intercessor_stalkerboltrifle" or "wpn_spm_intercessor_stalkerboltrifle_aux" or
                "wpn_spm_intercessorsgt_boltrifle" or "wpn_spm_intercessorsgt_autoboltrifle" or "wpn_spm_intercessorsgt_stalkerboltrifle",
            "upg_um_assault" or "upg_um_vanguard_assault"=>melee && id is
                "wpn_spm_asintercessor_chainsword" or "wpn_spm_asintercessorsgt_chainsword" or
                "wpn_spm_asintercessorsgt_hammer" or "wpn_spm_asintercessorsgt_powersword",
            "upg_um_victrix" or "macragge_guard"=>melee?
                id is "wpn_spm_bladeguard_powersword" or "wpn_spm_bladeguardsgt_powersword":
                id is "wpn_spm_bladeguard_hvyboltpistol" or "wpn_spm_bladeguardsgt_hvyboltpistol",
            "upg_um_breach"=>melee?id=="wpn_spm_terminator_powerfist":
                id is "wpn_spm_terminator_stormbolter" or "wpn_spm_terminator_stormbolter_moving" or
                "wpn_spm_terminator_assaultcannon",
            "upg_um_outrider"=>melee ? id=="wpn_spm_outrider_melee_codi" :
                id is "wpn_spm_outrider_twinboltrifle" or "wpn_spm_outrider_hvyboltpistol",
            "upg_um_invictor"=>melee ? id=="wpn_spm_invictor_melee_codi" :
                id is "wpn_spm_invictor_heavybolter" or "wpn_spm_invictor_twinironhailheavystubber" or
                "wpn_spm_invictor_twinautocannon" or "wpn_spm_invictor_incendium" or "wpn_spm_invictor_incendiumcannon",
            "upg_um_gladiator_reaper"=>!melee && id is "wpn_spm_gladiator_reaper_heavyonslaught" or
                "wpn_spm_gladiator_reaper_tempestbolter",
            "upg_um_gladiator_valiant"=>!melee && id is "wpn_spm_gladiator_valiant_twinlastalon" or
                "wpn_spm_gladiator_valiant_multimelta",
            _=>false
        };
    }

    private static bool Own(Unit u,WeaponModel w)
    {
        if (w.SourceUnitEntityId!=u.EntityId || w.DamageModelId!=u.DamageModelId ||
            w.DamageModelId==DamageModelId.Invalid || w.ParentId!=WeaponModelId.Invalid) return false;
        if (w.OwningEntityId==u.EntityId) return true;
        return u.TryGetMember(w.OwningEntityId,out var m) && m!=null && m.EntityId==w.OwningEntityId &&
            m.UnitEntityId==u.EntityId && !m.IsAttached && !m.IsHero && !m.IsDead && !m.IsDying;
    }

    private Unit? WeaponHost(Unit squad)
    {
        var units=c.Battle._unitSystem;
        if(!units.IsUnitAttachedToAnotherUnit(squad.EntityId,out int leader,out var leaderKey))return squad;
        if(leader<=0 || leader==squad.EntityId || !units.TryGetUnit(leader,out Unit host) || host==null ||
           host.EntityId!=leader || host.UnitId!=leaderKey || host.BattleSlotId!=squad.BattleSlotId ||
           host.IsMarkedForDelayedDeath || !FactionScope.IsTarget(host.Data?.Faction) ||
           c.Match(host.Identifier)?.Id is not ("unit_spm_chflibruniq_default" or "unit_spm_termcptuniq_default") ||
           !units.IsAnotherUnitAttached(leader,out int source,out var sourceKey) ||
           source!=squad.EntityId || sourceKey!=squad.UnitId)return null;
        return host;
    }

    // A commander can own the combined damage model. Only accept a real
    // attached, non-hero squad member as the individual weapon bearer.
    private bool OwnAttached(Unit squad,Unit host,WeaponModel w)
    {
        if(w.ParentId!=WeaponModelId.Invalid || w.DamageModelId==DamageModelId.Invalid ||
           (w.DamageModelId!=host.DamageModelId && w.DamageModelId!=squad.DamageModelId) ||
           (w.SourceUnitEntityId!=host.EntityId && w.SourceUnitEntityId!=squad.EntityId))return false;
        if(w.OwningEntityId==host.EntityId || w.OwningEntityId==squad.EntityId)
        {
            // Some weapons are owned by the combined unit rather than a model.
            // Require an active link to the original squad and none to the hero.
            var members=host.Members;
            if(members==null || members.Count is <2 or >32)return false;
            bool linked=false,hasLeader=false;
            for(int i=0;i<members.Count;i++)
            {
                var m=members[i];
                if(m==null || m.IsDead || m.IsDying)continue;
                if(m.UnitEntityId!=host.EntityId || m.DamageModelMemberId==DamageModelMemberId.Invalid)return false;
                if(m.IsHero && !m.IsAttached)hasLeader=true;
                if(!c.Battle._combatSystem.DoesMemberHaveActiveWeapon(m.DamageModelMemberId,w.ModelId))continue;
                if(m.IsHero || !m.IsAttached || m.OriginalUnitEntityId!=squad.EntityId ||
                   m.Identifier?.Contains("_one_shot",StringComparison.OrdinalIgnoreCase)==true)return false;
                linked=true;
            }
            return linked && hasLeader;
        }
        return host.TryGetMember(w.OwningEntityId,out var member) && member!=null &&
            member.EntityId==w.OwningEntityId && member.IsAttached && !member.IsHero &&
            member.UnitEntityId==host.EntityId && member.OriginalUnitEntityId==squad.EntityId &&
            !member.IsDying && !member.IsDead;
    }

    // A transient combat modifier is not a purchase. It never enters grants,
    // changes penetration, or qualifies a projectile for a paid upgrade.
    private static readonly PromotionRule DoctrineOnly=new(){Id="doctrine"};
    // This is a battle-local weapon profile, never a purchasable upgrade.
    private static readonly PromotionRule FirstEscort=new(){Id="macragge_guard",
        Unit="unit_spm_bladeguard_default",Ranged=24,Melee=260,Penetration=2};

    private Grant Unpaid(Unit unit)
    {
        if(c.PrivateStats && unit.Identifier==FirstEscort.Unit && c.FirstGuard(unit.EntityId) &&
            c.Match(unit.Identifier) is {Ranged:>0,Melee:>0} entry)
        {
            float gun=FirstEscort.Ranged/entry.Ranged-1f, sword=FirstEscort.Melee/entry.Melee-1f;
            if(gun is >0 and <=1 && sword is >0 and <=1)
                return new Grant(unit.EntityId,unit.BattleSlotId,unit.UnitId,FirstEscort,gun,sword);
        }
        return new Grant(unit.EntityId,unit.BattleSlotId,unit.UnitId,DoctrineOnly,0,0);
    }
    private void Index(Grant grant,Unit u)
    {
        var combat=c.Battle._combatSystem;
        Unit? host;
        try{host=WeaponHost(u);}
        catch(Exception e)
        {
            Warn("attach-lookup","attached weapon lookup unavailable: "+e.GetBaseException().Message);
            host=u;
        }
        if(host==null || host.DamageModelId==DamageModelId.Invalid ||
            !combat.TryGetDamageModel(host.DamageModelId,out var dm) || dm==null ||
            dm.EntityId!=host.EntityId || dm.BattleSlotId!=grant.Side) return;
        bool attached=host.EntityId!=grant.Entity;
        ids??=new WeaponIds();
        combat.FillAllWeaponIdsInto(host.EntityId,WeaponIterationMode.IncludeMembers,ids,true);
        // V1.2 fix: if host-level lookup yields 0 candidates (e.g. mid-refit or member-owned weapons),
        // fall back to scanning individual alive members and, when attached, the original squad entity.
        if (ids.Count==0)
        {
            if (attached)
                combat.FillAllWeaponIdsInto(u.EntityId,WeaponIterationMode.IncludeMembers,ids,false);
            var members=host.Members;
            if (members!=null && members.Count<=32)
            {
                for (int mi=0;mi<members.Count;mi++)
                {
                    var m=members[mi];
                    if (m==null || m.IsDead || m.IsDying || m.EntityId<=0) continue;
                    combat.FillAllWeaponIdsInto(m.EntityId,WeaponIterationMode.IncludeMembers,ids,false);
                }
            }
            if (attached && ids.Count==0 && u.Members!=null && u.Members.Count<=32)
            {
                for (int mi=0;mi<u.Members.Count;mi++)
                {
                    var m=u.Members[mi];
                    if (m==null || m.IsDead || m.IsDying || m.EntityId<=0) continue;
                    combat.FillAllWeaponIdsInto(m.EntityId,WeaponIterationMode.IncludeMembers,ids,false);
                }
            }
        }
        if (ids.Count>256) throw new InvalidOperationException("unexpected weapon list length");
        int count=0;
        WeaponModel? sample=null;
        for(int i=0;i<ids.Count;i++)
        {
            var id=ids[i];
            if (id==WeaponModelId.Invalid || !combat._weaponModels.TryGetActive(id,out var w) || w==null || w.ModelId!=id) continue;
            var h=w.StatsHandle;
            sample??=w;
            if(h.Entity.IsNone || h.Entity.IsAny) continue;
            var key=Key.Of(h);
            if (rejected.Contains(key)) continue;
            float delta=w.WeaponType switch {
                CombatInteractionType.Ranged or CombatInteractionType.SecondaryRanged=>grant.Ranged,
                CombatInteractionType.Melee=>grant.Melee, _=>0
            };
            bool promoted=delta>0 && Physical(grant,host,w);
            float doctrine=1;
            if(c.DoctrineSquads.Contains(grant.Entity) && !Ballistic(w.Identifier) &&
               !string.IsNullOrEmpty(w.Identifier) && w.Identifier.StartsWith("wpn_spm_",StringComparison.Ordinal) &&
               !w.Identifier.Contains("_abi") && !w.Identifier.Contains("grenade") && !w.Identifier.Contains("overcharge") &&
               !w.Identifier.Contains("rocket") && !w.Identifier.Contains("one_shot") &&
               !u.Identifier.Contains("_one_shot") && w.OwnerIdentifier?.Contains("_one_shot")!=true)
                doctrine=w.WeaponType switch {
                    CombatInteractionType.Melee=>c.DoctrineMelee*c.PersonalWeapon(u.Identifier,true),
                    CombatInteractionType.Ranged or CombatInteractionType.SecondaryRanged=>c.DoctrineRanged*c.PersonalWeapon(u.Identifier,false),
                    _=>1
                };
            bool eligible=promoted || (float.IsFinite(doctrine) && doctrine>=.9f && !Same(doctrine,1));
            bool owned=false;
            if(eligible)
            {
                try{owned=attached?OwnAttached(u,host,w):Own(u,w);}
                catch(Exception e){Warn("bearer","weapon bearer lookup skipped: "+e.GetBaseException().Message);}
                if(attached && !owned && notices.Count<192 && notices.Add($"reject:{grant.Entity}:{w.Identifier}"))
                    c.Log($"{Prefix}attachment rejected original={grant.Entity} host={host.EntityId} weapon={w.Identifier} owner={w.OwningEntityId} source={w.SourceUnitEntityId}");
            }
            if (!owned ||
                key==Key.Of(u.StatsHandle) || key==Key.Of(host.StatsHandle) || key==Key.Of(dm.StatsHandle) ||
                key!=Key.Of(combat.GetWeaponStatsHandle(id)) || !c.Battle._statsSystem.IsAlive(ref h))
            {
                rejected.Add(key);
                indexed.Remove(key);
                continue;
            }
            var identity=promoted || grant.Rule==DoctrineOnly ? grant : grant with {Rule=DoctrineOnly};
            var record=new Weapon(identity,id,w.OwningEntityId,w.Identifier,w.WeaponType,doctrine*(promoted?1f+delta:1f),h);
            if (indexed.TryGetValue(key,out var prior))
            {
                if (prior.Id!=id || prior.Grant!=identity || prior.Owner!=w.OwningEntityId || prior.Type!=w.WeaponType ||
                    prior.Identifier!=w.Identifier) { rejected.Add(key); indexed.Remove(key); }
                continue;
            }
            indexed.Add(key,record);
            count++;
        }
        if(grant.Rule==DoctrineOnly)return;
        if(attached && notices.Add("attached:"+grant.Entity+":"+host.EntityId+":"+count))
            c.Log($"{Prefix}attached original={grant.Entity} host={host.EntityId} verifiedWeapons={count}");
        if(count>0)
        {
            unboundAttempts.Remove(grant.Entity);
            retryAt.Remove(grant.Entity);
        }
        else
        {
            int attempts=unboundAttempts.TryGetValue(grant.Entity,out int prev)?prev+1:1;
            unboundAttempts[grant.Entity]=attempts;
            int delay=attempts<=2?5:Math.Min(10*attempts,90);
            retryAt[grant.Entity]=c.Battle.CurrentTick+delay;
            if(attempts>=2 && !notices.Contains("unbound:"+grant.Entity))
            {
                string detail=sample==null?"":$"sample={sample.Identifier} type={sample.WeaponType} source={sample.SourceUnitEntityId} owner={sample.OwningEntityId} parent={(int)sample.ParentId} dm={(int)sample.DamageModelId}/{(int)u.DamageModelId}";
                Warn("unbound:"+grant.Entity,$"entity={grant.Entity} {grant.Rule.Id}: no eligible weapon handles from {ids.Count} candidates (attempt {attempts}, retry +{delay}t); unchanged. {detail}");
            }
        }
    }

    private static bool Same(float a,float b) =>
        float.IsFinite(a) && float.IsFinite(b) && Math.Abs(a-b)<=Math.Max(.00001f,.000005f*Math.Abs(b));

    // Closed generic calls must be treated as optional on IL2CPP. No Get<T>
    // by ref, no component creation, no raw ECS address or pointer writes.
    private bool Read(StatsHandle h,out Damage d)
    {
        var stats=c.Battle._statsSystem;
        if (!noStatsRead)
            try { if (stats.TryGet<Damage>(ref h,out d)) return true; }
            catch(Exception e) { noStatsRead=true; Warn("stats-read","Stats.TryGet<Damage>: "+e.GetBaseException().Message); }
        if (!noWorldRead)
            try
            {
                if (stats.World.TryGetComponent<Damage>(h.Entity,out d))
                {
                    if (notices.Add("world-fallback")) c.Log(Prefix+"Damage read via World fallback.");
                    return true;
                }
            }
            catch(Exception e) { noWorldRead=true; Warn("world-read","World.TryGetComponent<Damage>: "+e.GetBaseException().Message); }
        d=default;
        return false;
    }

    private static bool SameDamage(Damage a,Damage b)=>KeepModifiers(a,b) &&
        Same(a.BaseValue,b.BaseValue) && Same(a.Value,b.Value) && a.IsDirty==b.IsDirty;

    private bool Write(StatsHandle h,Damage original,Damage value)
    {
        var stats=c.Battle._statsSystem;
        if (!noStatsRead && !noStatsWrite)
            try { if(stats.Set<Damage>(ref h,value)) return true; }
            catch(Exception e) { noStatsWrite=true; Warn("stats-write","Stats.Set<Damage>: "+e.GetBaseException().Message); }
        if (!noWorldWrite && !noWorldRead)
            try
            {
                var world=stats.World;
                if(!world.IsAlive(h.Entity) || !world.TryGetComponent<Damage>(h.Entity,out var observed)) return false;
                if(SameDamage(observed,value))return true;
                if(!SameDamage(observed,original))return false;
                world.SetComponent<Damage>(h.Entity,value);
                if (notices.Add("world-write-ok")) c.Log(Prefix+"Damage write via World fallback; verifying.");
                return true;
            }
            catch(Exception e) { noWorldWrite=true; Warn("world-write","World.SetComponent<Damage>: "+e.GetBaseException().Message); }
        return false;
    }

    private static bool KeepModifiers(Damage x,Damage y) =>
        Same(x.RelativeModifier,y.RelativeModifier) && Same(x.MultiplicativeModifier,y.MultiplicativeModifier) &&
        Same(x.AbsoluteModifier,y.AbsoluteModifier) && Same(x.VolatileAbsoluteModifier,y.VolatileAbsoluteModifier) &&
        Same(x.VolatileRelativeModifier,y.VolatileRelativeModifier) &&
        Same(x.VolatileMultiplicativeModifier,y.VolatileMultiplicativeModifier);

    // Preserve any current veteran or situational ratio. With a flat bonus the
    // order of operations is unknown, so never guess at an initial edit.
    private static Damage WithBase(Damage old,float target)
    {
        var result=old;
        float ratio=target/old.BaseValue;
        float cache=old.Value*ratio;
        if (!float.IsFinite(cache) || cache<0 || !float.IsFinite(target) || target<=0)
            throw new InvalidOperationException("invalid Damage scale");
        result.BaseValue=target;
        result.Value=cache;
        result.IsDirty=true;
        if(!Same(result.BaseValue,target) || !Same(result.Value,cache) || !KeepModifiers(result,old))
            throw new InvalidOperationException("Damage copy mismatch");
        return result;
    }

    private void Restore(Key key,Applied prior)
    {
        var h=prior.Weapon.Handle;
        if (Key.Of(h)!=key || !c.Battle._statsSystem.IsAlive(ref h)) { changes.Remove(key); return; }
        if(!Read(h,out var now)) { Warn("undo:"+key,"cannot inspect old handle "+key); return; }
        if(Same(now.BaseValue,prior.Promoted))
        {
            // Restore the exact pre-write copy if its other sources are intact.
            // A newly acquired flat bonus must not be multiplied by our ratio.
            Damage rollback;
            if (KeepModifiers(now,prior.Original)) rollback=prior.Original;
            else if(Same(now.AbsoluteModifier,0) && Same(now.VolatileAbsoluteModifier,0))
                rollback=WithBase(now,prior.Basis);
            else
            {
                rollback=now;
                rollback.BaseValue=prior.Basis;
                rollback.IsDirty=true;
            }
            if(!Write(h,now,rollback) || !Read(h,out var after) || !Same(after.BaseValue,prior.Basis))
            {
                Warn("undo:"+key,"base restore not verified "+key);
                return;
            }
        }
        else if(!Same(now.BaseValue,prior.Basis))
        {
            retired.Add(key);
            Warn("external:"+key,"external replacement preserved "+key);
        }
        changes.Remove(key);
    }

    private void End()
    {
        if(Interlocked.CompareExchange(ref live,null,this)!=this) return;
        // A different/destroyed world must never be touched during teardown.
        if(thread==Environment.CurrentManagedThreadId && LocalBattle())
        {
            foreach(var pair in changes.ToArray()) Restore(pair.Key,pair.Value);
            foreach(var pair in pierced.ToArray()) RestorePiercing(pair.Key,pair.Value);
        }
        if(changes.Count!=0) c.Log(Prefix+"battle-local handles left to world disposal: "+changes.Count);
    }

    private void Settle(Key key,Weapon item,int tick)
    {
        var h=item.Handle;
        if(retired.Contains(key) || !c.Battle._statsSystem.IsAlive(ref h) || Key.Of(h)!=key) return;
        if(!Read(h,out var before))
        {
            Warn("missing:"+item.Identifier,$"no instance Damage for {item.Identifier} handle={key.Id}:{key.Generation}; unchanged");
            return;
        }
        float basis=before.BaseValue;
        int resets=0;
        if(changes.TryGetValue(key,out var existing))
        {
            if(Same(basis,existing.Promoted))
            {
                if (tick>existing.Tick && notices.Add("stable:"+item.Grant.Rule.Id+":"+key))
                {
                    var unchanged=KeepModifiers(existing.Original,before);
                    var matches=Same(before.Value,existing.Original.Value*item.Factor);
                    c.Log(FormattableString.Invariant($"{Prefix}stable entity={item.Grant.Entity} weapon={item.Identifier} handle={key.Id}:{key.Generation} base={basis:G7} effective={before.Value:G7} check={(unchanged?(matches?"matched":"base-only"):"modifiers-changed")} rank={item.Grant.Rule.Id}"));
                }
                return;
            }
            if(!Same(basis,existing.Basis) || existing.Resets>=2)
            {
                changes.Remove(key);
                retired.Add(key);
                Warn("changed:"+key,$"engine changed {item.Identifier} base={basis}; no stacking");
                return;
            }
            resets=existing.Resets+1;
        }
        if(!(basis>0 && basis<1000000) || !(before.Value>0 && before.Value<1000000) ||
           !Same(before.AbsoluteModifier,0) || !Same(before.VolatileAbsoluteModifier,0))
        {
            Warn("basis:"+item.Identifier,$"unsupported {item.Identifier} base={basis} effective={before.Value} absolute={before.AbsoluteModifier}; unchanged");
            return;
        }
        float target=basis*item.Factor;
        var copy=WithBase(before,target);
        if (!Read(h,out var fresh) || !Same(fresh.BaseValue,basis) || !Same(fresh.Value,before.Value) ||
            !KeepModifiers(fresh,before)) return;
        var applied=new Applied(item,before,target,tick,resets);
        changes[key]=applied;
        if(!Write(h,fresh,copy) || !Read(h,out var actual) || !Same(actual.BaseValue,target) ||
            !Same(actual.Value,copy.Value) || !KeepModifiers(actual,before))
        {
            retired.Add(key);
            Warn("failed:"+key,"Damage write not verified, reverting "+item.Identifier);
            Restore(key,applied);
            return;
        }
        c.Log(FormattableString.Invariant($"{Prefix}written entity={item.Grant.Entity} {item.Grant.Rule.Id} weapon={item.Identifier} owner={item.Owner} {item.Type} handle={key.Id}:{key.Generation} base={basis:G7}->{actual.BaseValue:G7} effective={before.Value:G7}->{actual.Value:G7} resets={resets}"));
    }

    private void Reconcile(int tick)
    {
        foreach(var pair in pierced.ToArray())
        {
            if(indexed.TryGetValue(pair.Key,out var now) && SameOwner(now,pair.Value.Weapon))continue;
            RestorePiercing(pair.Key,pair.Value);
        }
        foreach(var pair in changes.ToArray())
        {
            var old=pair.Value.Weapon;
            if(indexed.TryGetValue(pair.Key,out var now) && SameOwner(now,old) && Same(now.Factor,old.Factor) && !retired.Contains(pair.Key)) continue;
            Restore(pair.Key,pair.Value);
            if(changes.ContainsKey(pair.Key)) retired.Add(pair.Key);
        }
        foreach(var pair in indexed)
        {
            var gun=pair.Value;
            if(gun.Grant.Rule.Unit==Executioner && notices.Count<256 &&
               notices.Add($"tank-ap:{gun.Grant.Entity}:{gun.Grant.Rule.Id}:{gun.Identifier}"))
            {
                try
                {
                    string gunAP=ReadAP(gun.Handle,out var ap)?$"{ap.BaseValue}/{ap.Value}":"?";
                    c.Log($"{Prefix}gun-ap unit={gun.Grant.Entity} rank={gun.Grant.Rule.Id} weapon={gun.Identifier} base/effective={gunAP}");
                }
                catch(Exception e){Warn("tank-ap","gun AP probe unavailable: "+e.GetBaseException().Message);}
            }
            if(Ballistic(pair.Value.Identifier))continue;
            ApplyPiercing(pair.Key,pair.Value,tick);
            try { Settle(pair.Key,pair.Value,tick); }
            catch(Exception ex)
            {
                retired.Add(pair.Key);
                Warn("write:"+pair.Value.Identifier,$"instance edit failed {pair.Value.Identifier}: {ex.GetBaseException().Message}");
                if(changes.TryGetValue(pair.Key,out var old)) Restore(pair.Key,old);
            }
        }
    }

    internal static void Tick(Context c)
    {
        var s=Volatile.Read(ref live);
        if (s==null || s.c!=c) return;
        try
        {
            s.thread=Environment.CurrentManagedThreadId;
            if (s.grants.Count==0 && s.c.DoctrineSquads.Count==0 && s.changes.Count==0 && s.pierced.Count==0) return;
            if (!s.Active()) { s.indexed.Clear(); s.grants.Clear(); return; }
            int tick=c.Battle.CurrentTick;
            if (tick>=s.lastTick && tick<s.nextScan)
            {
                bool valid=true;
                foreach(var grant in s.grants.Values)
                {
                    var u=s.Current(grant.Entity,grant.Side,grant.Rule);
                    if (u==null || u.UnitId!=grant.UnitId) {valid=false; break;}
                }
                if(valid) return;
            }
            s.lastTick=tick;
            s.nextScan=tick+5;
            s.indexed.Clear();
            s.rejected.Clear();
            foreach(var grant in s.grants.Values.ToArray())
            {
                var unit=s.Current(grant.Entity,grant.Side,grant.Rule);
                if (unit==null || unit.UnitId!=grant.UnitId)
                {
                    s.grants.Remove(grant.Entity);
                    s.retryAt.Remove(grant.Entity);
                    s.unboundAttempts.Remove(grant.Entity);
                    continue;
                }
                if (s.retryAt.TryGetValue(grant.Entity,out int waitUntil) && tick<waitUntil && tick>=s.lastTick)
                    continue;
                s.Index(grant,unit);
            }
            if(c.PrivateStats || c.DoctrineRanged>1 || c.DoctrineMelee>1)
            {
                foreach(int id in c.DoctrineSquads)
                {
                    if(s.grants.ContainsKey(id) || !c.Battle._unitSystem.TryGetUnit(id,out Unit u) || u==null ||
                       u.EntityId!=id || u.IsMarkedForDelayedDeath || u.UnitId==UnitId.Invalid ||
                       u.BattleSlotId!=c.Battle._battleParticipantSystem.LocalBattleSlotId ||
                       c.PrivateRoster && (int)u.BattleSlotId!=c.ChapterSlot ||
                       !FactionScope.IsTarget(u.Data?.Faction) || c.Match(u.Identifier)==null)continue;
                    // The attached squad enumerates the host's weapons already.
                    // A second pass as commander would reject the squad as a shared handle.
                    if(c.Battle._unitSystem.IsAnotherUnitAttached(id,out _,out _))continue;
                    s.Index(s.Unpaid(u),u);
                }
            }
            if (s.indexed.Count>0 && s.notices.Add("indexed"))
                c.Log($"{Prefix}indexed {s.indexed.Count} unique weapon handles; checking instance Damage");
            s.Reconcile(tick);
        }
        catch(Exception e)
        {
            s.indexed.Clear();
            s.Warn("index","weapon lookup unavailable: "+e.GetBaseException().Message);
        }
    }
}
