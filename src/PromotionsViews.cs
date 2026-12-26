using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime;
using KingArt.BattleLib;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.ListWrapper;
using KingArt.Localization.Internal.Text;
using UnityEngine;
using UiUpgrade = KingArt.Data.UpgradeData;
using UiAction = KingArt.Data.AbstractActionConfigData;
using UiCondition = KingArt.Data.AbstractConditionConfigData;
using UObject = UnityEngine.Object;

namespace Ultramar;

internal static partial class Promotions
{
    private const string TextPrefix="UM_PROMOTION_";
    private static readonly Dictionary<string,UiUpgrade> Views=new(StringComparer.Ordinal);
    private static Catalog? activeText;

    // Read the presentation actor, not simulation objects on Unity's thread.
    // Neither a queued purchase nor an empty slot counts as a finished guard.
    internal static bool Installed(BattleView view,int unitEntityId,string upgrade)
    {
        if(unitEntityId<=0 || view==null || Volatile.Read(ref activeText)==null)return false;
        try
        {
            if(!view.SystemActorsReady || view.GameFinished)return false;
            var system=view.UpgradeSystemActor;
            if(system==null || !system.TryGetUpgradeOptionsActor(unitEntityId,out var actor) ||
               actor==null || actor.EntityId!=unitEntityId)return false;
            // IL2CPP's nested Dictionary.ValueCollection/Enumerator wrappers
            // can fail type initialization. Use the closed dictionary only.
            var slots=actor._upgradeSlotDictionary;
            if(slots==null)return false;
            int count=slots.Count;
            if(count is <1 or >64)return false;
            for(int i=0,found=0;i<=64 && found<count;i++)
            {
                if(!slots.TryGetValue(i,out var slot))continue;
                found++;
                if(slot!=null && slot.SlotState==UpgradeSlotState.Installed &&
                   slot.SlottedUpgrade==upgrade)return true;
            }
        }
        catch(Exception)
        {
            // The view can retire or replace recycled actors during selection.
            // Cosmetic consumers must leave the original appearance alone.
        }
        return false;
    }

    private static string NameKey(PromotionRule rule)=>TextPrefix+rule.Id+"_NAME";
    private static string DescKey(PromotionRule rule)=>TextPrefix+rule.Id+"_DESC";

    // Called only from the Unity host's main thread, never from simulation
    // hooks. These are private views, not registered stock assets.
    internal static void PrepareViews(Rules rules,Action<string> warn)
    {
        if(!rules.Enabled || !rules.EnablePromotions || rules.AuditOnly || Views.Count!=0)return;
        try
        {
            foreach(var p in rules.Promotions)
            {
                var view=ScriptableObject.CreateInstance(Il2CppType.Of<UiUpgrade>()).Cast<UiUpgrade>();
                Views.Add(p.Id,view);
                view.hideFlags=HideFlags.HideAndDontSave;
                view.name=p.Id;
                view._identifier=p.Id;
                view.DisplayName=p.Title(rules.PreferChinese());
                view.IsWIP=false;
                view.HideIfConditionsFail=false;
                view.LocaKeyNameOverride=NameKey(p);
                view.LocaKeyDescriptionOverride=DescKey(p);
                view.AlternativeLocaKeyName=NameKey(p);
                view.AlternativeLocaKeyDescription=DescKey(p);
                view.VisualBalancingModifiers=new KingArt.Data.UIBalancingModifierData();
                view.TransferableFromUpgrades=new Il2CppSystem.Collections.Generic.List<UiUpgrade>();
                view.InterchangeableWithUpgrades=new Il2CppSystem.Collections.Generic.List<UiUpgrade>();
                view.UpgradeEffects=new ActionDataList{_list=new Il2CppSystem.Collections.Generic.List<UiAction>()};
                view.RevertEffects=new ActionDataList{_list=new Il2CppSystem.Collections.Generic.List<UiAction>()};
                view.PauseUpgradeConditions=new ConditionDataList{_list=new Il2CppSystem.Collections.Generic.List<UiCondition>()};
            }
        }
        catch(Exception e)
        {
            warn(Prefix+"view initialization failed, promotions disabled: "+e.Message);
            ReleaseViews();
        }
    }

    internal static void ReleaseViews()
    {
        if(Volatile.Read(ref activeText)!=null)return;
        foreach(var item in Views)
        {
            // Never destroy a Unity object still held by the game's lookup.
            if(UiUpgrade.DataByName!=null && UiUpgrade.DataByName.TryGetValue(item.Key,out var data)
               && data?.Pointer==item.Value.Pointer)continue;
            UObject.Destroy(item.Value);
        }
        Views.Clear();
    }

    private readonly record struct LocalText(string Zh,string En);
    private sealed class Catalog
    {
        internal readonly Rules Rules;
        internal readonly ConcurrentDictionary<string,LocalText> Keys=new(StringComparer.OrdinalIgnoreCase);
        internal bool FallbackZh;
        internal Catalog(Rules rules){Rules=rules;FallbackZh=rules.PreferChinese();}
    }

    private static LocalText Descriptions(PromotionRule rule,PromotionRule? previous)
    {
        var gate=rule.Gate switch {
            "BarracksII"=>new LocalText("二级兵营","Barracks II"),
            "SanctumII"=>new LocalText("二级圣所","Sanctum II"),
            "ArmouryII"=>new LocalText("二级军械库","Armoury II"),
            _=>throw new InvalidOperationException("unknown gate")
        };
        string priorZh=previous==null?"":"、"+previous.Title(true);
        string priorEn=previous==null?"":", "+previous.Title(false);
        string rankZh=rule.MinLevel>0?$"、老练 {rule.MinLevel} 级":"";
        string rankEn=rule.MinLevel>0?$", veterancy {rule.MinLevel}":"";
        var ap=rule.Id switch {
            "upg_um_executioner"=>new LocalText("普通弹穿甲目标：等离子 8，重激光 10。","Normal shot AP target: plasma 8, heavy laser 10."),
            "upg_um_macragge"=>new LocalText("普通弹穿甲目标：等离子和重激光均为 10。","Normal shot AP target: plasma and heavy laser 10."),
            "upg_um_scoutelite"=>new LocalText("卡宾枪穿甲 2 → 3，视野 +15%。","Carbine AP 2 to 3, vision +15%."),
            "upg_um_honoured"=>new LocalText($"加特林穿甲 +{rule.Penetration}，普通等离子穿甲 {PromotionRule.HonouredPlasmaAP}，过载不变。",
                $"Gatling AP +{rule.Penetration}, regular plasma AP {PromotionRule.HonouredPlasmaAP}. Overcharge unchanged."),
            _=>new LocalText($"主武器穿甲 +{rule.Penetration}。不影响技能和指挥官。",
                $"Primary weapon AP +{rule.Penetration}. Abilities and commanders excluded.")
        };
        bool eliteInfantry=rule.Requires!="" && !rule.Unique;
        return new LocalText(
            $"需要{gate.Zh}{priorZh}{rankZh}。完成后不可撤销。"+
            $"\n费用：{rule.Req} 征用、{rule.Power} 电力，{rule.Seconds} 秒。"+
            $"\n基础装备目标：生命 {rule.Hp}，远程/近战 {rule.Ranged:0.##}/{rule.Melee:0.##}。"+
            "\n"+ap.Zh+(eliteInfantry?"\n完成二阶后按原价补员。":"")+(rule.Unique?"\n本方限一台，含晋升中的车辆。":$"\n建议编入 {rule.Limit} 队，不限购。"),
            $"Requires {gate.En}{priorEn}{rankEn}. Permanent on completion."+
            $"\nCost: {rule.Req} requisition, {rule.Power} power, {rule.Seconds}s."+
            $"\nBase targets: {rule.Hp} HP, ranged/melee {rule.Ranged:0.##}/{rule.Melee:0.##}."+
            "\n"+ap.En+(eliteInfantry?"\nStandard reinforcement prices after promotion.":"")+(rule.Unique?"\nOne per side, including vehicles in training.":$"\nSuggested: {rule.Limit}. No hard cap."));
    }

    // MCM edits a managed language field only. Update Unity fallback names on the main thread.
    internal static void RefreshLanguage()
    {
        var table=Volatile.Read(ref activeText);
        if(table==null)return;
        bool zh=table.Rules.PreferChinese();
        if(zh==table.FallbackZh)return;
        table.FallbackZh=zh;
        foreach(var p in table.Rules.Promotions)
        {
            if(!ReferenceEquals(table,Volatile.Read(ref activeText)))return;
            try{if(Views.TryGetValue(p.Id,out var view) && view!=null)view.DisplayName=p.Title(zh);}
            catch(Exception){/* A retired view still has its private localization key. */}
        }
    }
    private static void BeginSession(Context c)
    {
        Check(Views.Count==c.Rules.Promotions.Length,"UI assets unavailable; no paid upgrades registered");
        var table=new Catalog(c.Rules);
        foreach(var p in c.Rules.Promotions)
        {
            var prior=p.Requires==""?null:Array.Find(c.Rules.Promotions,previous=>previous.Id==p.Requires);
            Check(table.Keys.TryAdd(NameKey(p),new LocalText(p.Title(true),p.Title(false))) &&
                  table.Keys.TryAdd(DescKey(p),Descriptions(p,prior)),
                  "duplicate promotion localization key: "+p.Id);
        }
        // The host owns the Harmony handle and removes its patches at unload.
        // During menus / another battle the hooks below are strict no-ops.
        foreach(var (name,callback) in new[]{
            (nameof(LocalizationTextManager.LocalizeString),nameof(Localize)),
            (nameof(LocalizationTextManager.HasKey),nameof(HasKey))})
        {
            var method=AccessTools.Method(typeof(LocalizationTextManager),name)
                ?? throw new MissingMethodException(name);
            if(Harmony.GetPatchInfo(method)?.Prefixes.Any(x=>x.owner==c.Patches.Id)==true)continue;
            c.Patches.Patch(method,prefix:new HarmonyMethod(typeof(Promotions),callback));
        }
        Check(Interlocked.CompareExchange(ref activeText,table,null)==null,"previous session is still active");
        c.Undo(()=>Interlocked.CompareExchange(ref activeText,null,table));
    }

    private static bool Localize(string __0,ref string __result)
    {
        var table=Volatile.Read(ref activeText);
        if(table==null || string.IsNullOrEmpty(__0))return true;
        if(table.Keys.TryGetValue(__0,out var value))
        {
            __result=table.Rules.PreferChinese()?value.Zh:value.En;
            return false;
        }
        // Shared stock weapon and building keys can be requested while an
        // Ultramarines squad is selected. Only localize our private keys.
        return true;
    }
    private static bool HasKey(string __0,ref bool __result)
    {
        var table=Volatile.Read(ref activeText);
        if(table==null || __0==null || !table.Keys.ContainsKey(__0))return true;
        __result=true;
        return false;
    }

    private static void RegisterView(Context c,PromotionRule p,UpgradeSimulationData model,UiUpgrade source)
    {
        var view=Views[p.Id];
        var registry=UiUpgrade.DataByName;
        Check(!registry.ContainsKey(p.Id),"display id collision");
        c.Undo(()=>{
            if(registry.TryGetValue(p.Id,out var item) && item is not null)
            {
                Check(item.Pointer==view.Pointer,"view replaced by another mod: "+p.Id);
                Check(registry.Remove(p.Id),"view was not released: "+p.Id);
            }
            view.SimulationData=null;
        });
        view.SimulationData=model;
        view._identifier=p.Id;
        view.DisplayName=p.Title(c.Rules.PreferChinese());
        view.LocaKeyNameOverride=NameKey(p);
        view.LocaKeyDescriptionOverride=DescKey(p);
        view.Icon=source.Icon;
        view.AlternativeIcon=source.Icon;
        view.OverheadIcon=source.OverheadIcon;
        view.IsImageIcon=source.IsImageIcon;
        Check(view._identifier==p.Id && view.SimulationData?.Pointer==model.Pointer,
              $"UI wiring mismatch for {p.Id}, raw={view._identifier}");
        registry.Add(p.Id,view);
        Check(UiUpgrade.TryGetData(p.Id,out var read) && read is not null && read.Pointer==view.Pointer,
              "new view could not be read back: "+p.Id);
        // Patch 2 can decorate/normalize the override strings. Translate the
        // actual getters as well, but never capture a stock or generic key.
        try
        {
            string? title=view.LocaKeyName, description=view.LocaKeyDescription;
            c.Log($"{Prefix}UI registered={p.Id}, raw={view._identifier}, getter={view.Identifier}, "+
                  $"nameKey={title??"<null>"}, descKey={description??"<null>"}");
            if(string.Equals(title,description,StringComparison.OrdinalIgnoreCase))
            {
                c.Warn(Prefix+p.Id+" duplicate native localization keys; keeping private overrides only");
                return;
            }
            BindAlias(c,p,title,NameKey(p));
            BindAlias(c,p,description,DescKey(p));
        }
        catch(Exception e)
        {
            c.Warn(Prefix+p.Id+" UI alias unavailable: "+e.Message);
        }
    }

    private static void BindAlias(Context c,PromotionRule p,string? key,string canonical)
    {
        var table=Volatile.Read(ref activeText);
        if(table==null || string.IsNullOrWhiteSpace(key) || table.Keys.ContainsKey(key))return;
        if(key.Length>256 || !key.Contains(p.Id,StringComparison.OrdinalIgnoreCase))
        {
            c.Warn(Prefix+p.Id+" ignored a non-private localization alias");
            return;
        }
        if(table.Keys.TryGetValue(canonical,out var text) && table.Keys.TryAdd(key,text))
            c.Undo(()=>table.Keys.TryRemove(key,out _));
    }
}
