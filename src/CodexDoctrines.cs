using System;
using System.Linq;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.GameCore.Services;
using KingArt.GameLib;
using KingArt.UI.DataBindingItems.InGameHud;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace Ultramar;

internal sealed partial class RankPanel
{
    // The promotion service retains the verified game even when nothing is selected.
    internal static BattleView? DoctrineView(Context owner)
    {
        var p=Volatile.Read(ref live);
        if(p==null || p.context!=owner || !p.InSession() ||
           p.game.State!=GameState.LocalPlaying || (int)p.game.LocalPlayerBattleSlotId!=owner.ChapterSlot)return null;
        var v=p.game.BattleView;
        return v!=null && !v.GameFinished && v.SystemActorsReady &&
            (int)v.LocalPlayerBattleSlotId==owner.ChapterSlot?v:null;
    }
}

internal static partial class CodexDoctrines
{
    private static Bar? bar;

    static partial void HookBar(State s)
    {
        try
        {
            var target=AccessTools.Method(typeof(SelectedEntityContextMenuViewModel),
                nameof(SelectedEntityContextMenuViewModel.UpdateInfo),new[]{typeof(UpdateInfo)}) ??
                throw new MissingMethodException("context menu.UpdateInfo");
            if(Harmony.GetPatchInfo(target)?.Postfixes.Any(h=>h.owner==s.C.Patches.Id)==true)return;
            s.C.Patches.Patch(target,postfix:new HarmonyMethod(typeof(CodexDoctrines),nameof(ObserveHud)));
        }
        catch(Exception e){s.C.Warn("[CodexBar] using reference dock: "+e.GetBaseException().Message);}
    }

    // No native list, skill, binding or layout is replaced. The observer only
    // measures the screen envelope and samples whether in-game chat has focus.
    private static void ObserveHud(SelectedEntityContextMenuViewModel __instance)
    {
        var b=bar;
        if(b==null || b.Owner!=Volatile.Read(ref live) || b.Owner.ThreadId!=Environment.CurrentManagedThreadId)return;
        try{if(__instance!=null)b.Observe(__instance);}
        catch(Exception e){b.AnchorFault(e);}
    }

    static partial void RetireBar(State? s)
    {
        var old=bar;
        if(old==null || s!=null && s!=old.Owner || Environment.CurrentManagedThreadId!=old.Owner.ThreadId)return;
        bar=null;
        old.Dispose();
    }

    static partial void UpdateBar(State? s)
    {
        if(bar!=null && bar.Owner!=s)RetireBar(bar.Owner);
        if(s==null || !s.C.PrivateRoster || s.C.Conquest || s.C.ChapterSlot<=0 ||
           !(s.C.Rules.EnableDoctrines || s.C.Rules.EnableCommanders))return;
        var b=bar??=new Bar(s);
        if(b.Owner!=s)return;
        try{b.Update();}
        catch(Exception e){b.Fault(e);}
    }

    // The existing MonoBehaviour also services RankPanel's IMGUI fallback.
    // This bar uses only native UGUI clicks, never GUI key events.
    internal static void Draw(){}

    private sealed partial class Bar
    {
        internal readonly State Owner;
        private Il2CppStructArray<Vector3>? corners;
        private StrategyBounds? native;
        private KingArt.UI.DataBindingItems.InGameHud.ContextMenuTooltipViewModel? nativeTip;
        private bool yielded;
        private DoctrineDock dock;
        private int nativeCount;
        private float measureAfter, measuredAt=-10f, chatAt=-10f, tickAt=-10f, retryAt;
        private int lastTick, failures;
        private bool anchorWarned,officerWarned;
        private CodexPage page;
        private BattleOfficer shownOfficer;
        private CodexOptions options;
        private string? lastDock;
        private bool chinese;

        internal Bar(State s){Owner=s;}

        private StrategyBounds? Extent(RectTransform? r,bool tooltip=false)
        {
            if(r==null || !r.gameObject.activeInHierarchy)return null;
            var canvas=r.GetComponentInParent<Canvas>();
            if(canvas==null || !canvas.isActiveAndEnabled)return null;
            var camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera;
            var c=corners??=new Il2CppStructArray<Vector3>(4L);
            r.GetWorldCorners(c);
            var low=RectTransformUtility.WorldToScreenPoint(camera,c[0]);
            var high=RectTransformUtility.WorldToScreenPoint(camera,c[2]);
            var bounds=new StrategyBounds(low.x,low.y,high.x,high.y);
            return (tooltip?bounds.Valid:bounds.Usable(Screen.width,Screen.height))?bounds:null;
        }

        private bool Overlap(DoctrineDock position,int popup)
        {
            if(nativeTip==null || !nativeTip.Show || nativeTip.Game?._battle?.Pointer!=Owner.C.Battle.Pointer)return false;
            if(!position.Covered(Extent(nativeTip.RectTransform,true),popup))return false;
            if(!yielded)Owner.C.Log("[CodexBar] yielded to native tooltip; raycast released");
            yielded=true;
            return true;
        }

        internal void Observe(SelectedEntityContextMenuViewModel menu)
        {
            float now=Time.unscaledTime;
            if(menu.Game?._battle?.Pointer!=Owner.C.Battle.Pointer)return;
            nativeTip=menu.ContextMenuTooltip;
            // Tooltip costs and the original hover target take precedence on
            // the same frame, independently of the slower position observer.
            if(showing && Overlap(dock,page==CodexPage.None?0:PanelHeight))Hide();
            if(now<measureAfter)return;
            measureAfter=now+.12f;
            if(menu._inGameHudViewModel?.ChatModule?.ChatBoxSelect==true)chatAt=now;
            var module=menu.StratagemModule;
            if(module==null || !module.IsVisible)return;
            var skills=module.Skills;
            int n=skills?.Count??0;
            if(n is <0 or >32)return;
            StrategyBounds? row=null;
            for(int i=0;i<n;i++)
            {
                var skill=skills![i];
                if(skill==null || !skill.IsVisible || Extent(skill.RectTransform) is not { } box)continue;
                row=row?.Union(box)??box;
            }
            var group=Extent(module.RectTransform);
            if(group.HasValue)row=row?.Union(group.Value)??group;
            nativeCount=n;native=row;measuredAt=now;
        }

        internal void AnchorFault(Exception e)
        {
            measureAfter=Time.unscaledTime+2f;
            if(anchorWarned)return;
            anchorWarned=true;
            Owner.C.Warn("[CodexBar] anchor unavailable: "+e.GetBaseException().Message);
        }

        // Revalidate the simulation receipt against the UI actors. Death,
        // reviving, a changed slot or an ambiguous roster disables both orders.
        private BattleOfficer OfficerNow(BattleView v)
        {
            if(!Owner.C.Rules.EnableCommanders)return default;
            var id=Volatile.Read(ref Owner.Commander);
            if(id==null || id.Entity<=0)return default;
            try
            {
                var actors=v.EntitySystemActor;
                var heroes=v.HeroSystemActor;
                var combat=v.CombatSystemActor;
                if(actors==null || heroes==null || combat==null ||
                   !actors.TryGetActor(id.Entity,out var actor) || actor==null ||
                   actor.EntityId!=id.Entity || actor.BattleSlotId!=v.LocalPlayerBattleSlotId ||
                   actor.Identifier!=id.Key || heroes.IsDownedHero(id.Entity,out _) ||
                   !combat.HasDamageModel(id.Entity,out var model) ||
                   combat.GetDamageModelActor(model)?.CurrentHealth is not >0f)return default;
                return new(id.Entity,id.Key);
            }
            catch(Exception e)
            {
                if(!officerWarned)Owner.C.Warn("[CodexBar] commander readback unavailable: "+e.GetBaseException().Message);
                officerWarned=true;
                return default;
            }
        }

        private bool Read(out CodexOptions snapshot)
        {
            snapshot=default;
            var s=Owner;
            if(Volatile.Read(ref live)!=s || Environment.CurrentManagedThreadId!=s.ThreadId ||
               !s.C.PrivateRoster || s.C.Conquest || s.C.RollbackFailed || s.C.Rules.AuditOnly ||
               !s.C.Rules.Enabled || s.C.Battle._isMultiplayerGame || !Application.isFocused ||
               EventSystem.current==null || Mouse.current==null || Time.unscaledTime-chatAt<.25f ||
               Time.unscaledTime-tickAt>.7f || RankPanel.DoctrineView(s.C) is not { } view)return false;
            var hero=OfficerNow(view);
            snapshot=new(s.C.Rules.EnableDoctrines,s.C.Rules.EnableCommanders,hero,s.Active,s.DoctrineCd,
                s.DualDoctrineRemaining,hero.Calgar?s.CalgarF2Cd:s.TiguriusF2Cd,
                hero.Calgar?s.CalgarF3Cd:s.TiguriusF3Cd);
            return true;
        }

        internal void Update()
        {
            float now=Time.unscaledTime;
            if(now<retryAt || failures>=3)return;
            if(Owner.C.Battle.CurrentTick!=lastTick){lastTick=Owner.C.Battle.CurrentTick;tickAt=now;}
            if(!Read(out options) || !DoctrineDock.Locate(Screen.width,Screen.height,
               now-measuredAt<1f?native:null,nativeCount,out var next) ||
               Overlap(next,page==CodexPage.None?0:PanelHeight)){Hide();return;}
            if(!options.Shows(page) || page==CodexPage.Command && options.Officer!=shownOfficer)page=CodexPage.None;
            if(shownOfficer!=options.Officer)
            {
                shownOfficer=options.Officer;
                Owner.C.Log("[CodexBar] local commander "+(shownOfficer.Id??"not deployed"));
            }
            string layout=now-measuredAt<1f && native!=null?"native":"reference";
            if(lastDock!=layout)
            {
                lastDock=layout;
                Owner.C.Log($"[CodexBar] {layout} anchor slots={nativeCount} left={next.X:F0} bottom={next.Bottom:F0} scale={next.Scale:F2}; mouse only");
            }
            Render(next);
        }

        private void Submit(int row,CodexAction action,BattleOfficer issuer)
        {
            if(!Read(out var current) || !current.Can(page,row,action,issuer))return;
            page=CodexPage.None;
            switch(action)
            {
                case CodexAction.Devastator:SwitchDoctrine(DoctrineKind.Devastator);break;
                case CodexAction.Tactical:SwitchDoctrine(DoctrineKind.Tactical);break;
                case CodexAction.Assault:SwitchDoctrine(DoctrineKind.Assault);break;
                case CodexAction.Adaptive:TriggerCalgarF2();break;
                case CodexAction.Contempt:TriggerCalgarF3();break;
                case CodexAction.Oath:TriggerTiguriusF2();break;
                case CodexAction.Fortress:TriggerTiguriusF3();break;
            }
        }

        internal void Fault(Exception e)
        {
            Dispose();
            retryAt=Time.unscaledTime+2;
            if(++failures<=3)Owner.C.Warn("[CodexBar] HUD unavailable: "+e.GetBaseException().Message);
        }
    }
}
