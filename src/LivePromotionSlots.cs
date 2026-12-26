using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.BattleLib.Conditions;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Upgrades;

namespace Ultramar;

internal static partial class Promotions
{
    private sealed record CheckRequest(int Entity,BattleSlotId Side,Offer Target);
    private static Binding? binding;
    static partial void StartGrants(Context c);
    static partial void SlotsRebuilt(Context c,int entity,string identifier,BattleSlotId side);
    [ThreadStatic] private static bool attaching;

    private sealed class Binding
    {
        internal readonly Context C;
        internal readonly Dictionary<(string Unit,string Id),Offer> Map;
        internal readonly Dictionary<string,Offer[]> Lines;
        internal readonly Dictionary<string,Offer> Owned;
        internal readonly HashSet<IntPtr> Actions;
        internal CheckRequest? Pending;
        private readonly HashSet<string> notices=new(StringComparer.Ordinal);
        internal Binding(Context c,List<Offer> offers)
        {
            C=c;
            Map=offers.ToDictionary(x=>(x.Unit,x.Rule.Id));
            Owned=offers.Where(x=>x.Rule.Unit==x.Unit).ToDictionary(x=>x.Rule.Id,StringComparer.Ordinal);
            Actions=Owned.Values.Select(x=>x.Model.UpgradeEffects[0].Pointer).ToHashSet();
            Lines=offers.GroupBy(x=>x.Unit).ToDictionary(g=>g.Key,g=>g.OrderBy(x=>x.Previous!=null).ToArray(),StringComparer.Ordinal);
        }
        internal void Note(string key,string text)
        {
            lock(notices)
                if(notices.Count<256 && notices.Add(key))C.Log("[LiveSlots] "+text);
        }
        internal bool Active(UpgradeSystem system) =>
            ReferenceEquals(this,Volatile.Read(ref binding)) && C.PrivateRoster && C.ChapterSlot>0 &&
            !C.Conquest && C.Rules.Enabled && C.Rules.EnablePromotions && !C.Rules.AuditOnly &&
            C.Rules.ReviewedBinary && !C.RollbackFailed && !C.Battle._isMultiplayerGame &&
            (int)(C.Battle._battleParticipantSystem?.LocalBattleSlotId??default)==C.ChapterSlot &&
            C.Battle._upgradeSystem?.Pointer==system.Pointer && Battle.Instance?.Pointer==C.Battle.Pointer;
    }

    internal static void EnsureInitializationHook(Context c)
    {
        var target=AccessTools.Method(typeof(UpgradeSystem),nameof(UpgradeSystem.InitializeUpgradeSlots),
            new[]{typeof(int),typeof(string),typeof(BattleSlotId),typeof(UpgradeSlotsSimulationData)})
            ??throw new MissingMethodException(nameof(UpgradeSystem.InitializeUpgradeSlots));
        var hooks=Harmony.GetPatchInfo(target);
        if(hooks?.Prefixes.Any(x=>x.owner==c.Patches.Id)!=true &&
           hooks?.Postfixes.Any(x=>x.owner==c.Patches.Id)!=true)
        {
            c.Patches.Patch(target,prefix:new HarmonyMethod(typeof(Promotions),nameof(StartingSlots)),
                postfix:new HarmonyMethod(typeof(Promotions),nameof(AfterSlots)));
            hooks=Harmony.GetPatchInfo(target);
        }
        Check(hooks?.Prefixes.Count(x=>x.owner==c.Patches.Id)==1 &&
            hooks.Postfixes.Count(x=>x.owner==c.Patches.Id)==1,"missing private equipment hook");
    }

    static partial void Connect(Context c,List<Offer> offers)
    {
        if(offers.Count==0 || c.Rules.AuditOnly || !c.Rules.EnablePromotions || c.Battle._isMultiplayerGame)return;
        var b=new Binding(c,offers);
        void Hook(string name,string? before,string after,params Type[] args)
        {
            try
            {
                var target=AccessTools.Method(typeof(UpgradeSystem),name,args) ?? throw new MissingMethodException(name);
                if(Harmony.GetPatchInfo(target)?.Postfixes.Any(x=>x.owner==c.Patches.Id)==true)return;
                c.Patches.Patch(target,prefix:before==null?null:new HarmonyMethod(typeof(Promotions),before),
                    postfix:new HarmonyMethod(typeof(Promotions),after));
            }
            catch(Exception e){c.Warn($"[LiveSlots] {name} unavailable: {e.GetBaseException().Message}");}
        }
        EnsureInitializationHook(c);
        Hook(nameof(UpgradeSystem.HandleEntitySpawned),null,nameof(AfterSpawn),typeof(EntitySpawnedMessage));
        Hook(nameof(UpgradeSystem.PrepareTickSync),null,nameof(AtSync));
        Check(Interlocked.CompareExchange(ref binding,b,null)==null,"another battle still holds live slots");
        c.Undo(()=>Interlocked.CompareExchange(ref binding,null,b));
        StartGrants(c);
        c.Log($"[LiveSlots] watching {b.Lines.Count} unit templates, {b.Map.Count} offers; native orders only");
    }

    internal static bool AskForCheck(Context c,int entity,BattleSlotId side,string identifier,PromotionRule p)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || b.C!=c || entity<=0 || (int)side<=0 || (int)side!=c.ChapterSlot ||
           c.GuardReserved(entity) ||
           c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side || c.Battle._isMultiplayerGame ||
           !b.Map.TryGetValue((identifier,p.Id),out var target) || target.Rule!=p)return false;
        return Interlocked.CompareExchange(ref b.Pending,new CheckRequest(entity,side,target),null)==null;
    }

    internal static (int Health,float Ranged,float Melee)? Preview(Context c,PromotionRule p)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || b.C!=c || !b.Map.TryGetValue((p.Unit,p.Id),out var o) || o.Rule!=p)return null;
        var first=o.Previous;
        if(first==null)return (o.TargetHp-o.BaseHp,o.Scale.Ranged,o.Scale.Melee);
        return (o.TargetHp-first.TargetHp,(1+o.Scale.Ranged)/(1+first.Scale.Ranged)-1,
                (1+o.Scale.Melee)/(1+first.Scale.Melee)-1);
    }

    internal static bool OwnsEquipmentSlot(Context c,int entity,BattleSlotId side,int slot,PromotionRule rule)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || b.C!=c || (int)side<=0 || (int)side!=c.ChapterSlot || slot<0)return false;
        var sys=c.Battle._upgradeSystem;
        return sys!=null && b.Active(sys) && sys.TryGetEntityUpgrades(entity,out var owner) &&
            owner!=null && owner.EntityId==entity && owner.BattleSlotId==side &&
            owner.TryGetUpgradeSlotWithId(slot,out var actual) && actual!=null &&
            actual.SlotTag=="um_"+rule.Id && actual.SlotType==UpgradeSlotType.Single &&
            sys.TryGetUpgradeOptionId(side,rule.Id,out var option) && option!=UpgradeOptionId.Invalid &&
            (actual.SlottedUpgrade==option || (actual.UpgradeOptions?.Count==1 && actual.UpgradeOptions[0]==option));
    }

    // The stock HUD can omit the additional slot even after a purchase.
    // Prefer the simulation when deciding whether a model merits its colours.
    internal static bool? InstalledInBattle(Context c,int entity,int side,string key)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || b.C!=c || side<=0)return null;
        if(side!=c.ChapterSlot)return false;
        var sys=c.Battle._upgradeSystem;
        if(sys==null || !b.Active(sys))return false;
        if(Transferred(c,entity,(BattleSlotId)side,key))return true;
        if(!sys.TryGetEntityUpgrades(entity,out var owner) || owner==null)return null;
        if(owner.EntityId!=entity || (int)owner.BattleSlotId!=side)return false;
        var slots=owner.UpgradeSlots;
        if(slots==null || slots.Length>64)return null;
        for(int i=0;i<slots.Length;i++)
        {
            var s=slots[i];
            if(s?.SlotTag!="um_"+key)continue;
            return s.SlotState==UpgradeSlotState.Installed &&
                sys.TryGetUpgradeOptionId(owner.BattleSlotId,key,out var oid) &&
                oid!=UpgradeOptionId.Invalid && s.SlottedUpgrade==oid;
        }
        return null;
    }

    private static void AtSync(UpgradeSystem __instance)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || Volatile.Read(ref b.Pending)==null || attaching)return;
        try
        {
            if(!b.Active(__instance))return;
            var task=Interlocked.Exchange(ref b.Pending,null);
            if(task==null)return;
            if(!b.C.Battle._unitSystem.TryGetUnit(task.Entity,out Unit unit) || unit==null ||
               unit.EntityId!=task.Entity || unit.BattleSlotId!=task.Side || !FactionScope.IsTarget(unit.Data?.Faction ?? default) ||
               unit.Identifier!=task.Target.Unit && unit.OriginalIdentifier!=task.Target.Unit)return;
            VerifyRuntime(__instance,task.Entity,task.Target.Unit,task.Side,"selection",true);
        }
        catch(Exception e){b.Note("sync-failed","selection check failed: "+e.GetBaseException().Message);}
    }

    // Replace only this invocation's argument. The engine can initialize
    // several sides from the same stock object, including during refits.
    private static void StartingSlots(UpgradeSystem __instance,int __0,string __1,BattleSlotId __2,
        ref UpgradeSlotsSimulationData? __3)
    {
        if(attaching || __0<=0 || (int)__2<=0 || string.IsNullOrEmpty(__1))return;
        var b=Volatile.Read(ref binding);
        try
        {
            if(b!=null && (int)__2==b.C.ChapterSlot && b.Lines.TryGetValue(__1,out var line) &&
                line[0].Layout.Accepts(__3) && VerifyRuntime(__instance,__0,__1,__2,"init",false))
            {
                __3=line[0].Owner;
                return;
            }
            PrivateReserve.Substitute(__instance,__1,__2,ref __3);
        }
        catch(Exception e){b?.Note("private-init","equipment left stock: "+e.GetBaseException().Message);}
    }
    private static void AfterSlots(UpgradeSystem __instance,int __0,string __1,BattleSlotId __2) =>
        VerifyRuntime(__instance,__0,__1,__2,"initialized",true);
    private static void AfterSpawn(UpgradeSystem __instance,EntitySpawnedMessage __0)
    {
        if(attaching || Volatile.Read(ref binding)==null || __0==null)return;
        try
        {
            if(__0.EntityType==EntityType.Unit)
                VerifyRuntime(__instance,__0.EntityId,__0.EntityIdentifier,__0.BattleSlotId,"spawn",true);
        }
        catch(Exception e){Volatile.Read(ref binding)?.Note("spawn-failed","spawn check failed: "+e.GetBaseException().Message);}
    }

    private static bool VerifyRuntime(UpgradeSystem sys,int entity,string key,BattleSlotId side,string phase,bool checkSlot)
    {
        var b=Volatile.Read(ref binding);
        if(b==null || attaching || entity<=0 || (int)side<=0 || (int)side!=b.C.ChapterSlot ||
           string.IsNullOrEmpty(key) || !b.Lines.TryGetValue(key,out var offers))return false;
        try
        {
            attaching=true;
            if(!b.Active(sys) || b.C.GuardReserved(entity) || !offers[0].Layout.Current(key))return false;
            bool ready=true;
            foreach(var offer in offers)
                ready&=VerifyOffer(b,sys,entity,key,side,phase,checkSlot,offer);
            if(phase is "initialized" or "spawn")SlotsRebuilt(b.C,entity,key,side);
            return ready;
        }
        catch(Exception e){b.Note($"bind:{entity}:{phase}",$"{phase} unit={entity}: "+e.GetBaseException().Message);return false;}
        finally {attaching=false;}
    }

    private static bool VerifyOffer(Binding b,UpgradeSystem sys,int entity,string key,BattleSlotId side,
        string phase,bool checkSlot,Offer offer)
    {
        try
        {
            string name=offer.Rule.Id;
            Check(name.StartsWith("upg_um_",StringComparison.Ordinal) &&
                  offer.Model.Identifier==name && offer.Slot.AvailableUpgradeOptions.Count==1 &&
                  offer.Slot.AvailableUpgradeOptions[0].UpgradeDataIdentifier==name &&
                  offer.Slot.AvailableUpgradeOptions[0].OwnerIdentifier==key &&
                  offer.Slot.AvailableUpgradeOptions[0].Conditions.Length==(offer.Rule.MinLevel>0?3:2),"invalid promotion owner");
            Check(UpgradeSimulationData.TryGetEntry(name,out var stock) && stock!=null &&
                  stock.Pointer==offer.Model.Pointer && stock.SlotTag==offer.Slot.SlotTag &&
                  stock.SlotTag=="um_"+name && FactionScope.IsTarget(stock.Faction),"template identity changed");
            if(!sys.TryGetUpgradeOptionId(side,name,out var option))
            {
                // Patch 2's generic TryGetOrAdd created a Hidden option even
                // with both our conditions true. Declare the intended status.
                sys.RegisterUpgradeOptionModel(side,name,UpgradeOptionModel.UpgradeOptionStatus.Visible,out _);
                if(!sys.TryGetUpgradeOptionId(side,name,out option))
                    Check(sys.TryGetOrAddUpgradeOptionId(side,name,out option),"side registration refused");
            }
            Check(option!=UpgradeOptionId.Invalid,"native option ID invalid");
            var model=sys.GetUpgradeOption(side,option);
            Check(model!=null && model.ModelId==option && model.Identifier==name &&
                  model.Data?.Pointer==stock!.Pointer && model.SlotTag==offer.Slot.SlotTag &&
                  FactionScope.IsTarget(model.Faction),"side registration mismatch");
            // A slot can also be created by the engine before our spawn hook.
            // Only publish a Hidden model which points to our own template.
            // Never change Locked, stock options, conditions or resource costs.
            var initial=model!.Status;
            if(initial==UpgradeOptionModel.UpgradeOptionStatus.Hidden)
            {
                sys.SetUpgradeOptionStatus(side,name,UpgradeOptionModel.UpgradeOptionStatus.Visible,model.LockedReason);
                var read=sys.GetUpgradeOption(side,option);
                Check(read!=null && read.Data?.Pointer==stock!.Pointer && read.ModelId==option &&
                      read.Identifier==name && read.SlotTag==offer.Slot.SlotTag,"changed model after publishing");
                model=read!;
            }
            b.Note($"model:{side}:{name}:{initial}:{model.Status}",
                $"side={(int)side} {name} model={(int)option} initial={initial} status={model.Status} phase={phase}");
            if(!checkSlot)return true;
            if(!sys.TryGetEntityUpgrades(entity,out var owner) || owner==null)
            {
                // Some units (Bladeguard) have no stock equipment system.
                // Never recreate an existing owner, or rebuild any stock slots.
                var data=offer.Owner.UpgradeSlots;
                Check(phase!="initialized" && data!=null && data.Length==b.Lines[key].Length &&
                      data[0]?.Pointer==offer.Slot.Pointer && offer.Owner.OwnerIdentifier==key,
                      "no native owner; cannot recreate stock equipment");
                sys.InitializeUpgradeSlots(entity,key,side,offer.Owner);
                Check(sys.TryGetEntityUpgrades(entity,out owner) && owner!=null,"game did not create a slot owner");
            }
            Check(owner!.EntityId==entity && owner.BattleSlotId==side,"wrong slot owner");
            string state=BindOffer(owner,offer,option);
            b.Note($"bound:{entity}:{name}:{state}",$"{phase} unit={entity} {name} {state}");
            return true;
        }
        catch(Exception e)
        {
            b.Note($"miss:{entity}:{phase}:{offer.Rule.Id}",$"{phase} unit={entity} {offer.Rule.Id} not bound: {e.GetBaseException().Message}");
            return false;
        }
    }

    private static string BindOffer(EntityUpgrades owner,Offer offer,UpgradeOptionId option)
    {
        var original=owner.UpgradeSlots;
        int n=original?.Length??0;
        Check(n<=64,"unexpected number of slots");
        EntityUpgradeSlot? slot=null;
        bool ordered=true;
        for(int i=0;i<n;i++)
        {
            var item=original![i];
            if(item==null){ordered=false;continue;}
            ordered&=item.Id==i;
            if(item.SlotTag==offer.Slot.SlotTag)
            {
                Check(slot==null && item.SlotType==UpgradeSlotType.Single,"ambiguous promotion slot");
                slot=item;
            }
            else
            {
                var ids=item.UpgradeOptions;
                if(ids==null)continue;
                Check(ids.Count<=64,"unexpected option count");
                for(int j=0;j<ids.Count;j++)Check(ids[j]!=option,"option assigned to unrelated slot");
            }
        }
        bool Linked(EntityUpgradeSlot s) => s.UpgradeOptions?.Count==1 && s.UpgradeOptions[0]==option &&
            owner.UpgradeOptionIdToConditionId.TryGetValue(option,out var condition) &&
            condition!=ConditionsModelId.Invalid;
        if(slot!=null && Linked(slot))return "verified slot="+slot.Id;
        if(slot!=null)Check(slot.SlotState==UpgradeSlotState.Free && !slot.IsExecutionPending &&
            !slot.IsSlotted() && slot.UpgradeOptions?.Count==0,"existing slot is occupied or partial");
        Check(!owner.UpgradeOptionIdToConditionId.TryGetValue(option,out _),"condition mapping already present");
        var config=offer.Slot.AvailableUpgradeOptions;
        Check(config!=null && config.Count==1 && config[0].UpgradeDataIdentifier==offer.Rule.Id &&
              config[0].OwnerIdentifier==offer.Unit && config[0].Conditions?.Length==(offer.Rule.MinLevel>0?3:2),"invalid promotion definition");
        Il2CppReferenceArray<EntityUpgradeSlot>? appended=null;
        if(slot==null)
        {
            // Only extend the exact stock layout by one. Preserve every
            // existing instance (including attached, busy and double slots).
            var layout=offer.Owner.UpgradeSlots;
            Check(ordered && n<64 && layout!=null && layout.Length>0,"unexpected stock layout");
            int offset=0;
            bool foundSlot=false;
            for(int i=0;i<layout!.Length;i++)
            {
                var entry=layout[i];
                if(entry.Pointer==offer.Slot.Pointer){foundSlot=true;break;}
                int repeat=UpgradeSystem.GetSlotAmountFromType(entry.SlotType);
                Check(repeat>0 && repeat<=n-offset,"invalid slot width");
                for(int j=0;j<repeat;j++)
                {
                    var prior=original![offset++];
                    Check(prior.SlotTag==entry.SlotTag && prior.SlotType==entry.SlotType,"different stock order");
                }
            }
            Check(foundSlot && offset==n && n<offer.Owner.GetTotalSlotsCount(),"incomplete stock layout");
            slot=new EntityUpgradeSlot(n,offer.Slot.SlotTag,UpgradeSlotType.Single);
            slot.SetBattleSlotId(owner.BattleSlotId);
            appended=new Il2CppReferenceArray<EntityUpgradeSlot>(n+1L);
            for(int i=0;i<n;i++)appended[i]=original![i];
            appended[n]=slot;
        }
        try
        {
            if(appended!=null)owner.UpgradeSlots=appended;
            owner.RegisterUpgradeOptionOnSlot(slot,config![0],option,false);
            Check(Linked(slot) && owner.TryGetUpgradeSlotWithId(slot.Id,out var actual) &&
                  actual?.Pointer==slot.Pointer,"registration did not retain both option and conditions");
            return (appended==null?"bound empty slot=":"appended slot=")+slot.Id;
        }
        catch
        {
            try
            {
                if(slot.UpgradeOptions?.Count==1 && slot.UpgradeOptions[0]==option)owner.UnregisterUpgradeOptionsOnSlot(slot);
                else if(owner.UpgradeOptionIdToConditionId.TryGetValue(option,out _))owner.UnregisterUpgradeOption(option);
            }
            finally
            {
                if(appended!=null && owner.UpgradeSlots?.Pointer==appended.Pointer)owner.UpgradeSlots=original!;
            }
            throw;
        }
    }
}
