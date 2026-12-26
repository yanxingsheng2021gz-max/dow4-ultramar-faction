using System;
using System.Collections.Generic;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Public.Stats;
using AP=KingArt.BattleLib.Public.Combat.Components.ArmorPenetration;

namespace Ultramar;

internal sealed partial class PromotionWeapons
{
    private sealed record Pierce(Weapon Weapon,AP Original,float Target,int Tick,int Resets);
    private readonly Dictionary<Key,Pierce> pierced=new();
    private readonly HashSet<Key> refusedAP=new();
    private bool noAPRead,noAPWorldRead,noAPWrite,noAPWorldWrite;

    private static bool SameOwner(Weapon a,Weapon b)=>a.Id==b.Id && a.Owner==b.Owner &&
        a.Identifier==b.Identifier && a.Grant==b.Grant && a.Type==b.Type;

    // Patch 2 skirmish values, including overrides. They are guards, not
    // substitutions: skip a foreign baseline rather than stacking another bonus.
    // Only physical weapons already authenticated by Index can reach this list.
    private static int ExpectedAP(Weapon item)
    {
        bool melee=item.Type==CombatInteractionType.Melee;
        return (item.Grant.Rule.Id,melee,item.Identifier) switch
        {
            ("upg_um_line" or "upg_um_sternguard",false,"wpn_spm_intercessor_boltrifle" or
                "wpn_spm_intercessor_boltrifle_aux" or "wpn_spm_intercessorsgt_boltrifle")=>3,
            ("upg_um_line" or "upg_um_sternguard",false,"wpn_spm_intercessor_autoboltrifle" or
                "wpn_spm_intercessor_autoboltrifle_aux" or "wpn_spm_intercessorsgt_autoboltrifle")=>2,
            ("upg_um_line" or "upg_um_sternguard",false,"wpn_spm_intercessor_stalkerboltrifle" or
                "wpn_spm_intercessor_stalkerboltrifle_aux" or "wpn_spm_intercessorsgt_stalkerboltrifle")=>5,
            ("upg_um_assault" or "upg_um_vanguard_assault",true,"wpn_spm_asintercessor_chainsword" or
                "wpn_spm_asintercessorsgt_chainsword")=>2,
            ("upg_um_assault" or "upg_um_vanguard_assault",true,"wpn_spm_asintercessorsgt_hammer")=>5,
            ("upg_um_assault" or "upg_um_vanguard_assault",true,"wpn_spm_asintercessorsgt_powersword")=>3,
            ("upg_um_victrix" or "macragge_guard",true,"wpn_spm_bladeguard_powersword" or
                "wpn_spm_bladeguardsgt_powersword")=>5,
            ("upg_um_breach",false,"wpn_spm_terminator_stormbolter" or
                "wpn_spm_terminator_stormbolter_moving")=>3,
            ("upg_um_breach",false,"wpn_spm_terminator_assaultcannon")=>8,
            ("upg_um_breach",true,"wpn_spm_terminator_powerfist")=>8,
            ("upg_um_honoured",false,"wpn_spm_dreadnoughtrdm_onsgatling_hvyonslaughtgatling")=>5,
            ("upg_um_vanguard" or "upg_um_scoutelite",false,"wpn_spm_infiltrat_boltcarbine" or
                "wpn_spm_infiltrat_boltcarbine_moving" or "wpn_spm_infiltratsgt_boltcarbine" or
                "wpn_spm_infiltratsgt_boltcarbine_moving")=>1,
            ("upg_um_marksman",false,"wpn_spm_eliminator_boltsniper" or
                "wpn_spm_eliminatorsgt_boltsniper")=>3,
            ("upg_um_marksman",false,"wpn_spm_eliminatorsgt_instigatorboltrifle")=>4,
            ("upg_um_marksman",false,"wpn_spm_eliminator_lasfusil" or
                "wpn_spm_eliminatorsgt_lasfusil")=>6,
            ("upg_um_fusilier",false,"wpn_spm_eradic_meltarifle" or
                "wpn_spm_eradicsgt_meltarifle")=>6,
            ("upg_um_fusilier",false,"wpn_spm_eradic_hvymeltarifle" or
                "wpn_spm_eradicsgt_hvymeltarifle")=>8,
            // Match the stock skirmish value for the active physical weapon.
            ("upg_um_outrider",false,"wpn_spm_outrider_twinboltrifle")=>-1,
            ("upg_um_invictor",true,"wpn_spm_invictor_melee_codi")=>-1,
            ("upg_um_invictor",false,"wpn_spm_invictor_twinautocannon" or "wpn_spm_invictor_incendium" or "wpn_spm_invictor_incendiumcannon")=>-1,
            ("upg_um_gladiator_reaper",false,"wpn_spm_gladiator_reaper_heavyonslaught")=>-1,
            ("upg_um_gladiator_valiant",false,"wpn_spm_gladiator_valiant_twinlastalon")=>-1,
            _=>0
        };
    }

    private bool ReadAP(StatsHandle h,out AP ap)
    {
        var stats=c.Battle._statsSystem;
        ap=default;
        if(!stats.IsAlive(ref h))return false;
        if(!noAPRead)
            try{if(stats.TryGet<AP>(ref h,out ap))return true;}
            catch(Exception e){noAPRead=true;Warn("ap-read","AP stats read: "+e.GetBaseException().Message);}
        if(!noAPWorldRead)
            try{return stats.World.TryGetComponent<AP>(h.Entity,out ap);}
            catch(Exception e){noAPWorldRead=true;Warn("ap-world-read","AP world read: "+e.GetBaseException().Message);}
        return false;
    }

    private static bool SameModifiers(AP a,AP b)=>Same(a.AbsoluteModifier,b.AbsoluteModifier) &&
        Same(a.RelativeModifier,b.RelativeModifier) && Same(a.MultiplicativeModifier,b.MultiplicativeModifier);
    private static bool SameAP(AP a,AP b)=>SameModifiers(a,b) && Same(a.BaseValue,b.BaseValue) && Same(a.Value,b.Value);

    // Never create an AP component. A wrapper may throw after the native
    // write succeeded, so reread the original before using the other path.
    private bool WriteAP(StatsHandle h,AP old,AP next)
    {
        var stats=c.Battle._statsSystem;
        if(!SameModifiers(old,next) || !ReadAP(h,out var before) || !SameAP(before,old))return false;
        if(!noAPRead && !noAPWrite)
        {
            try{stats.Set<AP>(ref h,next);}
            catch(Exception e){noAPWrite=true;Warn("ap-write","AP stats write: "+e.GetBaseException().Message);}
            if(!ReadAP(h,out var after))return false;
            if(SameAP(after,next))return true;
            if(!SameAP(after,old))return false;
        }
        if(noAPWorldRead || noAPWorldWrite)return false;
        try
        {
            var world=stats.World;
            if(!world.IsAlive(h.Entity) || !world.TryGetComponent<AP>(h.Entity,out var same) || !SameAP(old,same))return false;
            world.SetComponent<AP>(h.Entity,next);
        }
        catch(Exception e){noAPWorldWrite=true;Warn("ap-world-write","AP world write: "+e.GetBaseException().Message);}
        return ReadAP(h,out var read) && SameAP(read,next);
    }

    private void RestorePiercing(Key key,Pierce change)
    {
        try
        {
            var h=change.Weapon.Handle;
            if(Key.Of(h)!=key || !c.Battle._statsSystem.IsAlive(ref h)){pierced.Remove(key);return;}
            if(!ReadAP(h,out var now)){refusedAP.Add(key);return;}
            if(Same(now.BaseValue,change.Target))
            {
                var undo=change.Original;
                if(!SameModifiers(now,undo))
                {
                    // A later research/temporary bonus belongs to the game.
                    undo=now;
                    undo.BaseValue=change.Original.BaseValue;
                    if(Same(now.Value,now.BaseValue+now.AbsoluteModifier))
                        undo.Value=undo.BaseValue+now.AbsoluteModifier;
                    undo.IsDirty=true;
                }
                if(!WriteAP(h,now,undo))
                {
                    refusedAP.Add(key);
                    Warn("ap-undo:"+key,"AP rollback not verified "+change.Weapon.Identifier);
                    return;
                }
            }
            else if(!Same(now.BaseValue,change.Original.BaseValue))refusedAP.Add(key);
            pierced.Remove(key);
        }
        catch(Exception e){refusedAP.Add(key);Warn("ap-undo","AP restore: "+e.GetBaseException().Message);}
    }

    private void ApplyPiercing(Key key,Weapon item,int tick)
    {
        int bonus=item.Grant.Rule.Penetration;
        if(bonus is <1 or >2 || refusedAP.Contains(key))return;
        int expected=ExpectedAP(item);
        if(expected==0)return;
        try
        {
            var h=item.Handle;
            if(Key.Of(h)!=key || !ReadAP(h,out var old))
            {
                Warn("ap-missing:"+item.Identifier,$"no instance ArmorPenetration for {item.Identifier}, left unchanged");
                return;
            }
            if(expected==-1)
            {
                if(!KingArt.BattleLib.Data.WeaponSharedSimulationData.TryGetEntry(item.Identifier,out var definition) ||
                   definition==null || definition.Identifier!=item.Identifier)return;
                float basis=definition.ArmorPenetration;
                if(!float.IsFinite(basis) || basis<1 || basis+bonus>10 || !Same(basis,MathF.Round(basis)))return;
                expected=(int)basis;
            }
            int resets=0;
            if(pierced.TryGetValue(key,out var prior))
            {
                if(!SameOwner(prior.Weapon,item))return;
                if(Same(old.BaseValue,prior.Target))
                {
                    if(tick>prior.Tick && notices.Add("ap-stable:"+item.Grant.Rule.Id+":"+key))
                    {
                        string check=!SameModifiers(old,prior.Original)?"modifiers-changed":
                            Same(old.Value,prior.Original.Value+bonus)?"matched":"base-only";
                        c.Log($"[PromotionAP] stable entity={item.Grant.Entity} weapon={item.Identifier} handle={key.Id}:{key.Generation} base={old.BaseValue} effective={old.Value} check={check} rank={item.Grant.Rule.Id}");
                    }
                    return;
                }
                pierced.Remove(key);
                if(!Same(old.BaseValue,prior.Original.BaseValue) || prior.Resets>=2)
                {
                    refusedAP.Add(key);
                    Warn("ap-changed:"+key,"AP external change or repeated reset, keeping "+item.Identifier);
                    return;
                }
                resets=prior.Resets+1;
            }
            // Add points, not a damage multiplier. Only update the cached
            // effective value when existing modifiers are provably additive.
            if(!Same(old.BaseValue,expected) || !Same(old.Value,old.BaseValue+old.AbsoluteModifier) ||
               !Same(old.RelativeModifier,0) ||
               !(Same(old.MultiplicativeModifier,0) || Same(old.MultiplicativeModifier,1)) ||
               old.Value<0 || old.Value>32)
            {
                Warn("ap-baseline:"+item.Identifier,$"AP skipped {item.Identifier}: expected={expected} base={old.BaseValue} effective={old.Value}");
                return;
            }
            var next=old;
            next.BaseValue=expected+bonus;
            next.Value=old.Value+bonus;
            next.IsDirty=true;
            var change=new Pierce(item,old,expected+bonus,tick,resets);
            pierced[key]=change;
            if(!Same(next.BaseValue,expected+bonus) || !Same(next.Value,old.Value+bonus) || !WriteAP(h,old,next))
            {
                refusedAP.Add(key);
                RestorePiercing(key,change);
                Warn("ap-unverified:"+item.Identifier,"AP write not confirmed: "+item.Identifier);
                return;
            }
            c.Log($"[PromotionAP] written entity={item.Grant.Entity} weapon={item.Identifier} handle={key.Id}:{key.Generation} base={old.BaseValue}->{next.BaseValue} effective={old.Value}->{next.Value}");
        }
        catch(Exception e)
        {
            refusedAP.Add(key);
            if(pierced.TryGetValue(key,out var change))RestorePiercing(key,change);
            Warn("ap-error:"+item.Identifier,"AP unavailable: "+e.GetBaseException().Message);
        }
    }
}
