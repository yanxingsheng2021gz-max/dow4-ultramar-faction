#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Assets.Code;
using Assets.Code.GameSetup;
using DoW4.ModKit.Gate;
using HarmonyLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Factions;
using Picker=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Config.Faction>;
namespace Ultramar;
public static class ConversionChecks
{
    static int checks;
    static void Ok(bool yes,string name){if(!yes)throw new Exception(name);checks++;}
    static void PickerCases(Harmony patches)
    {
        V2AiSlots.Install(typeof(ConversionChecks).Assembly,patches,_=>{},message=>throw new Exception(message));
        var handlers=Harmony.Entries.Single(x=>x.Key.Name=="AugmentPicker").Value;
        foreach(string scenario in new[]{"normal","duplicate","human","other-human","not-armed","foreign","free","mixed",
                                  "mode","network","unknown","campaign","missing","prior-bit","wrong-slot","unknown-pack"})
        {
            var home=new BattleSlotConfig{BattleSlotId=BattleSlotId.Local,AvailableFactions=(FactionFlags)2};
            var ai=new BattleSlotConfig{BattleSlotId=BattleSlotId.Ai,AvailableFactions=(FactionFlags)2};
            var human=new GameSetupSlot{DefaultConfig=home,IsOccupiedByLocalPlayer=true};
            var bot=new GameSetupSlot{DefaultConfig=ai,IsOccupiedByAI=true};
            var setup=new GameSetupConfig{SetupSlots=new(){human,bot}};
            SkirmishSetupGate._service=new GameSetupService{LocalSetupSlot=human,CurrentSetup=setup};
            if(scenario=="free")bot.IsFree=true;
            if(scenario=="other-human")bot.IsOccupiedByAI=false;
            if(scenario=="duplicate")setup.SetupSlots.Add(bot);
            if(scenario=="mixed")bot.IsOccupiedByLocalPlayer=true;
            if(scenario=="mode")setup.SetupType=GameSetupType.Other;
            if(scenario=="network")setup.IsMultiplayer=true;
            if(scenario=="prior-bit")ai.AvailableFactions=(FactionFlags)258;
            if(scenario=="wrong-slot")ai.BattleSlotId=home.BattleSlotId;
            if(scenario=="missing")SkirmishSetupGate._service=null!;
            SkirmishSetupGate.Armed=scenario!="not-armed";
            V2Status.PackReady=scenario!="unknown-pack";
            V2Status.Mode=scenario=="campaign"?1:scenario=="unknown"?-1:0;
            var config=scenario=="human"?home:scenario=="foreign"?new BattleSlotConfig{BattleSlotId=BattleSlotId.Ai}:ai;
            var list=new Picker{Faction.SpaceMarine,Faction.Other};
            object?[] capture={config,null};
            handlers.Prefixes[0].PatchMethod.Invoke(null,capture);
            config.AvailableFactions|=(FactionFlags)256;
            list.Add(Faction.Private);
            handlers.Postfixes[0].PatchMethod.Invoke(null,new object?[]{config,list,capture[1]});
            bool eligible=scenario is "normal" or "prior-bit";
            Ok(list.SequenceEqual(eligible?new[]{Faction.SpaceMarine,Faction.Other}:new[]{Faction.SpaceMarine,Faction.Other,Faction.Private}),"AI picker "+scenario);
            Ok((((int)config.AvailableFactions & 256)==0)==(scenario=="normal"),"AI flag "+scenario);
        }
        V2Status.PackReady=true;V2Status.Mode=0;
    }

    static void SetupCases()
    {
        foreach(var scenario in new[]{"normal","stock","enemy","no-hero","duplicate","pointer","slot-operator","human-ai",
                "missing-operator","wrong-owner","network","campaign","invalid","unknown-mode","foreign-op","untrusted"})
        {
            var lobby=new BattleSetup();
            var player=new BattleSetup.Slot{BattleSlotId=BattleSlotId.Local,ChosenFaction=Faction.Private};
            player.ChosenHeroIdentifiers.Add("unit_um_calgar");player.ChosenHeroIdentifiers.Add("unit_um_tigurius");
            var ai=new BattleSetup.Slot{BattleSlotId=BattleSlotId.Ai,ChosenFaction=Faction.Private,
                AIType=AIType.Skirmish,ChosenHeroIdentifiers=player.ChosenHeroIdentifiers};
            lobby.Slots.Add(player);lobby.Slots.Add(ai);
            var cfg=lobby.OperatorsConfig;
            cfg.LocalPlayerId=10;
            cfg.Operators.Add(new HumanOperatorConfig{Id=10,BattleSlotId=BattleSlotId.Local});
            cfg.Operators.Add(new AIOperatorConfig{Id=20,BattleSlotId=BattleSlotId.Ai});
            switch(scenario)
            {
                case "stock":ai.ChosenFaction=Faction.SpaceMarine;break;
                case "enemy":ai.ChosenFaction=Faction.Other;break;
                case "no-hero":ai.ChosenHeroIdentifiers=new();break;
                case "duplicate":lobby.Slots.Add(ai);break;
                case "pointer":ai.Pointer=player.Pointer;break;
                case "slot-operator":cfg.Operators[1].BattleSlotId=BattleSlotId.Local;break;
                case "human-ai":player.AIType=AIType.Skirmish;break;
                case "missing-operator":cfg.Operators.RemoveAt(1);break;
                case "wrong-owner":cfg.LocalPlayerId=20;break;
                case "network":lobby.ScenarioModes|=ScenarioModes.Multiplayer;break;
                case "campaign":V2Status.Mode=1;break;
                case "invalid":lobby.ScenarioModes=ScenarioModes.Campaign;break;
                case "unknown-mode":V2Status.Mode=-1;break;
                case "foreign-op":cfg.Operators[1]=new HumanOperatorConfig{Id=20,BattleSlotId=BattleSlotId.Ai};break;
                case "untrusted":V2Status.PackReady=false;break;
            }
            var previous=ai.ChosenHeroIdentifiers;
            var team=ai.ChosenFaction;
            V2AiSlots.ProtectSetup(lobby);V2AiSlots.ProtectSetup(lobby);
            Ok(player.ChosenFaction==Faction.Private && player.ChosenHeroIdentifiers[0]=="unit_um_calgar" &&
                player.ChosenHeroIdentifiers[1]=="unit_um_tigurius","human altered "+scenario);
            if(scenario is "normal" or "no-hero" or "human-ai")
            {
                Ok(ai.ChosenFaction==Faction.SpaceMarine,"AI remained private "+scenario);
                if(scenario is "normal" or "human-ai")Ok(!ReferenceEquals(ai.ChosenHeroIdentifiers,previous) &&
                    ai.ChosenHeroIdentifiers.SequenceEqual(new[]{"unit_spm_termcptuniq_default","unit_spm_chflibruniq_default"}),"wrong stock officer");
            }
            else Ok(ai.ChosenFaction==team && ReferenceEquals(previous,ai.ChosenHeroIdentifiers),"unexpected setup change "+scenario);
            V2Status.Mode=0;V2Status.PackReady=true;
        }
    }
    public static string Run(string json)
    {
        checks=0;
        var h=new Harmony();
        V2Status.Sources["unit_um_calgar"]="unit_spm_termcptuniq_default";
        V2Status.Sources["unit_um_tigurius"]="unit_spm_chflibruniq_default";
        PickerCases(h);SetupCases();
        Ok(Harmony.Entries.Count==2 && Harmony.Entries.All(x=>x.Key.DeclaringType!.Namespace!.StartsWith("DoW4.ModKit.")),
            "do not patch native faction or upgrade actions");
        return $"PASS {checks} local-AI picker and setup assertions; synthetic fixtures only.";
    }
}
