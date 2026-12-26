using System;
using System.Threading;
using KingArt.UI.DataBindingItems.InGameHud;
using KingArt.UI.DataBindingItems.InGameHud.Strategem;

namespace Ultramar;

internal static partial class MacraggeGuard
{
    internal const string GuardIcon="UnitCardSpriteAtlas$$Square_UnitCard_SPM_DA_BladeGuard";
    internal const string OriginalIcon="UpgradeIconsAtlas$$Icon_strat_spm_reinforce_terminator";

    internal static StratagemSkillViewModel? ArtButton(Context c)
    {
        var s=Volatile.Read(ref active);
        return s!=null && s.C==c && Volatile.Read(ref s.Ui) is { } ui &&
            ui.Thread==Environment.CurrentManagedThreadId && OwnsButton(ui.Vm)?ui.Vm:null;
    }

    internal static int CardEntity(Context c)
    {
        var s=Volatile.Read(ref active);
        return s!=null && s.C==c && !Volatile.Read(ref s.Retired)?Volatile.Read(ref s.First)?.Entity??0:0;
    }

    internal static bool OwnsButton(StratagemSkillViewModel vm)
    {
        var s=Volatile.Read(ref active);
        if(s==null || vm==null || Volatile.Read(ref s.Bound) is not { } b)return false;
        try
        {
            var actor=vm._stratagemActor;
            return vm.Identifier==F2 && actor!=null && actor.Identifier==F2 &&
                actor.StratagemId==b.Id && s.Local() && b.Intact(s.Side);
        }
        catch(Exception e){s.Error("button identity",e);return false;}
    }

    // The tooltip is shared by the HUD. Only lease it for this hover and
    // restore fields that still hold our values. Never edit StratagemData.
    private sealed class Button
    {
        internal readonly StratagemSkillViewModel Vm;
        internal readonly int Thread=Environment.CurrentManagedThreadId;
        private readonly string? title,icon,hintTitle,hintBody;
        private string? writtenTitle,writtenBody;
        private ContextMenuTooltipViewModel? tip;
        private string? tipTitle,tipBody,tipIcon;
        internal bool Hovered;
        internal Button(StratagemSkillViewModel vm)
        {
            Vm=vm;title=vm.Title;icon=vm.Icon;
            hintTitle=vm.ToolTipTitle;hintBody=vm.ToolTipContent;
        }
        internal void Apply(Session session,bool tooltip)
        {
            bool first=Volatile.Read(ref session.First)==null;
            bool zh=session.C.Rules.PreferChinese();
            string name=first?(zh?"马库拉格近卫":"Guard of Macragge"):(zh?"剑卫老兵增援":"Bladeguard Reinforcements");
            string body=first?
                (zh?"雷鹰炮艇投送一队装备动力剑与盾牌的马库拉格近卫。每场仅首次成功增援获得专属强化；后续为老兵等级 4 的普通剑卫。":
                    "A Thunderhawk delivers the Guard of Macragge, armed with power swords and shields. Only the first successful call grants this guard. Later calls deliver level 4 Bladeguard."):
                (zh?"雷鹰炮艇投送一队老兵等级 4 的普通剑卫老兵，可正常晋升。本局不再增援专属近卫。":
                    "A Thunderhawk delivers regular level 4 Bladeguard Veterans, eligible for normal promotion. The unique guard cannot be recalled.");
            if(writtenTitle!=name && tip!=null)ReleaseTip();
            if(Vm.Title!=name)Vm.Title=name;
            if(Vm.ToolTipTitle!=name)Vm.ToolTipTitle=name;
            if(Vm.ToolTipContent!=body)Vm.ToolTipContent=body;
            // StrategemAbility binds its picture to Icon, with an INVERTED
            // HasImageIcon visibility gate. Writing ImageIcon hides the art.
            if(Vm.Icon==OriginalIcon || string.IsNullOrEmpty(Vm.Icon))Vm.Icon=GuardIcon;
            writtenTitle=name;writtenBody=body;
            if(!Hovered || !tooltip && tip!=null || Vm._tooltip is not { } shared)return;
            if(tip?.Pointer!=shared.Pointer)
            {
                ReleaseTip();
                tip=shared;tipTitle=shared.Title;tipBody=shared.Description;tipIcon=shared.Icon;
            }
            if(shared.Title!=name)shared.Title=name;
            if(shared.Description!=body)shared.Description=body;
            if(shared.Icon==OriginalIcon)shared.Icon=GuardIcon;
        }
        internal void ReleaseTip()
        {
            var shared=tip;
            tip=null;
            if(shared==null || Thread!=Environment.CurrentManagedThreadId)return;
            if(shared.Title==writtenTitle)shared.Title=tipTitle!;
            if(shared.Description==writtenBody)shared.Description=tipBody!;
            if(shared.Icon==GuardIcon)shared.Icon=tipIcon!;
        }
        internal void Release()
        {
            if(Thread!=Environment.CurrentManagedThreadId)return;
            ReleaseTip();
            if(Vm.Title==writtenTitle)Vm.Title=title!;
            if(Vm.Icon==GuardIcon)Vm.Icon=icon!;
            if(Vm.ToolTipTitle==writtenTitle)Vm.ToolTipTitle=hintTitle!;
            if(Vm.ToolTipContent==writtenBody)Vm.ToolTipContent=hintBody!;
        }
    }

    private sealed partial class Session
    {
        internal Button? Ui;
        internal void DropUi()=>Interlocked.Exchange(ref Ui,null)?.Release();
    }
    private static void Refresh(StratagemSkillViewModel __instance)
    {
        var s=Volatile.Read(ref active);
        if(s==null || __instance==null)return;
        try
        {
            if(!OwnsButton(__instance))
            {
                if(s.Ui?.Vm.Pointer==__instance.Pointer)s.DropUi();
                return;
            }
            if(s.Ui?.Vm.Pointer!=__instance.Pointer)
            {
                s.DropUi();
                s.Ui=new Button(__instance);
            }
            s.Ui.Apply(s,false);
        }
        catch(Exception e){s.Error("button",e);}
    }
    private static void Hint(StratagemSkillViewModel __instance)
    {
        var s=Volatile.Read(ref active);
        if(s==null)return;
        try
        {
            if(s.Ui is { Hovered:true } button && button.Vm.Pointer==__instance.Pointer && OwnsButton(__instance))
                button.Apply(s,true);
        }
        catch(Exception e){s.Error("tooltip",e);}
    }
    private static void Hover(StratagemSkillViewModel __instance,bool __0)
    {
        var s=Volatile.Read(ref active);
        if(s==null)return;
        try
        {
            if(__0)Refresh(__instance);
            if(s.Ui is not { } button || button.Vm.Pointer!=__instance.Pointer)return;
            button.Hovered=__0;
            if(__0)Hint(__instance);
            else button.ReleaseTip();
        }
        catch(Exception e){s.Error("hover",e);}
    }
    private static void Clean(StratagemSkillViewModel __instance)
    {
        var s=Volatile.Read(ref active);
        if(s==null)return;
        try{if(s.Ui?.Vm.Pointer==__instance.Pointer)s.DropUi();}
        catch(Exception e){s.Error("cleanup",e);}
    }
}
