using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Factions;
using KingArt.GameLib;
using Card=KingArt.UI.DataBindingItems.InGameHud.InfoCard.InfoCardViewModel;
using Item=KingArt.UI.DataBindingItems.InGameHud.Construction.ConstructionItemViewModel;
using Tooltip=KingArt.UI.DataBindingItems.InGameHud.ContextMenuTooltipViewModel;

namespace Ultramar;

internal static partial class RankNames
{
    // Only the original seven construction options have a build hover.
    // Upgraded and point structures still have their own selected-card titles.
    private sealed record Building(string Zh,string En,string? Option=null)
    {
        internal string Name(bool chinese)=>chinese?Zh:En;
    }
    private static readonly Dictionary<string,Building> Buildings=new(StringComparer.Ordinal)
    {
        ["bdg_spm_hq_s1"]=new("赫拉要塞","Fortress of Hera"),
        ["bdg_spm_production1_s1"]=new("马库拉格兵营 I","Macragge Barracks I","con_spm_production1_s1"),
        ["bdg_spm_production1_s2"]=new("马库拉格兵营 II","Macragge Barracks II"),
        ["bdg_spm_production2_s1"]=new("奥特拉玛军械库 I","Forge of Ultramar I","con_spm_production2_s1"),
        ["bdg_spm_production2_s2"]=new("奥特拉玛军械库 II","Forge of Ultramar II"),
        ["bdg_spm_production3_s1"]=new("英杰圣所 I","Sanctum of Heroes I","con_spm_production3_s1"),
        ["bdg_spm_production3_s2"]=new("英杰圣所 II","Sanctum of Heroes II"),
        ["bdg_spm_researchcenter_s1"]=new("战略指挥厅","Strategium","con_spm_researchcenter_s1"),
        ["bdg_spm_redeployment_s1"]=new("雷鹰中继站","Thunderhawk Relay","con_spm_redeployment_s1"),
        ["bdg_spm_turretsmall_base_s1"]=new("防御炮塔","Defence Turret","con_spm_turretsmall_base_s1"),
        ["bdg_spm_turretsmall_twinlastalon_s1"]=new("双联激光爪炮塔","Twin Las-talon Turret"),
        ["bdg_spm_turretlarge_base_s1"]=new("重型防御炮塔","Heavy Defence Turret","con_spm_turretlarge_base_s1"),
        ["bdg_spm_turretlarge_heavyflamer_s1"]=new("重喷火炮塔","Heavy Flamer Turret"),
        ["bdg_spm_powernode_open_s1"]=new("极限战士电力节点","Ultramar Power Node"),
        ["bdg_spm_powernode_edge_s1"]=new("极限战士电力节点","Ultramar Power Node"),
        ["bdg_spm_powernode_corner_s1"]=new("极限战士电力节点","Ultramar Power Node"),
        ["bdg_spm_powergenerator_s1"]=new("极限战士发电机","Ultramar Generator"),
        ["bdg_spm_listeningpost_s1"]=new("极限战士监听哨 1","Ultramar Listening Post 1"),
        ["bdg_spm_listeningpost_s2"]=new("极限战士监听哨 2","Ultramar Listening Post 2"),
        ["bdg_spm_listeningpost_s3"]=new("极限战士监听哨 3","Ultramar Listening Post 3")
    };

    private static void Hovered(Item __instance,bool __0)=>ConstructionEvent(__instance,!__0);
    private static void Refreshed(Item __instance)=>ConstructionEvent(__instance,false);

    private static void ConstructionEvent(Item item,bool leaving)
    {
        var session=Volatile.Read(ref active);
        if(writing || item==null || session==null || session.ThreadId!=Environment.CurrentManagedThreadId)return;
        try{session.Construction(item,leaving);}
        catch(Exception e){session.Fault(e);}
    }

    internal static bool TryBuildingTooltip(Context c,out Tooltip tooltip,out string structure)
    {
        tooltip=null!;structure="";
        var session=Volatile.Read(ref active);
        if(writing || session==null || session.ThreadId!=Environment.CurrentManagedThreadId)return false;
        try{return session.CurrentBuilding(c,out tooltip,out structure);}
        catch(Exception e){session.Fault(e);return false;}
    }

    private sealed partial class Session
    {
        private sealed record Hover(Item Item,Tooltip View,string Structure,string Native,string Painted);
        private Hover? hover;

        partial void AttachConstruction()
        {
            void Hook(string method,string callback)
            {
                var target=AccessTools.Method(typeof(Item),method,new[]{typeof(bool)})??throw new MissingMethodException(method);
                if(Harmony.GetPatchInfo(target)?.Postfixes.Any(p=>p.owner==c.Patches.Id)==true)return;
                c.Patches.Patch(target,postfix:new HarmonyMethod(typeof(RankNames),callback));
            }
            try
            {
                Hook(nameof(Item.OnHovered),nameof(Hovered));
                Hook(nameof(Item.UpdateToolTip),nameof(Refreshed));
                c.Log("[ChapterBuildings] 20 local card titles and 7 build options armed");
            }
            catch(Exception e){Fault(e);}
        }

        // This branch runs after the shared card's single-selection, owner and
        // view checks. A matching Marine template alone is never sufficient.
        partial void BuildingCard(Card card,int entity,BattleSlotId side,string identifier)
        {
            var key=card.Pointer;
            var system=c.Battle._structureSystem;
            if(string.IsNullOrEmpty(identifier) || card._entityIdentifier!=identifier ||
               !Buildings.TryGetValue(identifier,out var title) || system==null ||
               !system.IsStructure(entity,out var id) || system.GetBattleSlotId(id)!=side ||
               system.GetIdentifier(id)!=identifier || system.GetSimulationData(id) is not { } model ||
               model.Faction!=Faction.SpaceMarine || model.Identifier!=identifier)
            {Restore(key);return;}
            string text=card.EntityName;
            string native=text;
            if(labels.TryGetValue(key,out var old))
            {
                if(text==old.Painted)native=old.Native;
                else labels.Remove(key);
            }
            if(string.IsNullOrWhiteSpace(native) || Volatile.Read(ref active)!=this || old==null && labels.Count>=16)return;
            bool zh=c.Rules.PreferChinese(native);
            string painted=title.Name(zh);
            if(text==painted && old?.Entity==entity && old.Template==identifier && old.Painted==text)return;
            labels[key]=new Label(card,entity,native,painted,identifier,"building",zh);
            if(text!=painted)Write(card,painted);
            if(logged.Add("building:"+identifier))c.Log($"[ChapterBuildings] selected {identifier} -> {painted}");
        }

        private bool Verify(Item item,out Tooltip tip,out string structure)
        {
            tip=null!;structure="";
            if(!ReferenceEquals(this,Volatile.Read(ref active)) || c.Conquest || c.ChapterSlot<=0 ||
               !c.PrivateRoster || c.RollbackFailed || !c.Rules.Enabled || c.Rules.AuditOnly ||
               c.Battle._isMultiplayerGame || game.IsMultiplayerGame ||
               game._battle?.Pointer!=c.Battle.Pointer || Battle.Instance?.Pointer!=c.Battle.Pointer ||
               !(game.State==GameState.LocalPlaying || game.State==GameState.Local && game.IsBattleRunning) ||
               game.BattleView is not { } view || view.GameFinished || !view.SystemActorsReady ||
               (int)view.LocalPlayerBattleSlotId!=c.ChapterSlot || view.LocalPlayerBattleSlotId!=game.LocalPlayerBattleSlotId ||
               c.Battle._battleParticipantSystem?.LocalBattleSlotId!=view.LocalPlayerBattleSlotId ||
               item==null || item.Pointer==IntPtr.Zero || !item.IsHovered || !item._hasOptionSet ||
               item._tooltip is not { } candidate || !candidate.Show || candidate.Game?.Pointer!=game.Pointer ||
               item._setOptionActor is not { } actor || actor.BattleSlotId!=view.LocalPlayerBattleSlotId ||
               item._setOptionData is not { } data || data.PreviewStructure is not { } preview ||
               data.SimulationData is not { } model || model.Faction!=Faction.SpaceMarine ||
               string.IsNullOrEmpty(model.StructureIdentifier) || preview.Identifier!=model.StructureIdentifier ||
               !Buildings.TryGetValue(preview.Identifier,out var building) ||
               building.Option==null || building.Option!=actor.Identifier)return false;
            tip=candidate;
            structure=preview.Identifier;
            return true;
        }

        private static void SetHover(Tooltip view,string value)
        {
            writing=true;
            try{view.Title=value;}
            finally{writing=false;}
        }

        internal void Construction(Item item,bool leaving)
        {
            if(leaving || !Verify(item,out var tip,out var id))
            {
                if(hover?.Item.Pointer==item.Pointer)RestoreTooltip();
                return;
            }
            if(hover is { } last && (last.View.Pointer!=tip.Pointer || last.Item.Pointer!=item.Pointer || last.Structure!=id))
                RestoreTooltip();
            var prior=tip.Title;
            if(string.IsNullOrWhiteSpace(prior))return;
            string native=hover!=null && prior==hover.Painted?hover.Native:prior;
            string painted=Buildings[id].Name(c.Rules.PreferChinese(native));
            if(hover?.Painted==painted && prior==painted)return;
            hover=new Hover(item,tip,id,native,painted);
            if(prior!=painted)SetHover(tip,painted);
            if(logged.Add("construction:"+id))c.Log($"[ChapterBuildings] build tooltip {id} -> {painted}");
        }

        internal bool CurrentBuilding(Context context,out Tooltip tip,out string structure)
        {
            tip=null!;structure="";
            if(context!=c || hover is not { } old || !Verify(old.Item,out var current,out var id) ||
               current.Pointer!=old.View.Pointer || id!=old.Structure || current.Title!=old.Painted)return false;
            tip=current;structure=id;
            return true;
        }

        partial void CheckConstruction()
        {
            if(hover==null || ThreadId!=Environment.CurrentManagedThreadId)return;
            try
            {
                if(!CurrentBuilding(c,out _,out var id)){RestoreTooltip();return;}
                if(hover.Painted!=Buildings[id].Name(c.Rules.PreferChinese()))
                    Construction(hover.Item,false);
            }
            catch(Exception e){Fault(e);RestoreTooltip();}
        }

        partial void RestoreTooltip()
        {
            if(hover is not { } old)return;
            hover=null;
            try
            {
                if(old.View.Pointer!=IntPtr.Zero && old.Native!=old.Painted && old.View.Title==old.Painted)
                    SetHover(old.View,old.Native);
            }
            catch(Exception e){Fault(e);}
        }
    }
}
