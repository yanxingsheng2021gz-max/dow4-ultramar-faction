using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.Data;
using KingArt.ListWrapper;
using SimPart=KingArt.BattleLib.Data.AbstractSystemData;
using SimCatalog=KingArt.BattleLib.Data.AbstractSimulationData<KingArt.BattleLib.Data.UnitSimulationData>;
using UiCatalog=KingArt.Data.AbstractScriptableData<KingArt.Data.UnitData>;
using UnityObject=UnityEngine.Object;

namespace Ultramar;

internal static partial class V2Heroes
{
    private sealed record Publication(Hero Hero,UnitSimulationData Sim,UnitData Card);

    private static bool TryDonor(Hero hero,out UnitSimulationData sim,out UnitData card)
    {
        sim=null!;
        card=null!;
        return SimCatalog.TryGetEntry(hero.Donor,out sim) && sim!=null && sim.Identifier==hero.Donor &&
               sim.Faction==Faction.SpaceMarine && sim.IsHeroUnit && sim.SystemData!=null &&
               UiCatalog.TryGetData(hero.Donor,out card) && card!=null && card.Identifier==hero.Donor &&
               card.SimulationData?.Pointer==sim.Pointer && card.UnitySystemData!=null;
    }

    private enum Presence {Missing, Partial, Verified, Foreign}
    private static Presence Inspect(Publication item)
    {
        var id=item.Hero.Id;
        bool hasSim=SimCatalog.TryGetEntry(id,out var sim) && sim!=null;
        bool hasUi=UiCatalog.TryGetData(id,out var view) && view!=null;
        if(!hasSim && !hasUi)return Presence.Missing;
        if((hasSim && sim!.Pointer!=item.Sim.Pointer) || (hasUi && view!.Pointer!=item.Card.Pointer))return Presence.Foreign;
        if(!hasSim || !hasUi)return Presence.Partial;
        return sim!.Identifier==id && sim.IsHeroUnit && (int)sim.Faction==SideValue &&
               view!.Identifier==id && view.SimulationData?.Pointer==sim.Pointer && (int)view.Faction==SideValue
            ?Presence.Verified:Presence.Foreign;
    }
    private static bool Published(Publication item)=>Inspect(item)==Presence.Verified;

    private static void CheckSorted(string id,UnitSimulationData? expected)
    {
        var sorted=SimCatalog.SortedData.Writable;
        int found=0;
        for(int i=0;i<sorted.Count;i++)
        {
            var item=sorted[i];
            if(item==null || item.Identifier!=id)continue;
            if(expected==null || item.Pointer!=expected.Pointer || ++found>1)
                throw new InvalidOperationException("conflicting simulation index: "+id);
        }
        if(expected!=null && found!=1)throw new InvalidOperationException("missing simulation index: "+id);
    }

    private static void WithdrawSim(string id,UnitSimulationData ours)
    {
        if(SimCatalog.TryGetEntry(id,out var current) && current?.Pointer==ours.Pointer &&
           !SimCatalog.DataByName.Remove(id))throw new InvalidOperationException("cannot withdraw "+id);
        var sorted=SimCatalog.SortedData.Writable;
        for(int i=sorted.Count-1;i>=0;i--)if(sorted[i]?.Pointer==ours.Pointer)sorted.RemoveAt(i);
    }

    private static Publication Publish(Kit api,Hero hero,Stack<Action> undo)
    {
        string id=hero.Id;
        if(!TryDonor(hero,out var source,out var original) || SimCatalog.HasEntry(id) || UiCatalog.DataByName.ContainsKey(id))
            throw new InvalidOperationException("unavailable donor or occupied ID "+id);
        CheckSorted(id,null);
        CheckSorted(hero.Donor,source);
        var oldParts=source.SystemData;
        var oldViews=original.UnitySystemData;
        if(oldParts.Count is <1 or >64 || oldViews.Count is <1 or >64)
            throw new InvalidOperationException("unknown hero component layout");
        float upkeep=source.RequisitionUpkeep;
        var sim=(UnitSimulationData)api.Copy(source);
        var parts=new Il2CppSystem.Collections.Generic.List<SimPart>();
        var originToPrivate=new Dictionary<IntPtr,Il2CppObjectBase>();
        var indexes=new List<object>();
        for(int i=0;i<oldParts.Count;i++)
        {
            var part=oldParts[i];
            var own=api.Copy(part);
            originToPrivate.Add(part.Pointer,own);
            indexes.Add(api.Entry(hero,part,own,false));
            parts.Add(new SimPart(own.Pointer));
        }
        sim.SystemData=parts;
        sim.Faction=(Faction)SideValue;

        // Match by the actual simulation pointer, never by position. The two
        // stock commanders have different orders for HeroData and ReviverData.
        var views=new SystemDataList();
        var paired=new HashSet<IntPtr>();
        bool hasHero=false,hasReviver=false,hasUi=false,hasKit=false;
        for(int i=0;i<oldViews.Count;i++)
        {
            var input=oldViews[i];
            var view=api.Copy(input);
            var link=view.GetType().GetProperty("SimulationData");
            if(link?.CanWrite!=true || link.GetValue(view) is not Il2CppObjectBase originalPart ||
               !originToPrivate.TryGetValue(originalPart.Pointer,out var replacement) ||
               !paired.Add(originalPart.Pointer) || !link.PropertyType.IsInstanceOfType(replacement))
                throw new InvalidOperationException("cannot pair "+view.GetType().Name+" for "+id);
            link.SetValue(view,replacement);
            if(link.GetValue(view) is not Il2CppObjectBase copy || copy.Pointer!=replacement.Pointer ||
               link.GetValue(api.Real(input)) is not Il2CppObjectBase unchanged ||
               unchanged.Pointer!=originalPart.Pointer)
                throw new InvalidOperationException("component linkage changed on "+id);
            switch(view)
            {
                case HeroData data:
                    if(hasHero || !data.SimulationData.RevivingAllowed ||
                       !(data.SimulationData.ReviveTime>0) || !(data.SimulationData.ReviveRadius>0))
                        throw new InvalidOperationException("unsupported revive profile: "+id);
                    hasHero=true;
                    break;
                case ReviverData:
                    hasReviver=true;
                    break;
                case UIEntityData ui:
                    api.Localize(ui,hero);
                    hasUi=true;
                    break;
                case UpgradeSlotsData:
                    hasKit=true;
                    break;
            }
            indexes.Add(api.Entry(hero,input,view,true));
            views.Add(new IAbstractSystemData(view.Pointer));
        }
        if(!hasHero || !hasReviver || !hasUi || !hasKit)throw new InvalidOperationException("hero systems incomplete: "+id);

        var checkIndexes=api.Protect(hero,indexes);
        var instance=UnityObject.Instantiate((UnityObject)original);
        if(instance==null || instance.Pointer==original.Pointer)throw new InvalidOperationException("cannot create private card");
        undo.Push(()=>{if(instance!=null)UnityObject.Destroy(instance);});
        var card=instance.TryCast<UnitData>()??throw new InvalidOperationException("not a unit card");
        card.SimulationData=sim;
        card.UnitySystemData=views;
        card.Identifier=id;
        card.name=id;
        card.DisplayName=V2Status.Chinese?hero.Chinese:hero.English;
        card.hideFlags=UnityEngine.HideFlags.DontUnloadUnusedAsset;
        api.Prepare(sim,card,hero,undo);

        undo.Push(()=>{
            if(UiCatalog.TryGetData(id,out var active) && active?.Pointer==card.Pointer &&
               !UiCatalog.DataByName.Remove(id))throw new InvalidOperationException("cannot remove card "+id);
        });
        UiCatalog.DataByName.Add(id,card);
        api.PublishRows(indexes,parts.Count,undo);
        undo.Push(()=>WithdrawSim(id,sim));
        sim.Register(id);

        var publication=new Publication(hero,sim,card);
        if(!Published(publication) || !TryDonor(hero,out var originalSim,out var originalCard) ||
           originalSim.Pointer!=source.Pointer || originalCard.Pointer!=original.Pointer ||
           source.SystemData?.Pointer!=oldParts.Pointer || original.UnitySystemData?.Pointer!=oldViews.Pointer ||
           source.RequisitionUpkeep!=upkeep || sim.SystemData?.Pointer!=parts.Pointer ||
           card.UnitySystemData?.Pointer!=views.Pointer)
            throw new InvalidOperationException("hero publication ownership check failed: "+id);
        CheckSorted(id,sim);
        CheckSorted(hero.Donor,source);
        api.VerifyRows(indexes);
        checkIndexes();
        return publication;
    }
}
