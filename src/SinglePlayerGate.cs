using System;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.Application;
using KingArt.BattleLib;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Upgrades;
using KingArt.GameLib;
using KingArt.Ui.Public.MVVM.Util;
using KingArt.Utils;

namespace Ultramar;

// Adopted from Easy Econ 0.2.2 (AutoEconomy): 3-flag single-player gate,
// BattleView change / tick-rollback reset, and native GetResource / GetUpgradeCost readback.
internal static class SinglePlayerGate
{
    private static IntPtr lastView;
    private static int lastTick=-1;
    private static ModifiedResourceCostSet? costBuffer;

    internal static void Reset()
    {
        lastView=IntPtr.Zero;
        lastTick=-1;
    }

    internal static bool NewBattle(BattleView? view,int tick)
    {
        if(view==null)return false;
        IntPtr ptr=((Il2CppObjectBase)view).Pointer;
        bool changed=ptr!=lastView || tick<lastTick;
        if(changed)lastView=ptr;
        lastTick=tick;
        return changed;
    }

    private static T? ResolveService<T>(ServiceReference<T>? reference) where T : class
    {
        if(reference==null)return null;
        T? value=null;
        try{value=reference.Value;}
        catch(Exception){}
        return value ?? reference._service;
    }

    internal static string? WhyNot(Game? game,ILoadingManager? loader=null)
    {
        try
        {
            if(game==null)return "no Game";
            if(game.IsMultiplayerGame)return "Game.IsMultiplayerGame";
        }
        catch(Exception ex){return $"Game.IsMultiplayerGame unreadable ({ex.GetType().Name})";}
        try
        {
            if(Battle.Instance!=null && (Battle.IsMultiplayerGame || Battle.Instance._isMultiplayerGame))
                return "Battle.IsMultiplayerGame";
        }
        catch(Exception ex){return $"Battle.IsMultiplayerGame unreadable ({ex.GetType().Name})";}
        try
        {
            loader??=ResolveService<ILoadingManager>(UiHudUtil._loadingManagerReference);
            if(loader!=null && loader.IsMultiplayer)return "ILoadingManager.IsMultiplayer";
        }
        catch(Exception ex){return $"ILoadingManager.IsMultiplayer unreadable ({ex.GetType().Name})";}
        return null;
    }

    internal static bool TryReadWallet(BattleView? view,out float requisition,out float power)
    {
        requisition=0;power=0;
        if(view==null)return false;
        try
        {
            if(!view.SystemActorsReady || view.GameFinished)return false;
            var res=view.ResourceSystemActor;
            var me=view.LocalPlayerBattleSlotId;
            if(res==null || (int)me<=0)return false;
            requisition=res.GetResource(me,ResourceType.Requisition);
            power=res.GetResource(me,ResourceType.Power);
            return float.IsFinite(requisition) && float.IsFinite(power);
        }
        catch(Exception){return false;}
    }

    internal static bool TryReadUpgradeCost(BattleSlotId side,UpgradeOptionId optionId,out float requisition,out float power)
    {
        requisition=0;power=0;
        if((int)side<=0 || optionId==UpgradeOptionId.Invalid)return false;
        try
        {
            var sys=Battle.Instance?._upgradeSystem;
            if(sys==null)return false;
            costBuffer??=new ModifiedResourceCostSet();
            costBuffer.Clear();
            sys.GetUpgradeCost(side,optionId,costBuffer);
            var arr=costBuffer.ToArray();
            if(arr==null)return false;
            for(int i=0;i<arr.Length;i++)
            {
                var c=arr[i];
                if(c.TypeOfResource==ResourceType.Requisition)requisition+=c.Amount;
                else if(c.TypeOfResource==ResourceType.Power)power+=c.Amount;
            }
            return true;
        }
        catch(Exception){return false;}
    }
}
