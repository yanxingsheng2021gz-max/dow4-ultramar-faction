using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.GameLib;

namespace Ultramar;

// Exercise the production gate, not Unity. The historical slot layout is 0=world,
// 1=neutral, then 1..N as BattleSlotIds. Human operator IDs are not slot indices.
public static class ReplayHost
{
    public static string Run(string data)
    {
        var report=new List<string>();
        var info=new List<string>();
        var rules=Rules.Read(data);
        Host.Install(rules,info.Add,info.Add);
        Host.Views();
        void Invoke(string name,params object[] args)=>
            typeof(Host).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,args);
        try
        {
            foreach(var shape in new[]{"stock","none","skirmish","ai-only","two-players","foreign-owner","missing-operators","ai-operators-only",
                "duplicate-op","duplicate-slot","duplicate-owner","wrong-mode","live-owner-swap","reversed","network","old-save",
                "conquest","stock-with-blue","no-receipt","late-operators","swapped-hero","wrong-lobby-id","copied","reused",
                "late-choice","no-commander","foreign-hero","vanilla-blue-start","both-commanders","lobby-reset",
                "reconstructed","reconstructed-foreign","reconstructed-team"})
            {
                int ran=0,denied=0,unchanged=0;
                foreach(int size in new[]{2,4,6,8})
                for(int local=1;local<=size;local++)
                {
                    info.Clear();
                    Stub.applied.Clear();
                    var lobby=new BattleSetup{OperatorsConfig=new OperatorsConfig{LocalPlayerId=42}};
                    var sc=new ScenarioConfig{ScenarioType=(ScenarioModes)11};
                    var game=new Game{_battle=new Battle{BattleSetup=lobby}};
                    lobby.Slots.Add(new(){BattleSlotId=-1,ChosenFaction=Faction.Other});
                    lobby.Slots.Add(new(){BattleSlotId=0,ChosenFaction=Faction.Other});
                    for(int id=1;id<=size;id++)
                    {
                        bool person=id==local;
                        bool own=person && shape!="stock" && shape!="stock-with-blue" && shape!="vanilla-blue-start" && shape!="ai-only" ||
                            shape=="ai-only" && id==local%size+1;
                        lobby.Slots.Add(new(){
                            BattleSlotId=id,AIType=(person && shape is "none" or "foreign-owner")?AIType.None:AIType.Skirmish,
                            ChosenHeroIdentifiers=new(){own?"unit_um_calgar":"unit_spm_termcptuniq_default"},
                            SetSchemeIdentifier=shape=="stock-with-blue"?"ultramarines":"",
                            SubFactionOverride=shape=="stock-with-blue"?"ultramarines":"",
                            ChosenTeam=id<=size/2?1:2,ChosenFaction=own?Faction.Ultramarines:Faction.SpaceMarine});
                        if(person)lobby.OperatorsConfig.Operators.Add(new HumanOperatorConfig{
                            Id=42,BattleSlotId=shape=="foreign-owner"?local%size+1:local});
                        else lobby.OperatorsConfig.Operators.Add(new OperatorConfig{Id=100+id,BattleSlotId=id});
                    }
                    if(shape=="two-players")lobby.OperatorsConfig.Operators.Add(new HumanOperatorConfig{Id=43,BattleSlotId=local%size+1});
                    var operators=lobby.OperatorsConfig.Operators;
                    int other=local%size+1;
                    if(shape=="missing-operators")operators.Clear();
                    if(shape=="ai-operators-only")operators[local-1]=new OperatorConfig{Id=142,BattleSlotId=local};
                    if(shape=="duplicate-op")operators[other-1].Id=42;
                    if(shape=="duplicate-slot")lobby.Slots[other+1].BattleSlotId=local;
                    if(shape=="duplicate-owner")operators[other-1].BattleSlotId=local;
                    if(shape=="wrong-mode")lobby.Slots[local+1].AIType=AIType.Campaign;
                    if(shape=="reversed"){operators.Reverse();lobby.Slots.Reverse();}
                    V2Status.Campaign=shape=="conquest"?1:0;
                    var localRow=lobby.Slots.First(x=>x.BattleSlotId==local);
                    var typed=lobby.OperatorsConfig;
                    if(shape=="late-operators")lobby.OperatorsConfig=null!;
                    if(shape=="no-commander")localRow.ChosenHeroIdentifiers.Clear();
                    if(shape=="foreign-hero")localRow.ChosenHeroIdentifiers[0]="unit_spm_phoboscptuniq_default";
                    if(shape=="both-commanders")localRow.ChosenHeroIdentifiers.Add("unit_um_tigurius");
                    if(shape=="vanilla-blue-start")localRow.SetSchemeIdentifier=localRow.SubFactionOverride="ultramarines";
                    if(shape!="no-receipt" && shape!="network" && shape!="old-save" && shape!="late-choice")
                        SkirmishChapter.Capture(lobby,shape=="wrong-lobby-id"?other:local,info.Add);
                    if(shape=="lobby-reset")SkirmishChapter.Forget();
                    if(shape is "late-choice" or "vanilla-blue-start")Invoke("Local",game,lobby,false);
                    if(shape=="no-commander" && localRow.ChosenHeroIdentifiers.Count!=0)throw new Exception("unexpected commander");
                    if(shape=="late-operators")lobby.OperatorsConfig=typed;
                    if(shape=="swapped-hero")lobby.Slots[local+1].ChosenHeroIdentifiers[0]="unit_spm_chflibruniq_default";
                    if(shape=="copied" || shape.StartsWith("reconstructed")){
                        lobby=new BattleSetup{Slots=lobby.Slots.ToList(),OperatorsConfig=typed};
                        if(shape.StartsWith("reconstructed")){
                            lobby.Slots[local+1]=new BattleSetup.Slot{
                                BattleSlotId=local,AIType=AIType.Skirmish,ChosenFaction=Faction.Ultramarines,
                                ChosenTeam=shape=="reconstructed-team"?7:localRow.ChosenTeam,
                                ChosenHeroIdentifiers=new(){shape=="reconstructed-foreign"?"unit_um_tigurius":"unit_um_calgar"}};
                        }
                        game._battle.BattleSetup=lobby;
                    }
                    if(shape=="reused" && !SkirmishChapter.Claim(lobby,out _,out _))throw new Exception("missing first ticket");
                    var prior=lobby.Slots.Select(x=>x.ChosenFaction).ToArray();
                    if(shape=="reconstructed")prior[local+1]=Faction.SpaceMarine;
                    Invoke("Setup",game,sc,lobby,shape=="network",shape=="old-save");
                    if(shape=="live-owner-swap"){
                        operators[local-1].BattleSlotId=other;
                        operators[other-1].BattleSlotId=local;
                    }
                    Invoke("Linked",game._battle);
                    Invoke("AfterSetup",game);
                    Invoke("Finalizing",game._battle,false);
                    bool allowed=shape is "none" or "skirmish" or "reversed" or "late-operators" or "copied" or "late-choice" or "no-commander" or "reconstructed";
                    if(string.Concat(Stub.applied)!=(allowed?"BRTPV":""))
                        throw new Exception($"Unexpected modules for {shape} size={size} human={local}: {string.Concat(Stub.applied)}");
                    if(Stub.applied.Contains("P"))ran++;
                    if(info.Any(x=>x.Contains("no verified local Ultramarines selection")))denied++;
                    if(prior.SequenceEqual(lobby.Slots.Select(x=>x.ChosenFaction)))unchanged++;
                    Invoke("Leave");
                }
                if(unchanged!=20)throw new Exception("Gate mutated factions: "+shape);
                report.Add($"{shape}: promotions={ran}/20 denied={denied} correctFactions={unchanged}/20");
            }
            return string.Join("\n",report);
        }
        finally{Host.Shutdown();}
    }
}
