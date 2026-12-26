using System;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Upgrades;

namespace Ultramar;

internal static class TerminatorKit
{
    internal const string Breach="upg_um_breach";
    internal const string Primary="unit_spm_terminator_stormbolter_default";
    internal const string Standard="unit_spm_terminator_base";
    internal const string Cannon="unit_spm_terminator_assaultcannon";
    internal const string Flamer="unit_spm_terminator_hvyflamer";
    internal const string Bolt="spm_terminator_stormbolter";
    internal const string Sergeant="spm_terminatorsgt_stormbolter";
    internal const string CannonModel="spm_terminator_assaultcannon";
    internal const string FlamerModel="spm_terminator_hvyflamer";
    internal static bool Known(string id)=>id is Primary or Standard or Cannon or Flamer;

    // Pre-equipped stock squads have four 600 HP regulars plus a 600 HP
    // specialist instead of the usual 700 HP sergeant. Verify the native
    // composition and the matching pre-install before accepting this exception.
    internal static int Baseline(Context c,UnitSimulationData data,int stock)
    {
        if(stock!=3000 || data.Identifier is not (Cannon or Flamer) || !c.PrivateStats ||
           data.IsHeroUnit || data.Faction!=Faction.SpaceMarine || data.BaseUnitIdentifier!=Standard ||
           c.Match(data.Identifier) is not {Id:Primary,Members:5,BaseHp:3100,Hp:3600})
            return c.Baseline(data.Identifier,stock);
        string special=data.Identifier==Cannon?CannonModel:FlamerModel;
        var members=data.Models;
        if(members==null || members.Length!=2)return stock;
        int regular=0,heavy=0;
        for(int i=0;i<members.Length;i++)
        {
            var part=members[i];
            if(part==null || !ModelSimulationData.TryGetEntry(part.ModelDataIdentifier,out var model) ||
               model==null || model.Identifier!=part.ModelDataIdentifier || model.MaxHealth!=600)return stock;
            if(part.ModelDataIdentifier==Bolt && part.Amount==4)regular++;
            else if(part.ModelDataIdentifier==special && part.Amount==1)heavy++;
            else return stock;
        }
        if(regular!=1 || heavy!=1 || !UpgradeSlotsSimulationData.TryGetFirstEntry(data.Identifier,out var owner) ||
           owner==null || owner.OwnerIdentifier!=data.Identifier || owner.UpgradeSlots is not {Length:1} slots)return stock;
        var slot=slots[0];
        return slot!=null && slot.SlotTag=="equipment" && slot.SlotType==UpgradeSlotType.Loadout &&
            slot.IgnoreUpgradeActions && slot.PreInstalledUpgradeIdentifier=="upg_"+special?3600:stock;
    }
}

internal sealed partial class PromotionHealth
{
    // This is evidence of an observed member change, not an HP tolerance.
    // Use the unit, veteran and ECS generations to reject recycled identities.
    private readonly record struct Loadout(int Entity,int Unit,int Vet,DamageModelId Damage,int Handle,
        int Generation,string Template,int Specialist,bool Heavy);
    private readonly Dictionary<int,Loadout> terminators=new();

    private bool ReadKit(DamageModel dm,out Loadout result,bool observeQueue=false)
    {
        result=default;
        var b=c.Battle;
        int id=dm.EntityId;
        var side=dm.BattleSlotId;
        if(id<=0 || c.ChapterSlot<=0 || (int)side!=c.ChapterSlot || !c.PrivateStats || c.Conquest ||
           c.RollbackFailed || !c.Rules.Enabled || !c.Rules.ReviewedBinary || b._isMultiplayerGame ||
           Battle.Instance?.Pointer!=b.Pointer || b._battleParticipantSystem?.LocalBattleSlotId!=side ||
           !c.DoctrineSquads.Contains(id) || Attached(id) ||
           !b._unitSystem.TryGetUnit(id,out Unit u) || u==null || u.EntityId!=id || u.BattleSlotId!=side ||
           u.IsMarkedForDelayedDeath || (int)u.UnitId==(int)UnitId.Invalid ||
           dm.DamageModelId==DamageModelId.Invalid || u.DamageModelId!=dm.DamageModelId ||
           !Same(dm.StatsHandle,b._combatSystem.GetStatsHandle(u.DamageModelId)) ||
           !TerminatorKit.Known(u.Identifier) || u.Data==null || u.Data.Identifier!=u.Identifier ||
           u.Data.Faction!=Faction.SpaceMarine || u.Data.IsHeroUnit || u.MaxMemberCount!=5 ||
           !UnitSimulationData.TryGetEntry(u.Identifier,out var data) || data?.Pointer!=u.Data.Pointer ||
           data.GetMaxHealth()!=(u.Identifier is TerminatorKit.Cannon or TerminatorKit.Flamer?3000:3100) ||
           !b._veterancySystem.HasVeterancy(id,out var vet) || (int)vet<0 ||
           !b._upgradeSystem.TryGetEntityUpgrades(id,out var owner) || owner==null ||
           owner.EntityId!=id || owner.BattleSlotId!=side ||
           owner.UpgradeSlots is not {Length:>0 and <=64} slots)return false;

        // A native equipment change replaces just one member. The live squad
        // can retain its original identifier and can already be below strength.
        string? expected=null;
        for(int i=0;i<slots.Length;i++)
        {
            var slot=slots[i];
            if(slot==null || slot.SlotTag!="equipment")continue;
            if(expected!=null || slot.SlotType!=UpgradeSlotType.Loadout)return false;
            // The first doctrine scan can land after the order was queued,
            // even before an option ID is available. This read is exclusively
            // for remembering the still-present 700 HP sergeant. Both the
            // transition check and the last read before writing reject pending.
            bool pending=slot.IsExecutionPending;
            bool queued=pending || slot.SlotState==UpgradeSlotState.Upgrading;
            if(queued && (!observeQueue || u.Identifier is not (TerminatorKit.Primary or TerminatorKit.Standard)))
                return false;
            if(slot.SlottedUpgrade==UpgradeOptionId.Invalid &&
               (slot.SlotState==UpgradeSlotState.Free || pending && slot.SlotState==UpgradeSlotState.Upgrading))
            {expected=TerminatorKit.Sergeant;continue;}
            if((!queued && slot.SlotState!=UpgradeSlotState.Installed) || slot.SlottedUpgrade==UpgradeOptionId.Invalid)return false;
            bool Selected(string option)=>b._upgradeSystem.TryGetUpgradeOptionId(side,option,out var key) &&
                key==slot.SlottedUpgrade;
            if(!Selected("upg_spm_terminator_assaultcannon") && !Selected("upg_spm_terminator_hvyflamer"))return false;
            var option=b._upgradeSystem.GetUpgradeOption(side,slot.SlottedUpgrade);
            if(option==null || option.ModelId!=slot.SlottedUpgrade || option.SlotTag!="equipment" ||
               option.Faction!=Faction.SpaceMarine || option.Data==null ||
               !UpgradeSimulationData.TryGetEntry(option.Identifier,out var registered) ||
               registered?.Pointer!=option.Data.Pointer)return false;
            expected=option.Identifier switch{
                "upg_spm_terminator_assaultcannon"=>TerminatorKit.CannonModel,
                "upg_spm_terminator_hvyflamer"=>TerminatorKit.FlamerModel,
                _=>null};
            if(expected==null)return false;
            if(queued)expected=TerminatorKit.Sergeant;
        }
        if(expected==null || u.Members is not {Count:>0 and <=5} members)return false;
        bool heavy=expected!=TerminatorKit.Sergeant;
        int specialist=0;
        for(int i=0;i<members.Count;i++)
        {
            var m=members[i];
            if(m==null || m.UnitEntityId!=id || m.EntityId<=0 || m.IsAttached || m.IsDead || m.IsDying)return false;
            if(m.Identifier==TerminatorKit.Bolt && m.MaxHealth==600)continue;
            if(specialist!=0 || m.Identifier!=expected || m.MaxHealth!=(heavy?600:700))return false;
            specialist=m.EntityId;
        }
        if(specialist==0)return false;
        var token=dm.StatsHandle.Entity._Identity_k__BackingField;
        result=new Loadout(id,(int)u.UnitId,(int)vet,dm.DamageModelId,token.Id,token.Generation,
            u.Identifier,specialist,heavy);
        return true;
    }

    private void RememberKit(DamageModel dm)
    {
        if(!ReadKit(dm,out var now,true))return;
        // The equipment list, model list, and health delta may be published on
        // different ticks. Keep the previous specialist until the delta arrives.
        if(terminators.TryGetValue(dm.EntityId,out var old) && old.Heavy!=now.Heavy &&
           old with {Specialist=now.Specialist,Heavy=now.Heavy}==now)return;
        terminators[dm.EntityId]=now;
    }

    private bool ChangedKit(DamageModel dm,int from,int expected,out Loadout now)
    {
        now=default;
        if(Math.Abs((long)from-expected)!=100 || !terminators.TryGetValue(dm.EntityId,out var prior) ||
           !ReadKit(dm,out now) || now.Heavy==prior.Heavy || now.Specialist==prior.Specialist ||
           from!=expected+(now.Heavy?-100:100))return false;
        return prior with {Specialist=now.Specialist,Heavy=now.Heavy}==now;
    }

    internal bool BreachRosterReady(DamageModel dm)=>ReadKit(dm,out _);

    internal bool PendingBreachSwap(DamageModel dm,int verifiedBase)=>
        verifiedBase==4500 && !HasGuard(dm.EntityId) &&
        Read(c.Battle._statsSystem,dm.StatsHandle,out var hp) && ChangedKit(dm,hp._baseMax,verifiedBase,out _);

    // Resize uses FinalizeHealthSystem; it does not derive a base value from a
    // displayed bar, remove veteran bonuses, change member HP or heal injuries.
    private State SettleSwap(DamageModel dm,int from,int expected,int target,bool commit,out string reason)
    {
        reason="awaiting verified Terminator loadout";
        if(!ChangedKit(dm,from,expected,out var now))return State.Waiting;
        var state=Resize(dm,from,target,commit,from>target,out reason,now);
        if(state==State.Changed)
        {
            terminators[dm.EntityId]=now;
            c.Log($"[Terminator] member swap unit={now.Entity} veteran={now.Vet} heavy={now.Heavy} base={from}->{target}");
        }
        return state;
    }

    internal State InspectBreach(DamageModel dm,int baseline,int target,bool commit,bool confirmed,out string reason)
    {
        var state=Inspect(dm,baseline,target,commit,out reason);
        if(!c.PrivateStats || baseline!=3600 || target!=4500 || HasGuard(dm.EntityId))return state;
        if(state is State.Applied or State.Eligible or State.Changed)
        {
            RememberKit(dm);
            return state;
        }
        if(state!=State.Unavailable || !Read(c.Battle._statsSystem,dm.StatsHandle,out var hp))return state;
        if(hp._baseMax is 3500 or 3700)
            return SettleSwap(dm,hp._baseMax,baseline,target,commit,out reason);
        if(confirmed && hp._baseMax is 4400 or 4600)
            return SettleSwap(dm,hp._baseMax,target,target,commit,out reason);
        return state;
    }
}
