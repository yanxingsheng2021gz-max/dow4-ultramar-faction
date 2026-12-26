using System;
using System.Linq;
using System.IO;
using System.Text.Json.Nodes;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
namespace Ultramar;
public static class StatusChecks
{
    public static string Run(string path,string profile,string zh)
    {
        int count=0;
        void Check(bool ok,string what){if(!ok)throw new Exception(what);count++;}
        var rules=Rules.Read(profile);
        var pack=V2Pack.Read(path,V2Pack.Digest(path));
        V2Status.BindRoster(rules,pack,zh);
        Check(!V2Status.PackReady && !V2Status.PublishedRoster(),"unarmed access");
        var wiring=new HarmonyLib.Harmony();
        V2Status.Install(wiring,_=>{},message=>throw new Exception(message));
        Check(wiring.Hooks==0 && V2AiSlots.Installed==1 && V2Heroes.Installed==1,"expected one callback of each kind");
        V2Kit.Ready=V2Heroes.Ready=true;
        Check(V2Status.PackReady && V2Status.HeroesReady && V2Status.PublishedRoster(),"positive registration");
        Check(V2Status.ConquestMode()==0,"no Conquest installed in test process");
        Check(V2Status.FactionValue==7 && rules.UltramarinesFactionId==7 && !rules.ApplyToVanillaSpaceMarines,"slot");
        Check(FactionScope.IsTarget(Faction.SpaceMarine) && !FactionScope.IsTarget(null) &&
              !FactionScope.IsTarget(Faction.Ultramarines),"lobby faction is never a battle template");
        foreach(var id in new[]{"unit_um_calgar","unit_um_tigurius"})
        {
            string donor=V2Status.SourceOf(id)!;
            Check(donor.StartsWith("unit_spm_") && V2Heroes.PrivateId(donor)==id,"card roundtrip "+id);
            foreach(var suffix in new[]{"name","role","description"})
            {
                string key=id+"_"+suffix;
                Check(V2Status.EnglishTitles.ContainsKey(key) && V2Status.ChineseTitles.ContainsKey(key),"both labels "+key);
                Check(!V2Status.EnglishTitles.ContainsKey(donor+"_"+suffix),"original label not ours");
            }
            Check(rules.Match(id)==null && rules.Match(donor)!=null,"only stock keys during play");
        }
        Check(ReferenceEquals(rules.Match("unit_spm_repulsorexec_plasmainci_default"),rules.Match("unit_spm_repulsorexec_lasdestroyer")),"laser lineage");
        Check(ReferenceEquals(rules.Match("unit_spm_asintercessor_chainswd_default"),rules.Match("unit_spm_asintjumppack_jump")),"jump lineage");
        Check(rules.Match("unit_spm_chaplainuniq_default")==null && rules.Match("unit_spm_phoboscptuniq_default")==null,"stock-only heroes excluded");
        UnitSimulationData.Live.Faction=Faction.Ultramarines;
        Check(!V2Status.PublishedRoster(),"wrong squad ownership");
        UnitSimulationData.Live.Faction=Faction.SpaceMarine;
        StructureSimulationData.Live.Faction=Faction.Other;
        Check(!V2Status.PublishedRoster(),"wrong building ownership");
        StructureSimulationData.Live.Faction=Faction.SpaceMarine;
        var messages=new System.Collections.Generic.List<string>();
        for(int j=0;j<3;j++)
        {
            var b=new Battle();
            foreach(var veto in new[]{0,1}){
                var blocked=new Context(b,rules,new HarmonyLib.Harmony(),messages.Add,messages.Add){ChapterSlot=veto,Conquest=veto!=0};
                try{V2Status.StartBattle(blocked);throw new Exception("missing receipt/campaign");}catch(InvalidOperationException){}
                Check(blocked.Count==0 && V2Status.ActiveBattle==null,"no activation in excluded mode");
            }
            var c=new Context(b,rules,new HarmonyLib.Harmony(),messages.Add,messages.Add){
                ChapterSlot=j+1,ChapterHero=j==1?"unit_spm_termcptuniq_default":j==2?"unit_spm_chflibruniq_default":""};
            Check(V2Status.ActiveBattle==null && !c.PrivateStats,"start clean");
            b._isMultiplayerGame=true;
            try{V2Status.StartBattle(c);throw new Exception("activated online");}catch(InvalidOperationException){}
            b._isMultiplayerGame=false;
            Check(c.Count==0 && V2Status.ActiveBattle==null,"online activation side effect");
            V2Status.StartBattle(c);
            Check(c.PrivateStats && V2Status.ActiveBattle==b,"wrong live identity");
            Check(c.FirstGuard(721)==(j==1) && c.GuardReserved(722)==(j==1) && !c.FirstGuard(722),"Calgar only");
            Check(MacraggeGuard.Begins==(j==0?0:1),"no additional guard registration");
            if(j==1){
                Promotions.Paid=true;
                Check(!c.FirstGuard(721) && c.GuardReserved(721),"never combine with a late paid receipt");
                Promotions.Paid=false;Promotions.Installed=true;
                Check(!c.FirstGuard(721) && c.GuardReserved(721),"never combine with an installed Victrix slot");
                Promotions.Installed=false;
                Check(c.FirstGuard(721),"guard identity without a competing claim");
            }
            foreach(var rule in rules.Units)
            {
                Check(c.Baseline(rule.Id,rule.BaseHp)==rule.Hp,"health "+rule.Id);
                Check(c.Baseline(rule.Id,rule.Hp)==rule.Hp,"no double HP "+rule.Id);
                Check(c.Baseline("unit_spm_phoboscptuniq_default",rule.BaseHp)==rule.BaseHp,"health escaped");
                Check(c.PersonalWeapon("unit_spm_phoboscptuniq_default",false)==1,"buff escaped");
            }
            Check(c.Baseline("unit_spm_asintjumppack_jump",2000)==2000,"pack HP retained");
            foreach(var p in rules.Promotions)
            {
                var unit=rules.Match(p.Unit)!;
                var scale=Promotions.GetBoost(p,unit,c.Baseline(unit.Id,unit.BaseHp),c.ReadChannel(unit,false),c.ReadChannel(unit,true));
                Check(Promotions.GateId(p.Gate) is "bdg_spm_production1_s2" or "bdg_spm_production2_s2" or "bdg_spm_production3_s2","private gate "+p.Id);
                Check(Math.Abs(unit.Hp*(1+scale.Hp)-p.Hp)<.01f,"paid HP "+p.Id);
                if(unit.BaseRanged>0)
                    Check(Math.Abs(unit.BaseRanged*c.PersonalWeapon(unit.Id,false)*(1+scale.Ranged)-Math.Max(p.Ranged,unit.Ranged))<.02f,"ranged "+p.Id);
                if(unit.BaseMelee>0)
                    Check(Math.Abs(unit.BaseMelee*c.PersonalWeapon(unit.Id,true)*(1+scale.Melee)-Math.Max(p.Melee,unit.Melee))<.02f,"melee "+p.Id);
            }
            c.Restore();
            Check(!c.FirstGuard(721) && !c.GuardReserved(721),"guard ticket cleared");
            Check(!c.PrivateStats && V2Status.ActiveBattle==null && c.Count==0 && !c.RollbackFailed,"incomplete teardown");
        }
        var bad=JsonNode.Parse(zh)!.AsObject();
        bad["unit_spm_intercessor_boltrifle_default_name"]="wrong";
        bool refused=false;
        try{V2Status.BindRoster(rules,pack,bad.ToJsonString());}catch(InvalidDataException){refused=true;}
        Check(refused && !V2Status.ChineseTitles.ContainsKey("unit_spm_intercessor_boltrifle_default_name"),"stock label accepted");
        V2Status.Stop();
        Check(!V2Status.PackReady && !V2Status.HeroesReady && V2Status.Profile==null && V2Status.EnglishTitles.Count==0,"shutdown");
        return "PASS "+count+" private faction/identity, 2 heroes, 3 clean lifecycles and gated promotion checks.";
    }
}
