using System;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Public.Actors;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.GameCore.Services;
using KingArt.UI.DataBindingItems.InGameHud;
using KingArt.UI.DataBindingItems.InGameHud.Upgrades;
using UnityEngine;
using Entries=Il2CppSystem.Collections.Generic.List<KingArt.UI.DataBindingItems.InGameHud.Upgrades.UpgradeCreationData>;

namespace Ultramar;

internal sealed partial class RankPanel
{
    private float nextAnchor;
    private Il2CppStructArray<Vector3>? corners;
    static partial void ConnectGear(RankPanel p)
    {
        bool Observe(Type t,string method,Type[] parameters,string handler,bool before)
        {
            try
            {
                var m=AccessTools.Method(t,method,parameters)??throw new MissingMethodException(method);
                var prior=Harmony.GetPatchInfo(m);
                var hooks=before?prior?.Prefixes:prior?.Postfixes;
                if(hooks?.Any(h=>h.owner==p.context.Patches.Id)==true)return true;
                var h=new HarmonyMethod(typeof(RankPanel),handler);
                p.context.Patches.Patch(m,prefix:before?h:null,postfix:before?null:h);
                return true;
            }
            catch(Exception e){p.Once("dock:"+method,method+" fallback: "+e.GetBaseException().Message);return false;}
        }
        Observe(typeof(UpgradeModuleViewModel),nameof(UpgradeModuleViewModel.Update),
            new[]{typeof(UpdateInfo)},nameof(FollowWargear),false);
        Observe(typeof(UpgradeSlotSection),nameof(UpgradeSlotSection.SetUpgrades),
            new[]{typeof(Entries),typeof(bool),typeof(bool),typeof(int)},nameof(KeepStockRow),true);
        bool direct=Observe(typeof(UpgradeSlotSection),nameof(UpgradeSlotSection.SetSlot),
            new[]{typeof(int),typeof(EntityUpgradesActor),typeof(bool),typeof(bool),typeof(EntityUpgradeSlotActor),
                  typeof(int),typeof(string),typeof(UpgradeProgressActor),typeof(int).MakeByRefType()},
            nameof(KeepStockSlot),true);
        bool tooltip=Observe(typeof(UpgradeItemViewModel),nameof(UpgradeItemViewModel.UpdateToolTip),
            new[]{typeof(bool)},nameof(TooltipReady),true);
        p.Once("gear-hf1",$"[GearHF1] guards: direct={direct} tooltip={tooltip}");
    }

    // A rifle already spans two cells. Do not let the promoted squad's
    // extra Single slot consume the last native wargear option or hotkey.
    // Filter only the view's temporary list, never the simulation or actors.
    private static void KeepStockRow(ref Entries __0)
    {
        var p=Volatile.Read(ref live);
        if(p==null || p.thread!=Environment.CurrentManagedThreadId || __0==null)return;
        try
        {
            if(!p.InSession() || __0.Count is <1 or >64)return;
            var v=p.game.BattleView;
            if(v==null || v.GameFinished || !v.SystemActorsReady)return;
            ulong omitted=0;
            int count=0;
            for(int i=0;i<__0.Count;i++)
            {
                var entry=__0[i];
                if(entry==null || !p.PrivateGear(entry.EntityId,entry.EntityUpgradeSlotActor))continue;
                omitted|=1UL<<i;
                count++;
            }
            if(count==0)return;
            var native=new Entries();
            for(int i=0;i<__0.Count;i++)if((omitted&(1UL<<i))==0)native.Add(__0[i]);
            if(native.Count!=__0.Count-count)return;
            __0=native;
            p.Once($"stock:{native.Count}:{count}",$"hidden {count} private promotion slots; preserved {native.Count} stock entries");
        }
        catch(Exception e){p.Once("stock-row","stock row unchanged: "+e.GetBaseException().Message);}
    }

    private bool PrivateGear(int entity,EntityUpgradeSlotActor? slot)
    {
        string? tag=slot?.SlotTag;
        if(entity<=0 || slot==null || tag==null || !tag.StartsWith("um_upg_um_",StringComparison.Ordinal) ||
           !context.Rules.EnablePanel || !InSession())return false;
        var view=game.BattleView;
        if(view==null || view.GameFinished || !view.SystemActorsReady ||
           !view.EntitySystemActor.TryGetActor(entity,out var actor) || actor==null ||
           actor.EntityId!=entity || actor.BattleSlotId!=view.LocalPlayerBattleSlotId)return false;
        var profile=context.Match(actor.Identifier);
        var rule=Array.Find(context.Rules.Promotions,r=>r.Unit==profile?.Id && tag=="um_"+r.Id);
        return rule!=null && Promotions.OwnsEquipmentSlot(context,entity,actor.BattleSlotId,slot.Id,rule);
    }

    // The skirmish action grid also builds slots directly from its actor
    // dictionary. Patch 2 interprets true as "continue" without consuming
    // an order key. Leave slotsLeft and the original actors untouched.
    private static bool KeepStockSlot(int __0,EntityUpgradesActor __1,EntityUpgradeSlotActor __4,ref bool __result)
    {
        var p=Volatile.Read(ref live);
        if(p==null || p.thread!=Environment.CurrentManagedThreadId || __1==null || __4==null)return true;
        try
        {
            if(__1.EntityId!=__0 || (int)__1._battleSlotId!=p.context.ChapterSlot ||
               !p.PrivateGear(__0,__4))return true;
            p.Once("direct:"+__4.SlotTag,$"[GearHF1] private slot omitted from stock grid: {__4.SlotTag}");
            __result=true;
            return false;
        }
        catch(Exception e){p.Once("gear-slot","slot left native: "+e.GetBaseException().Message);return true;}
    }

    // A pooled item can outlive the row that supplied its conditions. Only
    // defer a broken tooltip, never Update, OnHovered, the order or payment.
    private static bool TooltipReady(UpgradeItemViewModel __instance)
    {
        var p=Volatile.Read(ref live);
        if(p==null || __instance==null || p.thread!=Environment.CurrentManagedThreadId)return true;
        try
        {
            var actor=__instance._upgradeOptionActor;
            var id=actor?.Identifier ?? __instance.UpgradeIdentifier;
            if(string.IsNullOrEmpty(id))return true;
            bool kit=id is "upg_spm_infiltrat_cp" or "upg_spm_infiltrat_heal";
            if(!kit && !id.StartsWith("upg_um_",StringComparison.Ordinal))return true;
            int entity=__instance._entityId;
            var parent=__instance.SlotItemViewModel;
            var owner=__instance._entityUpgradesActor ?? parent?.EntityUpgradesActor;
            var slot=parent?.UpgradeSlotActor;
            if(entity<=0 || owner==null || owner.EntityId!=entity || parent==null || parent.EntityId!=entity ||
               slot==null || (int)owner._battleSlotId!=p.context.ChapterSlot || !p.InSession())return true;
            if(kit)
            {
                if(!p.OwnsRefit(entity,owner,slot))return true;
            }
            else if(slot.SlotTag!="um_"+id || !p.PrivateGear(entity,slot))return true;

            string? reason=MissingTooltipData(__instance,actor);
            if(reason==null)return true;
            p.Once("tip:"+id+":"+reason,$"[GearHF1] deferred {id} tooltip only: {reason}");
            return false;
        }
        catch(Exception e){p.Once("gear-tip","tooltip left native: "+e.GetBaseException().Message);return true;}
    }

    private bool OwnsRefit(int entity,EntityUpgradesActor owner,EntityUpgradeSlotActor slot)
    {
        if(!context.PrivateRoster || context.ChapterSlot<=0 || context.Conquest || context.RollbackFailed ||
           !context.Rules.Enabled || context.Rules.AuditOnly || !context.Rules.EnablePanel ||
           !context.Rules.EnablePromotions || slot.SlotTag!="equipment" || slot.SlotState!=UpgradeSlotState.Upgrading)return false;
        var installed=slot.SlottedUpgrade;
        if(string.IsNullOrEmpty(installed))installed=slot.UpgradeOptionActor?.Identifier;
        if(installed is not ("upg_spm_infiltrat_cp" or "upg_spm_infiltrat_heal"))return false;
        var v=game.BattleView;
        return v!=null && v.SystemActorsReady && !v.GameFinished && owner._battleSlotId==v.LocalPlayerBattleSlotId &&
            v.LocalPlayerBattleSlotId==game.LocalPlayerBattleSlotId &&
            v.EntitySystemActor.TryGetActor(entity,out var actor) && actor!=null && actor.EntityId==entity &&
            actor.BattleSlotId==owner._battleSlotId && context.Match(actor.Identifier)?.Id=="unit_spm_infiltrat_boltcarbine_default" &&
            v.UpgradeSystemActor.TryGetUpgradeOptionsActor(entity,out var current) && current?.Pointer==owner.Pointer &&
            owner._upgradeSlotDictionary!=null && owner._upgradeSlotDictionary.TryGetValue(slot.Id,out var liveSlot) &&
            liveSlot?.Pointer==slot.Pointer;
    }

    private static string? MissingTooltipData(UpgradeItemViewModel item,UpgradeOptionActor? option)
    {
        if(option==null)return "option";
        if(item._tooltip==null || item._tooltipStringBuilder==null)return "view";
        var tests=option.ConditionsActor;
        if(tests==null)return null;
        var conditions=tests.Conditions;
        if(conditions==null)return "conditions";
        if(conditions.Count==0)return null; // A legitimate unconditional option needs no condition rows.
        var config=item._entityUpgradeOptionData;
        if(config==null || config.Upgrade==null || config.Upgrade.Identifier!=option.Identifier)return "slot metadata";
        var list=config.UpgradeConditions?._list;
        if(list==null || list.Count!=conditions.Count)return "condition metadata";
        for(int i=0;i<list.Count && i<64;i++)
            if(list[i]==null || conditions[i]==null)return "condition row";
        return null;
    }

    private static void FollowWargear(UpgradeModuleViewModel __instance)
    {
        var p=Volatile.Read(ref live);
        if(p==null || p.thread!=Environment.CurrentManagedThreadId || p.shown is not { } row)return;
        try
        {
            float now=Time.unscaledTime;
            if(now<p.nextAnchor || !p.InSession() || __instance._mainEntityId!=row.Entity)return;
            p.nextAnchor=now+.20f;
            var items=__instance.MainUpgradeSection?.UpgradeSlotItems;
            if(items==null || items.Count is <1 or >24)return;
            var c=p.corners??=new Il2CppStructArray<Vector3>(4L);
            Dock? best=null;
            for(int i=0;i<items.Count;i++)
            {
                var entry=items[i];
                var r=entry?.RectTransform;
                if(r==null || !r.gameObject.activeInHierarchy || !entry!.IsVisible)continue;
                var canvas=r.GetComponentInParent<Canvas>();
                if(canvas==null)continue;
                var cam=canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera;
                r.GetWorldCorners(c);
                var lo=RectTransformUtility.WorldToScreenPoint(cam,c[0]);
                var hi=RectTransformUtility.WorldToScreenPoint(cam,c[1]);
                if(Dock.TryAnchor(lo.x,(lo.y+hi.y)*.5f,hi.y-lo.y,out var dock) &&
                    (!best.HasValue || dock.Right>best.Value.Right))best=dock;
            }
            if(best is { } anchor)
            {
                p.Anchor(row.Entity,anchor);
                p.Once("dock:"+row.Rule.Id,$"aligned to equipment: {row.Rule.Id} right={anchor.Right:F0} bottom={anchor.Bottom:F0}");
            }
        }
        catch(Exception e)
        {
            p.nextAnchor=Time.unscaledTime+3;
            p.Once("anchor-error","using reference equipment position: "+e.GetBaseException().Message);
        }
    }
}
