using System;
using System.Threading;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Upgrades;
using KingArt.Input.InputModes;
using Assets.Code.Vision;

namespace Ultramar;

// The reserve is an extra entry on a private array, never a change to the
// captain's ability, to shared Terminator slots or to any other player's unit.
internal static class PrivateReserve
{
    private const string Troop="unit_spm_terminator_stormbolter_default";
    private const string Ability="upg_spm_termcptuniq_emergencyreserve";
    private sealed record Plan(Context C,UnitSimulationData Unit,UpgradeSlotsSimulationData Stock,
        IntPtr Rows,UpgradeSlotsSimulationData Local);
    private static Plan? current;
    [ThreadStatic] private static Plan? deploying;

    internal static void Apply(Context c)
    {
        if(!c.PrivateRoster || c.ChapterSlot<=0 || c.Conquest || c.Battle._isMultiplayerGame ||
           !c.Rules.Enabled || !c.Rules.ReviewedBinary || c.Rules.AuditOnly || !c.Rules.EnableTerminatorTeleport ||
           !UpgradeSimulationData.HasEntry(Ability) || !UnitSimulationData.TryGetEntry(Troop,out var unit) ||
           unit==null || unit.Identifier!=Troop || unit.IsHeroUnit || !FactionScope.IsTarget(unit.Faction) ||
           !UpgradeSlotsSimulationData.TryGetFirstEntry(Troop,out var stock) || stock==null ||
           stock.OwnerIdentifier!=Troop || stock.UpgradeSlots is not { } slots || slots.Length is <1 or >32)return;
        var extended=new Il2CppReferenceArray<UpgradeSlotSimulationData>(slots.Length+1L);
        for(int i=0;i<slots.Length;i++)
        {
            var row=slots[i];
            if(row==null || row.SlotTag=="um_reserve" || row.PreInstalledUpgradeIdentifier==Ability)return;
            extended[i]=row;
        }
        extended[slots.Length]=new UpgradeSlotSimulationData{
            SlotTag="um_reserve",SlotType=UpgradeSlotType.Single,
            PreInstalledUpgradeIdentifier=Ability,IgnoreUpgradeActions=false,
            AvailableUpgradeOptions=new Il2CppSystem.Collections.Generic.List<UpgradeOptionSimulationData>()
        };
        var local=new UpgradeSlotsSimulationData{OwnerIdentifier=Troop,UpgradeSlots=extended};
        if(local.Pointer==stock.Pointer || local.UpgradeSlots?.Pointer!=extended.Pointer ||
           local.GetTotalSlotsCount()!=stock.GetTotalSlotsCount()+1 || stock.UpgradeSlots?.Pointer!=slots.Pointer)
            throw new InvalidOperationException("Terminator reserve layout failed readback");
        Promotions.EnsureInitializationHook(c);
        var plan=new Plan(c,unit,stock,slots.Pointer,local);
        if(Interlocked.CompareExchange(ref current,plan,null)!=null)
            throw new InvalidOperationException("Another session owns the private reserve");
        c.Undo(()=>{Interlocked.CompareExchange(ref current,null,plan);deploying=null;});
        c.Log("[Reserve] local Terminator layout prepared; stock ability and cooldown unchanged");
        InstallInput(c);
    }

    internal static UpgradeSlotsSimulationData? Source(Context c,UnitSimulationData unit,UpgradeSlotsSimulationData? original)
    {
        var plan=Volatile.Read(ref current);
        return plan!=null && ReferenceEquals(plan.C,c) && unit.Pointer==plan.Unit.Pointer &&
            original?.Pointer==plan.Stock.Pointer && original?.UpgradeSlots?.Pointer==plan.Rows?plan.Local:null;
    }

    private static bool Local(Plan plan,BattleSlotId side)
    {
        var c=plan.C;
        return c.PrivateRoster && c.ChapterSlot>0 && (int)side==c.ChapterSlot &&
            !c.RollbackFailed && !c.Conquest && c.Rules.Enabled && c.Rules.EnableTerminatorTeleport &&
            c.Rules.ReviewedBinary && !c.Rules.AuditOnly && !c.Battle._isMultiplayerGame &&
            Battle.Instance?.Pointer==c.Battle.Pointer && c.Battle._battleParticipantSystem?.LocalBattleSlotId==side;
    }

    // Also support a game with promotion purchases disabled.
    internal static void Substitute(UpgradeSystem system,string key,BattleSlotId side,ref UpgradeSlotsSimulationData? owner)
    {
        if(key!=Troop)return;
        var plan=Volatile.Read(ref current);
        if(plan==null || !Local(plan,side) || plan.C.Battle._upgradeSystem?.Pointer!=system.Pointer ||
           owner?.Pointer!=plan.Stock.Pointer || owner?.UpgradeSlots?.Pointer!=plan.Rows ||
           !UpgradeSlotsSimulationData.TryGetFirstEntry(key,out var source) || source?.Pointer!=plan.Stock.Pointer ||
           !UnitSimulationData.TryGetEntry(key,out var unit) || unit?.Pointer!=plan.Unit.Pointer)return;
        owner=plan.Local;
    }

    private static void InstallInput(Context c)
    {
        try
        {
            // Resolve the two known types directly. Scanning unrelated IL2CPP
            // assemblies with AccessTools.TypeByName triggers typeload warnings.
            var target=AccessTools.Method(typeof(DeployReserveInputMode),nameof(DeployReserveInputMode.UpdateIsPositionValid),Type.EmptyTypes);
            var vision=AccessTools.Method(typeof(VisionService),nameof(VisionService.IsPositionKnown),new[]{typeof(UnityEngine.Vector2)});
            if(target==null || vision==null)return;
            if(Harmony.GetPatchInfo(target)?.Prefixes.Any(p=>p.owner==c.Patches.Id)!=true)
                c.Patches.Patch(target,prefix:new HarmonyMethod(typeof(PrivateReserve),nameof(Pre)){priority=Priority.Low},
                    finalizer:new HarmonyMethod(typeof(PrivateReserve),nameof(Finish)));
            if(Harmony.GetPatchInfo(vision)?.Prefixes.Any(p=>p.owner==c.Patches.Id)!=true)
                c.Patches.Patch(vision,prefix:new HarmonyMethod(typeof(PrivateReserve),nameof(Known)){priority=Priority.Low});
        }
        catch(Exception e){c.Warn("[Reserve] optional deployment targeting unavailable: "+e.GetBaseException().Message);}
    }
    private static void Pre()
    {
        deploying=null;
        var plan=Volatile.Read(ref current);
        if(plan==null)return;
        try
        {
            var actor=DeployReserveInputMode.DeployableReservistActor;
            if(actor!=null && actor.UnitIdentifier==Troop && Local(plan,actor.BattleSlotId))deploying=plan;
        }
        catch(Exception){deploying=null;}
    }
    private static void Finish()=>deploying=null;
    private static bool Known(ref bool __result)
    {
        if(deploying==null || !ReferenceEquals(deploying,Volatile.Read(ref current)))return true;
        __result=true;
        return false;
    }
}
