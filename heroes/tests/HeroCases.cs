#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DoW4.ModKit.Data;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Conditions;
using KingArt.Data;
using Strings=Il2CppSystem.Collections.Generic.List<string>;

namespace Ultramar;

public static class HeroCases
{
    private const string Hq="bdg_um_hq_s1",OriginalHq="bdg_spm_hq_s1";
    private const string Pack=@"C:\Fixture\BepInEx\plugins\DoW4.ModKit.Packs\Ultramarines\ultramarines.modkit.json";
    private static readonly string[] Donors={"unit_spm_termcptuniq_default","unit_spm_chflibruniq_default"};
    private static readonly string[] Heroes={"unit_um_calgar","unit_um_tigurius"};
    private static readonly string[] StockOnly={"unit_spm_phoboscptuniq_default","unit_spm_chaplainuniq_default"};
    private static readonly string[] Removed={"unit_um_vanguard_captain","unit_um_bike_chaplain"};
    private static int BaseCount=>Donors.Length+StockOnly.Length;
    private static int ActiveCount=>BaseCount+Heroes.Length;
    private static int tests;
    private static readonly List<string> Messages=new();
    private static void Check(bool ok,string label)
    {
        tests++;
        if(!ok)throw new InvalidOperationException("Hero harness: "+label);
    }
    private static void Seed()
    {
        UnitData.DataByName.Clear();
        UnitSimulationData.DataByName.Clear();UnitSimulationData.SortedData.Writable.Clear();
        StructureData.DataByName.Clear();
        ComponentEntry.Display.Clear();ComponentEntry.ThrowFor=null;
        V2Kit.Ready=true;V2Kit.Loading=true;
        var hq=new StructureData{Identifier=OriginalHq};
        StructureData.DataByName[OriginalHq]=hq;
        int index=0;
        foreach(string id in Donors.Concat(StockOnly))
        {
            var rule=index<Heroes.Length?V2Status.Profile.Match(id):null;
            var sim=new UnitSimulationData{RequisitionUpkeep=rule?.BaseUpkeep??51};
            var ui=new UnitData{SimulationData=sim,Identifier=id,DisplayName=id};
            var parts=new Il2CppObjectBase[]{new HeroData(),new ReviverData(),new UIEntityData(),
                       new UpgradeSlotsData(),new PassivePart(),new PassivePart()};
            foreach(var part in parts)
                sim.SystemData.Add((AbstractSystemData)part.GetType().GetProperty("SimulationData").GetValue(part));
            for(int n=0;n<parts.Length;n++)ui.UnitySystemData.Add(new IAbstractSystemData(parts[(n+index)%parts.Length].Pointer));
            sim.Register(id);
            UnitData.DataByName[id]=ui;
            var cost=new UnitBuildOptionSimulationData{
                OwnerIdentifier=OriginalHq,UnitIdentifier=id,Cost=rule?.BaseReq??999,Conditions=new Il2CppReferenceArray<AbstractConditionData>(2)};
            var row=new UnitBuildOptionData{SimulationData=cost,Unit=ui,Id=id};
            var gate=new IsHeroUnspawnedSimulationData{UnitIdentifier=id};
            var research=new HasResearchFulfilledConfigSimulationData{Inverse=true};
            var labels=new AbstractConditionConfigData[]{new IsHeroUnspawnedConditionData{HeroUnit=ui,SimulationData=gate},
                               new HasResearchFulfilledConfigData{SimulationData=research}};
            for(int n=0;n<2;n++)
            {
                var label=labels[(n+index)%2];
                row.Conditions._list.Add(label);
                cost.Conditions[n]=label.AbstractSimulationData;
            }
            hq.UnitySystemData.Add(new IAbstractSystemData(row.Pointer));
            index++;
        }
    }

    private static Harmony Install()
    {
        var h=new Harmony();
        var asm=typeof(HeroCases).Assembly;
        Messages.Clear();
        V2Heroes.Install(asm,h,Messages.Add,_=>{});
        V2Titles.Install(h,_=>{},msg=>throw new InvalidOperationException(msg));
        Check(h.Hooks.Count==5 && !h.Hooks.ContainsKey("Prepare") && !h.Hooks.ContainsKey("DeclaresUnit"),"managed bindings");
        Check(h.Hooks["LocalizeString"].after.Contains("dow4.modkit.texts"),"ModKit postfix ordering");
        return h;
    }
    private static string[] Select(Harmony h,int faction=7,string id="ultramarines",params string[] arr){
        object[] args={(Faction)faction,arr,id};
        h.Run("MakeSelectable",args);
        return ((IEnumerable<string>)args[1]).ToArray();
    }
    private static string Localize(Harmony h,string key,string original="stock"){
        object[] args={key,original};
        h.Run("LocalizeString",args);
        return (string)args[1];
    }
    private static bool Has(Harmony h,string key){
        object[] args={key,false};
        h.Run("HasKey",args);
        return (bool)args[1];
    }
    private static bool Offered(Harmony h,int side=7){
        object[] args={(Faction)side,null,true};
        h.Run("Preflight",args);
        return (bool)args[2];
    }
    public static string Run(string profile,string pack,string chinese)
    {
        tests=0;
        V2Status.Profile=JsonSerializer.Deserialize<Rules>(profile);
        using var parsed=JsonDocument.Parse(pack);
        var declarations=parsed.RootElement.GetProperty("ops").EnumerateArray().ToArray();
        var faction=declarations.Single(x=>x.GetProperty("op").GetString()=="addFaction");
        Check(faction.GetProperty("value").GetInt32()==7 &&
              faction.GetProperty("heroes").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(Heroes),"declared IDs");
        Check(!declarations.Any(x=>x.GetProperty("op").GetString()=="cloneUnit" &&
              Heroes.Contains(x.GetProperty("unit").GetString())),"no ordinary hero clones");
        Check(!declarations.Any(x=>x.GetProperty("op").GetString() is "setRecruits" or "cloneUnit" or "cloneResearch"),
            "the simulator must provide native recruits and technology");
        var en=declarations.Single(x=>x.GetProperty("op").GetString()=="setText").GetProperty("texts").Deserialize<Dictionary<string,string>>();
        var zh=JsonSerializer.Deserialize<Dictionary<string,string>>(chinese);
        foreach(string removed in Removed){
            Check(!en.Keys.Concat(zh.Keys).Any(k=>k.StartsWith(removed+"_")),"no translated or stale key "+removed);
            Check(!V2Status.Profile.Units.Any(r=>r.Id==removed),"no obsolete rule "+removed);
            Check(!pack.Contains(removed),"no obsolete pack reference "+removed);
        }
        en["faction_7_name"]="Ultramarines";zh["faction_7_name"]="极限战士";
        V2Status.EnglishTitles=en;V2Status.ChineseTitles=zh;
        foreach(bool tune in new[]{true,false})
        {
            V2Status.Profile.EnableEconomy=tune;
            V2Status.Chinese=false;
            Seed();
            var h=Install();
            Check(Select(h,1).Length==0 && Select(h,7,"unrelated").Length==0,"not our pack");
            Check(Select(h,7,"ultramarines","unit_other").Single()=="unit_other","foreign provider");
            V2Kit.Loading=false;
            Check(Select(h).Length==0,"loading scope required");
            V2Kit.Loading=true;
            Check(Select(h).SequenceEqual(Heroes),"menu declaration");
            V2Kit.Loading=false;
            V2Kit.Ready=false;
            V2Heroes.Tick();
            Check(!V2Heroes.Ready && UnitData.DataByName.Count==BaseCount && !Has(h,"faction_7_name"),"inactive framework");
            V2Kit.Ready=true;
            Check(!Offered(h) && Offered(h,1),"incomplete private menu veto");
            V2Heroes.Tick();
            Check(V2Heroes.Ready && UnitData.DataByName.Count==ActiveCount && UnitSimulationData.SortedData.Writable.Count==ActiveCount,"two private cards");
            foreach(string id in Removed)
                Check(!UnitData.DataByName.ContainsKey(id) && !UnitSimulationData.HasEntry(id) && !Has(h,id+"_name"),
                    "no removed private commander registered: "+id);
            foreach(string id in StockOnly)
                Check(UnitData.DataByName[id].Faction==Faction.SpaceMarine && UnitSimulationData.DataByName[id].RequisitionUpkeep==51,
                    "untouched remaining stock commander "+id);
            Check(Offered(h) && Offered(h,1),"lobby cards ready without patching recruitment");
            var scenario=new ScenarioConfig();
            var names=new Strings();
            for(int i=0;i<Heroes.Length;i++){
                var id=Heroes[i];names.Add(id);
                var stock=UnitData.DataByName[Donors[i]];
                var card=UnitData.DataByName[id];
                var p=V2Status.Profile.Match(Donors[i]);
                Check(card!=stock && (int)card.Faction==7 && card.SimulationData.IsHeroUnit && stock.Faction==Faction.SpaceMarine,
                    "private hero faction and identity "+id);
                Check(card.SimulationData.RequisitionUpkeep==p.BaseUpkeep &&
                    stock.SimulationData.RequisitionUpkeep==p.BaseUpkeep,"upkeep");
                for(int k=0;k<6;k++){
                    var part=card.SimulationData.SystemData[k].TryCast<AbstractSystemData>();
                    Check(part.OwnerIdentifier==id && part.Pointer!=stock.SimulationData.SystemData[k].Pointer &&
                         stock.SimulationData.SystemData[k].OwnerIdentifier==Donors[i],"paired component ownership");
                    var v=card.UnitySystemData[k];
                    Check(v.Pointer!=stock.UnitySystemData[k].Pointer,"private presentation part");
                }
                var health=card.SimulationData.SystemData[0].TryCast<HeroSimulationData>();
                Check(health.RevivingAllowed && health.ReviveRadius==10 && health.ReviveTime==10,"revive profile");
                Check(V2Heroes.SourceOf(id)==Donors[i] && V2Heroes.PrivateId(Donors[i])==id,"two-way card identity");
            }
            var vanilla=new Strings();
            var four=Donors.Concat(StockOnly).ToArray();
            foreach(var id in four)vanilla.Add(id);
            scenario.FactionsAvailableHeroes[Faction.SpaceMarine]=vanilla;
            scenario.FactionsAvailableHeroes[(Faction)7]=names;
            h.Run("EnsureHeroes",scenario,new Factions.Rule());
            Check(names.Count==Heroes.Length,"native picker owns its table");
            Check(scenario.FactionsAvailableHeroes[Faction.SpaceMarine]==vanilla &&
                vanilla.Count==four.Length && Enumerable.Range(0,four.Length).All(i=>vanilla[i]==four[i]),
                "native Space Marine roster must retain all four options in order");
            h.Run("EnsureHeroes",scenario,new Factions.Rule());
            Check(Messages.Count(m=>m.Contains("UM=2/2 SM=4/4 rows=4 mask=15"))==1,"single readback of complete stock table");
            var odd=new Strings();
            foreach(var id in new[]{four[0],four[0],four[2],four[3]})odd.Add(id);
            scenario.FactionsAvailableHeroes[Faction.SpaceMarine]=odd;
            h.Run("EnsureHeroes",scenario,new Factions.Rule());
            Check(Messages.Any(m=>m.Contains("UM=2/2 SM=3/4 rows=4 mask=13")) &&
                scenario.FactionsAvailableHeroes[Faction.SpaceMarine]==odd && odd[1]==four[0],
                "incomplete scenario is reported without modifying its table");
            scenario.FactionsAvailableHeroes.Remove(Faction.SpaceMarine);
            h.Run("EnsureHeroes",scenario,new Factions.Rule());
            Check(Messages.Any(m=>m.Contains("UM=2/2 SM=absent")) && !scenario.FactionsAvailableHeroes.ContainsKey(Faction.SpaceMarine),
                "no invention of a missing stock table");
            scenario.FactionsAvailableHeroes[Faction.SpaceMarine]=vanilla;
            Check(StructureData.DataByName[OriginalHq].UnitySystemData.Count==4,"stock HQ untouched");
            if(tune)SkillCases.Run(Check);
            foreach(var row in en){
                V2Status.Chinese=false;
                Check(Localize(h,row.Key)==row.Value && Has(h,row.Key),"English "+row.Key);
                V2Status.Chinese=true;
                Check(Localize(h,row.Key,row.Value)==zh[row.Key],"Chinese "+row.Key);
            }
            foreach(string key in new[]{"unit_spm_termcptuniq_default_name","faction_6_name","unit_um_unknown_name",
                "unit_um_calgar_name_extra","upg_um_line_name","UM_PROMOTION_upg_um_line_NAME","unit_ba_name","",null})
                Check(!Has(h,key) && Localize(h,key)=="stock","unrelated locale "+key);
            var originals=Donors.Select(id=>UnitData.DataByName[id].DisplayName).ToArray();
            for(int n=0;n<24;n++)
            {
                V2Status.Chinese=(n&1)==0;
                V2Heroes.Tick();
                foreach(string id in Heroes)
                    Check(UnitData.DataByName[id].DisplayName==(V2Status.Chinese?zh:en)[id+"_name"],
                        "private hero name should not wait for the one-second registration poll");
                Check(originals.SequenceEqual(Donors.Select(id=>UnitData.DataByName[id].DisplayName)),
                    "manual language change modified the stock commanders");
            }
            var oldCard=UnitData.DataByName[Heroes[0]];
            for(int cycle=0;cycle<3;cycle++){
                V2Heroes.Tick();
                Check(Offered(h) && UnitData.DataByName[Heroes[0]]==oldCard && UnitData.DataByName.Count==ActiveCount,
                    "next battle must not duplicate or orphan cards");
            }
            UnitData.DataByName.Remove(Heroes[0]);
            Check(!V2Heroes.EnsureRegistered() && !V2Heroes.Ready && !Offered(h),"temporary missing card");
            Check(!V2Heroes.EnsureRegistered() && UnitData.DataByName.Count==ActiveCount-1 &&
                UnitSimulationData.DataByName.Count==ActiveCount,"no duplicate on transient readback");
            UnitData.DataByName[Heroes[0]]=oldCard;
            Check(V2Heroes.EnsureRegistered() && Offered(h) && UnitData.DataByName[Heroes[0]]==oldCard,"same set restored");
            foreach(var id in Heroes){UnitData.DataByName.Remove(id);UnitSimulationData.DataByName.Remove(id);}
            Check(V2Heroes.EnsureRegistered() && UnitData.DataByName[Heroes[0]]!=oldCard &&
                UnitData.DataByName.Count==ActiveCount && UnitSimulationData.SortedData.Writable.Count==ActiveCount,
                "fresh table after full data reload");
            Check(Offered(h),"renewed lobby registry");
            V2Heroes.Stop();V2Titles.Stop();
            Check(!V2Heroes.Ready && !Has(h,"faction_7_name") && UnitData.DataByName.Count==BaseCount &&
                UnitSimulationData.DataByName.Count==BaseCount && UnitSimulationData.SortedData.Writable.Count==BaseCount &&
                ComponentEntry.Display.Count==0,"clean rollback");
        }
        foreach(string fault in new[]{"missing","bad-hero","foreign","partial","replaced"})
        {
            Seed();
            var h=Install();
            Select(h);
            if(fault=="foreign")UnitData.DataByName.Add(Heroes[^1],new UnitData());
            if(fault=="partial")ComponentEntry.ThrowFor=Heroes[^1];
            if(fault=="bad-hero")UnitData.DataByName[Donors[1]].SimulationData.SystemData[0].TryCast<HeroSimulationData>().RevivingAllowed=false;
            if(fault=="missing")UnitData.DataByName.Remove(Donors[1]);
            V2Heroes.Tick();
            if(fault=="replaced"){
                UnitData.DataByName[Heroes[0]]=new UnitData{Identifier="foreign"};
                Check(!V2Heroes.EnsureRegistered(),"replaced registry entry");
            }else Check(!Offered(h),"unverified hero HQ should not be published: "+fault);
            V2Heroes.Stop();V2Titles.Stop();
            Check(ComponentEntry.Display.Count==0 && UnitSimulationData.DataByName.Count==BaseCount &&
                UnitSimulationData.SortedData.Writable.Count==BaseCount,"fault cleanup: "+fault);
            if(fault=="foreign")Check(UnitData.DataByName.ContainsKey(Heroes[^1]),"preserve foreign preexisting card");
            if(fault=="replaced")Check(UnitData.DataByName[Heroes[0]].Identifier=="foreign","preserve foreign replacement");
        }
        return $"Hero/locale: {tests} managed assertions, {Heroes.Length} private heroes, stock HQ preserved, 5 fault cases; no game runtime.";
    }
}
