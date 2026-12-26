using System;
using System.Text;
using KingArt.BattleLib;
using KingArt.BattleLib.Conditions;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Upgrades;
using UnityEngine;

namespace Ultramar;

internal sealed partial class RankPanel
{
    static partial void ObserveSelected(RankPanel panel,int id,BattleSlotId side,string identifier,PromotionRule rule);

    // Query simulation options, not the HUD's optional/stale display mirror.
    // References: obuw's UpgradeAvailable / AutoUpgrade, DawnOfWarIV.
    // This lookup never registers an option, pays costs or issues an order.
    private Row NativeRow(BattleView view,int id,BattleSlotId side,PromotionRule p,string identifier)
    {
        int rank=-1;
        Row Stop(State s,string reason)
        {
            Once($"native:{id}:{p.Id}:{s}:{reason}",$"native {p.Id} unit={id} side={(int)side} {s}: {reason}");
            return new Row(id,side,p,s,Rank:rank);
        }
        Row Missing(UpgradeSystem system,string cause,bool hasOwner)
        {
            // Distinguish an absent *player* registration from a registered
            // model missing on just this unit. No TryGetOrAdd or repair here.
            try
            {
                if(!system.TryGetUpgradeOptionId(side,p.Id,out var registered))
                    return Stop(State.Missing,cause+"; no model registered for side");
                string has=hasOwner && registered!=UpgradeOptionId.Invalid
                    ? system.HasUpgradeOption(id,registered).ToString() : "unknown";
                return Stop(State.Missing,$"{cause}; sideModel={(int)registered}, entityHasOption={has}");
            }
            catch(Exception detail)
            {
                return Stop(State.Missing,cause+"; registry read unavailable: "+detail.GetBaseException().Message);
            }
        }
        string phase="battle";
        try
        {
            if(Battle.Instance?.Pointer!=context.Battle.Pointer)
                return Stop(State.Missing,"battle pointer changed");
            // Native equipment conversion may briefly destroy the upgrade
            // owner. Observe only our own receipt; never cancel an equipment order.
            phase="promotion transfer";
            string? receipt=Promotions.TransferStatus(context,id,side,p.Id,identifier);
            if(p.MinLevel>0)rank=Promotions.RankFor(context,id,side,p);
            if(receipt!=null)
            {
                State? state=receipt switch {
                    "training"=>State.Training, "checking"=>State.Checking,
                    "increased"=>State.Installed, "unverified"=>State.Unverified, _=>null
                };
                if(state.HasValue)
                {
                    if(p.Unique && uniquePending.Entity==id)uniquePending=default;
                    return Stop(state.Value,"transfer="+receipt);
                }
            }
            if(p.Requires!="" && Promotions.TransferStatus(context,id,side,p.Requires,identifier)!="increased")
                return Stop(State.Locked,"previous promotion not verified");
            if(p.MinLevel>0 && rank<p.MinLevel)
                return Stop(State.Level,"needs veterancy "+p.MinLevel);
            if(p.Unique && (Promotions.UniqueBusy(context,id,p) ||
                (uniquePending.Rule==p.Id && uniquePending.Entity!=id && Time.unscaledTime-uniquePending.When<1.25f)))
                return Stop(State.Occupied,"unique promotion already committed");
            phase="native equipment";
            var sys=Battle.UpgradeSystem;
            if(sys==null)return Stop(State.Missing,"no native UpgradeSystem");
            if(!sys.TryGetEntityUpgrades(id,out var owner) || owner==null)
                return Missing(sys,"no native EntityUpgrades",false);
            if(owner.EntityId!=id || owner.BattleSlotId!=side)
                return Stop(State.Missing,$"native owner={owner.EntityId}/{(int)owner.BattleSlotId} mismatch");
            var slots=owner.UpgradeSlots;
            if(slots==null || slots.Length is <1 or >64)
                return Missing(sys,$"native slot count={slots?.Length??-1}",true);
            phase="slot scan";
            var trace=new StringBuilder();
            EntityUpgradeSlot? target=null;
            UpgradeOptionModel? option=null;
            var modelId=UpgradeOptionId.Invalid;
            string expectedTag="um_"+p.Id;
            int matchingTags=0,matchingOptions=0;
            for(int i=0;i<slots.Length;i++)
            {
                var slot=slots[i];
                if(slot==null){trace.Append($" [{i} null]");continue;}
                var options=slot.UpgradeOptions;
                int size=options?.Count??0;
                trace.Append($" [{i} id={slot.Id} tag={slot.SlotTag} {slot.SlotType}/{slot.SlotState} active={(int)slot.SlottedUpgrade} opts={size}:");
                if(slot.SlotTag==expectedTag)
                {
                    matchingTags++;
                    target=slot;
                }
                if(size is <0 or >64)return Stop(State.Missing,"unexpected option count: "+size);
                for(int k=0;k<size;k++)
                {
                    var key=options![k];
                    if((int)key<0){trace.Append($" {(int)key}:invalid");continue;}
                    var candidate=sys.GetUpgradeOption(side,key);
                    if(candidate==null){trace.Append($" {(int)key}:null");continue;}
                    string name=candidate.Identifier;
                    trace.Append($" {(int)key}:{name}({candidate.Status})");
                    if(name!=p.Id)continue;
                    matchingOptions++;
                    if(slot.SlotTag!=expectedTag)continue;
                    modelId=key;
                    option=candidate;
                }
                trace.Append(']');
            }
            string summary=trace.ToString();
            Once($"native-list:{id}:{summary}",$"native slots unit={id} side={(int)side} expected={p.Id}:{summary}");
            if(matchingTags!=1 || target==null)
                return Missing(sys,$"found {matchingTags} slots for tag {expectedTag}; matching options={matchingOptions}",true);
            if(target.Id<0 || target.SlotType!=UpgradeSlotType.Single)
                return Stop(State.Locked,$"unexpected slot id/type {target.Id}/{target.SlotType}");
            if(target.SlotState==UpgradeSlotState.Installed &&
                (target._installedUpgradeIdentifier==p.Id || (option!=null && target.SlottedUpgrade==modelId) ||
                 sys.TryGetUpgradeOptionId(side,p.Id,out var bound) && bound!=UpgradeOptionId.Invalid && target.SlottedUpgrade==bound))
            {
                var proof=Promotions.ResultFor(context,id,p.Id);
                var status=proof switch {"increased"=>State.Installed,"checking"=>State.Checking,_=>State.Unverified};
                return Stop(status,$"installed on slot {target.Id}; health={proof??"no receipt"}");
            }
            if(target.SlotState==UpgradeSlotState.Upgrading || target.IsExecutionPending)
                return Stop(State.Training,$"slot {target.Id} in progress");
            if(Promotions.PaidBefore(context,id,p.Id))
                return Stop(State.Paid,"previously confirmed promotion; no second purchase");
            if(target.SlotState!=UpgradeSlotState.Free || target.IsSlotted() || target.IsImmutable())
                return Stop(State.Locked,"slot occupied or immutable");
            if(matchingOptions!=1 || option==null)
                return Missing(sys,$"slot {target.Id} missing or ambiguous identifier; matches={matchingOptions}",true);
            if(option.ModelId!=modelId || !FactionScope.IsTarget(option.Faction) || option.SlotTag!=target.SlotTag)
                return Stop(State.Locked,$"model mismatch {(int)modelId}/{(int)option.ModelId} {option.Faction} tag={option.SlotTag}");
            if(option.Status==UpgradeOptionModel.UpgradeOptionStatus.Hidden)
                return Stop(State.Hidden,"option status=Hidden");
            if(option.Status!=UpgradeOptionModel.UpgradeOptionStatus.Visible)
                return Stop(State.Locked,"option status="+option.Status);

            phase="native conditions";
            // All of our upgrades require an owning side's tier-II
            // building. Invalid/unregistered IDs cannot be treated as free.
            var conditions=owner.UpgradeOptionIdToConditionId;
            if(conditions==null || !conditions.TryGetValue(modelId,out var conditionId) ||
                conditionId==ConditionsModelId.Invalid)
                return Stop(State.Locked,$"no registered conditions for option {(int)modelId}");
            if(Battle.ConditionSystem==null || !Battle.ConditionSystem.IsConditionValid(conditionId))
                return Stop(State.Requirement,$"conditions {(int)conditionId} false; check {p.Gate} and retreat");
            if(!target.IsValidForStartUpgrade(StartUpgradeType.Install,option.SlotTag))
                return Stop(State.Locked,"slot not valid for install");
            if(!owner.IsAvailableUpgradeOption(target,option,out var reason))
                return Stop(State.Locked,"option unavailable: "+reason);
            if(!option.IsExecutable(id,target.Id))return Stop(State.Locked,"native effect not executable");

            phase="native price";
            var quote=new ModifiedResourceCostSet();
            sys.GetUpgradeCost(side,modelId,quote);
            var costs=quote.ToArray();
            if(costs==null || costs.Length!=2)
                return Stop(State.Locked,$"expected two resource costs, got {costs?.Length??-1}");
            var wallet=view.ResourceSystemActor;
            if(wallet==null)return Stop(State.Locked,"resource actor missing");
            float req=0,power=0;
            for(int i=0;i<costs.Length;i++)
            {
                var fee=costs[i];
                if(!float.IsFinite(fee.Amount) || fee.Amount<=0)return Stop(State.Locked,"invalid native price");
                if(fee.TypeOfResource==ResourceType.Requisition)req+=fee.Amount;
                else if(fee.TypeOfResource==ResourceType.Power)power+=fee.Amount;
                else return Stop(State.Locked,"unexpected currency: "+fee.TypeOfResource);
            }
            if(req!=p.Req || power!=p.Power)
                return Stop(State.Locked,$"price mismatch native={req}/{power} expected={p.Req}/{p.Power}");
            phase="available funds";
            var stockR=wallet.GetResource(side,ResourceType.Requisition);
            var stockP=wallet.GetResource(side,ResourceType.Power);
            if(!float.IsFinite(stockR)||!float.IsFinite(stockP)||stockR<req||stockP<power)
                return Stop(State.Funds,$"need {req}/{power}");
            if(orderTimes.TryGetValue((id,p.Id),out float prior) && Time.unscaledTime-prior<1.25f)
                return Stop(State.Pending,"awaiting game");
            if(!Promotions.CanPrepare(context,id,side,p))
                return Stop(State.Preflight,"health preflight not ready");
            Once($"allowed:{id}:{p.Id}:{target.Id}:{(int)modelId}",
                $"native ready: {p.Id} unit={id} slot={target.Id} option={(int)modelId} condition={(int)conditionId} price={req}/{power}");
            return new Row(id,side,p,State.Ready,modelId,target.Id,rank);
        }
        catch(Exception error)
        {
            return Stop(State.Missing,phase+": "+error.GetBaseException().Message);
        }
    }
}
