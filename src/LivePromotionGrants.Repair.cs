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
    private static bool SameSquad(Context c,Grant g,Unit unit)
    {
        if(unit.EntityId!=g.Entity || unit.BattleSlotId!=g.Side)return false;
        bool sameHandle=(int)unit.UnitId==g.UnitKey;
        if(g.Vet<0)return sameHandle;
        var rebuilt=g.LastRebuild;
        // A new unit handle is legitimate on conversion only if the actual
        // veterancy identity survived. A recycled entity number isn't proof.
        return (sameHandle || (rebuilt!=null && rebuilt.Profile==unit.Identifier && rebuilt.Key==(int)unit.UnitId) ||
                (g.BoundProfile!=null && (int)unit.UnitId==g.BoundKey) ||
                (g.BoundProfile??g.Original)!=unit.Identifier) &&
            c.Battle._veterancySystem.HasVeterancy(g.Entity,out var vet) && (int)vet==g.Vet;
    }

    internal static string? TransferStatus(Context c,int entity,BattleSlotId side,string id,string? actor=null)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Session.C!=c ||
           !l.Entitlements.TryGetValue((entity,id),out var g) || g.Rule.Id!=id || g.Side!=side ||
           !l.Session.Active(c.Battle._upgradeSystem) || c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side ||
           (actor!=null && (!l.Session.Map.TryGetValue((actor,id),out var shown) || shown.Rule!=g.Rule)) ||
           !c.Battle._unitSystem.TryGetUnit(entity,out Unit u) || u==null ||
           !FactionScope.IsTarget(u.Data?.Faction) || !SameSquad(c,g,u) ||
           !l.Session.Map.TryGetValue((u.Identifier,id),out var template) || template.Rule!=g.Rule)return null;
        return ResultFor(c,entity,id);
    }

    // Once the original order finished, its receipt belongs to the squad.
    // Conversion may rebuild the equipment list, not its paid entitlement.
    private static bool Transferred(Context c,int entity,BattleSlotId side,string id)
    {
        var l=Volatile.Read(ref activeLedger);
        return l!=null && l.Session.C==c && l.Entitlements.TryGetValue((entity,id),out var g) &&
            l.Applied.ContainsKey((entity,g.UnitKey,id)) &&
            TransferStatus(c,entity,side,id) is "checking" or "increased" or "unverified";
    }


    private static void Forget(Ledger ledger,Grant grant)
    {
        if(!ledger.Entitlements.TryGetValue((grant.Entity,grant.Rule.Id),out var held) || held!=grant)return;
        ledger.Entitlements.TryRemove((grant.Entity,grant.Rule.Id),out _);
        ledger.Results.TryRemove((grant.Entity,grant.Rule.Id),out _);
        ledger.Applied.TryRemove((grant.Entity,grant.UnitKey,grant.Rule.Id),out _);
        if(grant.Rule.Unique)Interlocked.CompareExchange(ref ledger.UniqueOwner,null,grant);
    }

    private static bool InProgress(Ledger ledger,Grant g)
    {
        var system=ledger.Session.C.Battle._upgradeSystem;
        return system._upgradeProgress.TryGetActive((UpgradeProgressId)g.Progress,out var p) && p!=null &&
            (int)p.UpgradeProgressModelId==g.Progress && p.UpgradingEntityId==g.Entity &&
            p.UpgradeIdentifier==g.Rule.Id && p.BattleSlotId==g.Side &&
            p.StartUpgradeType==StartUpgradeType.Install;
    }

    // Keep the reservation through equipment rebuilds. The entity and veteran
    // generations, not the currently visible HUD card, establish ownership.
    private static void CheckFlagship(Ledger l)
    {
        var g=Volatile.Read(ref l.UniqueOwner);
        if(g==null)return;
        var c=l.Session.C;
        if(!c.Battle._unitSystem.TryGetUnit(g.Entity,out Unit u) || u==null)
        {
            if(++l.MissingUnique<90 || g.Installed<0 && InProgress(l,g))return;
        }
        else if(u.BattleSlotId==g.Side && u.EntityId==g.Entity && !u.IsMarkedForDelayedDeath &&
            (g.Vet<0 || !c.Battle._veterancySystem.HasVeterancy(g.Entity,out var vet) || (int)vet==g.Vet))
        {
            l.MissingUnique=0;
            return;
        }
        if(l.Waiting.TryGetValue(g.Entity,out var waiting) && waiting==g)l.Waiting.Remove(g.Entity);
        if(l.Observed.TryGetValue(g.Entity,out var active) && active==g)l.Observed.Remove(g.Entity);
        if(l.Entitlements.TryGetValue((g.Entity,g.Rule.Requires),out var first) && first.Vet==g.Vet)
        {
            if(active==first)l.Observed.Remove(g.Entity);
            Forget(l,first);
        }
        Forget(l,g);
        c.Log($"[Grant] flagship released unit={g.Entity} progress={g.Progress}");
    }


    // observable here; record exactly what was paid (from the receipt), never
    // create a second Grant and queue the engine's own CancelUpgrade for the
    // next simulation tick.
    private static void QueueDuplicate(Ledger l,Context c,UpgradeProgressModel payment,Unit u,
        PromotionRule rule,BattleSlotId side,int id,string reason)
    {
        int progress=(int)payment.UpgradeProgressModelId;
        // QA-1: a duplicate progress must be deduped just like an accepted one.
        // Without this ticket, every replayed Setup postfix for the same
        // progress queued it again and warned again; with an async cancel that
        // meant CancelUpgrade was called twice for one progress.
        if(!l.Tickets.Add((id,rule.Id,progress)))
        {
            Interlocked.Increment(ref l.DuplicateReplays);
            l.Session.Note("replay:"+id+":"+rule.Id+":"+progress,
                $"duplicate receipt replay unit={id} option={rule.Id} progress={progress} noGrant=True queued=False");
            return;
        }
        string amounts="unknown";
        try
        {
            var fees=payment.PaidResources?.ToArray();
            if(fees!=null && fees.Length is >0 and <=8)
            {
                var parts=new string[fees.Length];
                for(int i=0;i<fees.Length;i++)parts[i]=$"{fees[i].TypeOfResource}={fees[i].Amount}";
                amounts=string.Join(",",parts);
            }
        }
        catch(Exception ex){LogGuardFault(l,"duplicate-fees",ex);}
        int prior=-1;
        if(l.Entitlements.TryGetValue((id,rule.Id),out var held))prior=held.Progress;
        else
        {
            var higher=HigherTierEntitlement(c,id,side,rule);
            if(higher!=null && l.Entitlements.TryGetValue((id,higher.Id),out var top))prior=top.Progress;
        }
        l.PendingCancels.Enqueue(new PendingCancel{Entity=id,Side=side,Rule=rule.Id,Progress=progress,
            OrderSlot=payment.UpgradeSlotId,Option=payment.UpgradeOptionId,Kind=payment.StartUpgradeType,UnitKey=(int)u.UnitId});
        int n=Interlocked.Increment(ref l.Duplicates);
        c.Warn($"[PromotionDuplicate] entity={id} option={rule.Id} progress={progress} slot={payment.UpgradeSlotId} "+
            $"side={(int)side} paid=[{amounts}] seconds={payment.UpgradeTime} reason={reason} "+
            $"priorProgress={prior} duplicateNo={n} action=cancel-queued noGrant=True refund=unverified");
    }

    // Next tick: ask the engine to cancel every duplicate receipt exactly
    // once (only when its progress is still active). If the readback still
    // shows the order, observe it for a few ticks without calling CancelUpgrade
    // again, then record it as unverified. Refund is never claimed.
    private static void ProcessDuplicateCancels(Ledger l)
    {
        if(l.PendingCancels.IsEmpty)return;
        var c=l.Session.C;
        var sys=c.Battle._upgradeSystem;
        int n=l.PendingCancels.Count;
        for(int i=0;i<n;i++)
        {
            if(!l.PendingCancels.TryDequeue(out var item))break;
            try
            {
                var pid=(UpgradeProgressId)item.Progress;
                bool active=sys._upgradeProgress.TryGetActive(pid,out var found) && found!=null;
                // A pooled progress number is not an order identity. If either
                // the recipient or the live recipe changed, never cancel it.
                if(active && (!item.Matches(found!) ||
                   !c.Battle._unitSystem.TryGetUnit(item.Entity,out Unit recipient) || recipient==null ||
                   recipient.EntityId!=item.Entity || recipient.BattleSlotId!=item.Side ||
                   (int)recipient.UnitId!=item.UnitKey || item.Side!=c.Battle._battleParticipantSystem?.LocalBattleSlotId))
                {
                    Interlocked.Increment(ref l.CancelSkipped);
                    c.Warn($"[PromotionDuplicate] cancel-skipped entity={item.Entity} progress={item.Progress} identity changed");
                    continue;
                }
                if(item.Attempts==0)
                {
                    if(!active)
                    {
                        Interlocked.Increment(ref l.CancelSkipped);
                        c.Log($"[PromotionDuplicate] cancel-skipped entity={item.Entity} option={item.Rule} "+
                            $"progress={item.Progress} active=False refund=unverified");
                        continue;
                    }
                    // Belt and braces for QA-1: one CancelUpgrade call per
                    // progress id even if a replay/race queued it twice. The
                    // other queued item (if any) keeps observing the readback.
                    if(!l.CancelAttempted.TryAdd(item.Progress,0))
                    {
                        Interlocked.Increment(ref l.CancelSkipped);
                        c.Log($"[PromotionDuplicate] cancel-skipped entity={item.Entity} option={item.Rule} "+
                            $"progress={item.Progress} active=True alreadyAttempted=True refund=unverified");
                        continue;
                    }
                    c.Log($"[PromotionDuplicate] cancel-requested entity={item.Entity} option={item.Rule} "+
                        $"progress={item.Progress} attempt=1 refund=unverified");
                    item.Attempts=1;
                    Interlocked.Increment(ref l.CancelCalls);
                    sys.CancelUpgrade(pid,1f);
                    active=sys._upgradeProgress.TryGetActive(pid,out var after) && after!=null && item.Matches(after);
                    if(!active)
                    {
                        Interlocked.Increment(ref l.CancelConfirmed);
                        c.Log($"[PromotionDuplicate] cancelled entity={item.Entity} option={item.Rule} "+
                            $"progress={item.Progress} attempt=1 removed=True refund=unverified");
                    }
                    else
                    {
                        Interlocked.Increment(ref l.CancelUnverified);
                        c.Warn($"[PromotionDuplicate] cancel-unverified entity={item.Entity} option={item.Rule} "+
                            $"progress={item.Progress} attempt=1 active=True observe=True refund=unverified");
                        l.PendingCancels.Enqueue(item);
                    }
                    continue;
                }
                // CancelUpgrade was requested exactly once. From here on only
                // observe the readback; never risk a second cancel/refund call.
                item.Attempts++;
                if(!active)
                {
                    Interlocked.Increment(ref l.CancelConfirmed);
                    c.Log($"[PromotionDuplicate] cancelled entity={item.Entity} option={item.Rule} "+
                        $"progress={item.Progress} attempt={item.Attempts} removed=True observed=True refund=unverified");
                }
                else if(item.Attempts>=6)
                {
                    Interlocked.Increment(ref l.CancelUnverified);
                    c.Warn($"[PromotionDuplicate] cancel-unverified entity={item.Entity} option={item.Rule} "+
                        $"progress={item.Progress} attempts={item.Attempts} active=True final=True refund=unverified");
                }
                else l.PendingCancels.Enqueue(item);
            }
            catch(Exception e)
            {
                item.Attempts++;
                if(item.Attempts>=6)
                {
                    Interlocked.Increment(ref l.CancelUnverified);
                    c.Warn($"[PromotionDuplicate] cancel-unverified entity={item.Entity} option={item.Rule} "+
                        $"progress={item.Progress} attempts={item.Attempts} error={e.GetBaseException().Message} refund=unverified");
                }
                else l.PendingCancels.Enqueue(item);
            }
        }
    }

    // A completed paid entitlement can lose the native Installed marker when
    // a refit changes the private slot layout (plasma slots 3/4 -> laser 2/3).
    // Repair only that case: native Free slot, our linked option, completed
    // grant, live identity. The engine's own installer is used with
    // skipUpgradeActions=true (HP/weapons were already applied and audited)
    // and wasPreInstalled=false; the result is read back, never assumed.
    private static void RepairNativeInstalled(Ledger l,int onlyEntity=0)
    {
        if(l.Entitlements.IsEmpty)return;
        var c=l.Session.C;
        var sys=c.Battle._upgradeSystem;
        var snapshot=l.Entitlements.ToArray();
        for(int i=0;i<snapshot.Length;i++)
        {
            var g=snapshot[i].Value;
            if(g.Installed<0 || onlyEntity>0 && g.Entity!=onlyEntity)continue;
            if(!ReferenceEquals(Volatile.Read(ref activeLedger),l) || !l.Session.Active(sys))return;
            try{RepairGrantNative(l,g,sys);}
            catch(Exception e)
            {
                Interlocked.Increment(ref l.NativeRepairFails);
                l.Session.Note("reinstall:"+g.Entity+":"+g.Rule.Id,"native reinstall error: "+e.GetBaseException().Message);
            }
        }
    }

    private static void RepairGrantNative(Ledger l,Grant g,UpgradeSystem sys)
    {
        var c=l.Session.C;
        // Re-check identity every tick: an entitlement for a dead or recycled
        // squad must never be painted onto the new occupant.
        if(!HasEntitlement(c,g.Entity,g.Side,g.Rule.Id))return;
        if(!sys.TryGetEntityUpgrades(g.Entity,out var owner) || owner==null ||
           owner.EntityId!=g.Entity || owner.BattleSlotId!=g.Side)return;
        if(!sys.TryGetUpgradeOptionId(g.Side,g.Rule.Id,out var option) || option==UpgradeOptionId.Invalid)return;
        var model=sys.GetUpgradeOption(g.Side,option);
        if(model==null || model.ModelId!=option || model.Identifier!=g.Rule.Id || model.SlotTag!="um_"+g.Rule.Id ||
           !FactionScope.IsTarget(model.Faction))return;
        var slots=owner.UpgradeSlots;
        if(slots==null || slots.Length is <1 or >64)return;
        EntityUpgradeSlot? slot=null;
        for(int i=0;i<slots.Length;i++)
        {
            var s=slots[i];
            if(s==null || s.SlotTag!="um_"+g.Rule.Id)continue;
            if(slot!=null)return; // ambiguous tag: do not guess
            slot=s;
        }
        if(slot==null || slot.SlotType!=UpgradeSlotType.Single)return;
        if(slot.SlotState==UpgradeSlotState.Installed)
        {
            // Already native-installed: never call the installer twice. A
            // mismatched option proves something else owns the slot.
            if(slot.SlottedUpgrade!=option && slot._installedUpgradeIdentifier!=g.Rule.Id)
                l.Session.Note("reinstall:mismatch:"+g.Entity+":"+g.Rule.Id,
                    $"native slot already installed with another option unit={g.Entity} option={g.Rule.Id} slot={slot.Id}");
            return;
        }
        // Never touch a training/in-flight slot or an execution-pending slot.
        if(slot.SlotState!=UpgradeSlotState.Free || slot.IsSlotted() || slot.IsExecutionPending)return;
        // The rebuilt owner must already have re-registered our option and its
        // condition mapping (BindOffer); otherwise wait for the next tick.
        var options=slot.UpgradeOptions;
        if(options==null || options.Count!=1 || options[0]!=option)return;
        var conditions=owner.UpgradeOptionIdToConditionId;
        if(conditions==null || !conditions.TryGetValue(option,out var condition) ||
           condition==ConditionsModelId.Invalid)return;
        if(!OwnsEquipmentSlot(c,g.Entity,g.Side,slot.Id,g.Rule))return;
        try{slot.InstallUpgrade(g.Side,g.Entity,model,true,false);}
        catch(Exception e)
        {
            Interlocked.Increment(ref l.NativeRepairFails);
            l.Session.Note("reinstall:fail:"+g.Entity+":"+g.Rule.Id,
                $"native reinstall failed unit={g.Entity} option={g.Rule.Id} slot={slot.Id}: "+e.GetBaseException().Message);
            return;
        }
        if(slot.SlotState==UpgradeSlotState.Installed && slot.SlottedUpgrade==option)
        {
            int n=Interlocked.Increment(ref l.NativeInstalls);
            c.Log($"[Grant] native-installed restored unit={g.Entity} option={g.Rule.Id} slot={slot.Id} "+
                $"optionId={(int)option} progress={g.Progress} repaired={n} via=InstallUpgrade");
        }
        else
        {
            Interlocked.Increment(ref l.NativeRepairFails);
            l.Session.Note("reinstall:readback:"+g.Entity+":"+g.Rule.Id,
                $"native reinstall readback failed unit={g.Entity} option={g.Rule.Id} slot={slot.Id} "+
                $"state={slot.SlotState} slotted={(int)slot.SlottedUpgrade}");
        }
    }

}
