using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Production;
using KingArt.BattleLib.Resources;
using Fees=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Resources.ResourceCost>;

namespace Ultramar;

// A producer owns its model; a UnitBuildOptionSimulationData template is shared by
// everyone. Only substitute the value arguments during this producer's own Setup.
internal static class ChapterProduction
{
    private const string ModKit="dow4.modkit.recruitVisibility";
    private static Session? active;
    [ThreadStatic] private static Registration? scope;
    private static volatile bool installed;

    private sealed class Session
    {
        internal readonly Context C;
        internal readonly ConcurrentDictionary<string,byte> Notes=new();
        internal int Applied,Skipped,Read;
        internal Session(Context c)=>C=c;
        internal void Note(string key,string text,bool warning=false)
        {
            try
            {
                if(Notes.Count>=128 || !Notes.TryAdd(key,0))return;
                if(warning)C.Warn("[ChapterProduction] "+text);
                else C.Log("[ChapterProduction] "+text);
            }
            catch(Exception){/* A logging error must not cancel native recruitment. */}
        }
    }

    private readonly record struct Price(int Req,int Power,int Seconds,int Population);
    private sealed record Registration(Session Session,ProductionSystem System,int Entity,BattleSlotId Slot,
        string Building,UnitBuildOptionSimulationData Source,string Unit,Price Stock,Price Target)
    {
        internal bool Claimed;
        internal ProductionProviderId Provider;
        internal IntPtr Model;
        internal int Duration;
    }

    internal static void Install(Harmony patches,Action<string> info,Action<string> warn)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
        static HarmonyMethod Hook(string name)=>new(typeof(ChapterProduction),name)
            {priority=Priority.Last,after=new[]{ModKit}};
        try
        {
            var producer=typeof(ProductionSystem).GetMethod("RegisterProducer",flags,null,
                new[]{typeof(int),typeof(string),typeof(BattleSlotId),typeof(UnitBuildOptionSimulationData)},null)
                ??throw new MissingMethodException("RegisterProducer/4");
            var setup=typeof(ProductionOptionModel).GetMethods(flags)
                .Single(m=>m.Name=="Setup" && m.GetParameters().Length==12);
            var args=setup.GetParameters();
            if(setup.ReturnType!=typeof(void) || producer.ReturnType!=typeof(void) ||
               args[0].ParameterType!=typeof(ProductionProviderId) || args[2].ParameterType!=typeof(string) ||
               args[3].ParameterType!=typeof(int) || args[4].ParameterType!=typeof(Fees) ||
               args[5].ParameterType!=typeof(int) || args[9].ParameterType!=typeof(bool))
                throw new NotSupportedException("unexpected production parameters");
            bool Ours(MethodInfo target)=>Harmony.GetPatchInfo(target)?.Prefixes.Any(p=>p.owner==patches.Id &&
                p.PatchMethod.DeclaringType==typeof(ChapterProduction))==true;
            if(Ours(producer) && Ours(setup) && installed)return;
            installed=false;
            if(Ours(producer) || Ours(setup))throw new InvalidOperationException("partial production hooks");
            patches.Patch(producer,prefix:Hook(nameof(Enter)),postfix:Hook(nameof(Readback)),finalizer:Hook(nameof(Leave)));
            patches.Patch(setup,prefix:Hook(nameof(Quote)));
            installed=true;
            info("[ChapterProduction] scoped ground quotes armed; no roster or reserve edits");
        }
        catch(Exception e){installed=false;warn("[ChapterProduction] native prices retained: "+e.GetBaseException().Message);}
    }

    private static bool Permitted(Context c)
    {
        var r=c.Rules;
        return installed && c.ChapterSlot is >0 and <=32 && c.PrivateRoster && !c.Conquest && !c.RollbackFailed &&
            ReferenceEquals(r,V2Status.Profile) &&
            r.Enabled && r.EnableEconomy && !r.AuditOnly && r.ReviewedBinary && r.StrictVersionLock &&
            r.Build=="27447005" && r.Version==Rules.Release && !r.ApplyToVanillaSpaceMarines &&
            r.UltramarinesFactionId==7 && V2Status.PackReady && !c.Battle._isMultiplayerGame &&
            c.Battle.Pointer!=IntPtr.Zero && V2Status.ActiveBattle?.Pointer==c.Battle.Pointer;
    }

    internal static void Begin(Context c)
    {
        if(!Permitted(c))return;
        var s=new Session(c);
        if(Interlocked.CompareExchange(ref active,s,null)!=null)return;
        c.Undo(()=>{
            Interlocked.CompareExchange(ref active,null,s);
            if(scope?.Session==s)scope=null;
            s.Note("end",$"local slot={c.ChapterSlot} model substitutions={s.Applied}, readbacks={s.Read}, skips={s.Skipped}");
        });
        s.Note("begin",$"local slot={c.ChapterSlot}; regular SM production only; population, stock research and modifiers retained");
    }

    private static bool Local(Session session,ProductionSystem system,BattleSlotId slot)
    {
        var c=session.C;
        if(!ReferenceEquals(session,Volatile.Read(ref active)) || (int)slot!=c.ChapterSlot || !Permitted(c) ||
           Battle.Instance?.Pointer!=c.Battle.Pointer || system==null || system.Pointer==IntPtr.Zero ||
           c.Battle._productionSystem?.Pointer!=system.Pointer ||
           c.Battle._battleParticipantSystem is not { } players || players.LocalBattleSlotId!=slot ||
           players.GetFaction(slot)!=Faction.SpaceMarine)return false;
        const ScenarioModes allowed=ScenarioModes.Singleplayer|ScenarioModes.Skirmish|ScenarioModes.Implicit;
        var mode=c.Battle.ScenarioModes;
        return (mode&~allowed)==0 && (mode&ScenarioModes.Skirmish)!=0;
    }

    // The same troop can have a different stock price or duration in a different
    // building. These are the Patch 2 ground combinations, not reserve defaults.
    private static bool Plan(UnitRule rule,string building,out Price stock,out Price target)
    {
        const string hq="bdg_spm_hq_s1", b1="bdg_spm_production1_s1", b2="bdg_spm_production1_s2",
            a1="bdg_spm_production2_s1", a2="bdg_spm_production2_s2",
            h1="bdg_spm_production3_s1", h2="bdg_spm_production3_s2";
        const string recon="unit_spm_infiltrat_boltcarbine_default", reaper="unit_spm_gladiator_reaper_default";
        stock=(building,rule.Id) switch
        {
            (hq,"unit_spm_chflibruniq_default")=>new(350,50,30,0),
            (hq,"unit_spm_termcptuniq_default")=>new(450,50,40,0),
            (hq or b1 or b2,recon)=>new(350,0,15,5),
            (b1 or b2,"unit_spm_intercessor_boltrifle_default")=>new(400,0,15,5),
            (b1 or b2,"unit_spm_asintercessor_chainswd_default")=>new(400,0,15,5),
            (b1 or b2,"unit_spm_eliminator_boltsniper_default")=>new(450,0,20,6),
            (b1 or b2,"unit_spm_invictor_incendium_default")=>new(470,40,20,8),
            (a1 or a2,"unit_spm_outrider_standard_default")=>new(450,15,20,8),
            (a1 or a2 or h1 or h2,"unit_spm_dreadnoughtrdm_onsgatling_default")=>new(550,65,30,12),
            (a1 or a2,reaper)=>new(600,65,25,12),
            (a1 or a2,"unit_spm_repulsorexec_plasmainci_default")=>new(700,85,45,15),
            (h1 or h2,"unit_spm_bladeguard_default")=>new(500,20,25,6),
            (h1 or h2,"unit_spm_eradic_meltarifle_default")=>new(450,20,25,6),
            (h1 or h2,"unit_spm_terminator_stormbolter_default")=>new(550,40,30,8),
            _=>default
        };
        target=new(rule.Req,rule.Power,rule.Seconds,stock.Population);
        if(rule.Conversion || stock.Req==0 ||
           stock!=new Price(rule.BaseReq,rule.BasePower,rule.BaseSeconds,rule.BasePopulation))return false;
        if(rule.Id==recon && building is b1 or b2)
        {
            int discount=building==b2?50:0;
            stock=stock with {Req=stock.Req-discount,Seconds=10};
            target=target with {Req=target.Req-discount,Seconds=target.Seconds-4};
        }
        if(rule.Id==reaper && building==a1)
        {
            stock=stock with {Seconds=30};
            target=target with {Seconds=target.Seconds+5};
        }
        static bool Bounded(int from,int to)=>to is >=0 and <=5000 && to*2>=from && to*2<=from*3;
        return stock!=target && Bounded(stock.Req,target.Req) && Bounded(stock.Power,target.Power) &&
            Bounded(stock.Seconds,target.Seconds);
    }

    private static void Enter(ProductionSystem __instance,int __0,string __1,BattleSlotId __2,
        UnitBuildOptionSimulationData __3,out Registration? __state)
    {
        // Mask an outer registration even for a nested AI producer or unrecognized item.
        __state=scope;
        scope=null;
        var s=Volatile.Read(ref active);
        if(s==null || __0<=0 || (int)__2!=s.C.ChapterSlot || __3==null)return;
        try
        {
            if(!Local(s,__instance,__2) || __3.Pointer==IntPtr.Zero || __3.SpawnsBuildingInsteadOfUnit)return;
            var id=__3.UnitIdentifier;
            if(string.IsNullOrEmpty(id) || s.C.Match(id) is not { } rule || rule.Id!=id ||
               !Plan(rule,__1,out var stock,out var target))return;
            scope=new Registration(s,__instance,__0,__2,__1,__3,id,stock,target);
        }
        catch(Exception e){s.Note("enter","registration ignored: "+e.GetBaseException().Message,true);}
    }

    private static void Leave(Registration? __state)=>scope=__state;

    // Check the live option at the point of substitution, not when the
    // outer hook began: another hook may already have replaced its data.
    private static bool SameRecipe(Registration row)
    {
        var source=row.Source;
        if(source.Pointer==IntPtr.Zero || source.UnitIdentifier!=row.Unit || source.SpawnsBuildingInsteadOfUnit ||
           !string.IsNullOrEmpty(source.OwnerIdentifier) && source.OwnerIdentifier!=row.Building ||
           row.Session.C.Match(row.Unit) is not { } rule || rule.Id!=row.Unit ||
           !Plan(rule,row.Building,out var stock,out var target) || stock!=row.Stock || target!=row.Target ||
           !UnitSimulationData.TryGetEntry(row.Unit,out var unit) || unit==null || unit.Pointer==IntPtr.Zero ||
           unit.Identifier!=row.Unit || unit.Faction!=Faction.SpaceMarine)return false;
        var entries=UnitBuildOptionSimulationData.AllEntries(row.Building);
        if(entries==null || entries.Count is <1 or >64)return false;
        int matches=0;
        for(int i=0;i<entries.Count;i++)
        {
            var entry=entries[i];
            if(entry==null || entry.UnitIdentifier!=row.Unit)continue;
            if(entry.Pointer!=source.Pointer)return false;
            matches++;
        }
        return matches==1;
    }

    private static bool Owner(Registration row,ProductionProviderId provider)
    {
        if(provider==ProductionProviderId.Invalid || !Local(row.Session,row.System,row.Slot))return false;
        var producer=row.System.GetProductionProvider(provider);
        var structures=row.Session.C.Battle._structureSystem;
        return producer!=null && producer.EntityId==row.Entity && producer.BattleSlotId==row.Slot &&
            structures!=null && structures.IsStructure(row.Entity,out var id) &&
            structures.GetBattleSlotId(id)==row.Slot && structures.GetIdentifier(id)==row.Building &&
            structures.GetSimulationData(id) is { } data && data.Faction==Faction.SpaceMarine &&
            data.Identifier==row.Building && StructureSimulationData.TryGetEntry(row.Building,out var stock) &&
            stock?.Pointer==data.Pointer && data.Pointer!=IntPtr.Zero;
    }

    private static bool Signature(int n,Func<int,ResourceCost> read,Price expected)
    {
        if(n is <1 or >3)return false;
        int seen=0;
        for(int i=0;i<n;i++)
        {
            var item=read(i);
            int bit=item.TypeOfResource switch{
                ResourceType.Requisition=>1,ResourceType.Power=>2,ResourceType.Population=>4,_=>0};
            if(bit==0 || (seen&bit)!=0 || item.Amount!=(bit==1?expected.Req:bit==2?expected.Power:expected.Population))return false;
            seen|=bit;
        }
        return (seen&1)!=0 && (expected.Power==0 || (seen&2)!=0);
    }

    private static void Quote(ProductionOptionModel __instance,ProductionProviderId __0,string __2,
        ref int __3,ref Fees __4,int __5,bool __9)
    {
        var row=scope;
        if(row==null || row.Claimed || row.Unit!=__2 || __9)return;
        row.Claimed=true;
        var s=row.Session;
        try
        {
            void Skip(string reason)
            {
                Interlocked.Increment(ref s.Skipped);
                s.Note("skip:"+row.Building+":"+row.Unit,$"retained native {row.Building}/{row.Unit}: {reason}");
            }
            if(__instance==null || __instance.Pointer==IntPtr.Zero || !Owner(row,__0))
            {Skip("unverified producer");return;}
            if(!SameRecipe(row)){Skip("source no longer matches reviewed stock option");return;}
            var original=__4;
            var source=row.Source;
            var fees=source.BuildCost;
            var stock=row.Stock;
            int ticks=SimulationConversionUtil.SecondsToTicks(1f);
            int duration=__3;
            if(ticks is <1 or >1000 ||
               (source.BuildTime!=stock.Seconds && source.BuildTime!=stock.Seconds*ticks) ||
               (duration!=stock.Seconds && duration!=stock.Seconds*ticks) || __5!=stock.Population ||
               fees==null || !Signature(fees.Length,i=>fees[i],stock) ||
               original==null || !Signature(original.Count,i=>original[i],stock))
            {Skip($"source/quote mismatch: time={duration}, population={__5}");return;}
            var costs=new Fees();
            for(int i=0;i<original.Count;i++)
            {
                var value=original[i];
                if(value.TypeOfResource==ResourceType.Requisition)value.Amount=row.Target.Req;
                if(value.TypeOfResource==ResourceType.Power)value.Amount=row.Target.Power;
                costs.Add(value);
            }
            if(costs.Pointer==IntPtr.Zero || costs.Pointer==original.Pointer || costs.Count!=original.Count ||
               !Signature(costs.Count,i=>costs[i],row.Target) || !Owner(row,__0))
            {Skip("detached quote validation failed");return;}
            row.Provider=__0;
            row.Model=__instance.Pointer;
            row.Duration=row.Target.Seconds*(duration/stock.Seconds);
            __4=costs;
            __3=row.Duration;
            Interlocked.Increment(ref s.Applied);
        }
        catch(Exception e){s.Note("quote","quote unavailable: "+e.GetBaseException().Message,true);}
    }

    // Read the initialized option after production registration. Never rewrite
    // an active queue, a player's wallet or an effective price that includes buffs.
    private static void Readback()
    {
        var row=scope;
        if(row==null || row.Model==IntPtr.Zero)return;
        var s=row.Session;
        var key=row.Building+":"+row.Unit;
        try
        {
            if(!Owner(row,row.Provider) ||
               !row.System.TryGetProductionOptionModelId(row.Provider,row.Unit,out var option) ||
               !row.System.TryGetActiveProductionOption(option,out var model) || model==null ||
               model.Pointer!=row.Model || model.ProductionProviderId!=row.Provider ||
               model.Identifier!=row.Unit || model.PopulationCost!=row.Stock.Population ||
               model.BuildCosts is not { } fees || !Signature(fees.Count,i=>fees[i],row.Target))
            {s.Note("miss:"+key,"local model readback unavailable: "+key,true);return;}
            Interlocked.Increment(ref s.Read);
            var quote=new ModifiedResourceCostSet();
            row.System.GetBuildCostNonAlloc(model,quote);
            bool hasPower=quote.TryGetResourceAmount(ResourceType.Power,out float power);
            if(!hasPower)power=0;
            if(!quote.TryGetResourceAmount(ResourceType.Requisition,out float req) ||
               !hasPower && row.Target.Power>0 || !float.IsFinite(req) || !float.IsFinite(power))
            {s.Note("miss:"+key,"effective quote incomplete: "+key,true);return;}
            int time=row.System.GetBuildTime(model);
            s.Note("read:"+key,$"slot={(int)row.Slot} producer={row.Entity} {key} base R/P/time={row.Target.Req}/{row.Target.Power}/{row.Duration}; effective={req}/{power}/{time}, pop={model.PopulationCost}; not proof of payment");
        }
        catch(Exception e){s.Note("read-error:"+key,"effective quote unavailable: "+e.GetBaseException().Message,true);}
    }
}
