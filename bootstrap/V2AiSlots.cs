using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Assets.Code;
using Assets.Code.GameSetup;
using HarmonyLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Factions;
using Picker=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Config.Faction>;
using HeroList=Il2CppSystem.Collections.Generic.List<string>;

namespace Ultramar;

// Operate on ModKit's managed picker wrapper, not the game's native selector.
// ModKit normally omits custom factions on AI slots, but PassiveGuard or an
// additional AI profile can extend the list and its mask.
internal static class V2AiSlots
{
    private const BindingFlags Static=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
    private const int Mask=1<<(V2Pack.Slot+1);
    private static FieldInfo? service;
    private static MethodInfo? localHuman;
    private static Action<string>? info,warn;
    private static int noted,failed;

    internal static void Install(Assembly kit,Harmony patches,Action<string> log,Action<string> warning)
    {
        var gate=kit.GetType("DoW4.ModKit.Gate.SkirmishSetupGate",true)!;
        service=gate.GetField("_service",Static)??throw new MissingFieldException(gate.FullName,"_service");
        localHuman=gate.GetMethod("IsLocalHumanConfig",Static,null,
            new[]{typeof(BattleSlotConfig),typeof(GameSetupConfig).MakeByRefType(),typeof(string).MakeByRefType()},null)
            ??throw new MissingMethodException(gate.FullName,"IsLocalHumanConfig");
        var target=kit.GetType("DoW4.ModKit.Data.Factions",true)!.GetMethod("AugmentPicker",Static,null,
            new[]{typeof(BattleSlotConfig),typeof(Picker)},null)??throw new MissingMethodException("AugmentPicker");
        var final=gate.GetMethod("OnBattleSetup",Static,null,new[]{typeof(GameSetupConfig),typeof(BattleSetup)},null)
            ??throw new MissingMethodException("OnBattleSetup");
        info=log;warn=warning;noted=failed=0;
        patches.Patch(target,prefix:new HarmonyMethod(typeof(V2AiSlots),nameof(Capture)){priority=Priority.First},
            postfix:new HarmonyMethod(typeof(V2AiSlots),nameof(Filter)){priority=Priority.Last});
        patches.Patch(final,prefix:new HarmonyMethod(typeof(V2AiSlots),nameof(BeforeSetup)){priority=Priority.First});
        log("[V2AiSlots] local skirmish picker guard armed; no native picker patches");
    }

    private static void Capture(BattleSlotConfig __0,out bool __state)
    {
        __state=false;
        try{__state=V2Status.PackReady && __0!=null && ((int)__0.AvailableFactions & Mask)==0;}
        catch(Exception e){Fault(e);}
    }

    private static bool ConfirmAi(BattleSlotConfig config)
    {
        if(config.Pointer==IntPtr.Zero || V2Status.ConquestMode()!=0 ||
           service?.GetValue(null) is not GameSetupService game ||
           game.LocalSetupSlot is not { } player || !player.IsOccupiedByLocalPlayer ||
           player.DefaultConfig is not { } own || own.Pointer==config.Pointer ||
           own.BattleSlotId==config.BattleSlotId)return false;
        object?[] args={own,null,null};
        if(localHuman?.Invoke(null,args) is not true || args[1] is not GameSetupConfig setup ||
           setup.Pointer==IntPtr.Zero || setup.Pointer!=game.CurrentSetup?.Pointer ||
           setup.SetupType!=GameSetupType.Skirmish || setup.IsMultiplayer ||
           setup.SetupSlots is not { } slots || slots.Count is <2 or >32)return false;
        int humans=0,found=0;
        for(int i=0;i<slots.Count;i++)
        {
            var slot=slots[i];
            if(slot==null || slot.IsFree)continue;
            if(slot.DefaultConfig is not { } candidate)return false;
            if(slot.IsOccupiedByLocalPlayer)
            {
                if(slot.IsOccupiedByAI || candidate.Pointer!=own.Pointer)return false;
                humans++;
            }
            else if(!slot.IsOccupiedByAI)return false;
            if(candidate.Pointer!=config.Pointer && candidate.BattleSlotId!=config.BattleSlotId)continue;
            if(candidate.Pointer!=config.Pointer || candidate.BattleSlotId!=config.BattleSlotId ||
               slot.IsOccupiedByLocalPlayer || !slot.IsOccupiedByAI)return false;
            found++;
        }
        return humans==1 && found==1;
    }

    private static void Filter(BattleSlotConfig __0,Picker __1,bool __state)
    {
        try
        {
            if(!V2Status.PackReady || __0==null || __1==null || __1.Count is <1 or >64)return;
            var ours=(Faction)V2Pack.Slot;
            int count=0;
            for(int i=0;i<__1.Count;i++)if(__1[i]==ours)count++;
            if(count==0 || count==__1.Count || !ConfirmAi(__0))return;
            // Do not alter unrelated faction availability, force a choice, or
            // clear a pre-existing flag that might belong to another consumer.
            for(int i=__1.Count-1;i>=0;i--)if(__1[i]==ours)__1.RemoveAt(i);
            if(__state && ((int)__0.AvailableFactions & Mask)!=0)
                __0.AvailableFactions=(FactionFlags)((int)__0.AvailableFactions & ~Mask);
            if(Interlocked.Exchange(ref noted,1)==0)
                info?.Invoke("[V2AiSlots] removed Ultramarines from confirmed ordinary skirmish AI choices");
        }
        catch(Exception e){Fault(e);}
    }
    private static void Fault(Exception e)
    {
        try{if(Interlocked.Exchange(ref failed,1)==0)warn?.Invoke("[V2AiSlots] picker skipped: "+e.GetBaseException().Message);}
        catch(Exception){/* Diagnostics cannot throw through the native picker. */}
    }

    private static void BeforeSetup(GameSetupConfig __0,BattleSetup __1)
    {
        try
        {
            if(__0==null || __1==null || __0.IsMultiplayer || __0.SetupType!=GameSetupType.Skirmish ||
               service?.GetValue(null) is not GameSetupService game || game.CurrentSetup?.Pointer!=__0.Pointer ||
               game.LocalSetupSlot?.DefaultConfig is not { } own)
            {SkirmishChapter.Forget();return;}
            object?[] args={own,null,null};
            if(localHuman?.Invoke(null,args) is true && args[1] is GameSetupConfig current &&
               current.Pointer==__0.Pointer)
            {
                ProtectSetup(__1);
                SkirmishChapter.Capture(__1,(int)own.BattleSlotId,info);
            }
            else SkirmishChapter.Forget();
        }
        catch(Exception e){SkirmishChapter.Forget();Fault(e);}
    }

    // Called before ModKit records pending slots, then again by the host after
    // its local-mode checks. A copied hero list never aliases the human's list.
    internal static void ProtectSetup(BattleSetup setup)
    {
        try
        {
            const ScenarioModes allowed=ScenarioModes.Singleplayer|ScenarioModes.Skirmish|ScenarioModes.Implicit;
            if(!V2Status.PackReady || setup==null || (setup.ScenarioModes&~allowed)!=0 ||
               (setup.ScenarioModes&(ScenarioModes.Singleplayer|ScenarioModes.Skirmish))==0 ||
               V2Status.ConquestMode()!=0 || setup.Slots is not { } slots || slots.Count is <2 or >32 ||
               setup.OperatorsConfig is not { } config || config.Operators is not { } operators ||
               operators.Count is <2 or >32)return;
            var unitIds=new HashSet<int>();
            var seen=new HashSet<BattleSlotId>();
            var ai=new HashSet<BattleSlotId>();
            var pointers=new HashSet<IntPtr>();
            BattleSlotId? human=null;
            for(int i=0;i<operators.Count;i++)
            {
                var op=operators[i];
                if(op==null || op.Pointer==IntPtr.Zero || !pointers.Add(op.Pointer) ||
                   (int)op.BattleSlotId<=0 || !unitIds.Add(op.Id) || !seen.Add(op.BattleSlotId))return;
                if(op.TryCast<HumanOperatorConfig>()!=null)
                {
                    if(human.HasValue || config.LocalPlayerId!=op.Id)return;
                    human=op.BattleSlotId;
                }
                else if(op.TryCast<AIOperatorConfig>() is { } bot && bot.AIType==AIType.Skirmish && op.Id!=config.LocalPlayerId)
                    ai.Add(op.BattleSlotId);
                else return;
            }
            if(!human.HasValue || ai.Count==0)return;
            var candidates=new List<BattleSetup.Slot>();
            seen.Clear();
            for(int i=0;i<slots.Count;i++)
            {
                var slot=slots[i];
                if(slot==null || slot.Pointer==IntPtr.Zero || !pointers.Add(slot.Pointer) ||
                   !seen.Add(slot.BattleSlotId))return;
                // The same skirmish flag is present on the human row in live
                // Patch 2 layouts. The typed operator is authoritative.
                if(slot.BattleSlotId==human.Value && slot.AIType is not (AIType.None or AIType.Skirmish))return;
                if(ai.Contains(slot.BattleSlotId) && slot.AIType==AIType.Skirmish &&
                   ((int)slot.ChosenFaction==V2Pack.Slot || slot.ChosenFaction==Faction.SpaceMarine))candidates.Add(slot);
            }
            if(!seen.Contains(human.Value))return;
            foreach(var candidate in candidates)RestoreStockAi(candidate);
        }
        catch(Exception e){Fault(e);}
    }

    private static void RestoreStockAi(BattleSetup.Slot slot)
    {
        var saved=slot.ChosenFaction;
        bool remap=(int)saved==V2Pack.Slot;
        var prior=slot.ChosenHeroIdentifiers;
        // A multi-hero stock slot may belong to another mod. Only repair a
        // single stale private choice, never reinterpret a whole stock roster.
        if(prior?.Count>16 || !remap && (saved!=Faction.SpaceMarine || prior?.Count!=1))return;
        HeroList? replacement=null;
        if(prior!=null)
        {
            for(int i=0;i<prior.Count;i++)
            {
                var id=prior[i];
                if(id is not ("unit_um_calgar" or "unit_um_tigurius"))continue;
                var stock=V2Status.SourceOf(id);
                if(stock!=(id=="unit_um_calgar"?"unit_spm_termcptuniq_default":"unit_spm_chflibruniq_default"))return;
                if(replacement==null)
                {
                    replacement=new HeroList();
                    for(int j=0;j<prior.Count;j++)replacement.Add(prior[j]);
                }
                replacement[i]=stock;
            }
        }
        if(!remap && replacement==null)return;
        if(slot.ChosenFaction!=saved || slot.AIType!=AIType.Skirmish || slot.ChosenHeroIdentifiers?.Pointer!=prior?.Pointer)return;
        try
        {
            if(replacement!=null)slot.ChosenHeroIdentifiers=replacement;
            if(remap)slot.ChosenFaction=Faction.SpaceMarine;
            if(slot.ChosenFaction!=Faction.SpaceMarine ||
               replacement!=null && slot.ChosenHeroIdentifiers?.Pointer!=replacement.Pointer)
                throw new InvalidOperationException("AI faction reset read-back failed");
        }
        catch
        {
            if(remap && slot.ChosenFaction==Faction.SpaceMarine)slot.ChosenFaction=saved;
            if(replacement!=null && slot.ChosenHeroIdentifiers?.Pointer==replacement.Pointer)
                slot.ChosenHeroIdentifiers=prior;
            throw;
        }
        info?.Invoke($"[V2AiSlots] restored stock AI slot={(int)slot.BattleSlotId} factionChanged={remap} heroListChanged={replacement!=null}");
    }
}
