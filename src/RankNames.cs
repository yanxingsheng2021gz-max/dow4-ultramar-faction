using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Upgrades;
using KingArt.GameCore.Services;
using KingArt.GameLib;
using Card=KingArt.UI.DataBindingItems.InGameHud.InfoCard.InfoCardViewModel;

namespace Ultramar;

// Only the selected instance's HUD label changes. Never edit the template,
// localized name, unit identifier, upgrade options, portrait or production UI.
internal static partial class RankNames
{
    private static Session? active;
    private static readonly ConcurrentQueue<Session> retired=new();
    [ThreadStatic] private static bool writing;

    internal static void Begin(Context c,Game game,int mainThread)
    {
        if(c.Rules.AuditOnly || !c.Rules.Enabled || !c.PrivateRoster || c.ChapterSlot<=0 || c.Conquest ||
           (!c.Rules.EnablePromotions && !c.Rules.EnableCommanders) ||
           c.Battle._isMultiplayerGame || game==null || mainThread<=0)return;
        void Hook(string name,Type[] args,bool before)
        {
            var m=AccessTools.Method(typeof(Card),name,args)??throw new MissingMethodException(name);
            var info=Harmony.GetPatchInfo(m);
            var hooks=before?info?.Prefixes:info?.Postfixes;
            if(hooks?.Any(h=>h.owner==c.Patches.Id)==true)return;
            var handler=new HarmonyMethod(typeof(RankNames),before?nameof(ReleaseCard):nameof(AfterCard));
            c.Patches.Patch(m,prefix:before?handler:null,postfix:before?null:handler);
        }
        Hook(nameof(Card.Reset),Type.EmptyTypes,true);
        Hook(nameof(Card.Cleanup),Type.EmptyTypes,true);
        Hook(nameof(Card.RefreshSelection),Type.EmptyTypes,false);
        Hook(nameof(Card.Update),new[]{typeof(UpdateInfo)},false);
        var s=new Session(c,game,mainThread);
        if(Interlocked.CompareExchange(ref active,s,null)!=null)
            throw new InvalidOperationException("another name session still active");
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref active,null,s)!=s)return;
            if(Environment.CurrentManagedThreadId==mainThread)s.Close();
            else retired.Enqueue(s);
        });
        s.StartBuildingLabels();
        c.Log("[RankNames] selected squad display ready");
    }

    internal static void Drain()
    {
        if(writing)return;
        while(retired.TryPeek(out var s) && s.ThreadId==Environment.CurrentManagedThreadId &&
              retired.TryDequeue(out var old))old.Close();
        Volatile.Read(ref active)?.TickBuildingTooltip();
    }
    private static void ReleaseCard(Card __instance)=>Handle(__instance,true);
    private static void AfterCard(Card __instance)=>Handle(__instance,false);
    internal static void BeforeDraw()
    {
        var s=Volatile.Read(ref active);
        if(writing || s==null || s.ThreadId!=Environment.CurrentManagedThreadId)return;
        try{s.Recheck();}
        catch(Exception e){s.Forget();s.Fault(e);}
    }
    private static void Handle(Card card,bool clear)
    {
        if(writing || card==null)return;
        Drain();
        var s=Volatile.Read(ref active);
        if(s==null || s.ThreadId!=Environment.CurrentManagedThreadId)return;
        try
        {
            if(clear){s.Forget(card.Pointer);s.Restore(card.Pointer);}
            else s.Observe(card);
        }
        catch(Exception e)
        {
            try{s.Forget(card.Pointer);s.Restore(card.Pointer);}catch(Exception){ }
            s.Fault(e);
        }
    }

    private sealed record Label(Card View,int Entity,string Native,string Painted,string Template,string Stage,bool Chinese)
    {
        internal int LastTick;
    }
    private sealed partial class Session
    {
        internal void StartBuildingLabels()=>AttachConstruction();
        internal void TickBuildingTooltip()=>CheckConstruction();
        partial void AttachConstruction();
        partial void CheckConstruction();
        partial void RestoreTooltip();
        partial void BuildingCard(Card card,int entity,BattleSlotId side,string identifier);
        private readonly Context c;
        private readonly Game game;
        private readonly Dictionary<IntPtr,Label> labels=new();
        private readonly HashSet<string> logged=new(StringComparer.Ordinal);
        private readonly Dictionary<string,PromotionRule> rules=new(StringComparer.Ordinal);
        private readonly Dictionary<string,PromotionRule> successors=new(StringComparer.Ordinal);
        internal readonly int ThreadId;
        private int failures;
        private Card? observed;
        private IntPtr observedKey;
        private int observedEntity,frames;
        private string? observedTemplate;
        internal void Forget(IntPtr key=default)
        {
            if(key!=IntPtr.Zero && key!=observedKey)return;
            observed=null;observedKey=IntPtr.Zero;observedTemplate=null;frames=0;
        }
        internal void Observe(Card card)
        {
            Render(card);
            if(card.Pointer==IntPtr.Zero || !card.ShowInfoCard || card._mainSelectionEntityId<=0 ||
               card._entityType is not (EntityType.Unit or EntityType.Structure))
            {Forget(card.Pointer);return;}
            if(observedKey!=card.Pointer || observedEntity!=card._mainSelectionEntityId ||
               observedTemplate!=card._entityIdentifier || labels.ContainsKey(card.Pointer))frames=6;
            observed=card;observedKey=card.Pointer;observedEntity=card._mainSelectionEntityId;
            observedTemplate=card._entityIdentifier;
        }
        // Native localization may finish after the selection callback. Retry
        // only this card and run the same ownership/receipt checks, never
        // replay a painted label against the next occupant of a pooled view.
        internal void Recheck()
        {
            if(observed is not { } card)return;
            bool relabel=labels.TryGetValue(observedKey,out var old) && old.Entity==observedEntity &&
                         old.Chinese!=c.Rules.PreferChinese();
            if(relabel)frames=6;
            if(frames<=0)return;
            frames--;
            if(card.Pointer!=observedKey || !card.ShowInfoCard || card._mainSelectionEntityId!=observedEntity ||
               !string.IsNullOrEmpty(observedTemplate) && card._entityIdentifier!=observedTemplate)
            {Forget();return;}
            if(old!=null && old.Entity==observedEntity)
            {
                string now=card.EntityName;
                if(now==old.Painted)
                {
                    if(!LocalCard(card,out _,out _)){Restore(observedKey);Forget();return;}
                    if(!relabel)return;
                }
                else if(now!=old.Native && !string.IsNullOrWhiteSpace(now)){Forget();return;}
            }
            Render(card);
        }
        internal Session(Context context,Game g,int thread)
        {
            c=context;game=g;ThreadId=thread;
            foreach(var p in c.Rules.Promotions)
            {
                if(string.IsNullOrWhiteSpace(p.Name) || !p.Id.StartsWith("upg_um_",StringComparison.Ordinal))continue;
                if(p.Requires=="")rules.Add(p.Unit,p);
                else successors.Add(p.Requires,p);
            }
        }
        internal void Fault(Exception e)
        {
            if(++failures<=2)c.Warn("[RankNames] display skipped: "+e.GetBaseException().Message);
        }
        private static void Write(Card card,string name)
        {
            writing=true;
            try{card.EntityName=name;}
            finally{writing=false;}
        }
        internal void Restore(IntPtr key)
        {
            if(!labels.Remove(key,out var label))return;
            // A normal selection refresh or another plugin might have already
            // supplied the next label. Do not roll a newer value back.
            if(label.Native!=label.Painted && label.View.Pointer==key && label.View.EntityName==label.Painted)
                Write(label.View,label.Native);
        }
        internal void Close()
        {
            Forget();
            RestoreTooltip();
            foreach(var key in labels.Keys.ToArray())
                try{Restore(key);}catch(Exception e){Fault(e);}
        }

        private bool LocalCard(Card card,out int unit,out BattleSlotId side)
        {
            unit=card._mainSelectionEntityId;
            side=BattleSlotId.Invalid;
            if(unit<=0 || !c.PrivateRoster || c.RollbackFailed || !card.ShowInfoCard ||
               card._entityType is not (EntityType.Unit or EntityType.Structure) ||
               game._battle?.Pointer!=c.Battle.Pointer || Battle.Instance?.Pointer!=c.Battle.Pointer ||
               game.IsMultiplayerGame || c.Battle._isMultiplayerGame ||
               !(game.State==GameState.LocalPlaying || (game.State==GameState.Local && game.IsBattleRunning)))return false;
            var v=game.BattleView;
            if(v==null || v.GameFinished || !v.SystemActorsReady)return false;
            side=v.LocalPlayerBattleSlotId;
            if((int)side<=0 || (int)side!=c.ChapterSlot || game.LocalPlayerBattleSlotId!=side ||
               c.Battle._battleParticipantSystem?.LocalBattleSlotId!=side ||
               ((int)card._battleSlotId>0 && card._battleSlotId!=side))return false;
            var picks=v.GetSelectionActor(v.LocalPlayerId)?.SelectedEntities;
            return picks!=null && picks.Count==1 && picks[0]==unit;
        }

        internal void Render(Card card)
        {
            var key=card.Pointer;
            if(key==IntPtr.Zero)return;
            if(!LocalCard(card,out int entity,out var side)){Restore(key);return;}
            var view=game.BattleView;
            if(!view.EntitySystemActor.TryGetActor(entity,out var info) || info==null ||
               info.EntityId!=entity || info.BattleSlotId!=side || info.Type!=card._entityType)
            {Restore(key);return;}
            if(info.Type==EntityType.Structure){BuildingCard(card,entity,side,info.Identifier);return;}
            var profile=c.Match(info.Identifier);
            if(profile==null || !ReferenceEquals(c.Match(card._entityIdentifier),profile) ||
               !c.Battle._unitSystem.TryGetUnit(entity,out Unit actual) || actual==null ||
               actual.EntityId!=entity || actual.BattleSlotId!=side || !FactionScope.IsTarget(actual.Data?.Faction) ||
               !ReferenceEquals(c.Match(actual.Identifier),profile))
            {Restore(key);return;}

            // These are native hero identifiers shared with all Space Marines.
            // Only a verified, selected local hero may receive a chapter title.
            bool commander=profile.Id is "unit_spm_termcptuniq_default" or "unit_spm_chflibruniq_default";
            if(commander && (actual.IsMarkedForDelayedDeath || actual.Data?.IsHeroUnit!=true ||
               actual.Data.Identifier!=profile.Id || actual.Identifier!=profile.Id || info.Identifier!=profile.Id ||
               card._entityIdentifier!=profile.Id))
            {Restore(key);return;}
            string text=card.EntityName;
            string original=text;
            if(labels.TryGetValue(key,out var old))
            {
                if(text==old.Painted)
                {
                    // Both callbacks can run several times per simulation
                    // tick. Ownership/selection are always verified first.
                    if(old.Entity==entity && old.Template==actual.Identifier && old.LastTick==view.CurrentTick &&
                       old.Chinese==c.Rules.PreferChinese(old.Native))return;
                    original=old.Native;
                }
                else labels.Remove(key);
            }
            if(string.IsNullOrWhiteSpace(original))return;
            bool zh=c.Rules.PreferChinese(original);
            if(commander)
            {
                string name=profile.Id=="unit_spm_termcptuniq_default"
                    ? (zh?"马纽斯·卡尔加":"Marneus Calgar")
                    : (zh?"首席智库提古里乌斯":"Chief Librarian Tigurius");
                SetTitle(name,profile.Id,"");
                return;
            }
            if(profile.Id=="unit_spm_bladeguard_default" && c.FirstGuard(entity))
            {
                SetTitle(zh?"马库拉格近卫":"Guard of Macragge","macragge_guard","");
                return;
            }
            if(!c.Rules.EnablePromotions || !rules.TryGetValue(profile.Id,out var rule)){Restore(key);return;}
            // An accepted receipt blocks re-purchase, but it does not award a
            // title while the first promotion is still training or cancellable.
            if(Promotions.InstalledInBattle(c,entity,(int)side,rule.Id)!=true &&
               !Promotions.HasCompletedStage(c,entity,side,rule.Id) &&
               !Promotions.PaidBefore(c,entity,rule.Id))
            {Restore(key);return;}
            // Keep the existing name through second-stage training and cancellation.
            // Equipment is not proof that this squad has earned the unique title.
            if(successors.TryGetValue(rule.Id,out var next) && next.Unit==profile.Id)
            {
                var state=Promotions.TransferStatus(c,entity,side,next.Id,actual.Identifier);
                if(state=="increased" || state=="checking" && old?.Entity==entity &&
                    old.Painted==text && old.Stage==next.Id && Promotions.PaidBefore(c,entity,next.Id) ||
                    // A completed second stage stays the title even while a
                    // refit temporarily reports checking/unverified. Paid is
                    // recorded once and is never demoted by readback state.
                    Promotions.HasCompletedStage(c,entity,side,next.Id))
                    rule=next;
            }
            string baseName=rule.Title(zh);
            string suffix=Kit(c,entity,side,actual.Identifier,rule.Id,zh);
            string title=suffix.Length==0 || (zh && baseName.Length+suffix.Length>12)
                ? baseName : baseName+" · "+suffix;
            SetTitle(title,rule.Id,suffix);

            void SetTitle(string value,string stage,string equipment)
            {
                if(text==value && old?.Entity==entity && old.Template==actual.Identifier && old.Painted==text)
                {old.LastTick=view.CurrentTick;return;}
                if(!ReferenceEquals(this,Volatile.Read(ref active)) || labels.Count>=16 && old==null)return;
                labels[key]=new Label(card,entity,original,value,actual.Identifier,stage,zh){LastTick=view.CurrentTick};
                if(text!=value)Write(card,value);
                if(logged.Add(stage+":"+equipment))
                    c.Log($"[RankNames] entity={entity} {actual.Identifier} -> {value}");
            }
        }
    }


    private static string Kit(Context c,int id,BattleSlotId side,string unit,string role,bool zh)
    {
        // Patch 2 sometimes leaves the default unit id on an equipped squad.
        // Prefer installed weapons; never use a pending order or the offered list.
        string fallback=unit switch {
            "unit_spm_asintjumppack_jump"=>zh?"跳包":"Jump",
            "unit_spm_asintjumppack_jump_sgt_hammer"=>zh?"跳包/锤":"Jump/Hammer",
            "unit_spm_asintjumppack_jump_sgt_powerswd"=>zh?"跳包/剑":"Jump/Sword",
            "unit_spm_dreadnoughtrdm_plasmainci"=>zh?"等离子":"Plasma",
            "unit_spm_dreadnoughtrdm_onsgatling_default"=>zh?"加特林":"Gatling",
            "unit_spm_repulsorexec_plasmainci_default"=>zh?"等离子":"Plasma",
            "unit_spm_repulsorexec_lasdestroyer"=>zh?"重激光":"Las-Destroyer",
            "unit_spm_terminator_assaultcannon"=>zh?"突击炮":"Assault Cannon",
            "unit_spm_terminator_hvyflamer"=>zh?"重喷火":"Heavy Flamer",
            "unit_spm_infiltrat_boltcarbine_default"=>zh?"卡宾":"Carbine",
            "unit_spm_eliminator_boltsniper_default"=>zh?"爆弹狙":"Sniper",
            "unit_spm_eliminator_lasfusil"=>zh?"激光":"Las Fusil",
            "unit_spm_eradic_meltarifle_default"=>zh?"热熔":"Melta",
            "unit_spm_eradic_heavymeltarifle"=>zh?"重熔":"Multi-Melta",
            "unit_spm_intercessor_pyreblaster"=>zh?"喷火":"Pyreblaster",
            "unit_spm_intercessor_stalker_boltrifle"=>zh?"潜猎":"Stalker",
            "unit_spm_intercessor_auto_boltrifle" or "unit_spm_intercessor_auto_boltrifle_auxgrenade"=>zh?"自动":"Auto",
            "unit_spm_intercessor_auxgrenade"=>zh?"榴弹":"Grenade",
            "unit_spm_asintercessor_sgt_hammer" or "unit_spm_asintercessor_sgt-hammer"=>zh?"战锤":"Hammer",
            "unit_spm_asintercessor_sgt_powerswd" or "unit_spm_asintercessor_sgt-powerswd"=>zh?"动力剑":"Sword",
            _=>""
        };
        var sys=c.Battle._upgradeSystem;
        if(sys==null || !sys.TryGetEntityUpgrades(id,out var owner) || owner==null ||
           owner.EntityId!=id || owner.BattleSlotId!=side)return fallback;
        var slots=owner.UpgradeSlots;
        if(slots==null || slots.Length>64)return fallback;
        for(int i=0;i<slots.Length;i++)
        {
            var entry=slots[i];
            if(entry==null || !entry.IsInstalled() || entry.SlottedUpgrade==UpgradeOptionId.Invalid)continue;
            var opt=sys.GetUpgradeOption(side,entry.SlottedUpgrade);
            if(opt==null || opt.ModelId!=entry.SlottedUpgrade)continue;
            // A transferred or stale option from another family is not proof
            // that this squad is using its weapon.
            switch((role,opt.Identifier))
            {
                case ("upg_um_vanguard" or "upg_um_scoutelite","upg_spm_infiltrat_cp"):return zh?"通讯":"Comms";
                case ("upg_um_vanguard" or "upg_um_scoutelite","upg_spm_infiltrat_heal"):return zh?"医疗":"Helix";
                case ("upg_um_executioner" or "upg_um_macragge","upg_spm_repulsorexec_lasdestroyer"):return zh?"重激光":"Las-Destroyer";
                case ("upg_um_executioner" or "upg_um_macragge","upg_spm_repulsorexec_plasmainci"):return zh?"等离子":"Plasma";
                case ("upg_um_marksman","upg_spm_eliminator_lasfusil"):return zh?"激光":"Las Fusil";
                case ("upg_um_fusilier","upg_spm_eradic_heavymeltarifle"):return zh?"重熔":"Multi-Melta";
                case ("upg_um_assault" or "upg_um_vanguard_assault","upg_spm_jumppack_ability"):if(fallback=="")fallback=zh?"跳包":"Jump";break;
                case ("upg_um_assault" or "upg_um_vanguard_assault","upg_spm_asintjumppacksgt_hmrplasma"):return zh?"跳包/锤":"Jump/Hammer";
                case ("upg_um_assault" or "upg_um_vanguard_assault","upg_spm_asintjumppacksgt_pwrflame"):return zh?"跳包/剑":"Jump/Sword";
                case ("upg_um_honoured","upg_spm_dreadnoughtrdm_plasmainci"):return zh?"等离子":"Plasma";
                case ("upg_um_honoured","upg_spm_dreadnoughtrdm_onsgatling"):return zh?"加特林":"Gatling";
                case ("upg_um_breach","upg_spm_terminator_assaultcannon"):return zh?"突击炮":"Assault Cannon";
                case ("upg_um_breach","upg_spm_terminator_hvyflamer"):return zh?"重喷火":"Heavy Flamer";
                case ("upg_um_line" or "upg_um_sternguard","upg_spm_intercessor_autoboltrifle"):return zh?"自动":"Auto";
                case ("upg_um_line" or "upg_um_sternguard","upg_spm_intercessor_stalkerboltrifle"):return zh?"潜猎":"Stalker";
                case ("upg_um_line" or "upg_um_sternguard","upg_spm_intercessor_pyreblaster"):return zh?"喷火":"Pyreblaster";
                case ("upg_um_line" or "upg_um_sternguard","upg_spm_intercessor_auxgrenade"):fallback=zh?"榴弹":"Grenade";break;
                case ("upg_um_assault" or "upg_um_vanguard_assault","upg_spm_asintercessorsgt_hmrplasma"):fallback=zh?"战锤":"Hammer";break;
                case ("upg_um_assault" or "upg_um_vanguard_assault","upg_spm_asintercessorsgt_pwrflame"):fallback=zh?"动力剑":"Sword";break;
            }
        }
        return fallback;
    }
}
