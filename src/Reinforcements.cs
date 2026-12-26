using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;
using Assets.Code.Gameplay.Abilities;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Resources;
using KingArt.GameLib;

namespace Ultramar;

internal sealed class Reinforcements
{
    private readonly Context ctx;
    private readonly Game? game;
    private static Reinforcements? running;
    private readonly ConcurrentDictionary<(string Unit,string Reason),byte> report=new();
    private sealed record QuoteLease(IntPtr State,Il2CppStructArray<ResourceCost> Cost,UnitRule Rule,
        int BuildR,int BuildP,int Req,int Power);
    private readonly ConcurrentDictionary<int,QuoteLease> leases=new();
    private int eliteQuotes,eliteRestored;
    private int failures;
    private int quotesObserved,quotesChanged,paidStacks,paidFalse,skips,walletReads,paidAtTarget;

    private Reinforcements(Context c,Game? g){ctx=c;game=g;}
    internal static void Install(Harmony patch)
    {
        void Bind(string target,string callback)
        {
            var m=AccessTools.Method(typeof(AidAbilitySubSystem),target) ?? throw new MissingMethodException(target);
            var post=typeof(Reinforcements).GetMethod(callback,BindingFlags.Static|BindingFlags.NonPublic);
            var pre=callback==nameof(Payment)?new HarmonyMethod(typeof(Reinforcements),nameof(BeforePayment))
                {priority=Priority.Low}:null;
            patch.Patch(m,prefix:pre,postfix:new HarmonyMethod(post){priority=Priority.Low});
        }
        Bind(nameof(AidAbilitySubSystem.TryPayForReinforceStack),nameof(Payment));
        Bind(nameof(AidAbilitySubSystem.UpdateAidCost),nameof(Quote));
    }

    internal static void Begin(Context c,Game? g=null)
    {
        var instance = new Reinforcements(c,g);
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref running,null,instance)==instance)instance.Finish();
        });
        Volatile.Write(ref running,instance);
    }

    private UnitRule? Find(AidAbilityState a)
    {
        if(a==null||a.AidAbilityType!=AidAbilityType.Reinforcement ||
           a.GetPrimaryReinforcementBehaviour()!=AidBehaviour.SpawnModels)return null;
        var b=Battle.Instance;
        if(b==null || b.Pointer!=ctx.Battle.Pointer || b._isMultiplayerGame || ctx.Conquest || !ctx.Rules.EnableReinforce ||
           (int)a.BattleSlotId<=0 || b._battleParticipantSystem?.LocalBattleSlotId!=a.BattleSlotId)return null;
        var us=Battle.UnitSystem;
        if (us==null||!us.TryGetUnitId(a.OwnerEntityId,out var uid))return null;
        var rule=ctx.Match(us.GetUnitIdentifier(uid));
        return rule?.ReinforceReq>0 ? rule : null;
    }
    private bool First(string unit,string reason)=>report.TryAdd((unit,reason),0);

    // Only sample the first instance of a given shape or rejection, never the hot path.
    private static string Shape(Il2CppStructArray<ResourceCost>? costs)
    {
        if(costs==null)return "null";
        if(costs.Length is <1 or >8)return "length="+costs.Length;
        var parts=new string[costs.Length];
        for(int i=0;i<parts.Length;i++)
        {
            var row=costs[i];
            parts[i]=$"{row.TypeOfResource}({(int)row.TypeOfResource})={row.Amount:G7}";
        }
        return string.Join(",",parts);
    }
    private void Fail(Exception e)
    {
        if(Interlocked.Increment(ref failures)==1)ctx.Warn("[Reinforce] Skipped: "+e.Message);
    }
    private void Skip(string unit,string reason,AidAbilityState? a=null)
    {
        Interlocked.Increment(ref skips);
        if(!First(unit,reason))return;
        var sample=a==null?"":$" build=[{Shape(a.BuildCost)}] aid=[{Shape(a.AidCost)}] multiplier={a.CostMultiplier}";
        ctx.Log($"[Reinforce] {unit}: quote skipped ({reason}){sample}");
    }
    private void Finish()
    {
        try
        {
            ctx.Log($"[Reinforce] summary quotes={Volatile.Read(ref quotesObserved)}, changed={Volatile.Read(ref quotesChanged)}, "+
                $"paidStacks={Volatile.Read(ref paidStacks)}, paidAtTarget={Volatile.Read(ref paidAtTarget)}, "+
                $"paidFalse={Volatile.Read(ref paidFalse)}, skips={Volatile.Read(ref skips)}, "+
                $"T2native={Volatile.Read(ref eliteQuotes)}, T2restored={Volatile.Read(ref eliteRestored)}, "+
                $"walletSnapshots={Volatile.Read(ref walletReads)}; walletDelta=unverified");
        }
        catch(Exception) { }
    }
    private static void Quote(AidAbilityState __0)
    {
        var live=Volatile.Read(ref running);
        if(live==null||live.failures>=3)return;
        try { live.Edit(__0); }
        catch(Exception ex){live.Fail(ex);}
    }
    // Only withdraw our own outstanding quote. Never add a charge, modify an
    // already paid stack, or reverse someone else's discount.
    private static void BeforePayment(AidAbilityState __0)
    {
        var live=Volatile.Read(ref running);
        if(live==null || __0==null)return;
        try{if(live.leases.ContainsKey(__0.OwnerEntityId))live.Edit(__0,true);}
        catch(Exception e){live.Fail(e);}
    }
    private static string? Second(UnitRule rule)=>rule.Id switch {
        "unit_spm_intercessor_boltrifle_default"=>"upg_um_sternguard",
        "unit_spm_asintercessor_chainswd_default"=>"upg_um_vanguard_assault",
        _=>null
    };
    private void Edit(AidAbilityState a,bool payment=false)
    {
        var u=Find(a);
        if(u==null)return;
        if(!payment)Interlocked.Increment(ref quotesObserved);
        int target=a.GetAidTargetEntityId();
        if(target!=a.OwnerEntityId){Skip(u.Id,"target is not owner");return;}
        if(a.IsAidCostDirty){Skip(u.Id,"aid cost already dirty");return;}
        if(a.CostMultiplier!=1f){Skip(u.Id,"cost multiplier",a);return;}
        var build=a.BuildCost;
        if(build==null||build.Length<1||build.Length>8){Skip(u.Id,"unsupported build cost shape",a);return;}
        int br=0,bp=0;
        float pop=0;
        int populationCap=Math.Max(u.BasePopulation,u.Population);
        // BuildCost is a read-only reference. Sum split price rows only when their
        // exact total matches a known whole-squad price. Population is not money.
        for(int i=0;i<build.Length;i++)
        {
            var fee=build[i];
            if(fee.Amount==0)continue;
            if(!float.IsFinite(fee.Amount)||fee.Amount<0||fee.Amount>100000)
            {Skip(u.Id,"invalid build cost amount",a);return;}
            if(fee.TypeOfResource==ResourceType.Population && pop==0 && fee.Amount<=populationCap)
            {pop=fee.Amount;continue;}
            if(fee.Amount!=MathF.Round(fee.Amount)){Skip(u.Id,"fractional build price",a);return;}
            if(fee.TypeOfResource==ResourceType.Requisition)br+=(int)fee.Amount;
            else if(fee.TypeOfResource==ResourceType.Power)bp+=(int)fee.Amount;
            else {Skip(u.Id,"unsupported build cost currency",a);return;}
        }
        var old=a.AidCost;
        if(old==null || old.Length<1 || old.Length>8){Skip(u.Id,"unsupported aid cost shape",a);return;}
        int nr=0,np=0;
        bool hasPop=false;
        for(int i=0;i<old.Length;i++)
        {
            var v=old[i];
            if(v.Amount==0)continue;
            // Preserve the native population entry byte-for-byte, including fractional costs.
            if(v.TypeOfResource==ResourceType.Population && !hasPop && v.Amount>0 && v.Amount<=populationCap)
            {hasPop=true;continue;}
            if(!float.IsFinite(v.Amount)||v.Amount<0||v.Amount>1000||v.Amount!=MathF.Round(v.Amount))
            {Skip(u.Id,"non-integral or out-of-range native quote",a);return;}
            if (v.TypeOfResource==ResourceType.Requisition && nr==0)nr=(int)v.Amount;
            else if(v.TypeOfResource==ResourceType.Power && np==0)np=(int)v.Amount;
            else {Skip(u.Id,"unsupported or duplicate quote currency",a);return;}
        }
        bool matching=(br==u.Req && bp==u.Power)||(br==u.BaseReq && bp==u.BasePower);
        if(!matching){Skip(u.Id,"unexpected build price",a);return;}
        if(ctx.Rules.AuditOnly || !ReferenceEquals(Volatile.Read(ref running),this))return;
        string? second=Second(u);
        if(second!=null && Promotions.HasCompletedStage(ctx,target,(KingArt.BattleLib.Factions.BattleSlotId)(int)a.BattleSlotId,second))
        {
            Interlocked.Increment(ref eliteQuotes);
            if(leases.TryRemove(target,out var lease) && lease.Rule==u && lease.State==a.Pointer &&
               lease.Cost.Pointer==old.Pointer && br==lease.BuildR && bp==lease.BuildP &&
               nr==u.ReinforceReq && np==u.ReinforcePower &&
               ReinforcePlan.MatchesPrice(u.Members,br,bp,lease.Req,lease.Power))
            {
                var undo=new Il2CppStructArray<ResourceCost>(old.Length);
                for(int i=0;i<old.Length;i++)
                {
                    var row=old[i];
                    if(row.Amount>0 && row.TypeOfResource==ResourceType.Requisition)row.Amount=lease.Req;
                    if(row.Amount>0 && row.TypeOfResource==ResourceType.Power)row.Amount=lease.Power;
                    undo[i]=row;
                }
                if(a.AidCost?.Pointer!=old.Pointer || !ReferenceEquals(Volatile.Read(ref running),this))return;
                a.AidCost=undo;
                Interlocked.Increment(ref eliteRestored);
            }
            if(First(u.Id,"elite"))ctx.Log($"[Reinforce] T2 native price retained {u.Id} owner={target} cost=[{Shape(a.AidCost)}]");
            return;
        }
        if(payment)return;
        if(nr==u.ReinforceReq && np==u.ReinforcePower)return;
        if(!ReinforcePlan.MatchesPrice(u.Members,br,bp,nr,np))
        {
            Skip(u.Id,"not a one-member quote",a);
            return;
        }
        if(!ReinforcePlan.Try(u,nr,np,out int req,out int power))
        {
            Skip(u.Id,"not a safe discount target",a);
            return;
        }
        // This array is an ability-state quote, not the global template, build cost
        // or a previously paid stack. Let the game own payment, refunds and queues.
        var next=new Il2CppStructArray<ResourceCost>(old.Length);
        for(int i=0;i<old.Length;i++)
        {
            var v=old[i];
            if(v.Amount>0 && v.TypeOfResource==ResourceType.Requisition)v.Amount=req;
            if(v.Amount>0 && v.TypeOfResource==ResourceType.Power)v.Amount=power;
            next[i]=v;
        }
        if(!ReferenceEquals(Volatile.Read(ref running),this))return;
        if(second!=null)
        {
            if(a.Pointer==IntPtr.Zero || next.Pointer==IntPtr.Zero ||
                (leases.Count>=256 && !leases.ContainsKey(target)))return;
            leases[target]=new QuoteLease(a.Pointer,next,u,br,bp,nr,np);
        }
        a.AidCost=next;
        Interlocked.Increment(ref quotesChanged);
        if(First(u.Id,"changed"))
            ctx.Log($"[Reinforce] {u.Id}: quote {nr}/{np} -> {req}/{power}; owner={a.OwnerEntityId} build=[{Shape(build)}] native=[{Shape(old)}] check paid amount independently");
    }
    private static void Payment(AidAbilityState __0, Il2CppSystem.Collections.Generic.List<ResourceCost> __3, bool __result)
    {
        var live=Volatile.Read(ref running);
        if(live==null||live.failures>=3)return;
        try
        {
            var u=live.Find(__0);
            if(u==null)return;
            if(!__result){Interlocked.Increment(ref live.paidFalse);return;}
            if(__3==null||__3.Count>8)return;
            float req=0,pwr=0;
            for(int i=0;i<__3.Count;i++){
                var v=__3[i];
                if(v.TypeOfResource==ResourceType.Requisition)req+=v.Amount;
                if(v.TypeOfResource==ResourceType.Power)pwr+=v.Amount;
            }
            if(req==0&&pwr==0)return;
            Interlocked.Increment(ref live.paidStacks);
            bool atTarget=req==u.ReinforceReq && pwr==u.ReinforcePower;
            if(atTarget)Interlocked.Increment(ref live.paidAtTarget);
            string walletNote="wallet=view-pending";
            if(live.game!=null && SinglePlayerGate.WhyNot(live.game)==null &&
               SinglePlayerGate.TryReadWallet(live.game.BattleView,out float bankReq,out float bankPwr))
            {
                Interlocked.Increment(ref live.walletReads);
                walletNote=$"bank={bankReq:0.#}/{bankPwr:0.#} (native GetResource)";
            }
            if(live.First(u.Id,atTarget?"paid":"other payment"))
                live.ctx.Log($"[Reinforce] {u.Id}: paid-stack record {req}/{pwr}, target {u.ReinforceReq}/{u.ReinforcePower}, "+
                    $"owner={__0.OwnerEntityId} atTarget={atTarget} result=True ({walletNote})");
        }
        catch(Exception ex){live.Fail(ex);}
    }
}
