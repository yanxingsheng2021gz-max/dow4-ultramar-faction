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

    // Resolve our promotion from the native option (identifier + private tag),
    // not from a template-scoped dictionary. After a refit the same registered
    // option can sit on a different loadout; the old Owned lookup missed that.
    private static PromotionRule? RuleForOption(Context c,UpgradeSystem sys,BattleSlotId side,
        UpgradeOptionId option,out UpgradeOptionModel? model)
    {
        model=null;
        if(option==UpgradeOptionId.Invalid || sys==null)return null;
        try
        {
            model=sys.GetUpgradeOption(side,option);
            if(model==null || string.IsNullOrEmpty(model.Identifier) || !FactionScope.IsTarget(model.Faction))return null;
            var rules=c.Rules.Promotions;
            for(int i=0;i<rules.Length;i++)
            {
                var p=rules[i];
                if(p.Id==model.Identifier && model.SlotTag=="um_"+p.Id)return p;
            }
        }
        catch(Exception ex){model=null;c.Warn("[OrderGuard] option lookup: "+ex.GetBaseException().Message);}
        return null;
    }

    // Rate-limited pre-payment diagnostics. Both the accepted first order and
    // every rejection are visible; the original problem was a silent path.
    private static void LogOrderGuard(Ledger l,string source,int entity,BattleSlotId side,
        UpgradeOptionId option,int slot,PromotionRule? rule,bool ours,bool paidBefore,bool allow,string reason,
        StartUpgradeType? type=null)
    {
        try
        {
            // The type and reason are part of the rate-limit key so a
            // Replace/Overwrite rejection, a failed-native follow-up or a
            // same-order-active allow is not hidden behind a different line
            // for the same rule within the same 1.5 s.
            string ruleKey=(rule?.Id??"?")+(allow?"|allow":"|deny")+(type.HasValue?"|"+type.Value:"")+"|"+reason;
            var key=(source,entity,ruleKey);
            long now=Environment.TickCount64;
            var last=l.GuardLogged.GetOrAdd(key,-1L);
            if(last>=0 && now-last<1500){Interlocked.Increment(ref l.GuardSuppressed);return;}
            // Allowed first-purchase lines may be many; rejection lines get a
            // higher cap so a real duplicate attempt is not lost to log noise.
            if(last<0 && l.GuardLogged.Count>(allow?512:1024)){Interlocked.Increment(ref l.GuardSuppressed);return;}
            l.GuardLogged[key]=now;
            l.Session.C.Log($"[OrderGuard] source={source} entity={entity} side={(int)side} "+
                $"option={rule?.Id??"?"} slot={slot} paidBefore={(paidBefore?"True":"False")} "+
                $"ours={(ours?"True":"False")} allow={(allow?"True":"False")} reason={reason} "+
                $"type={(type.HasValue?type.Value.ToString():"-")} "+
                $"rejects={Volatile.Read(ref l.GuardRejects)} paidRejects={Volatile.Read(ref l.GuardPaidRejects)} "+
                $"nonInstallRejects={Volatile.Read(ref l.NonInstallRejects)} "+
                $"duplicates={Volatile.Read(ref l.Duplicates)} repaired={Volatile.Read(ref l.NativeInstalls)} "+
                $"suppressed={Volatile.Read(ref l.GuardSuppressed)}");
        }
        catch(Exception ex){LogGuardFault(l,"order-log",ex);}
    }

    private static void LogOrderSummary(Ledger l)
    {
        try
        {
            var c=l.Session.C;
            c.Log($"[OrderGuard] summary starts={Volatile.Read(ref l.StartAllowed)} "+
                $"startFailed={Volatile.Read(ref l.StartFailed)} "+
                $"rejects={Volatile.Read(ref l.GuardRejects)} paidRejects={Volatile.Read(ref l.GuardPaidRejects)} "+
                $"higherRejects={Volatile.Read(ref l.GuardHigherRejects)} suppressed={Volatile.Read(ref l.GuardSuppressed)} "+
                $"nonInstallCalls={Volatile.Read(ref l.NonInstallCalls)} nonInstallRejects={Volatile.Read(ref l.NonInstallRejects)} "+
                $"duplicates={Volatile.Read(ref l.Duplicates)} duplicateReplays={Volatile.Read(ref l.DuplicateReplays)} "+
                $"cancelRequests={Volatile.Read(ref l.CancelCalls)} cancelConfirmed={Volatile.Read(ref l.CancelConfirmed)} "+
                $"cancelUnverified={Volatile.Read(ref l.CancelUnverified)} nativeRepaired={Volatile.Read(ref l.NativeInstalls)} "+
                $"nativeRepairFailed={Volatile.Read(ref l.NativeRepairFails)}");
            c.Log($"[PromotionDuplicate] summary duplicates={Volatile.Read(ref l.Duplicates)} "+
                $"replays={Volatile.Read(ref l.DuplicateReplays)} cancelRequests={Volatile.Read(ref l.CancelCalls)} "+
                $"cancelled={Volatile.Read(ref l.CancelConfirmed)} unverified={Volatile.Read(ref l.CancelUnverified)} "+
                $"skipped={Volatile.Read(ref l.CancelSkipped)} refund=unverified(wallet not observable)");
        }
        catch(Exception ex){LogGuardFault(l,"order-log",ex);}
    }


    private static void AfterCancel(UpgradeSystem __instance,UpgradeProgressId __0)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Entitlements.IsEmpty)return;
        try
        {
            if(!l.Session.Active(__instance))return;
            foreach(var g in l.Waiting.Values)
            {
                if(g.Progress!=(int)__0 || g.Installed>=0)continue;
                Forget(l,g);
                l.Waiting.Remove(g.Entity);
                l.Session.C.Log($"[Grant] cancelled unit={g.Entity} progress={g.Progress}");
                break;
            }
        }
        catch(Exception e){l.Session.Note("cancel","cancel check: "+e.GetBaseException().Message);}
    }

    // The plasma hull has an extra overcharge slot. Its two private slots
    // move from 3/4 to 2/3 on a laser refit. The old index may now be the
    // OTHER promotion, so identify the destination by its private tag.
    private static int Reconnect(Ledger l,Grant g,EntityUpgrades owner,UpgradeOptionModel model,int? finishing=null)
    {
        if(g.Installed>=0 || !l.Waiting.TryGetValue(g.Entity,out var waiting) || waiting!=g ||
           owner.EntityId!=g.Entity || owner.BattleSlotId!=g.Side || model.Identifier!=g.Rule.Id ||
           model.ModelId!=g.OrderOption || !ReadGrant(l,g,out var profile,out _) ||
           model.Data?.Pointer!=profile.Model.Pointer || model.SlotTag!=profile.Slot.SlotTag)return -1;
        bool changed=profile.Unit!=(g.Reconnected??g.Original);
        if(!changed && (finishing==null || finishing!=g.PreviousSlot || g.PreviousSlot<0))return -1;
        var c=l.Session.C;
        var system=c.Battle._upgradeSystem;
        if(!system._upgradeProgress.TryGetActive((UpgradeProgressId)g.Progress,out var order) || order==null ||
           (int)order.UpgradeProgressModelId!=g.Progress || order.UpgradingEntityId!=g.Entity ||
           order.UpgradeIdentifier!=g.Rule.Id || order.BattleSlotId!=g.Side ||
           order.UpgradeOptionId!=model.ModelId || order.StartUpgradeType!=StartUpgradeType.Install)return -1;
        var slots=owner.UpgradeSlots;
        if(slots==null || slots.Length>64)return -1;
        int slotId=-1;
        for(int i=0;i<slots.Length;i++)
        {
            var candidate=slots[i];
            if(candidate?.SlotTag!=model.SlotTag)continue;
            if(slotId>=0 || candidate.Id<0)return -1;
            slotId=candidate.Id;
        }
        int old=g.OrderSlot;
        if(slotId<0 || (order.UpgradeSlotId!=old && order.UpgradeSlotId!=slotId) ||
           (finishing!=null && finishing!=slotId && finishing!=(changed?old:g.PreviousSlot)) ||
           !OwnsEquipmentSlot(c,g.Entity,g.Side,slotId,g.Rule) ||
           !owner.TryGetUpgradeSlotWithId(slotId,out var slot) || slot==null || slot.IsExecutionPending)return -1;
        if(old!=slotId)
        {
            if(g.Vet<0 || g.Rule.Id is not ("upg_um_executioner" or "upg_um_macragge"))return -1;
            int laser=g.Rule.Unique?3:2;
            if(!((old==laser+1 && slotId==laser && profile.Unit=="unit_spm_repulsorexec_lasdestroyer") ||
                 (old==laser && slotId==laser+1 && profile.Unit=="unit_spm_repulsorexec_plasmainci_default")))return -1;
        }
        // Link the original paid timer only. Do not create an order or apply
        // effects here. A failed link can be retried on the next simulation tick.
        if(slot.SlotState==UpgradeSlotState.Free)
        {
            if(!changed || slot.IsSlotted() || !slot.IsValidForStartUpgrade(StartUpgradeType.Install,model.SlotTag) ||
               !slot.StartUpgrade(model,StartUpgradeType.Install))return -1;
        }
        if(slot.SlotState!=UpgradeSlotState.Upgrading || slot.SlottedUpgrade!=model.ModelId)return -1;
        if(!changed)return slotId;
        if(order.UpgradeSlotId!=slotId)
        {
            order.UpgradeSlotId=slotId;
            if(order.UpgradeSlotId!=slotId)return -1;
        }
        g.PreviousSlot=old;
        g.OrderSlot=slotId;
        g.Reconnected=profile.Unit;
        c.Log($"[Grant] transfer unit={g.Entity} progress={g.Progress} slot={slotId} linked=True previousSlot={old} option={g.Rule.Id}");
        return slotId;
    }

    private static void BeforeFinish(EntityUpgrades __instance,ref int __0,UpgradeOptionModel __1,StartUpgradeType __2)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || __instance==null || __1==null || __2!=StartUpgradeType.Install || l.Entitlements.IsEmpty)return;
        try
        {
            if(l.Session.Active(l.Session.C.Battle._upgradeSystem) &&
               l.Entitlements.TryGetValue((__instance.EntityId,__1.Identifier),out var g))
            {
                // Finish can be dispatched with a cached index on the refit tick.
                int slot=Reconnect(l,g,__instance,__1,__0);
                if(slot>=0)__0=slot;
            }
        }
        catch(Exception e){l.Session.Note("finish","transfer before finish: "+e.GetBaseException().Message);}
    }


    private static void RejectOrder(Ledger l,string source,int entity,BattleSlotId side,
        UpgradeOptionId option,int slot,PromotionRule rule,string reason)
    {
        bool paid=false;
        try
        {
            if(HasEntitlement(l.Session.C,entity,side,rule.Id)){paid=true;reason="same-stage";}
            else if(HigherTierPaid(l.Session.C,entity,side,rule)){paid=true;reason="higher-tier";}
        }
        catch(Exception ex){LogGuardFault(l,"reject-check",ex);}
        Interlocked.Increment(ref l.GuardRejects);
        if(paid)Interlocked.Increment(ref l.GuardPaidRejects);
        LogOrderGuard(l,source,entity,side,option,slot,rule,true,paid,false,reason);
    }

    // This is the last local command boundary BEFORE payment. Never intercept
    // stock equipment, other players or options registered by another mod.
    private static bool BeforeRequest(Battle __instance,int __0,BattleSlotId __1,UpgradeOptionId __2,int __3)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || __instance==null || __instance.Pointer!=l.Session.C.Battle.Pointer)return true;
        bool ours=false;
        PromotionRule? rule=null;
        try
        {
            var c=l.Session.C;
            var sys=c.Battle._upgradeSystem;
            if(!l.Session.Active(sys) || __2==UpgradeOptionId.Invalid ||
               c.Battle._battleParticipantSystem?.LocalBattleSlotId!=__1)return true;
            rule=RuleForOption(c,sys,__1,__2,out var model);
            if(rule==null)return true;
            ours=true;
            if(rule.Id=="upg_um_victrix" && c.GuardReserved(__0))
            {
                RejectOrder(l,"RequestStartUpgrade",__0,__1,__2,__3,rule,"reserved-first-guard");
                return false;
            }
            if(model!.ModelId!=__2 || !OwnsEquipmentSlot(c,__0,__1,__3,rule) ||
               !CanPrepare(c,__0,__1,rule))
            {
                RejectOrder(l,"RequestStartUpgrade",__0,__1,__2,__3,rule,"not-ready");
                return false;
            }
            var key=OrderKey(__0,rule);
            int tick=c.Battle.CurrentTick;
            var request=new Reservation(__0,tick);
            bool reserved=l.Reservations.TryGetValue(key,out var pending)
                ? tick-pending.Tick>=120 && l.Reservations.TryUpdate(key,request,pending)
                : l.Reservations.TryAdd(key,request);
            if(!reserved)
            {
                RejectOrder(l,"RequestStartUpgrade",__0,__1,__2,__3,rule,"reserved");
                return false;
            }
            // The simulation can acknowledge a previous command between the
            // UI preflight and this reservation. Never submit it twice.
            if(HasEntitlement(c,__0,__1,rule.Id) || HigherTierPaid(c,__0,__1,rule) ||
               l.Entitlements.ContainsKey((__0,rule.Id)) ||
               rule.Unique && Volatile.Read(ref l.UniqueOwner)!=null)
            {
                ((ICollection<KeyValuePair<(int,string),Reservation>>)l.Reservations).Remove(new(key,request));
                RejectOrder(l,"RequestStartUpgrade",__0,__1,__2,__3,rule,"late-entitlement");
                return false;
            }
            LogOrderGuard(l,"RequestStartUpgrade",__0,__1,__2,__3,rule,true,false,true,"ok");
            return true;
        }
        catch(Exception e)
        {
            l.Session.Note("guard","order guard: "+e.GetBaseException().Message);
            if(ours)
            {
                Interlocked.Increment(ref l.GuardRejects);
                LogOrderGuard(l,"RequestStartUpgrade",__0,__1,__2,__3,rule,true,false,false,"error");
            }
            return !ours;
        }
    }

    // The engine may emit the receipt (UpgradeProgressModel.Setup) and only
    // afterwards call StartUpgrade for the very same order. A receipt-first
    // grant is marked in ReceiptFirst and allowed through once when its own
    // progress is still active and this call matches it exactly. A normal
    // StartUpgrade-first order is recorded in StartAuthorized when its receipt
    // arrives instead, so a duplicate StartUpgrade while that order trains
    // remains a real "same-stage" rejection. Completed orders have no active
    // progress and are always rejected.
    private static bool TrySameOrderInFlight(Ledger l,Context c,UpgradeSystem sys,int entity,BattleSlotId side,
        UpgradeOptionId option,int slot,PromotionRule rule,out Grant held)
    {
        held=null!;
        if(!HasEntitlement(c,entity,side,rule.Id) ||
           !l.Entitlements.TryGetValue((entity,rule.Id),out var g) || g==null || g.Side!=side)return false;
        held=g;
        if(!l.ReceiptFirst.TryGetValue(g.Progress,out var queued))return false;
        if(c.Battle.CurrentTick-queued>30){l.ReceiptFirst.TryRemove(g.Progress,out _);return false;}
        if(!sys._upgradeProgress.TryGetActive((UpgradeProgressId)g.Progress,out var order) || order==null)return false;
        return (int)order.UpgradeProgressModelId==g.Progress && order.UpgradingEntityId==entity &&
            order.BattleSlotId==side && order.UpgradeIdentifier==rule.Id &&
            order.UpgradeOptionId==option && order.UpgradeSlotId==slot &&
            order.StartUpgradeType==StartUpgradeType.Install;
    }

    // Final pre-payment boundary: UpgradeSystem.StartUpgrade(side, entity,
    // option, slot, type, paidResources). The engine itself uses this to start
    // an order (including the native wargear path which never reaches
    // Battle.RequestStartUpgrade). A stage with an existing same/higher paid
    // entitlement is refused here, before a progress/receipt can be created.
    // The decision uses the stable entitlement + live identity, never Results.
    private static bool BeforeStartUpgrade(UpgradeSystem __instance,BattleSlotId __0,int __1,
        UpgradeOptionId __2,int __3,StartUpgradeType __4,ModifiedResourceCostSet __5)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || __instance==null)return true;
        PromotionRule? rule=null;
        bool ours=false;
        try
        {
            var c=l.Session.C;
            if(!l.Session.Active(__instance) || __2==UpgradeOptionId.Invalid ||
               c.Battle._battleParticipantSystem?.LocalBattleSlotId!=__0)return true;
            var model=__instance.GetUpgradeOption(__0,__2);
            if(model==null || model.ModelId!=__2)return true;
            rule=RuleForOption(c,__instance,__0,__2,out _);
            if(rule==null)
            {
                // An option claiming our private prefix but not registered by
                // this session must be visible, never silently treated stock.
                if(model.Identifier!=null && model.Identifier.StartsWith("upg_um_",StringComparison.Ordinal))
                    LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,null,false,false,true,"unrecognized-um-option");
                return true;
            }
            ours=true;
            if(rule.Id=="upg_um_victrix" && c.GuardReserved(__1))
            {
                RejectOrder(l,"StartUpgrade",__1,__0,__2,__3,rule,"reserved-first-guard");
                return false;
            }
            if(__4!=StartUpgradeType.Install)Interlocked.Increment(ref l.NonInstallCalls);
            bool same=HasEntitlement(c,__1,__0,rule.Id);
            var higher=same?null:HigherTierEntitlement(c,__1,__0,rule);
            if(same || higher!=null)
            {
                // Setup-before-StartUpgrade ordering: the receipt has already
                // created this grant and its progress is the active order this
                // StartUpgrade is continuing. Allow without counting a reject.
                if(same && TrySameOrderInFlight(l,c,__instance,__1,__0,__2,__3,rule,out var held))
                {
                    l.ReceiptFirst.TryRemove(held.Progress,out _);
                    l.StartAuthorized.TryRemove((__1,rule.Id,__3,__2),out _);
                    Interlocked.Increment(ref l.StartAllowed);
                    LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,rule,true,true,true,"same-order-active",__4);
                    return true;
                }
                Interlocked.Increment(ref l.GuardRejects);
                Interlocked.Increment(ref l.GuardPaidRejects);
                if(higher!=null)Interlocked.Increment(ref l.GuardHigherRejects);
                if(__4!=StartUpgradeType.Install)Interlocked.Increment(ref l.NonInstallRejects);
                LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,rule,true,true,false,
                    higher!=null?"higher-tier:"+higher.Id:"same-stage",__4);
                return false;
            }
            // Same shared eligibility as the UI/preflight: prerequisite was
            // verified increased, level met, unique slot not held elsewhere.
            // This closes native side doors (e.g. buying stage2 before stage1)
            // which have no Requires condition of their own.
            if(!EligibleStage(c,__1,__0,rule))
            {
                Interlocked.Increment(ref l.GuardRejects);
                if(__4!=StartUpgradeType.Install)Interlocked.Increment(ref l.NonInstallRejects);
                string why=rule.Requires!="" && (!HasEntitlement(c,__1,__0,rule.Requires)||TransferStatus(c,__1,__0,rule.Requires)!="increased")?"missing-prereq:"+rule.Requires:(rule.MinLevel>0 && RankFor(c,__1,__0,rule)<rule.MinLevel?"level-too-low":"not-eligible");
                LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,rule,true,false,false,why,__4);
                return false;
            }
            // Normal order: remember that this exact StartUpgrade was allowed
            // so its upcoming receipt is not mistaken for a receipt-first order.
            l.StartAuthorized[(__1,rule.Id,__3,__2)]=c.Battle.CurrentTick;
            Interlocked.Increment(ref l.StartAllowed);
            LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,rule,true,false,true,"ok",__4);
            return true;
        }
        catch(Exception e)
        {
            LogGuardFault(l,"startupgrade-guard",e);
            if(ours)
            {
                Interlocked.Increment(ref l.GuardRejects);
                if(__4!=StartUpgradeType.Install)Interlocked.Increment(ref l.NonInstallRejects);
                LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,rule,true,false,false,"error",__4);
                return false; // fail closed only for options proven to be ours
            }
            return true;
        }
    }

    // Harmony postfix: if the native StartUpgrade returned false after our
    // prefix allowed it (payment failed, slot invalid, engine rejected), the
    // authorization must not stay behind for a later receipt to consume.
    private static void AfterStartUpgrade(UpgradeSystem __instance,BattleSlotId __0,int __1,
        UpgradeOptionId __2,int __3,StartUpgradeType __4,bool __result)
    {
        if(__result)return;
        var l=Volatile.Read(ref activeLedger);
        if(l==null || __instance==null)return;
        try
        {
            var c=l.Session.C;
            if(!l.Session.Active(__instance) || __2==UpgradeOptionId.Invalid)return;
            var rule=RuleForOption(c,__instance,__0,__2,out _);
            if(rule==null)return;
            if(l.StartAuthorized.TryRemove((__1,rule.Id,__3,__2),out _))
            {
                Interlocked.Increment(ref l.StartFailed);
                LogOrderGuard(l,"StartUpgrade",__1,__0,__2,__3,rule,true,false,false,
                    "start-returned-false",__4);
            }
        }
        catch(Exception e)
        {
            LogGuardFault(l,"startupgrade-postfix",e);
        }
    }

    // The UI asks for a check, not for a write. A new squad cannot pay until
    // its own component can be read and recalculated on the simulation thread.
    internal static bool CanPrepare(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Session.C!=c || !l.CanDetect || !l.Session.Active(c.Battle._upgradeSystem) ||
           !c.Battle._unitSystem.TryGetUnit(entity,out Unit u) || u==null || u.EntityId!=entity ||
           u.BattleSlotId!=side || (int)side<=0 || u.IsMarkedForDelayedDeath || !EligibleStage(c,entity,side,rule) ||
           l.Applied.ContainsKey((entity,(int)u.UnitId,rule.Id)) ||
           TransferStatus(c,entity,side,rule.Id)!=null)return false;
        if(l.Reservations.TryGetValue(OrderKey(entity,rule),out var pending) &&
           c.Battle.CurrentTick-pending.Tick<120)return false;
        var probe=new HealthProbe(entity,side,(int)u.UnitId,rule,u.Identifier,u.DamageModelId);
        long now=Environment.TickCount64;
        var known=l.Checks.TryGetValue(entity,out var answer) && answer.Request==probe;
        if(!known || now-answer!.When>1000)Interlocked.CompareExchange(ref l.Request,probe,null);
        return known && answer!.Ok && now-answer.When<3500;
    }
    private static void Preflight(Ledger l)
    {
        var request=Interlocked.Exchange(ref l.Request,null);
        if(request==null)return;
        var c=l.Session.C;
        int id=request.Entity;
        bool ok=false;
        string detail="owner unavailable";
        try
        {
            if(c.Battle._unitSystem.TryGetUnit(id,out Unit u) && u!=null && u.BattleSlotId==request.Side &&
                u.Identifier==request.Profile && u.DamageModelId==request.Damage &&
                (int)u.UnitId==request.Key && ReadGrant(l,new Grant(u,request.Rule,-1,c.Battle.CurrentTick),
                    out var profile,out var dm))
                ok=EligibleStage(c,id,request.Side,request.Rule) &&
                   (request.Rule.Id==TerminatorKit.Breach
                    ? l.Health.InspectBreach(dm,profile.BaseHp,profile.TargetHp,false,false,out detail)
                    : l.Health.Inspect(dm,profile.Previous?.TargetHp??profile.BaseHp,profile.TargetHp,false,out detail))
                       ==PromotionHealth.State.Eligible;
        }
        catch(Exception e){detail=e.GetBaseException().Message;}
        l.Checks[id]=new Answer(request,ok,Environment.TickCount64);
        l.Session.Note("read:"+id+":"+ok,$"health preflight unit={id} eligible={ok}: {detail}");
    }

    // Called by the simulation's upgrade queue. Selection and the post-battle
    // preview are never proof of payment. Store identities, not pooled models.
    static partial void RecordPayment(Context c,UpgradeProgressModel payment)
    {
        var ledger=Volatile.Read(ref activeLedger);
        if(ledger==null || ledger.Session.C!=c || !ledger.Session.Active(c.Battle._upgradeSystem))return;
        var side=payment.BattleSlotId;
        int id=payment.UpgradingEntityId;
        if((int)side<=0 || c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side || id<=0 ||
           !c.Battle._unitSystem.TryGetUnit(id,out Unit u) || u==null || u.EntityId!=id || u.BattleSlotId!=side ||
           !FactionScope.IsTarget(u.Data?.Faction))
        {
            ledger.Session.Note("unmatched:"+id,$"payment not matched: unit={id} side={(int)side} "+
                $"local={c.Battle._battleParticipantSystem?.LocalBattleSlotId} slot={payment.UpgradeSlotId}");
            return;
        }
        // Resolve our rule by identifier, independent of the current template
        // and of Owned/Data pointers: after a refit the old template no longer
        // exists, yet a duplicate receipt must still be recognized as ours.
        PromotionRule? rule=null;
        for(int i=0;i<c.Rules.Promotions.Length;i++)
            if(c.Rules.Promotions[i].Id==payment.UpgradeIdentifier){rule=c.Rules.Promotions[i];break;}
        int progress=(int)payment.UpgradeProgressModelId;
        // 1. The accepted progress was announced again. Idempotent no-op:
        //    never re-grant and never cancel the order it belongs to.
        if(rule!=null && ledger.Tickets.Contains((id,rule.Id,progress)))
        {
            Interlocked.Increment(ref ledger.DuplicateReplays);
            ledger.Session.Note("replay:"+id+":"+rule.Id+":"+progress,
                $"receipt replay unit={id} option={rule.Id} progress={progress} grant=existing");
            return;
        }
        // 2. A NEW progress for an already paid stage (or for a lower stage
        //    while a higher stage is owned). Payment already happened; this
        //    receipt must never create a Grant. Warn and queue a cancel.
        if(rule!=null)
        {
            bool same=HasEntitlement(c,id,side,rule.Id);
            var higher=same?null:HigherTierEntitlement(c,id,side,rule);
            if(same || higher!=null)
            {
                QueueDuplicate(ledger,c,payment,u,rule,side,id,same?"same-stage":"higher-tier:"+higher!.Id);
                return;
            }
        }
        // A private spawn receipt and a native equipment request can race.
        // Never grant the purchasable tier to the first F2 squad, even when
        // Setup notified us of payment ahead of StartUpgrade.
        bool reserved=rule?.Id=="upg_um_victrix" && c.GuardReserved(id);
        if(rule==null || !ledger.Session.Map.TryGetValue((u.Identifier,rule.Id),out var offer) || offer.Rule!=rule ||
           !OwnsEquipmentSlot(c,id,side,payment.UpgradeSlotId,rule) || !reserved && !EligibleStage(c,id,side,rule))
        {
            ledger.Session.Note("unmatched:"+id,$"payment not matched: unit={id} side={(int)side} "+
                $"local={c.Battle._battleParticipantSystem?.LocalBattleSlotId} slot={payment.UpgradeSlotId}");
            return;
        }
        var system=c.Battle._upgradeSystem;
        if(payment.StartUpgradeType!=StartUpgradeType.Install ||
           !system.TryGetUpgradeOptionId(side,rule.Id,out var option) ||
           option==UpgradeOptionId.Invalid || payment.UpgradeOptionId!=option ||
           system.GetUpgradeOption(side,option)?.Data?.Pointer!=offer.Model.Pointer)
        {
            ledger.Session.Note("receipt-option:"+id,"rejected unmatched promotion option for unit="+id);
            return;
        }
        var paid=payment.PaidResources?.ToArray();
        if(paid==null || paid.Length!=2)return;
        float req=0,power=0;
        for(int i=0;i<paid.Length;i++)
        {
            if(paid[i].TypeOfResource==ResourceType.Requisition)req+=paid[i].Amount;
            else if(paid[i].TypeOfResource==ResourceType.Power)power+=paid[i].Amount;
        }
        if(req!=rule.Req || power!=rule.Power)return;
        if(reserved || rule.Id=="upg_um_victrix" && c.GuardReserved(id))
        {
            QueueDuplicate(ledger,c,payment,u,rule,side,id,"reserved-first-guard");
            return;
        }
        var g=new Grant(u,rule,progress,c.Battle.CurrentTick)
            {OrderSlot=payment.UpgradeSlotId,OrderOption=option};
        // Race safety after the stable checks: an entitlement or an in-flight
        // order may have appeared between the reads. Treat it as a duplicate
        // instead of silently dropping a paid receipt.
        if(ledger.Applied.ContainsKey((id,g.UnitKey,rule.Id)) || PaidBefore(c,id,rule.Id) ||
           ledger.Waiting.ContainsKey(id))
        {
            QueueDuplicate(ledger,c,payment,u,rule,side,id,"race");
            return;
        }
        if(!ledger.Tickets.Add((id,rule.Id,progress)))
        {
            Interlocked.Increment(ref ledger.DuplicateReplays);
            ledger.Session.Note("replay:"+id+":"+rule.Id+":"+progress,
                $"receipt replay unit={id} option={rule.Id} progress={progress} grant=existing");
            return;
        }
        if(c.Battle._veterancySystem.HasVeterancy(id,out var vet))g.Vet=(int)vet;
        if(ReadGrant(ledger,g,out var current,out var dm))
        {
            g.Baseline=current.BaseHp;
            g.Before=dm.MaxHealth;
        }
        if(g.Rule.Unique)
        {
            if(Interlocked.CompareExchange(ref ledger.UniqueOwner,g,null)!=null)return;
            ledger.MissingUnique=0;
        }
        // Ordering evidence for BeforeStartUpgrade. Normal order: this receipt
        // follows the StartUpgrade we just allowed for the same entity/rule/
        // slot/option. Setup-first order: no such allowance exists, so this
        // progress may pass StartUpgrade once while it is still active.
        // No age check: a slow/normal receipt may arrive long after StartUpgrade
        // and must still consume its authorization (otherwise the grant would
        // be mislabeled receipt-first and a training duplicate could pass once).
        // A failed native StartUpgrade clears its authorization in the postfix.
        bool authorized=ledger.StartAuthorized.TryRemove((id,rule.Id,payment.UpgradeSlotId,option),out _);
        if(!authorized)ledger.ReceiptFirst[progress]=c.Battle.CurrentTick;
        ledger.Waiting[id]=g;
        ledger.Entitlements[(id,g.Rule.Id)]=g;
        ledger.Results[(id,g.Rule.Id)]="training";
        ledger.Reservations.TryRemove(OrderKey(id,g.Rule),out _);
        c.Log($"[Grant] paid unit={id} option={g.Rule.Id} progress={g.Progress} before={g.Before:0.##}");
    }

    // Paid receipt for a stage which already has a Grant. The wallet is not
}
