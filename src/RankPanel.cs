using System;
using System.Collections.Generic;
using System.Threading;
using KingArt.BattleLib;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Upgrades;
using KingArt.GameLib;
using UnityEngine;

namespace Ultramar;

// The native loadout strip is not guaranteed to allocate another visible icon.
// A separate single-selection command uses only the live simulation slots.
// It cannot grant an upgrade, skip prerequisites or pay/refund any resources.
internal sealed partial class RankPanel
{
    private enum State{Missing,Hidden,Locked,Requirement,Level,Occupied,Funds,Preflight,Ready,Pending,Training,Checking,Unverified,Installed,Paid}
    private sealed record Row(int Entity,BattleSlotId Side,PromotionRule Rule,State Status,
        UpgradeOptionId Option=UpgradeOptionId.Invalid,int Slot=-1,int Rank=-1);
    private static RankPanel? live;
    private static Font? font;
    private bool fontUnavailable;
    private readonly Context context;
    private readonly Game game;
    private readonly int thread;
    private readonly HashSet<string> traces=new(StringComparer.Ordinal);
    private GUIStyle? heading,detail,action;
    private Row? shown;
    private Row? pressed;
    private float nextRefresh;
    private readonly Dictionary<(int,string),float> orderTimes=new();
    private (int Entity,string Rule,float When) uniquePending;
    private int drawErrors;
    private bool nativeVisible=false;
    static partial void RefreshHud(RankPanel? p);
    static partial void ReleaseHud();
    static partial void ConnectGear(RankPanel p);
    static partial void ObserveEscort(RankPanel panel,int id,BattleSlotId side,string unit);
    private RankPanel(Context c,Game g,int main){context=c;game=g;thread=main;}

    internal static void Begin(Context c,Game g,int main)
    {
        if(c.Rules.AuditOnly||!c.Rules.EnablePromotions ||
           (!c.Rules.EnablePanel && !c.Rules.EnableDoctrines && !c.Rules.EnableCommanders))return;
        var p=new RankPanel(c,g,main);
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref live,null,p)==p && Environment.CurrentManagedThreadId==p.thread)
                ReleaseHud();
        });
        Volatile.Write(ref live,p);
        if(!c.Rules.EnablePanel)
        {
            c.Log("[RankPanel] selection only: commander controls enabled, promotion HUD hidden");
            return;
        }
        ConnectGear(p);
        c.Log("[RankPanel] ready: equipment dock, mouse only; native orders only");
    }
    private string? lastSelectedUnitId;
    internal static string? ActiveSelectedUnitId()
    {
        var panel=Volatile.Read(ref live);
        return panel!=null && panel.InSession()?Volatile.Read(ref panel.lastSelectedUnitId):null;
    }
    internal static PromotionRule? ActiveSelectedPromotion()
    {
        var p=Volatile.Read(ref live);
        var row=p?.shown;
        if(p==null || row==null)return null;
        if(row.Status is State.Installed or State.Paid)return row.Rule;
        if(!string.IsNullOrEmpty(row.Rule.Requires))
        {
            var prev=Array.Find(p.context.Rules.Promotions,x=>x.Id==row.Rule.Requires);
            if(prev!=null)return prev;
        }
        return null;
    }

    internal static void Unload()
    {
        Volatile.Write(ref live,null);
        ReleaseHud();
        if(font!=null)UnityEngine.Object.Destroy(font);
        font=null;
    }
    private void Once(string key,string message)
    {
        if(traces.Count<150 && traces.Add(key))context.Log("[RankPanel] "+message);
    }
    private bool InSession()
    {
        return ReferenceEquals(this,Volatile.Read(ref live)) && Environment.CurrentManagedThreadId==thread &&
               game._battle?.Pointer==context.Battle.Pointer && !game.IsMultiplayerGame &&
               !context.Battle._isMultiplayerGame && (game.State==GameState.LocalPlaying ||
                       (game.State==GameState.Local && game.IsBattleRunning));
    }

    // Only a verified receipt for this exact squad unlocks the next purchase.
    // Preserve a later receipt even if refitting temporarily hides the first slot.
    private PromotionRule? Stage(int id,BattleSlotId side,string unit,string actor)
    {
        var rules=context.Rules.Promotions;
        var first=Array.Find(rules,x=>x.Unit==unit && x.Requires=="");
        if(first==null)return null;
        var next=Array.Find(rules,x=>x.Unit==unit && x.Requires==first.Id);
        if(next==null || Promotions.Preview(context,next)==null)return first;
        return Promotions.TransferStatus(context,id,side,first.Id,actor)=="increased" ||
               Promotions.TransferStatus(context,id,side,next.Id,actor) is "training" or "checking" or "increased" or "unverified"
               ?next:first;
    }

    private Row? Selected()
    {
        Volatile.Write(ref lastSelectedUnitId, null);
        if(!InSession())return null;
        var view=game.BattleView;
        if(view==null||view.GameFinished||!view.SystemActorsReady)return null;
        var side=view.LocalPlayerBattleSlotId;
        if((int)side<=0||side!=game.LocalPlayerBattleSlotId)return null;
        var list=view.GetSelectionActor(view.LocalPlayerId)?.SelectedEntities;
        Once("ui-ready",$"battle view ready: local={(int)side}, game={game.State}, selectionReader={list!=null}");
        if(list==null||list.Count!=1)return null;
        int id=list[0];
        if(id<=0||!view.EntitySystemActor.TryGetActor(id,out var info)||info==null||
           info.EntityId!=id||info.BattleSlotId!=side)return null;
        var unit=context.Match(info.Identifier);
        if(unit==null && info.Identifier!=null && info.Identifier.Contains("um_",StringComparison.OrdinalIgnoreCase))
            Once("selected:"+info.Identifier,"selected actor="+info.Identifier+"; checking parent");
        if(unit==null)
        {
            if(view.UnitSystemActor==null||!view.UnitSystemActor.TryGetUnitEntityId(id,out int parent)||
               parent<=0||!view.EntitySystemActor.TryGetActor(parent,out info)||info==null||
               info.EntityId!=parent||info.BattleSlotId!=side)return null;
            id=parent;
            unit=context.Match(info.Identifier);
        }
        if(unit==null || string.IsNullOrWhiteSpace(info.Identifier))return null;
        Volatile.Write(ref lastSelectedUnitId,info.Identifier);
        if(!context.Rules.EnablePanel || context.GuardReserved(id))return null;
        var p=Stage(id,side,unit.Id,info.Identifier);
        if(p==null)
        {
            ObserveEscort(this,id,side,unit.Id);
            return null;
        }
        ObserveSelected(this,id,side,info.Identifier,p);
        var row=NativeRow(view,id,side,p,info.Identifier);
        if(p.Requires!="" && row.Status==State.Missing &&
           Promotions.TransferStatus(context,id,side,p.Requires,info.Identifier)=="increased" &&
           Array.Find(context.Rules.Promotions,x=>x.Id==p.Requires) is { } previous)
            return new Row(id,side,previous,State.Installed);
        return row;
    }

    internal static void Update()
    {
        var p=Volatile.Read(ref live);
        if(p==null){RefreshHud(null);return;}
        if(Environment.CurrentManagedThreadId!=p.thread)return;
        try
        {
            float now=Time.unscaledTime;
            if(now<p.nextRefresh)return;
            p.nextRefresh=now+.12f;
            var row=p.Selected();
            if(row!=p.shown)p.pressed=null;
            p.shown=row;
            if(row!=null)p.Once(row.Entity+"-"+row.Rule.Id+"-"+row.Status,
                $"selection={row.Entity} {row.Rule.Id} {row.Status} rank={row.Rank} required={row.Rule.MinLevel}");
        }
        catch(Exception e)
        {
            p.shown=null;p.pressed=null;
            p.Once("lookup"+e.GetType().Name,"selection unavailable: "+e.GetBaseException().Message);
        }
        finally { RefreshHud(p); }
    }

    private void Order(Row shownRow)
    {
        // A click is not permission to buy on a newly selected unit.
        if(shownRow.Status!=State.Ready||!InSession())return;
        var latest=Selected();
        if(latest!=shownRow || latest.Option==UpgradeOptionId.Invalid || latest.Slot<0)return;
        orderTimes[(latest.Entity,latest.Rule.Id)]=Time.unscaledTime;
        if(latest.Rule.Unique)uniquePending=(latest.Entity,latest.Rule.Id,Time.unscaledTime);
        shown=latest with {Status=State.Pending};
        context.Battle.RequestStartUpgrade(latest.Entity,latest.Side,latest.Option,latest.Slot);
        context.Log($"[RankPanel] requested {latest.Rule.Id} unit={latest.Entity} slot={latest.Slot}; awaiting game acknowledgement");
    }

    internal static void Draw()
    {
        var p=Volatile.Read(ref live);
        if(p==null||p.shown==null||p.nativeVisible||p.drawErrors>=3||Environment.CurrentManagedThreadId!=p.thread)return;
        try {
            if(p.InSession()){
                p.Render(p.shown);
                p.Once("box","IMGUI fallback rendered; no DrawTexture calls");
            }
        }
        catch(Exception e)
        {
            p.drawErrors++;
            p.Once("draw"+e.GetType().Name,"draw/command unavailable: "+e.GetBaseException().Message);
        }
    }
    private GUIStyle Style(int size,Color color)
    {
        var style=new GUIStyle{fontSize=size,alignment=TextAnchor.MiddleCenter,wordWrap=false,richText=false};
        if(font!=null)style.font=font;
        style.normal.textColor=color;
        return style;
    }
    private (string Title,string Price,string Caption,string Effects,string Piercing,string Tier) TextFor(Row row)
    {
        bool wantZh=context.Rules.PreferChinese();
        // Unity can retire a dynamic font between skirmishes. Share a live
        // face, not a previous match's failed lookup.
        if(wantZh && font==null && !fontUnavailable)
        {
            // A single .ttf face also works on builds where Unity cannot
            // resolve the Windows YaHei .ttc collection by its family name.
            foreach(string family in new[]{"SimHei","黑体","Microsoft YaHei UI","Microsoft YaHei","微软雅黑","DengXian","SimSun"})
            {
                try
                {
                    var f=Font.CreateDynamicFontFromOSFont(family,18);
                    if(f==null)continue;
                    if(f.HasCharacter('晋')&&f.HasCharacter('升')){font=f;break;}
                    UnityEngine.Object.Destroy(f);
                }
                catch(Exception) { /* Try the next installed face. */ }
            }
            fontUnavailable=font==null;
        }
        bool zh=wantZh && font!=null;
        string gate=row.Rule.Gate switch{
            "BarracksII"=>zh?"兵营 II":"Barracks II",
            "SanctumII"=>zh?"圣所 II":"Sanctum II",
            _=>zh?"军械库 II":"Armoury II"
        };
        string name=row.Rule.Title(zh);
        bool second=row.Rule.Requires!="";
        string label=row.Status switch{
            State.Ready when second=>zh?"再晋升":"Ascend",
            State.Ready=>zh?"晋升":"Promote",
            State.Installed=>zh?"已晋升":"Promoted",
            State.Checking=>zh?"晋升中":"Training",
            State.Unverified=>zh?"待确认":"Review",
            State.Paid=>zh?"已付费":"Paid",
            State.Training=>zh?"晋升中":"Training",
            State.Pending=>zh?"已下令":"Sent",
            State.Requirement=>zh?"未解锁":"Locked",
            State.Level=>zh?$"需{row.Rule.MinLevel}级":$"Level {row.Rule.MinLevel}",
            State.Occupied=>zh?"已满编":"At limit",
            State.Preflight=>zh?"准备中":"Stand by",
            State.Funds=>zh?"资源不足":"No funds",
            _=>zh?"不可用":"Locked"
        };
        string cost=row.Status switch {
            State.Installed when second && !row.Rule.Unique=>zh?"二阶老兵   ·   原价补员":"Veterans   /   Standard reinforcement cost",
            State.Installed=>zh?"换装保留晋升   ·   老练另计":"Rank retained on refit + veterancy",
            State.Unverified=>zh?"已付费，生命加成尚未确认":"Paid. HP bonus not yet confirmed",
            State.Paid=>zh?"已完成付费，无需再次购买":"Already paid for this squad",
            State.Requirement=>zh?$"需要{gate}   ·   撤退时不可晋升":$"Requires {gate} and not retreating",
            State.Training or State.Checking=>zh?"训练中   ·   保留原有老练":"Training   /   Veterancy retained",
            _=>zh?$"{gate}  征用 {row.Rule.Req}  电力 {row.Rule.Power}  {row.Rule.Seconds} 秒":
                $"{gate}   {row.Rule.Req} R   {row.Rule.Power} P   {row.Rule.Seconds}s"
        };
        string effects="";
        if(row.Status==State.Installed && Promotions.LiveStats(context,row.Entity,row.Side,row.Rule) is { } live)
        {
            effects=live.LiveHp>0
                ?(zh?$"实效生命 {live.LiveHp}":$"Live HP {live.LiveHp}")
                :(zh?$"基础生命 {row.Rule.Hp}":$"Base HP {row.Rule.Hp}");
            if(live.Ranged>.0001f)effects+=(zh?"  远程 +":"  Ranged +")+$"{100*live.Ranged:0.#}%";
            if(live.Melee>.0001f)effects+=(zh?"  近战 +":"  Melee +")+$"{100*live.Melee:0.#}%";
        }
        else if(Promotions.Preview(context,row.Rule) is { } bonus)
        {
            effects=(zh?"生命 +":"HP +")+bonus.Health;
            if(bonus.Ranged>.0001f)effects+=(zh?"  远程 +":"  Ranged +")+$"{100*bonus.Ranged:0.#}%";
            if(bonus.Melee>.0001f)effects+=(zh?"  近战 +":"  Melee +")+$"{100*bonus.Melee:0.#}%";
        }
        var piercing=row.Rule.Penetration>0
            ?(zh?"主武器穿甲 +":"Primary weapon AP +")+row.Rule.Penetration
            :(zh?"原版穿甲":"Standard penetration");
        if(row.Rule.Id=="upg_um_honoured" && row.Rule.Penetration>0)
            piercing=zh?$"加特林穿甲 +{row.Rule.Penetration}    普通等离子穿甲 {PromotionRule.HonouredPlasmaAP}":
                $"Gatling AP +{row.Rule.Penetration}    Plasma AP {PromotionRule.HonouredPlasmaAP}";
        if(row.Rule.Id=="upg_um_scoutelite")
            piercing=zh?"卡宾枪穿甲 2 → 3    视野 +15%":"Carbine AP 2 → 3    Vision +15%";
        if(row.Rule.Id is "upg_um_executioner" or "upg_um_macragge")
        {
            int plasma=second?10:8;
            piercing=zh?$"主炮穿甲目标：等离子 {plasma} / 重激光 10":$"Target AP: Plasma {plasma} / Heavy laser 10";
        }
        string tier="";
        if(row.Rule.MinLevel>0)
        {
            var previous=second?Array.Find(context.Rules.Promotions,x=>x.Id==row.Rule.Requires):null;
            string rank=row.Rank>=0?row.Rank.ToString():"?";
            string earned=previous!=null && row.Status!=State.Installed?
                (zh?"已获"+previous.Title(true)+"，":previous.Title(false)+"  ·  "):"";
            string cap=row.Rule.Unique?(zh?"，限1台":"  /  Max 1"):"";
            tier=earned+(zh?$"老练 {rank} / {row.Rule.MinLevel} 级":$"Vet {rank}/{row.Rule.MinLevel}")+cap;
            if(row.Status==State.Occupied)
                tier=earned+(zh?"全军唯一名额已占用":"Unique slot taken");
        }
        return (name,cost,label,effects,piercing,tier);
    }

    // Distances are measured from the right/bottom of the render area.
    // The fallback is the gap between the army strip and the Wargear row,
    // measured at 2560x1440. A live native slot can refine both coordinates.
    private readonly record struct Dock(float Right,float Bottom,float Scale)
    {
        internal const float W=90,H=60;
        internal Rect Hit=>new(Screen.width-Right-W*Scale,Screen.height-Bottom-H*Scale*.5f,W*Scale,H*Scale);
        internal static float ReferenceScale=>Math.Clamp(Math.Min(Screen.width/2560f,Screen.height/1440f),.45f,3f);
        internal static Dock Fallback=>new(442*ReferenceScale,123*ReferenceScale,ReferenceScale);
        internal static bool TryAnchor(float left,float center,float height,out Dock dock)
        {
            float s=ReferenceScale,inset=Screen.width-left;
            dock=Fallback;
            if(!float.IsFinite(inset+center+height) || inset<382*s || inset>510*s ||
               center<65*s || center>188*s || height<32*s || height>99*s)return false;
            float factor=Math.Clamp(inset/419f,s*.8f,s*1.28f);
            dock=new Dock(Math.Max(437*s,inset+23*factor),center,factor);
            return true;
        }
    }
    private Font? cachedFont;
    private int cachedHeadSize,cachedDetailSize,cachedActionSize;
    private Dock gearDock;
    private int dockedEntity;
    private float dockUntil;
    private Dock Position(Row row)=>dockedEntity==row.Entity && Time.unscaledTime<=dockUntil?gearDock:Dock.Fallback;
    private void Anchor(int entity,Dock value)
    {
        dockedEntity=entity;gearDock=value;dockUntil=Time.unscaledTime+.65f;
    }
    private void Render(Row row)
    {
        var copy=TextFor(row);
        bool ready=row.Status==State.Ready;
        var dock=Position(row);
        var hit=dock.Hit;
        float scale=Math.Max(.75f,dock.Scale);
        float height=copy.Tier==""?123:149;
        float w=348*scale,x=hit.x+hit.width-w,y=hit.y-(height+8)*scale;
        int headSize=Math.Max(9,(int)(18*scale));
        int detailSize=Math.Max(9,(int)(16*scale));
        int actionSize=Math.Max(9,(int)((font!=null?19:15)*dock.Scale));
        if(!ReferenceEquals(cachedFont,font))
        {
            cachedFont=font;
            heading=null;detail=null;action=null;
        }
        if(heading==null || cachedHeadSize!=headSize){heading=Style(headSize,new Color(1,.86f,.51f,1));cachedHeadSize=headSize;}
        if(detail==null || cachedDetailSize!=detailSize){detail=Style(detailSize,new Color(.91f,.94f,1,1));cachedDetailSize=detailSize;}
        if(action==null || cachedActionSize!=actionSize){action=Style(actionSize,Color.white);cachedActionSize=actionSize;}
        var oldColor=GUI.color;int depth=GUI.depth;
        try
        {
            GUI.depth=-125;
            GUI.color=Color.white;
            // Patch 2's DrawTexture overload chain ends in an exception stub.
            var ev=Event.current;
            bool hover=ev!=null&&hit.Contains(ev.mousePosition);
            if(hover)
            {
                GUI.Box(new Rect(x,y,w,height*scale),string.Empty);
                GUI.Label(new Rect(x,y+4*scale,w,28*scale),copy.Title,heading);
                GUI.Label(new Rect(x,y+34*scale,w,28*scale),copy.Effects,detail);
                GUI.Label(new Rect(x,y+61*scale,w,26*scale),copy.Piercing,detail);
                GUI.Label(new Rect(x,y+88*scale,w,28*scale),copy.Price,detail);
                if(copy.Tier!="")GUI.Label(new Rect(x,y+116*scale,w,26*scale),copy.Tier,detail);
            }
            if(ev!=null&&ev.type==EventType.MouseDown)
                pressed=ready && hover && ev.button==0 ? row : null;
            GUI.color=ready?(hover?new Color(.15f,.43f,.86f,1):new Color(.11f,.30f,.65f,1)):new Color(.20f,.25f,.32f,1);
            GUI.Box(hit,string.Empty);
            GUI.color=Color.white;
            if(ready){
                if(GUI.Button(hit,copy.Caption,action) && pressed==row){pressed=null;Order(row);}
            }
            else GUI.Label(hit,copy.Caption,action);
        }
        finally { GUI.color=oldColor;GUI.depth=depth; }
    }
}
