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
    private sealed class Grant
    {
        internal readonly int Entity,Progress,UnitKey;
        internal readonly string Original;
        internal int Vet=-1,VerifiedBase,RecoveryChecks;
        internal string? Reconnected;
        internal int OrderSlot=-1,PreviousSlot=-1;
        internal UpgradeOptionId OrderOption=UpgradeOptionId.Invalid;
        internal volatile string? BoundProfile;
        internal volatile int BoundKey;
        internal volatile Rebuild? LastRebuild;
        internal readonly BattleSlotId Side;
        internal readonly PromotionRule Rule;
        internal readonly int Created;
        internal int Baseline,Installed=-1,Sent=-1,Attempts,AtLevel=-1,LastLevel=-1,Rebinds;
        internal float Before,LastHealth;
        internal bool Claimed;
        internal bool Confirmed;
        internal Grant(Unit unit,PromotionRule rule,int progress,int tick)
        {
            Entity=unit.EntityId;UnitKey=(int)unit.UnitId;Side=unit.BattleSlotId;Original=unit.Identifier;
            Rule=rule;Progress=progress;Created=tick;
        }
    }
    private sealed record HealthProbe(int Entity,BattleSlotId Side,int Key,PromotionRule Rule,
        string Profile,DamageModelId Damage);
    private sealed record Answer(HealthProbe Request,bool Ok,long When);
    // A receipt accepted after payment for a stage that is already owned.
    // It never became a Grant. Cancellation is the engine's decision and the
    // wallet is not observable here, so only request + readback are logged.
    private sealed class PendingCancel
    {
        internal int Entity,Progress,Attempts,OrderSlot,UnitKey;
        internal UpgradeOptionId Option;
        internal StartUpgradeType Kind;
        internal BattleSlotId Side;
        internal string Rule="";
        internal bool Matches(UpgradeProgressModel model)=>model!=null &&
            (int)model.UpgradeProgressModelId==Progress && model.UpgradingEntityId==Entity &&
            model.BattleSlotId==Side && model.UpgradeIdentifier==Rule && model.UpgradeSlotId==OrderSlot &&
            model.UpgradeOptionId==Option && model.StartUpgradeType==Kind;
    }
    private sealed class Ledger
    {
        internal readonly Binding Session;
        internal readonly Dictionary<int,Grant> Waiting=new();
        internal readonly Dictionary<int,Grant> Observed=new();
        internal readonly ConcurrentDictionary<(int,string),string> Results=new();
        // A weapon swap may discard the private slot. UI and model readers
        // can only see paid orders; a completed receipt is scoped to this battle.
        internal readonly ConcurrentDictionary<(int,string),Grant> Entitlements=new();
        internal readonly ConcurrentDictionary<(int,int,string),byte> Applied=new();
        internal readonly PromotionHealth Health;
        internal readonly ConcurrentDictionary<int,Answer> Checks=new();
        internal HealthProbe? Request;
        internal readonly List<int> Buffer=new();
        internal bool CanDetect,WeaponHook;
        internal int LastTick=-1,NextAudit,MissingUnique;
        internal bool ArmourHook;
        internal readonly ConcurrentDictionary<(int,string),Reservation> Reservations=new();
        // Progress IDs include the native pool generation. Keep accepted and
        // cancelled tickets until battle disposal, independent of live slots.
        internal readonly HashSet<(int,string,int)> Tickets=new();
        internal Grant? UniqueOwner;
        // Paid after the entitlement existed. Kept out of Waiting/Entitlements
        // and never granted; AfterPrepare asks the engine to cancel it.
        internal readonly ConcurrentQueue<PendingCancel> PendingCancels=new();
        // Ordering proof for the last guard: an allowed StartUpgrade which has
        // not yet produced its receipt (normal order), or a receipt-created
        // progress whose StartUpgrade has not been seen yet (Setup-first order,
        // where the engine calls StartUpgrade after UpgradeProgressModel.Setup).
        internal readonly ConcurrentDictionary<(int Entity,string Rule,int Slot,UpgradeOptionId Option),int> StartAuthorized=new();
        internal readonly ConcurrentDictionary<int,int> ReceiptFirst=new();
        // One CancelUpgrade request per duplicate progress, even if a receipt
        // replay or a race queued the same progress twice.
        internal readonly ConcurrentDictionary<int,byte> CancelAttempted=new();
        internal readonly ConcurrentDictionary<(string Source,int Entity,string Rule),long> GuardLogged=new();
        internal int Duplicates,DuplicateReplays,CancelCalls,CancelConfirmed,CancelUnverified,CancelSkipped;
        internal int StartAllowed,StartFailed,NonInstallCalls,NonInstallRejects;
        internal int GuardRejects,GuardPaidRejects,GuardHigherRejects,GuardSuppressed;
        internal int NativeInstalls,NativeRepairFails;
        internal Ledger(Binding b){Session=b;Health=new PromotionHealth(b.C);}
    }
    private static Ledger? activeLedger;
    private sealed record Reservation(int Entity,int Tick);
    private sealed record Rebuild(string Profile,int Key);
    private static (int,string) OrderKey(int entity,PromotionRule rule)=>(rule.Unique?0:entity,rule.Id);

    static partial void StartGrants(Context c)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || b.C!=c || c.Rules.AuditOnly || c.Battle._isMultiplayerGame)return;
        var ledger=new Ledger(b);
        var request=AccessTools.Method(typeof(Battle),nameof(Battle.RequestStartUpgrade),
            new[]{typeof(int),typeof(BattleSlotId),typeof(UpgradeOptionId),typeof(int)})
            ?? throw new MissingMethodException("RequestStartUpgrade");
        if(Harmony.GetPatchInfo(request)?.Prefixes.Any(x=>x.owner==c.Patches.Id)!=true)
            c.Patches.Patch(request,prefix:new HarmonyMethod(typeof(Promotions),nameof(BeforeRequest)){priority=Priority.High});
        Check(Harmony.GetPatchInfo(request)?.Prefixes.Any(x=>x.owner==c.Patches.Id)==true,
            "native order guard unavailable");
        // The 4-argument Battle.RequestStartUpgrade hook only covers callers
        // which use that entry point. The engine's own queue also starts an
        // upgrade through UpgradeSystem.StartUpgrade; put the same paid-before
        // decision there, immediately before the native payment/progress code.
        // An unavailable method must fail initialization, not pretend success.
        var start=AccessTools.Method(typeof(UpgradeSystem),nameof(UpgradeSystem.StartUpgrade),
            new[]{typeof(BattleSlotId),typeof(int),typeof(UpgradeOptionId),typeof(int),
                  typeof(StartUpgradeType),typeof(ModifiedResourceCostSet)})
            ?? throw new MissingMethodException("UpgradeSystem.StartUpgrade(BattleSlotId,int,UpgradeOptionId,int,StartUpgradeType,ModifiedResourceCostSet)");
        var startInfo=Harmony.GetPatchInfo(start);
        if(startInfo?.Prefixes.Any(x=>x.owner==c.Patches.Id)!=true ||
           startInfo?.Postfixes.Any(x=>x.owner==c.Patches.Id)!=true)
            c.Patches.Patch(start,prefix:new HarmonyMethod(typeof(Promotions),nameof(BeforeStartUpgrade)){priority=Priority.High},
                postfix:new HarmonyMethod(typeof(Promotions),nameof(AfterStartUpgrade)){priority=Priority.Low});
        var startHook=Harmony.GetPatchInfo(start);
        Check(startHook?.Prefixes.Any(x=>x.owner==c.Patches.Id)==true &&
              startHook?.Postfixes.Any(x=>x.owner==c.Patches.Id)==true,
            "native payment guard unavailable");
        try
        {
            var run=AccessTools.Method(typeof(UpgradeSystem),nameof(UpgradeSystem.Prepare),Type.EmptyTypes)
                ?? throw new MissingMethodException("UpgradeSystem.Prepare");
            if(Harmony.GetPatchInfo(run)?.Postfixes.Any(x=>x.owner==c.Patches.Id)!=true)
                c.Patches.Patch(run,postfix:new HarmonyMethod(typeof(Promotions),nameof(AfterPrepare)){priority=Priority.Low});
        }
        catch(Exception e){throw new InvalidOperationException("Paid promotions require the settlement hook",e);}
        try
        {
            var stat=AccessTools.Method(typeof(IncreaseStatActionConfigSimulationData),
                nameof(IncreaseStatActionConfigSimulationData.Execute),new[]{typeof(BattleSlotId),typeof(int)})
                ?? throw new MissingMethodException("IncreaseStatActionConfigSimulationData.Execute");
            if(Harmony.GetPatchInfo(stat)?.Prefixes.Any(x=>x.owner==c.Patches.Id)!=true)
                c.Patches.Patch(stat,prefix:new HarmonyMethod(typeof(Promotions),nameof(BeforeStat)));
            ledger.CanDetect=true;
        }
        catch(Exception e){throw new InvalidOperationException("Paid promotions require the action observer",e);}
        try{PromotionWeapons.Begin(c);ledger.WeaponHook=true;}
        catch(Exception e){c.Warn("[Grant] weapon observer unavailable: "+e.GetBaseException().Message);}
        try{ArmourHonours.Begin(c);ledger.ArmourHook=true;}
        catch(Exception e){c.Warn("[Grant] tank attributes unavailable: "+e.GetBaseException().Message);}
        if(ledger.WeaponHook)
        {
            try{PromotionPlasma.Begin(c);}
            catch(Exception e){c.Warn("[Grant] plasma observer unavailable: "+e.GetBaseException().Message);}
        }
        try
        {
            var finish=AccessTools.Method(typeof(EntityUpgrades),nameof(EntityUpgrades.FinishUpgrade),
                new[]{typeof(int),typeof(UpgradeOptionModel),typeof(StartUpgradeType)})
                ?? throw new MissingMethodException("EntityUpgrades.FinishUpgrade");
            if(Harmony.GetPatchInfo(finish)?.Prefixes.Any(x=>x.owner==c.Patches.Id)!=true)
                c.Patches.Patch(finish,prefix:new HarmonyMethod(typeof(Promotions),nameof(BeforeFinish)));
            var cancel=AccessTools.Method(typeof(UpgradeSystem),nameof(UpgradeSystem.CancelUpgrade),
                new[]{typeof(UpgradeProgressId),typeof(float)}) ?? throw new MissingMethodException("CancelUpgrade");
            if(Harmony.GetPatchInfo(cancel)?.Postfixes.Any(x=>x.owner==c.Patches.Id)!=true)
                c.Patches.Patch(cancel,postfix:new HarmonyMethod(typeof(Promotions),nameof(AfterCancel)){priority=Priority.Low});
        }
        catch(Exception e){c.Warn("[Grant] transfer observer unavailable: "+e.GetBaseException().Message);}
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref activeLedger,null,ledger)==ledger)LogOrderSummary(ledger);
        });
        Volatile.Write(ref activeLedger,ledger);
        c.Log($"[Grant] settlement armed; detect={ledger.CanDetect} weapons={ledger.WeaponHook}");
    }

    internal static bool PaidBefore(Context c,int entity,string id)
    {
        var l=Volatile.Read(ref activeLedger);
        return l!=null && l.Session.C==c && l.Entitlements.TryGetValue((entity,id),out var g) &&
            Transferred(c,entity,g.Side,id);
    }

    // Stable, monotonic entitlement. A receipt accepted for this entity/side
    // and still authenticated by the live unit + veterancy identity is paid.
    // Applied/Results/InstalledInBattle are progress/display state only and
    // must not be consulted to prove payment or to close a stage. The legacy
    // PaidBefore above remains the "verified readable" predicate for callers
    // which need a live readback; every order/payment decision below uses
    // these helpers instead.
    internal static bool HasEntitlement(Context c,int entity,BattleSlotId side,string id)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Session.C!=c || (int)side<=0 || string.IsNullOrEmpty(id) ||
           !l.Session.Active(c.Battle._upgradeSystem) ||
           !l.Entitlements.TryGetValue((entity,id),out var g) || g.Side!=side || g.Rule.Id!=id)return false;
        return c.Battle._unitSystem.TryGetUnit(entity,out Unit u) && u!=null && u.EntityId==entity &&
            u.BattleSlotId==side && !u.IsMarkedForDelayedDeath && SameSquad(c,g,u);
    }

    internal static bool HasCompletedStage(Context c,int entity,BattleSlotId side,string id)
    {
        if(!HasEntitlement(c,entity,side,id))return false;
        var l=Volatile.Read(ref activeLedger);
        return l!=null && l.Entitlements.TryGetValue((entity,id),out var g) && g.Installed>=0;
    }

    // Follow Requires links from candidate upwards; return the rule on the
    // path if ancestor is one of its prerequisites.
    private static PromotionRule? RequiredBy(Rules rules,PromotionRule? candidate,string ancestor)
    {
        var p=candidate;
        for(int depth=0;depth<8 && p!=null && p.Requires!="";depth++)
        {
            if(p.Requires==ancestor)return p;
            PromotionRule? prior=null;
            for(int i=0;i<rules.Promotions.Length;i++)
                if(rules.Promotions[i].Id==p.Requires){prior=rules.Promotions[i];break;}
            if(prior==null)return null;
            p=prior;
        }
        return null;
    }

    // A paid higher stage closes every lower stage, including while the
    // higher order is still training (so letting it time out cannot make the
    // low stage purchasable again in the meantime).
    internal static PromotionRule? HigherTierEntitlement(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        var rules=c.Rules;
        for(int i=0;i<rules.Promotions.Length;i++)
        {
            var q=rules.Promotions[i];
            if(q.Id==rule.Id || q.Requires=="")continue;
            if(RequiredBy(rules,q,rule.Id)!=null && HasEntitlement(c,entity,side,q.Id))return q;
        }
        return null;
    }
    internal static bool HigherTierPaid(Context c,int entity,BattleSlotId side,PromotionRule rule) =>
        HigherTierEntitlement(c,entity,side,rule)!=null;

    // The deepest paid stage of this rule line. Used for display only; a
    // temporary Results/Action state can never demote a paid stage.
    internal static PromotionRule HighestPaidStage(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        var best=rule;
        if(!HasEntitlement(c,entity,side,best.Id))return best;
        for(int depth=0;depth<8;depth++)
        {
            PromotionRule? next=null;
            for(int i=0;i<c.Rules.Promotions.Length;i++)
            {
                var q=c.Rules.Promotions[i];
                if(q.Requires==best.Id && HasEntitlement(c,entity,side,q.Id)){next=q;break;}
            }
            if(next==null)break;
            best=next;
        }
        return best;
    }

    private static void LogGuardFault(Ledger l,string area,Exception e)
    {
        try{l.Session.Note("guard-fault:"+area,area+": "+e.GetBaseException().Message);}
        catch(Exception ex){System.Diagnostics.Debug.WriteLine("[OrderGuard] "+area+": "+ex.Message);}
    }

    internal static int RankFor(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Session.C!=c || !l.Session.Active(c.Battle._upgradeSystem) ||
           (int)side<=0 || c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side ||
           !c.Battle._unitSystem.TryGetUnit(entity,out Unit u) || u==null || u.EntityId!=entity ||
           u.BattleSlotId!=side || u.IsMarkedForDelayedDeath || !FactionScope.IsTarget(u.Data?.Faction) ||
           !l.Session.Map.TryGetValue((u.Identifier,rule.Id),out var offer) || offer.Rule!=rule)return -1;
        ReadVeterancy(c,entity,out var level);
        return level;
    }

    internal static (int LiveHp,float Ranged,float Melee)? LiveStats(Context c,int entity,BattleSlotId side,PromotionRule p)
    {
        try
        {
            var l=Volatile.Read(ref activeLedger);
            if(l==null || l.Session.C!=c || !l.Session.Active(c.Battle._upgradeSystem) ||
               (int)side<=0 || c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side ||
               !l.Session.Map.TryGetValue((p.Unit,p.Id),out var o) || o.Rule!=p)return null;
            int liveHp=0;
            if(c.Battle._unitSystem.TryGetUnit(entity,out Unit u) && u!=null && u.EntityId==entity &&
               u.BattleSlotId==side && !u.IsMarkedForDelayedDeath && u.DamageModelId!=DamageModelId.Invalid &&
               c.Battle._combatSystem.TryGetDamageModel(u.DamageModelId,out var dm) && dm!=null)
            {
                float hp=dm.SyncMaxHealth>0?dm.SyncMaxHealth:dm.MaxHealth;
                if(float.IsFinite(hp)&&hp>0)liveHp=(int)Math.Round(hp);
            }
            return (liveHp,o.Scale.Ranged,o.Scale.Melee);
        }
        catch(Exception){return null;}
    }

    internal static bool UniqueBusy(Context c,int entity,PromotionRule rule)
    {
        if(!rule.Unique)return false;
        var l=Volatile.Read(ref activeLedger);
        if(l==null || l.Session.C!=c)return true;
        var owner=Volatile.Read(ref l.UniqueOwner);
        if(owner!=null)return owner.Entity!=entity;
        return l.Reservations.TryGetValue(OrderKey(entity,rule),out var pending) &&
            pending.Entity!=entity && c.Battle.CurrentTick-pending.Tick<120;
    }

    private static bool EligibleStage(Context c,int entity,BattleSlotId side,PromotionRule rule)
    {
        if(rule.Id=="upg_um_victrix" && c.GuardReserved(entity))return false;
        if(rule.MinLevel>0 && RankFor(c,entity,side,rule)<rule.MinLevel)return false;
        // Paid state is the stable entitlement, not Applied/Results. A stage
        // which is already owned (training or completed) cannot be bought
        // again, and owning a higher stage closes every lower stage regardless
        // of a refit, slot rebuild, unit handle or temporary result state.
        if(HasEntitlement(c,entity,side,rule.Id) || HigherTierPaid(c,entity,side,rule))return false;
        if(rule.Requires!="" && (!HasEntitlement(c,entity,side,rule.Requires) ||
            TransferStatus(c,entity,side,rule.Requires)!="increased"))return false;
        return !UniqueBusy(c,entity,rule);
    }


    internal static string? ResultFor(Context c,int entity,string key)
    {
        var ledger=Volatile.Read(ref activeLedger);
        if(ledger==null || ledger.Session.C!=c)return null;
        return ledger.Results.TryGetValue((entity,key),out var state)?state:null;
    }
}
