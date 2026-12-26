using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Conditions;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Actions;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Upgrades;
using KingArt.BattleLib.Public.Upgrades;

namespace Ultramar;

internal static partial class Promotions
{
    // A guard can cross a refit only on a registered pair of loadouts.
    // Use the actual offer (including the jump pack's +100), not a wildcard
    // match or a guess based on the current amount of health.
    internal static bool GuardBase(Context c,int id,BattleSlotId side,string from,int stock,int permanent,
        string to,int nextStock,out int nextPermanent)
    {
        nextPermanent=nextStock;
        if(from==to && stock==nextStock && permanent==stock)return true;
        var b=Volatile.Read(ref binding);
        if(b==null || b.C!=c || !b.Active(c.Battle._upgradeSystem) ||
           !b.Lines.TryGetValue(from,out var offers))return false;
        foreach(var old in offers)
        {
            if(old.BaseHp!=stock || !b.Map.TryGetValue((to,old.Rule.Id),out var next) ||
               next.Rule!=old.Rule || next.BaseHp!=nextStock)continue;
            if(permanent==stock)return true;
            if(permanent!=old.TargetHp || !HasCompletedStage(c,id,side,old.Rule.Id))continue;
            nextPermanent=next.TargetHp;
            return true;
        }
        return false;
    }

    private static bool ReadGrant(Ledger ledger,Grant g,out Offer current,out DamageModel dm)
    {
        current=null!;dm=null!;
        var battle=ledger.Session.C.Battle;
        if(battle._battleParticipantSystem?.LocalBattleSlotId!=g.Side ||
           !battle._unitSystem.TryGetUnit(g.Entity,out Unit u) || u==null || u.EntityId!=g.Entity ||
           !SameSquad(ledger.Session.C,g,u) || !FactionScope.IsTarget(u.Data?.Faction) ||
           !ledger.Session.Map.TryGetValue((u.Identifier,g.Rule.Id),out var profile) || profile.Rule!=g.Rule ||
           u.DamageModelId==DamageModelId.Invalid || !battle._combatSystem.TryGetDamageModel(u.DamageModelId,out var target) ||
           target==null || target.EntityId!=g.Entity || target.BattleSlotId!=g.Side ||
           target.DamageModelId!=u.DamageModelId || !float.IsFinite(target.MaxHealth) || target.MaxHealth<=0)return false;
        current=profile;dm=target;
        return true;
    }

    // On this build the engine invoked our stat action but never increased
    // the health component. Defer only that exact private action to Settle.
    // Do not alter native equipment, the payment, or the training queue.
    private static bool BeforeStat(IncreaseStatActionConfigSimulationData __instance,BattleSlotId __0,int __1)
    {
        var ledger=Volatile.Read(ref activeLedger);
        if(ledger==null || __instance==null)return true;
        try
        {
            var c=ledger.Session.C;
            if(!ledger.Session.Active(c.Battle._upgradeSystem))return true;
            if(ledger.Observed.TryGetValue(__1,out var prior) && prior.Side==__0 &&
               ReadGrant(ledger,prior,out var completed,out _) &&
               completed.Model.UpgradeEffects[0]?.Pointer==__instance.Pointer)return false;
            if(!ledger.Waiting.TryGetValue(__1,out var g) ||
               g.Side!=__0 || !ReadGrant(ledger,g,out var profile,out var dm) ||
               profile.Model.UpgradeEffects[0]?.Pointer!=__instance.Pointer)
                return !ledger.Session.Actions.Contains(__instance.Pointer);
            if(!g.Claimed){g.Before=dm.MaxHealth;g.Baseline=profile.BaseHp;}
            return false;
        }
        catch(Exception e)
        {
            ledger.CanDetect=false;
            ledger.Session.Note("stat-hook","stat observer disabled: "+e.GetBaseException().Message);
        }
        return !ledger.Session.Actions.Contains(__instance.Pointer);
    }

    static partial void ApplyLocalDoctrines(Context c,PromotionHealth health,int tick);
    private static void AfterPrepare(UpgradeSystem __instance)
    {
        var ledger=Volatile.Read(ref activeLedger);
        if(ledger==null)return;
        try
        {
            if(!ledger.Session.Active(__instance))return;
            var c=ledger.Session.C;
            int tick=c.Battle.CurrentTick;
            if(tick==ledger.LastTick)return;
            ledger.LastTick=tick;
            // Duplicate receipts queued by the previous tick have already been
            // paid; ask the engine to cancel exactly those progress ids once.
            ProcessDuplicateCancels(ledger);
            CheckFlagship(ledger);
            if(Volatile.Read(ref ledger.Request)!=null)Preflight(ledger);
            if(ledger.Waiting.Count>0)
            {
                ledger.Buffer.Clear();
                ledger.Buffer.AddRange(ledger.Waiting.Keys);
                foreach(var id in ledger.Buffer)
                {
                    if(!ledger.Waiting.TryGetValue(id,out var g))continue;
                    try
                    {
                        if(Settle(ledger,g,tick))ledger.Waiting.Remove(id);
                    }
                    catch(Exception e)
                    {
                        if(g.Rule.Unique && g.Installed<0)
                        {
                            ledger.Session.Note("unique-retry:"+id,"holding flagship pending native cancellation or recovery: "+e.GetBaseException().Message);
                            continue;
                        }
                        ledger.Waiting.Remove(id);
                        if(g.Installed>=0)
                        {
                            ledger.Observed[id]=g;
                            ledger.Results[(id,g.Rule.Id)]="unverified";
                        }
                        else Forget(ledger,g);
                        c.Warn($"[Grant] unit={id} stopped: "+e.GetBaseException());
                    }
                }
            }
            try{ApplyLocalDoctrines(c,ledger.Health,tick);}
            catch(Exception e){ledger.Session.Note("doctrines","local modifier skipped: "+e.GetBaseException().Message);}
            if(ledger.WeaponHook)PromotionWeapons.Tick(c);
            if(ledger.ArmourHook)ArmourHonours.Tick(c);
            // A refit which changed the private slot layout leaves the native
            // Installed marker unset even though the paid entitlement is
            // completed. Restore it after the engine's transfer pass and
            // before the health audit, using the engine's own installer.
            RepairNativeInstalled(ledger);
            if(ledger.Observed.Count>0 && tick>=ledger.NextAudit)
            {
                ledger.NextAudit=tick+30;
                AuditGrowth(ledger);
            }
        }
        catch(Exception e){ledger.Session.Note("settle-failed","settlement failed: "+e.GetBaseException().Message);}
    }

    static partial void SlotsRebuilt(Context c,int entity,string identifier,BattleSlotId side)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Session.C!=c || !l.Session.Lines.TryGetValue(identifier,out var offers) ||
           c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side ||
           !c.Battle._unitSystem.TryGetUnit(entity,out Unit unit) || unit==null || unit.EntityId!=entity ||
           unit.Identifier!=identifier || unit.BattleSlotId!=side || !FactionScope.IsTarget(unit.Data?.Faction))return;
        // Two refits can run between health audits. Remember each authenticated
        // transition, but do not authorize a new handle on a same-template spawn.
        // The native Installed repair is deliberately deferred to the next
        // AfterPrepare tick: the engine's own transfer pass for this refit may
        // still be running while these initialization/spawn hooks fire.
        foreach(var offer in offers)
        {
            if(!l.Entitlements.TryGetValue((entity,offer.Rule.Id),out var g) || g.Side!=side ||
               g.Vet<0 || g.Rule!=offer.Rule || !c.Battle._veterancySystem.HasVeterancy(entity,out var vet) ||
               (int)vet!=g.Vet)continue;
            if((g.LastRebuild?.Profile??g.BoundProfile??g.Original)!=identifier)
                g.LastRebuild=new Rebuild(identifier,(int)unit.UnitId);
            l.NextAudit=0;
        }
    }

    // Rebind the equipped weapon instances, not the old template's guns.
    // Track is idempotent; this does not spend resources or start an upgrade.
    private static void BindProfile(Ledger ledger,Grant g,Offer profile)
    {
        var c=ledger.Session.C;
        if(!c.Battle._unitSystem.TryGetUnit(g.Entity,out Unit u) || u==null)return;
        if(ledger.ArmourHook && (g.Rule.Unit=="unit_spm_repulsorexec_plasmainci_default" || g.Rule.Id=="upg_um_scoutelite"))
        {
            try{ArmourHonours.Refresh(c,g.Entity,g.Side,g.Rule);}
            catch(Exception e){ledger.Session.Note("honours:"+g.Entity,"honours refresh skipped: "+e.GetBaseException().Message);}
        }
        bool changed=g.BoundProfile!=profile.Unit || g.BoundKey!=(int)u.UnitId;
        if(!changed && (!ledger.WeaponHook || PromotionWeapons.IsTracked(c,g.Entity,g.Side,g.Rule)))return;
        if(changed && g.BoundProfile!=null)
            c.Log($"[Grant] loadout unit={g.Entity} {g.BoundProfile}->{profile.Unit} originalProgress={g.Progress}");
        g.BoundKey=(int)u.UnitId;
        g.BoundProfile=profile.Unit;
        if(changed)
        {
            g.Rebinds=g.RecoveryChecks=0;
            if(g.Rule.Requires!="" && ledger.Entitlements.TryGetValue((g.Entity,g.Rule.Requires),out var prior) &&
               prior.Side==g.Side && prior.Vet==g.Vet && prior.Installed>=0)
            {
                prior.BoundKey=g.BoundKey;
                prior.BoundProfile=g.BoundProfile;
            }
            // A completed grant can be re-bound before the next AfterPrepare
            // scan; try the native repair right here as well (idempotent).
            if(g.Installed>=0)RepairNativeInstalled(ledger,g.Entity);
        }
        if(!ledger.WeaponHook)return;
        try{PromotionWeapons.Track(c,g.Entity,g.Side,g.Rule,profile.Scale.Ranged,profile.Scale.Melee);}
        catch(Exception e){c.Warn($"[Grant] unit={g.Entity} weapon tracking failed: "+e.GetBaseException().Message);}
    }

    private static bool Settle(Ledger ledger,Grant g,int tick)
    {
        var c=ledger.Session.C;
        if(tick-g.Created>7200 && g.Installed<0 && !InProgress(ledger,g) &&
           InstalledInBattle(c,g.Entity,(int)g.Side,g.Rule.Id)!=true)
        {
            Forget(ledger,g);
            return true;
        }
        // The combined formation may borrow the commander's component for
        // longer than the normal settlement timeout. Wait for the paid squad,
        // not the host; cancellation/death and changed ownership still win.
        if(ledger.Health.HasGuard(g.Entity) && HasEntitlement(c,g.Entity,g.Side,g.Rule.Id) &&
           ledger.Health.Attached(g.Entity))return false;
        if(!ReadGrant(ledger,g,out var profile,out var dm))
        {
            if(++g.Attempts<90)return false;
            if(g.Installed<0 && (InProgress(ledger,g) || g.Rule.Unique))
            {
                g.Attempts=0;
                return false;
            }
            if(g.Installed>=0)
            {
                ledger.Results[(g.Entity,g.Rule.Id)]="unverified";
                g.Attempts=0;
                ledger.Observed[g.Entity]=g;
            }
            else
            {
                Forget(ledger,g);
            }
            return true;
        }
        g.Attempts=0;
        if(InstalledInBattle(c,g.Entity,(int)g.Side,g.Rule.Id)!=true)
        {
            if((g.Reconnected??g.Original)!=profile.Unit)
            {
                var sys=c.Battle._upgradeSystem;
                if(sys.TryGetEntityUpgrades(g.Entity,out var owner) && owner!=null &&
                   sys.TryGetUpgradeOptionId(g.Side,g.Rule.Id,out var opt) && opt!=UpgradeOptionId.Invalid)
                {
                    var model=sys.GetUpgradeOption(g.Side,opt);
                    if(model!=null && Reconnect(ledger,g,owner,model)<0)
                        ledger.Session.Note($"refit:{g.Progress}:{profile.Unit}",
                            $"refit pending unit={g.Entity} progress={g.Progress} option={g.Rule.Id} oldSlot={g.OrderSlot} profile={profile.Unit} active={InProgress(ledger,g)}");
                }
            }
            if(!g.Claimed){g.Before=dm.MaxHealth;g.Baseline=profile.BaseHp;}
            return false;
        }
        if(g.Installed<0)
        {
            g.Installed=tick;
            if(profile.Previous!=null)ledger.Observed.Remove(g.Entity);
            ledger.Applied.TryAdd((g.Entity,g.UnitKey,g.Rule.Id),0);
            ledger.Results[(g.Entity,g.Rule.Id)]="checking";
            ledger.Checks.TryRemove(g.Entity,out _);
        }
        BindProfile(ledger,g,profile);
        if(tick-g.Installed<3)return false;
        float live=dm.MaxHealth;
        if(g.Baseline!=profile.BaseHp || g.Before<=0)
        {
            g.Baseline=profile.BaseHp;
            g.Before=live;
            if(g.Claimed && g.VerifiedBase!=profile.TargetHp)g.Claimed=false;
        }
        if(!g.Claimed)
        {
            // F3 can expire between this commit and the delayed readback.
            g.Before=ledger.Health.BeforeGrant(dm);
            ReadVeterancy(c,g.Entity,out g.AtLevel);
            var result=InspectGrant(ledger,g,profile,dm,true,out var reason);
            if(result==PromotionHealth.State.Waiting && tick-g.Installed<75)return false;
            g.Claimed=true;g.Sent=tick;
            g.Confirmed=result is PromotionHealth.State.Changed or PromotionHealth.State.Applied;
            if(g.Confirmed)g.VerifiedBase=profile.TargetHp;
            c.Log($"[Grant] component unit={g.Entity} result={result} {reason}");
            return false;
        }
        if(tick-Math.Max(g.Sent,g.Installed)<15)return false;
        string vet=ReadVeterancy(c,g.Entity,out g.LastLevel);
        var status=InspectGrant(ledger,g,profile,dm,false,out var readback);
        if(status==PromotionHealth.State.Waiting && tick-g.Sent<60)return false;
        // A conversion can also land between the first write and its
        // readback. Retry only on a verified reset, never over another mod.
        if(g.Confirmed && status==PromotionHealth.State.Eligible && g.Rebinds<3)
        {
            g.Rebinds++;
            g.Claimed=false;
            return false;
        }
        bool increased=g.Confirmed && status==PromotionHealth.State.Applied &&
            Math.Abs(dm.SyncMaxHealth-live)<.5f && live>g.Before+.5f;
        g.LastHealth=live;g.Confirmed=increased;
        ledger.Observed[g.Entity]=g;
        ledger.Results[(g.Entity,g.Rule.Id)]=increased?"increased":"unverified";
        c.Log($"[Grant] {(increased?"increased":"UNVERIFIED")} unit={g.Entity} option={g.Rule.Id} "+
            $"progress={g.Progress} base={profile.BaseHp} target={profile.TargetHp} before={g.Before:0.##} "+
            $"live={live:0.##} sync={dm.SyncMaxHealth:0.##} levelAtGrant={g.AtLevel} "+vet+" readback="+readback);
        return true;
    }

    // A retained receipt prevents a second charge, but is not on its own
    // proof of an installed native option on the current squad.
    private static bool InstalledBreach(Ledger ledger,Grant g,Offer profile)
    {
        if(g.Rule.Id!=TerminatorKit.Breach || g.Installed<0 || g.Vet<0 || profile.BaseHp!=3600 ||
           profile.TargetHp!=4500 || !TerminatorKit.Known(profile.Unit) ||
           !ledger.Entitlements.TryGetValue((g.Entity,g.Rule.Id),out var paid) || !ReferenceEquals(paid,g) ||
           !ledger.Applied.ContainsKey((g.Entity,g.UnitKey,g.Rule.Id)))return false;
        var sys=ledger.Session.C.Battle._upgradeSystem;
        if(!sys.TryGetEntityUpgrades(g.Entity,out var owner) || owner==null || owner.EntityId!=g.Entity ||
           owner.BattleSlotId!=g.Side || owner.UpgradeSlots is not {Length:>0 and <=64} slots ||
           !sys.TryGetUpgradeOptionId(g.Side,g.Rule.Id,out var option) || option==UpgradeOptionId.Invalid)return false;
        var model=sys.GetUpgradeOption(g.Side,option);
        if(model==null || model.ModelId!=option || model.Data?.Pointer!=profile.Model.Pointer ||
           model.Identifier!=g.Rule.Id || model.SlotTag!=profile.Slot.SlotTag)return false;
        int matched=0;
        for(int i=0;i<slots.Length;i++)
        {
            var slot=slots[i];
            if(slot==null || slot.SlotTag!=profile.Slot.SlotTag)continue;
            if(slot.SlotType!=UpgradeSlotType.Single || slot.SlotState!=UpgradeSlotState.Installed ||
               slot.IsExecutionPending || slot.SlottedUpgrade!=option)return false;
            matched++;
        }
        return matched==1;
    }

    private static PromotionHealth.State InspectGrant(Ledger ledger,Grant g,Offer profile,
        DamageModel dm,bool commit,out string details)
    {
        if(InstalledBreach(ledger,g,profile))
            return ledger.Health.InspectBreach(dm,profile.BaseHp,profile.TargetHp,commit,g.VerifiedBase==profile.TargetHp,out details);
        var state=ledger.Health.Inspect(dm,profile.Previous?.TargetHp??profile.BaseHp,profile.TargetHp,commit,out details);
        // A refit may discard both staged HP changes in a single rebuild.
        // A confirmed second purchase restores its total, never two bonuses.
        if(state==PromotionHealth.State.Unavailable && profile.Previous!=null &&
           ledger.Applied.ContainsKey((g.Entity,g.UnitKey,g.Rule.Id)) &&
           ledger.Entitlements.TryGetValue((g.Entity,g.Rule.Requires),out var first) &&
           first.Installed>=0 && first.Side==g.Side)
            return ledger.Health.Inspect(dm,profile.BaseHp,profile.TargetHp,commit,out details);
        // Some conversions retain the promoted ground base, others replace
        // it with a clean pack profile. Never stack on an unknown baseline.
        if(state==PromotionHealth.State.Unavailable && g.Rule.Id is "upg_um_assault" or "upg_um_vanguard_assault" &&
           g.VerifiedBase==g.Rule.Hp && profile.TargetHp>g.VerifiedBase &&
           profile.Unit is JumpUnit or JumpHammer or JumpSword)
            return ledger.Health.Inspect(dm,g.VerifiedBase,profile.TargetHp,commit,out details);
        return state;
    }

    // No selection or repeated clicks required. Observe the same entity
    // through rank changes. Repair only a complete reset to the exact original
    // component baseline, never add a further bonus to a promoted roster.
    private static void AuditGrowth(Ledger ledger)
    {
        var c=ledger.Session.C;
        ledger.Buffer.Clear();
        ledger.Buffer.AddRange(ledger.Observed.Keys);
        foreach(int id in ledger.Buffer)
        {
            var g=ledger.Observed[id];
            if(!ReadGrant(ledger,g,out var profile,out var dm) ||
               InstalledInBattle(c,id,(int)g.Side,g.Rule.Id)!=true)
            {
                // A commander may temporarily own the health component. Retain
                // the paid squad, never write its HP to the combined formation.
                if(PaidBefore(c,id,g.Rule.Id) && c.Battle._unitSystem.TryGetUnit(id,out Unit source) &&
                   source!=null && !source.IsMarkedForDelayedDeath &&
                   ledger.Session.Map.TryGetValue((source.Identifier,g.Rule.Id),out var bound) && bound.Rule==g.Rule)
                {
                    g.Attempts=0;
                    BindProfile(ledger,g,bound);
                    continue;
                }
                if(++g.Attempts>=3)
                {
                    ledger.Observed.Remove(id);
                    if(!c.Battle._unitSystem.TryGetUnit(id,out Unit found) || found==null || found.IsMarkedForDelayedDeath)
                    {
                        Forget(ledger,g);
                        if(g.Rule.Requires!="" && ledger.Entitlements.TryGetValue((id,g.Rule.Requires),out var first))Forget(ledger,first);
                    }
                    else ledger.Results[(id,g.Rule.Id)]="unverified";
                }
                continue;
            }
            g.Attempts=0;
            string vet=ReadVeterancy(c,id,out int level);
            BindProfile(ledger,g,profile);
            // A conversion may finish while the new health component is still
            // being synchronized. Recheck only authenticated, paid squads.
            // Restoring the missing heavy specialist can take longer than the
            // normal recovery window. Only an authenticated, still-installed
            // receipt and a known roster may reopen a failed settlement.
            bool breach=InstalledBreach(ledger,g,profile) && ledger.Health.BreachRosterReady(dm);
            if(!g.Confirmed && (g.RecoveryChecks<5 || breach) && g.Rebinds<3 &&
               ledger.Applied.ContainsKey((id,g.UnitKey,g.Rule.Id)))
            {
                g.RecoveryChecks++;
                var retry=InspectGrant(ledger,g,profile,dm,false,out _);
                if(retry==PromotionHealth.State.Applied && g.VerifiedBase==profile.TargetHp)
                {
                    g.Confirmed=true;
                    ledger.Results[(id,g.Rule.Id)]="increased";
                }
                else if(retry==PromotionHealth.State.Eligible && (g.VerifiedBase>0 || profile.Unit!=g.Original || breach))
                {
                    g.Confirmed=true;
                    ledger.Results[(id,g.Rule.Id)]="checking";
                }
            }
            if(g.Confirmed)
            {
                var hp=InspectGrant(ledger,g,profile,dm,false,out _);
                bool weaponSwap=breach && hp==PromotionHealth.State.Eligible && ledger.Health.PendingBreachSwap(dm,g.VerifiedBase);
                if(hp==PromotionHealth.State.Eligible && (g.Rebinds<3 || weaponSwap))
                {
                    // A newly observed weapon replacement is not a retry of a
                    // broken refit. The identity token is consumed by the write.
                    if(!weaponSwap)g.Rebinds++;
                    var result=InspectGrant(ledger,g,profile,dm,true,out var detail);
                    if(result==PromotionHealth.State.Changed)
                    {
                        g.VerifiedBase=profile.TargetHp;
                        ledger.Results[(id,g.Rule.Id)]="checking";
                        ledger.NextAudit=c.Battle.CurrentTick+3;
                    }
                    c.Log($"[Grant] roster reset unit={id} attempt={g.Rebinds} result={result} {detail}");
                }
                else if(hp==PromotionHealth.State.Applied && ResultFor(c,id,g.Rule.Id)=="checking")
                {
                    ledger.Results[(id,g.Rule.Id)]="increased";
                    c.Log($"[Grant] restored unit={id} profile={profile.Unit} progress={g.Progress} "+
                        $"base={profile.TargetHp} live={dm.MaxHealth:0.##} sync={dm.SyncMaxHealth:0.##} "+vet);
                }
                else if(hp is PromotionHealth.State.Unavailable or PromotionHealth.State.Eligible)
                {
                    g.Confirmed=false;
                    ledger.Results[(id,g.Rule.Id)]="unverified";
                    c.Warn($"[Grant] unit={id} modified baseline no longer confirmed; preserving other effects");
                }
            }
            if(level==g.LastLevel && Math.Abs(dm.MaxHealth-g.LastHealth)<.5f)continue;
            c.Log($"[Grant] growth unit={id} option={g.Rule.Id} base={profile.BaseHp} "+
                $"previous={g.LastHealth:0.##} live={dm.MaxHealth:0.##} sync={dm.SyncMaxHealth:0.##} "+
                $"previousLevel={g.LastLevel} "+vet);
            g.LastHealth=dm.MaxHealth;
            g.LastLevel=level;
        }
    }

}
