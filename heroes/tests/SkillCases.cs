#nullable disable
using System;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Public.Stats;

namespace Ultramar;

internal static class SkillCases
{
    private static StatsHandle H(int id)=>new(new(new(id,1)));
    internal static void Run(Action<bool,string> check)
    {
        foreach(var (cast,hero,cooldown,after,duration,boosted) in new[]{
            ("abi_spm_chflibruniq_smite","unit_spm_chflibruniq_default",25,23,0,0),
            ("abi_spm_chflibruniq_shield","unit_spm_chflibruniq_default",100,90,20,22),
            ("abi_spm_termcptuniq_battlecry","unit_spm_termcptuniq_default",30,30,10,11)})
        foreach(var test in new[]{"seconds","ticks","retry-generation","retry-after-delay","campaign","no-settings","multiplayer","audit","no-proof",
             "wrong-slot","wrong-hero","wrong-owner","wrong-ability","wrong-template","unreviewed","stale",
             "attached","host","dead","cooling","random","modified","multiplier","current-duration",
             "wrong-chapter","bad-unit-id","executing","missing-subsystem","wrong-sub-id","wrong-sub-pointer","pending","wrong-selection","foreign-base","desync",
             "rejected","throw-after","external-drift","foreign-on-exit","id-reuse"})
        {
            if(cast.EndsWith("battlecry") && test is "rejected" or "throw-after" or "desync")continue;
            var b=Battle.Instance=new Battle();
            var r=V2Status.Profile;
            r.EnableSkills=test!="no-settings";
            r.AuditOnly=test=="audit";r.ReviewedBinary=test!="unreviewed";
            b._isMultiplayerGame=test=="multiplayer";
            var c=new Context(b,r,new HarmonyLib.Harmony(),_=>{},_=>{}){PrivateRoster=true,ChapterHero=test=="wrong-selection"?"other":hero,ChapterSlot=test=="wrong-chapter"?2:1,Conquest=test=="campaign"};
            int k=test=="ticks"?30:1;
            const int id=509;
            if(test!="no-proof")c.DoctrineSquads.Add(id);
            var u=b._unitSystem.Client=new Unit{EntityId=id,Identifier=hero,UnitId=(UnitId)11,
                Data=UnitSimulationData.DataByName[hero],DamageModelId=(DamageModelId)14,StatsHandle=H(71)};
            var dm=b._combatSystem.Owner=new DamageModel{EntityId=id,DamageModelId=u.DamageModelId,StatsHandle=H(72)};
            bool buff=cast.EndsWith("battlecry");
            AbstractAbilityState state=b._abilitySystem.Card=buff
                ?new BuffAbilityState{MaxDurationBaseValue=k*duration,
                    SimulationData=new BuffAbilitySimulationData{Duration=duration,Type=AbilityType.Buff}}
                :new MultiStepAbilityState{ActiveDuration=k*duration,
                    SimulationData=new MultiStepAbilitySimulationData{ActiveDuration=duration,Type=AbilityType.MultiStep}};
            var data=state.SimulationData;
            data.Cooldown=cooldown;data.Identifier=state.Identifier=cast;
            state.OwnerEntityId=id;state.MaxCooldown=state.MaxCooldownBaseValue=k*cooldown;
            // Deliberately leave the optional handles unusable (live Patch 2 regression).
            switch(test){
                case "wrong-slot":u.BattleSlotId=2;dm.BattleSlotId=2;break;
                case "wrong-hero":u.Identifier=buff?"unit_spm_chflibruniq_default":"unit_spm_termcptuniq_default";break;
                case "wrong-owner":state.OwnerEntityId++;break;
                case "wrong-ability":state.Identifier+="_lightning";break;
                case "wrong-template":data.Identifier+="_extra";break;
                case "stale":Battle.Instance=new Battle();break;
                case "attached":state.IsAttached=true;break;
                case "host":b._unitSystem.Merged=true;break;
                case "dead":dm.CurrentHealth=0;break;
                case "cooling":state.State=AbilityState.Cooldown;state.CurrentCooldown=10;break;
                case "random":state.MaxCooldownRandomness=.5f;break;
                case "modified":state.MaxCooldown=state.MaxCooldownBaseValue=cooldown+1;break;
                case "multiplier":state.AbilityCooldownSpeedMultiplier=1.25f;break;
                case "current-duration":
                    if(state is BuffAbilityState bf)bf.CurrentDuration=1;
                    else ((MultiStepAbilityState)state).CurrentDuration=1;
                    break;
                case "bad-unit-id":b._unitSystem.BadUnitId=true;break;
                case "executing":b._abilitySystem.Executing=true;break;
                case "missing-subsystem":b._abilitySystem.Detached=true;break;
                case "wrong-sub-id":b._abilitySystem.BadId=true;break;
                case "wrong-sub-pointer":b._abilitySystem.OtherInstance=true;break;
                case "pending":b._abilitySystem.Pending=true;break;
                case "foreign-base":data.Cooldown+=2;break;
                case "desync":state.MaxCooldown=0;break;
                case "rejected":state.Reject=true;break;
                case "throw-after":state.ThrowOnce=true;break;
            }
            float Duration()=>state is BuffAbilityState x?x.MaxDuration:((MultiStepAbilityState)state).ActiveDuration;
            float old=state.MaxCooldown,original=state.MaxCooldownBaseValue,start=Duration(),current=state.CurrentCooldown;
            float template=data.Cooldown;
            bool expected=test is "seconds" or "ticks" or "external-drift" or "foreign-on-exit" or "id-reuse" or "retry-generation" or "retry-after-delay";
            V2HeroSkills.Begin(c);
            if(test is "retry-generation" or "retry-after-delay")
            {
                b._abilitySystem.Transient=2;
                for(int j=0;j<10;j++)V2HeroSkills.Check(c,id);
                check(b._abilitySystem.Reads==2 && state.MaxCooldown==old && Duration()==start,"throttled read failure");
                if(test=="retry-generation")u.UnitId++;
                else b.CurrentTick=SimulationConversionUtil.SecondsToTicks(4f);
            }
            V2HeroSkills.Check(c,id);
            string label=cast+"/"+test;
            check(state.MaxCooldown==(expected?k*after:old) &&
                state.MaxCooldownBaseValue==(expected?k*after:original) && Duration()==(expected?k*boosted:start),
                "isolated instance "+label);
            if(test=="external-drift"){
                if(buff)((BuffAbilityState)state).MaxDurationBaseValue=13;
                else state.MaxCooldown=state.MaxCooldownBaseValue=33;
            }
            var saved=(state.MaxCooldown,state.MaxCooldownBaseValue,Duration());
            for(int i=0;i<5;i++)V2HeroSkills.Check(c,id);
            check(saved==(state.MaxCooldown,state.MaxCooldownBaseValue,Duration()),"repeat changed "+label);
            if(test=="foreign-on-exit")u.BattleSlotId=dm.BattleSlotId=3;
            if(test=="id-reuse")u.UnitId++;
            c.Restore();
            bool keep=test is "external-drift" or "foreign-on-exit" or "id-reuse";
            check((state.MaxCooldown,state.MaxCooldownBaseValue,Duration())==(keep?saved:(old,original,start)) &&
                  state.CurrentCooldown==current && !c.RollbackFailed,"non-destructive cleanup "+label);
            check(data.Cooldown==template && (data is BuffAbilitySimulationData x?x.Duration:((MultiStepAbilitySimulationData)data).ActiveDuration)==duration,
                "shared template altered "+label);
            r.AuditOnly=false;r.EnableSkills=true;r.ReviewedBinary=true;
        }
    }
}
