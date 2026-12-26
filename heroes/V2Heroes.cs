using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib.Config;
using NativeStrings=Il2CppSystem.Collections.Generic.List<string>;

namespace Ultramar;

internal static partial class V2Heroes
{
    private static readonly Dictionary<string,Publication> published=new(StringComparer.Ordinal);
    private static readonly Stack<Action> undo=new();
    private static readonly HashSet<string> notices=new(StringComparer.Ordinal);
    private static readonly object noticeLock=new();
    private static Action<string> info=_=>{},warn=_=>{};
    private static Kit? installed;
    private static volatile bool declared,registered,disabled;
    private static bool configuring,lastChinese;
    private static int uiThread,attempts;
    private static long nextPoll;
    internal static bool Ready=>registered && declared && !disabled && V2Kit.Ready;

    private static void Once(string tag,string text,bool warning=false)
    {
        lock(noticeLock){if(notices.Count>=32 || !notices.Add(tag))return;}
        (warning?warn:info)("[UM Heroes] "+text);
    }
    private static void WarnOnce(string tag,Exception error)=>
        Once(tag,tag+": "+error.GetBaseException().Message,true);

    internal static void Install(Assembly kit,Harmony patches,Action<string> log,Action<string> warning)
    {
        if(installed!=null)throw new InvalidOperationException("hero binding already installed");
        var api=new Kit(kit);
        info=log;warn=warning;
        uiThread=Environment.CurrentManagedThreadId;
        static HarmonyMethod Hook(string name)=>
            new(typeof(V2Heroes).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!);
        patches.Patch(api.Select,prefix:Hook(nameof(SupplyHeroes)));
        patches.Patch(api.Preflight,postfix:Hook(nameof(HomeChecked)));
        patches.Patch(api.Ensure,postfix:Hook(nameof(PickerChecked)));
        installed=api;
        info("[UM Heroes] lobby cards armed; no changes to native HQ or command abilities; waiting for registered game data");
    }

    private static void SupplyHeroes(Faction __0,ref IEnumerable<string> __1,string __2)
    {
        if(installed==null || !V2Kit.Loading || (int)__0!=SideValue || __2!=FactionId || declared)return;
        try
        {
            if(__1!=null)
                foreach(var _ in __1){Once("foreign-menu","another commander provider owns this picker",true);return;}
            __1=Array.ConvertAll(Officers,x=>x.Id);
            declared=true;
            Once("declared",$"{Officers.Length} private commander IDs supplied to the Ultramarines picker");
        }
        catch(Exception e){WarnOnce("selection",e);}
    }

    private static void HomeChecked(Faction __0,ref string __1,ref bool __result)
    {
        if(installed==null || !declared || (int)__0!=SideValue || !__result)return;
        if(Ready)return;
        __result=false;
        __1="Ultramarines lobby cards not yet verified";
    }

    private static void PickerChecked(ScenarioConfig __0,object __1)
    {
        if(!Ready || __0==null || __1==null)return;
        try
        {
            if(__1.GetType().GetField("Faction")?.GetValue(__1) is not Faction f || (int)f!=SideValue)return;
            var table=__0.FactionsAvailableHeroes;
            if(table==null || !table.TryGetValue(f,out var selected) || selected==null || selected.Count!=Officers.Length)
            {Once("picker-missing","picker does not contain the expected commander pair",true);return;}
            for(int i=0;i<Officers.Length;i++)
                if(selected[i]!=Officers[i].Id){Once("picker-mismatch","unexpected picker row; leaving selection alone",true);return;}
            Once("picker","Calgar and Tigurius read back from the skirmish scenario");
            // This table belongs to the scenario. Inspect it, but never add
            // missing stock heroes or assume that four entries are four unique IDs.
            if(!table.TryGetValue(Faction.SpaceMarine,out var stock) || stock==null)
            {Once("stock-picker-absent","picker table: UM=2/2 SM=absent; scenario left unchanged");return;}
            int size=stock.Count;
            if(size<0 || size>32)return;
            int mask=0;
            for(int i=0;i<size;i++)
                mask|=stock[i] switch{
                    "unit_spm_termcptuniq_default"=>1,
                    "unit_spm_chflibruniq_default"=>2,
                    "unit_spm_phoboscptuniq_default"=>4,
                    "unit_spm_chaplainuniq_default"=>8,
                    _=>0
                };
            Once($"stock-picker-{size}-{mask}",
                $"picker table: UM=2/2 SM={System.Numerics.BitOperations.PopCount((uint)mask)}/4 rows={size} mask={mask}; read only");
        }
        catch(Exception e){WarnOnce("picker",e);}
    }

    // Call on the Unity thread. The ModKit DataReady event occurs at first
    // producer spawn, too late for both the lobby picker and Conquest menus.
    internal static void Tick()
    {
        if(installed==null || !declared || !V2Kit.Ready || disabled)return;
        if(!registered && !configuring)uiThread=Environment.CurrentManagedThreadId;
        if(uiThread!=Environment.CurrentManagedThreadId)return;
        long now=Environment.TickCount64;
        if(now<nextPoll && (!registered || V2Status.Chinese==lastChinese))return;
        nextPoll=now+1000;
        if(!EnsureRegistered())return;
        try
        {
            bool chinese=V2Status.Chinese;
            if(chinese==lastChinese)return;
            foreach(var item in published.Values)
                if(Published(item))item.Card.DisplayName=chinese?item.Hero.Chinese:item.Hero.English;
            lastChinese=chinese;
        }
        catch(Exception e){WarnOnce("language",e);}
    }

    internal static bool EnsureRegistered()
    {
        var api=installed;
        if(api==null || !declared || !V2Kit.Ready || disabled)return false;
        if(uiThread!=Environment.CurrentManagedThreadId)return Ready;
        if(configuring)return false;
        configuring=true;
        try
        {
            if(published.Count!=0)
            {
                // Cloned HQs belong to one match, commander definitions to the
                // menu. Do not issue another set of names while a scene only
                // temporarily lacks one half of the native data registries.
                int complete=0,absent=0;
                foreach(var item in published.Values)
                {
                    switch(Inspect(item))
                    {
                        case Presence.Verified:complete++;break;
                        case Presence.Missing:absent++;break;
                        case Presence.Foreign:
                            registered=false;
                            disabled=true;
                            Once("ownership","private hero owner changed; no replacement will be overwritten",true);
                            return false;
                    }
                }
                registered=complete==Officers.Length;
                if(registered)return true;
                if(absent!=Officers.Length)return false;
                foreach(var hero in Officers)if(!TryDonor(hero,out _,out _))return false;
                if(!Withdraw()){disabled=true;return false;}
                Once("renew","old private tables retired; rebuilding against the new stock roster");
            }
            foreach(var hero in Officers)
                if(!TryDonor(hero,out _,out _))return false;
            attempts++;
            foreach(var hero in Officers)published.Add(hero.Id,Publish(api,hero,undo));
            lastChinese=V2Status.Chinese;
            registered=true;
            attempts=0;
            Once("registry",$"registered {published.Count}/{Officers.Length} private commanders with Hero, Reviver, UI and loadout; faction={SideValue}");
            return true;
        }
        catch(Exception e)
        {
            bool constructing=attempts>0;
            registered=false;
            WarnOnce("registration",e);
            if(constructing && (!Withdraw() || attempts>=3))disabled=true;
            return false;
        }
        finally{configuring=false;}
    }

    private static bool Withdraw()
    {
        bool ok=true;
        while(undo.Count>0)
        {
            try{undo.Pop()();}
            catch(Exception e){ok=false;WarnOnce("withdraw",e);}
        }
        published.Clear();
        return ok;
    }

    internal static void Stop()
    {
        installed=null;
        registered=declared=false;
        if(uiThread==Environment.CurrentManagedThreadId)disabled=!Withdraw();
        else if(undo.Count!=0)
        {
            disabled=true;
            Once("off-thread","off-thread unload: no Unity access, restart the game before reloading",true);
        }
        attempts=0;nextPoll=0;
        info=_=>{};warn=_=>{};
        lock(noticeLock)notices.Clear();
    }
}
