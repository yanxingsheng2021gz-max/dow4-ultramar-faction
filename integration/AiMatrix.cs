using System;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Factions;
using Assets.Code;
using Assets.Code.GameSetup;
using DoW4.ModKit.Gate;
using Heroes=Il2CppSystem.Collections.Generic.List<string>;
using Picker=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Config.Faction>;

namespace Ultramar;
public static class AiMatrix
{
    static readonly string[] Marines={"unit_spm_termcptuniq_default","unit_spm_chflibruniq_default",
        "unit_spm_phoboscptuniq_default","unit_spm_chaplainuniq_default"};
    static readonly string[] UM={"unit_um_calgar","unit_um_tigurius"};
    static BattleSetup.Slot Add(BattleSetup setup,int slot,Faction faction,string hero,bool human=false)
    {
        var r=new BattleSetup.Slot{BattleSlotId=(BattleSlotId)slot,AIType=AIType.Skirmish,
            ChosenFaction=faction,ChosenHeroIdentifiers=new Heroes{hero}};
        setup.Slots.Add(r);
        OperatorConfig op=human?new HumanOperatorConfig():new AIOperatorConfig();
        op.Id=human?42:slot+200;
        op.BattleSlotId=r.BattleSlotId;
        setup.OperatorsConfig.Operators.Add(op);
        return r;
    }
    public static string Run()
    {
        var h=new Harmony();
        V2AiSlots.Install(typeof(AiMatrix).Assembly,h,_=>{},msg=>throw new Exception(msg));
        var hooks=Harmony.Entries.Single(x=>x.Key.Name=="AugmentPicker").Value;
        var creation=Harmony.Entries.Single(x=>x.Key.Name=="OnBattleSetup").Value;
        if(hooks.Prefixes.Count!=1 || hooks.Postfixes.Count!=1 || creation.Prefixes.Count!=1)
            throw new Exception("unexpected number of setup guards");
        var setup=new GameSetupConfig();
        var player=new GameSetupSlot{DefaultConfig=new BattleSlotConfig{BattleSlotId=(BattleSlotId)2},IsOccupiedByLocalPlayer=true};
        var a=new GameSetupSlot{DefaultConfig=new BattleSlotConfig{BattleSlotId=(BattleSlotId)1},IsOccupiedByAI=true};
        var e=new GameSetupSlot{DefaultConfig=new BattleSlotConfig{BattleSlotId=(BattleSlotId)3},IsOccupiedByAI=true};
        setup.SetupSlots.Add(player);setup.SetupSlots.Add(a);setup.SetupSlots.Add(e);
        SkirmishSetupGate._service=new GameSetupService{CurrentSetup=setup,LocalSetupSlot=player};
        void Before(BattleSetup draft)=>creation.Prefixes[0].PatchMethod.Invoke(null,new object[]{setup,draft});
        foreach(var s in new[]{player,a,e})
        {
            var picker=new Picker{Faction.SpaceMarine,Faction.Other,(Faction)6};
            object?[] args={s.DefaultConfig,null};
            hooks.Prefixes[0].PatchMethod.Invoke(null,args);
            picker.Add(Faction.Private);
            hooks.Postfixes[0].PatchMethod.Invoke(null,new object?[]{s.DefaultConfig,picker,args[1]});
            if(!picker.Take(3).SequenceEqual(new[]{Faction.SpaceMarine,Faction.Other,(Faction)6}) ||
               picker.Contains(Faction.Private)!=s.IsOccupiedByLocalPlayer || picker.Count!=(s.IsOccupiedByLocalPlayer?4:3))
                throw new Exception("picker scope");
        }
        V2Status.Sources[UM[0]]=Marines[0];V2Status.Sources[UM[1]]=Marines[1];
        int vanilla=0;
        foreach(string me in Marines)
        foreach(string ally in Marines)
        foreach(string enemy in Marines)
        {
            var draft=new BattleSetup();
            draft.OperatorsConfig.LocalPlayerId=42;
            Add(draft,2,Faction.SpaceMarine,me,true);
            Add(draft,1,Faction.SpaceMarine,ally);
            Add(draft,3,Faction.SpaceMarine,enemy);
            var refs=draft.Slots.Select(x=>x.ChosenHeroIdentifiers).ToArray();
            Before(draft);V2AiSlots.ProtectSetup(draft);
            if(!draft.Slots.All(x=>x.ChosenFaction==Faction.SpaceMarine) ||
               !refs.SequenceEqual(draft.Slots.Select(x=>x.ChosenHeroIdentifiers)) ||
               !refs.Select(x=>x.Single()).SequenceEqual(new[]{me,ally,enemy}))
                throw new Exception("stock-only selection changed");
            if(SkirmishChapter.Claim(draft,out _,out _))throw new Exception("unselected stock chapter enabled");
            vanilla++;
        }
        // Exercise a second chapter next to slot 7. A neighbouring faction
        // retains its own slot, hero collection and scheme, whichever seat
        // the player edits; no third-party plugin is loaded for the fixture.
        int mixed=0;
        foreach(bool localOther in new[]{false,true})
        foreach(string chapter in UM)
        foreach(string stock in Marines)
        foreach(bool enemyOther in new[]{false,true})
        foreach(bool reverse in new[]{false,true})
        {
            var draft=new BattleSetup();
            draft.OperatorsConfig.LocalPlayerId=42;
            var local=Add(draft,2,localOther?(Faction)6:Faction.Private,localOther?Marines[3]:chapter,true);
            var other=Add(draft,enemyOther?3:1,(Faction)6,Marines[3]);
            var marine=Add(draft,enemyOther?1:3,Faction.SpaceMarine,stock);
            (enemyOther?other:marine).ChosenTeam=2;
            other.SetSchemeIdentifier=other.SubFactionOverride="neighbour";
            if(localOther)local.SetSchemeIdentifier=local.SubFactionOverride="neighbour";
            if(reverse){draft.Slots.Reverse();draft.OperatorsConfig.Operators.Reverse();}
            var oldOther=other.ChosenHeroIdentifiers;var oldLocal=local.ChosenHeroIdentifiers;
            var oldStock=marine.ChosenHeroIdentifiers;
            Before(draft);V2AiSlots.ProtectSetup(draft);
            if(other.ChosenFaction!=(Faction)6 || other.SetSchemeIdentifier!="neighbour" ||
                other.SubFactionOverride!="neighbour" || !ReferenceEquals(oldOther,other.ChosenHeroIdentifiers) ||
                oldOther.Single()!=Marines[3] || marine.ChosenFaction!=Faction.SpaceMarine ||
                !ReferenceEquals(oldStock,marine.ChosenHeroIdentifiers) || oldStock.Single()!=stock)
                throw new Exception("touched a peer chapter or ordinary AI");
            bool claimed=SkirmishChapter.Claim(draft,out int owner,out string chosen);
            if(localOther ? claimed || local.ChosenFaction!=(Faction)6 || local.SetSchemeIdentifier!="neighbour" ||
                !ReferenceEquals(local.ChosenHeroIdentifiers,oldLocal) || oldLocal.Single()!=Marines[3] :
                !claimed || owner!=2 || chosen!=V2Status.SourceOf(chapter) || local.ChosenFaction!=Faction.SpaceMarine)
                throw new Exception("mixed-chapter player identity changed");
            mixed++;
        }
        int preserved=0, correct=0, fallback=0, stale=0, total=0;
        foreach(string me in UM)
        foreach(string ally in Marines)
        foreach(string enemy in Marines)
        foreach(bool reversed in new[]{false,true})
        {
            var draft=new BattleSetup();
            draft.OperatorsConfig.LocalPlayerId=42;
            draft.Slots.Add(new BattleSetup.Slot{BattleSlotId=(BattleSlotId)(-1)});
            draft.Slots.Add(new BattleSetup.Slot{BattleSlotId=(BattleSlotId)0});
            var self=Add(draft,2,Faction.Private,me,true);
            var friend=Add(draft,1,Faction.SpaceMarine,ally);
            var rival=Add(draft,3,Faction.SpaceMarine,enemy);
            rival.ChosenTeam=2;
            if(reversed){draft.Slots.Reverse();draft.OperatorsConfig.Operators.Reverse();}
            var left=friend.ChosenHeroIdentifiers;var right=rival.ChosenHeroIdentifiers;
            var selected=self.ChosenHeroIdentifiers;
            Before(draft);V2AiSlots.ProtectSetup(draft);
            if(friend.ChosenFaction==Faction.SpaceMarine && rival.ChosenFaction==Faction.SpaceMarine &&
               ReferenceEquals(left,friend.ChosenHeroIdentifiers) && ReferenceEquals(right,rival.ChosenHeroIdentifiers) &&
               left.Single()==ally && right.Single()==enemy)preserved++;
            if(self.ChosenFaction==Faction.SpaceMarine && !ReferenceEquals(selected,self.ChosenHeroIdentifiers) &&
                selected.Single()==me && self.ChosenHeroIdentifiers.Single()==V2Status.SourceOf(me) &&
                self.SetSchemeIdentifier=="ultramarines" && self.SubFactionOverride=="ultramarines" &&
                friend.SetSchemeIdentifier=="" && rival.SetSchemeIdentifier=="" &&
                SkirmishChapter.Claim(draft,out int id,out string hero) && id==2 &&
                hero==V2Status.SourceOf(me) && SkirmishChapter.Owns(draft,id,hero) &&
                !SkirmishChapter.Claim(draft,out _,out _))correct++;
            // Simulate a randomizer that left an unplayable private AI faction.
            friend.ChosenFaction=Faction.Private;
            friend.ChosenHeroIdentifiers=selected;
            Before(draft);
            if(friend.ChosenFaction!=Faction.SpaceMarine || friend.ChosenHeroIdentifiers.Single()!=V2Status.SourceOf(me))
                throw new Exception("private AI leaked into the framework setup");
            V2AiSlots.ProtectSetup(draft);
            if(friend.ChosenFaction==Faction.SpaceMarine && friend.ChosenHeroIdentifiers.Single()==V2Status.SourceOf(me) &&
                self.ChosenFaction==Faction.SpaceMarine && self.ChosenHeroIdentifiers.Single()==V2Status.SourceOf(me) && selected.Single()==me && rival.ChosenHeroIdentifiers.Single()==enemy)fallback++;
            // Simulate a remembered or switched lobby with a stale private hero in a stock AI slot.
            friend.ChosenFaction=Faction.SpaceMarine;friend.ChosenHeroIdentifiers=selected;
            V2AiSlots.ProtectSetup(draft);V2AiSlots.ProtectSetup(draft);
            if(friend.ChosenFaction==Faction.SpaceMarine && friend.ChosenHeroIdentifiers.Single()==V2Status.SourceOf(me) &&
                selected.Single()==me && rival.ChosenHeroIdentifiers.Single()==enemy)stale++;
            // Do not rewrite an expanded roster owned by a different mod.
            var group=friend.ChosenHeroIdentifiers=new Heroes{ally,me};
            Before(draft);V2AiSlots.ProtectSetup(draft);
            if(friend.ChosenHeroIdentifiers!=group || !group.SequenceEqual(new[]{ally,me}))
                throw new Exception("third-party multi-hero selection changed");
            total++;
        }
        if(vanilla!=64 || total!=64 || preserved!=total || correct!=total || fallback!=total || stale!=total)
            throw new Exception($"stock={preserved}, local={correct}, fallback={fallback}, stale={stale}, total={total}");
        return $"picker=3/3 mixed={mixed}/64 stockOnly={vanilla}/64 preservedStockPair={preserved}/{total} mappedChapter={correct}/{total} remapAi7={fallback}/{total} stalePrivateInSM={stale}/{total}";
    }
}
