using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Assets.Code.ArmyPainter;
using Assets.Code.ArmyPainter.Serialization;
using Assets.Code.Gameplay.Puppet;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Factions;
using KingArt.Dow.Pool;
using KingArt.GameLib;
using UnityEngine;
using SchemeList = Il2CppSystem.Collections.Generic.List<Assets.Code.ArmyPainter.Serialization.ArmyPainterSchemeData>;

namespace Ultramar;

// The rendering ID is not a chapter name. Only apply a scheme when the native
// model/archetype lookup resolves back to the selected Space Marine preset.
internal sealed class HonoursPaint
{
    private sealed record Style(string Unit,string Upgrade,string Id,string Title);
    // V2.2.0 Regal 13-slot paint mapping:
    // 2-tier units progress T1 -> T2 (Intercessors/Assault: umcompanyvet -> umveterans;
    // Infiltrators: umscoutelite -> umveterans; Repulsor Executioner: umexec_t1 -> ummacragge).
    // Every 1-tier unit gets its own distinct, regal high-gloss palette with zero T1 overlap.
    private static readonly Style Line=new("unit_spm_intercessor_boltrifle_default","upg_um_line","umcompanyvet","UM Company Vet");
    private static readonly Style Sternguard=new(Line.Unit,"upg_um_sternguard","umveterans","UM Veterans");
    private static readonly Style Assault=new("unit_spm_asintercessor_chainswd_default","upg_um_assault","umcompanyvet","UM Company Vet");
    private static readonly Style VanguardAssault=new(Assault.Unit,"upg_um_vanguard_assault","umveterans","UM Veterans");
    private static readonly Style Breach=new("unit_spm_terminator_stormbolter_default","upg_um_breach","umterminators","UM Terminators");
    private static readonly Style Vanguard=new("unit_spm_infiltrat_boltcarbine_default","upg_um_vanguard","umscoutelite","UM Scout Elite");
    private static readonly Style ScoutElite=new(Vanguard.Unit,"upg_um_scoutelite","umveterans","UM Veterans");
    private static readonly Style Marksman=new("unit_spm_eliminator_boltsniper_default","upg_um_marksman","umeliminator","UM Eliminator");
    private static readonly Style Fusilier=new("unit_spm_eradic_meltarifle_default","upg_um_fusilier","umfusilier","UM Fusilier");
    private static readonly Style Guard=new("unit_spm_bladeguard_default","upg_um_victrix","umvictrix","UM Victrix");
    private static readonly Style Escort=new(Guard.Unit,"macragge_guard","umguardprime","UM Guard of Macragge");
    private static readonly Style Honoured=new("unit_spm_dreadnoughtrdm_onsgatling_default","upg_um_honoured","umhonoured","UM Honoured");
    private static readonly Style Executioner=new("unit_spm_repulsorexec_plasmainci_default","upg_um_executioner","umexec_t1","UM Executioner");
    private static readonly Style Macragge=new(Executioner.Unit,"upg_um_macragge","ummacragge","UM Macragge");
    private static readonly Style Outrider=new("unit_spm_outrider_standard_default","upg_um_outrider","umoutrider","UM Outrider");
    private static readonly Style Invictor=new("unit_spm_invictor_incendium_default","upg_um_invictor","uminvictor","UM Invictor");
    private static readonly Style GladiatorValiant=new("unit_spm_gladiator_valiant","upg_um_gladiator_valiant","umgladiator","UM Gladiator");
    private static readonly Style GladiatorReaper=new("unit_spm_gladiator_reaper_default","upg_um_gladiator_reaper","umgladiator","UM Gladiator");
    private static readonly Style Calgar=new("unit_spm_termcptuniq_default","","","");
    private static readonly Style Tigurius=new("unit_spm_chflibruniq_default","","","");
    private static readonly Style ChapterBlue=new("","chapter","ultramarines","Ultramarines");

    private sealed class Entry
    {
        internal ModelInstance Model=null!;
        internal Style Style=null!;
        internal int Entity;
        internal FactionSchemeID Old, Applied;
        internal bool Tinted;
        internal bool Confirmed;
        internal string ConfirmedUpgrade="";
        internal float NextBaseCheck;
        internal FactionSchemeID BaseSource;
        internal int PendingRelease;
        internal int ConsecutiveFailures;
        internal float RetryAt;
    }
    private readonly record struct Origin(int Squad,int Host,int Side,Style Style,IntPtr Member,float Time,bool Elite=false,bool Summoned=false);
    // Render puppets can be returned and rebuilt when attaching a commander.
    // Only the live member, its source squad, style and side may carry proof
    // across that transition. Never remember a promotion on the host hero.
    private readonly Dictionary<int,Origin> origins=new();

    private static HonoursPaint? active;
    private static readonly ConcurrentQueue<HonoursPaint> retired=new();
    [ThreadStatic] private static bool refreshing;
    private readonly Dictionary<IntPtr,Entry> tracked=new();
    private sealed record Verified(IntPtr Service, FactionSchemeID Id, string Name, IntPtr Data);
    private sealed record Lease(SchemeList List, int Index, ArmyPainterSchemeData Copy);
    private readonly List<Lease> leases=new();
    private readonly Dictionary<string,Verified> ids=new();
    private IntPtr cachedSchemeSvc;
    private SchemeList? cachedSchemes;
    private int skippedConfirmed;
    private readonly HashSet<string> verifiedThisTick=new();
    private readonly Dictionary<string,float> misses=new();
    private readonly HashSet<string> reported=new();
    private readonly Context ctx;
    private readonly Game game;
    private readonly int main;
    // One log line per (entity, style, target scheme) is enough to prove the
    // first write; later repetitions are sampled and all attempts are counted
    // in the session [PaintSummary]. Failures are never sampled away.
    private const int ApplyLogEvery=25;
    private readonly Dictionary<string,int> applyCounts=new();
    private int applied,repaired,restores,restoreFailed,applyFailed,unconfirmed,refused,ownerErrors,faults;
    private int returns,adds,engineResets,reboundRestores,successLogs;
    private int leaseDropped,leaseKept,leaseRefused;
    private bool closed;
    private float next;
    private HonoursPaint(Context context,Game source,int thread){ctx=context;game=source;main=thread;}
    internal static void Install(Harmony patches)
    {
        var reset=AccessTools.Method(typeof(ModelInstance),nameof(ModelInstance.OnReturnInstance),Type.EmptyTypes)
            ?? throw new MissingMethodException("OnReturnInstance");
        var assign=AccessTools.Method(typeof(ModelInstance),nameof(ModelInstance.RefreshID),
            new[]{typeof(int),typeof(FactionSchemeID),typeof(string)}) ?? throw new MissingMethodException("RefreshID");
        patches.Patch(reset,prefix:new HarmonyMethod(typeof(HonoursPaint),nameof(Release)){priority=Priority.Low});
        patches.Patch(assign,postfix:new HarmonyMethod(typeof(HonoursPaint),nameof(Assign)){priority=Priority.Low});
    }
    internal static void Begin(Context c,Game game,int mainThread)
    {
        // A previous close may have been deferred from a simulation thread.
        // Drain it before a new session can reuse the painter list or keys.
        Drain();
        if(!c.PrivateRoster || c.ChapterSlot<=0 || c.Conquest || c.Rules.AuditOnly ||
           c.Battle._isMultiplayerGame || !c.Rules.Enabled)return;
        var x=new HonoursPaint(c,game,mainThread);
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref active,null,x)!=x)return;
            // A simulation thread may signal the end of a match. Unity visual
            // objects and the painter list must only be touched on the main thread.
            if(Environment.CurrentManagedThreadId==x.main)x.Close();
            else retired.Enqueue(x);
        });
        Volatile.Write(ref active,x);
    }

    private static void Drain()
    {
        while(retired.TryPeek(out var old) && old.main==Environment.CurrentManagedThreadId &&
              retired.TryDequeue(out var item))item.Close();
    }
    private void Close()
    {
        if(closed)return;
        closed=true;
        CommanderVisuals.ResetSession();
        int trackedAtClose=tracked.Count,originsAtClose=origins.Count,leasesAtClose=leases.Count;
        foreach(var entry in tracked.Values.ToArray())
            try{Reset(entry);}catch(Exception e){Fault(e);}
        tracked.Clear();
        origins.Clear();
        for(int i=leases.Count-1;i>=0;i--)
            try{Drop(leases[i]);}catch(Exception e){Fault(e);}
        leases.Clear();
        ids.Clear();
        cachedSchemes=null;
        cachedSchemeSvc=IntPtr.Zero;
        // The summary is emitted even when the session never tinted anything.
        // failed counts failed colour writes (apply + restore); faults and
        // ownerErrors are exception counters and are shown separately.
        string summary=
            $"[PaintSummary] applied={applied} unique={applyCounts.Count} repeats={applied-applyCounts.Count} "+
            $"repairs={repaired} restores={restores} restoreFailed={restoreFailed} unconfirmed={unconfirmed} "+
            $"failed={applyFailed+restoreFailed} applyFailed={applyFailed} refused={refused} faults={faults} "+
            $"ownerErrors={ownerErrors} trackedAtClose={trackedAtClose} originsAtClose={originsAtClose} "+
            $"leasesAtClose={leasesAtClose} leaseDropped={leaseDropped} leaseKept={leaseKept} leaseRefused={leaseRefused} "+
            $"returns={returns} adds={adds} engineResets={engineResets} reboundRestores={reboundRestores} successLogs={successLogs} skippedConfirmed={skippedConfirmed}";
        if(applyFailed+restoreFailed+faults+ownerErrors>0)ctx.Warn(summary);
        else ctx.Log(summary);
        applyCounts.Clear();
        misses.Clear();
        reported.Clear();
        verifiedThisTick.Clear();
    }

    private static void Assign(ModelInstance __instance,int __0,string __2)
    {
        var x=Volatile.Read(ref active);
        if (x==null||refreshing||Environment.CurrentManagedThreadId!=x.main||x.faults>2)return;
        try
        {
            var key=__instance.Pointer;
            if(x.ctx.Rules.EnableCommanders)CommanderVisuals.OnModelAssigned(__instance,__0,__2,x.ctx);
            if(!x.ctx.Rules.EnableColors)return;
            var style=Candidate(__2)??Candidate(__instance.Descriptor?.Identifier);
            if(x.tracked.TryGetValue(key,out var pending) && pending.PendingRelease>0)
            {
                if(pending.Entity==__0)x.Reset(pending);
                x.tracked.Remove(key);
            }
            if(x.tracked.TryGetValue(key,out var same) && same.Entity==__0 && style!=null && same.Style==style)
            {
                // An ordinary game refresh is not a new member. Retain the
                // pre-tint colour unless the engine itself supplied a new one.
                same.Model=__instance;
                if(same.Tinted && __instance.SchemeID!=null && !Equal(__instance.SchemeID.FactionScheme,same.Applied))
                {
                    same.Tinted=false;
                    same.Confirmed=false;
                    same.ConfirmedUpgrade="";
                    x.engineResets++;
                }
                return;
            }
            if(x.tracked.TryGetValue(key,out var prior) && prior.Tinted && __instance.SchemeID!=null &&
               Equal(__instance.SchemeID.FactionScheme,prior.Applied))
            {
                // The render instance was rebound without being returned to the pool.
                SetScheme(__instance,prior.Old);
                x.reboundRestores++;
            }
            x.tracked.Remove(key);
            if (__0<=0||x.tracked.Count>=256||style==null)return;
            x.tracked[key]=new Entry{Model=__instance,Entity=__0,Style=style};
            x.adds++;
        }
        catch(Exception e){x.Fault(e);}
    }
    private static Style? Candidate(string? id)
    {
        if(string.IsNullOrEmpty(id))return null;
        int at=id.IndexOf("spm_",StringComparison.OrdinalIgnoreCase);
        if(at<0 || (at>0 && id[at-1]!='_'))return null;
        var name=id.AsSpan(at);
        if(name.StartsWith("spm_bladeguard",StringComparison.OrdinalIgnoreCase))return Guard;
        if(name.StartsWith("spm_dreadnoughtrdm",StringComparison.OrdinalIgnoreCase))return Honoured;
        if(name.StartsWith("spm_repulsorexec",StringComparison.OrdinalIgnoreCase))return Executioner;
        if(name.StartsWith("spm_terminatorcpt",StringComparison.OrdinalIgnoreCase) ||
           name.StartsWith("spm_termcptuniq",StringComparison.OrdinalIgnoreCase))return Calgar;
        if(name.StartsWith("spm_chflibruniq",StringComparison.OrdinalIgnoreCase) ||
           name.StartsWith("spm_chieflibrarian",StringComparison.OrdinalIgnoreCase))return Tigurius;
        if(name.StartsWith("spm_terminator",StringComparison.OrdinalIgnoreCase))return Breach;
        if(name.StartsWith("spm_intercessor",StringComparison.OrdinalIgnoreCase))return Line;
        if(name.StartsWith("spm_asintercessor",StringComparison.OrdinalIgnoreCase)||
           name.StartsWith("spm_asintjumppack",StringComparison.OrdinalIgnoreCase))return Assault;
        if(name.StartsWith("spm_infiltrat",StringComparison.OrdinalIgnoreCase))return Vanguard;
        if(name.StartsWith("spm_eliminator",StringComparison.OrdinalIgnoreCase))return Marksman;
        if(name.StartsWith("spm_eradic",StringComparison.OrdinalIgnoreCase))return Fusilier;
        if(name.StartsWith("spm_outrider",StringComparison.OrdinalIgnoreCase))return Outrider;
        if(name.StartsWith("spm_invictor",StringComparison.OrdinalIgnoreCase))return Invictor;
        if(name.StartsWith("spm_gladiator_valiant",StringComparison.OrdinalIgnoreCase))return GladiatorValiant;
        if(name.StartsWith("spm_gladiator_reaper",StringComparison.OrdinalIgnoreCase))return GladiatorReaper;
        return null;
    }
    private static bool Equal(FactionSchemeID a,FactionSchemeID b)=>a.Index==b.Index && a.Dynamic==b.Dynamic;
    private static void SetScheme(ModelInstance model,FactionSchemeID scheme)
    {
        if(refreshing)return;
        refreshing=true;
        try{model.RefreshID(scheme);}
        finally{refreshing=false;}
    }
    private static void Release(ModelInstance __instance)
    {
        var x=Volatile.Read(ref active);
        if (x==null||Environment.CurrentManagedThreadId!=x.main)return;
        CommanderVisuals.OnModelReleased(__instance);
        if(!x.tracked.TryGetValue(__instance.Pointer,out var entry))return;
        x.returns++;
        entry.PendingRelease=1;
        x.TryRelease(entry);
    }
    private void TryRelease(Entry entry)
    {
        var key=entry.Model.Pointer;
        try{Reset(entry);}
        catch(Exception e)
        {
            if(++entry.PendingRelease<=3)return;
            Report("release:"+entry.Entity,"colour restore not confirmed for "+entry.Entity+": "+e.GetBaseException().Message);
        }
        if(tracked.TryGetValue(key,out var currentEntry) && ReferenceEquals(entry,currentEntry))tracked.Remove(key);
    }
    private void Reset(Entry e)
    {
        e.ConsecutiveFailures=0;
        e.RetryAt=0;
        e.Confirmed=false;
        e.ConfirmedUpgrade="";
        if(!e.Tinted)return;
        try
        {
            var model=e.Model;
            if(model.EntityInfo!=null&&model.EntityInfo.EntityId==e.Entity&&model.SchemeID!=null&&Equal(model.SchemeID.FactionScheme,e.Applied))
            {
                SetScheme(model,e.Old);
                if(model.SchemeID==null || !Equal(model.SchemeID.FactionScheme,e.Old))
                    throw new InvalidOperationException("original scheme not restored");
                restores++;
            }
            e.Tinted=false;
        }
        catch
        {
            restoreFailed++;
            throw;
        }
    }
    private void Fault(Exception e)
    {
        faults++;
        if(faults<=3)ctx.Warn("[Paint] "+e.Message);
    }
    internal static void Tick()
    {
        Drain();
        var x=Volatile.Read(ref active);
        if(x==null||Environment.CurrentManagedThreadId!=x.main||x.tracked.Count==0)return;
        try
        {
            float now=Time.unscaledTime;
            if(now<x.next)return;
            x.next=now+.5f;
            var view=x.game.BattleView;
            if(x.game._battle?.Pointer!=x.ctx.Battle.Pointer || view==null||!view.SystemActorsReady||view.GameFinished||x.game.IsMultiplayerGame)return;
            x.verifiedThisTick.Clear();
            foreach(var e in x.tracked.Values.ToArray())
            {
                if(!ReferenceEquals(x,Volatile.Read(ref active)))return;
                if(e.PendingRelease>0){x.TryRelease(e);continue;}
                if(x.faults>2)continue;
                try{x.Refresh(view,e);}
                catch(Exception ex)
                {
                    // A transient actor failure must not disable other squads.
                    x.ownerErrors++;
                    try{x.Reset(e);}catch(Exception){e.PendingRelease=1;}
                    x.Report("owner-error/"+e.Style.Upgrade,"member lookup skipped: "+ex.GetBaseException().Message);
                }
            }
        }
        catch(Exception ex){x.Fault(ex);}
    }
    private static bool Commander(string? key)=>key is "unit_spm_chflibruniq_default" or "unit_spm_termcptuniq_default";

    private bool ResolveOrigin(BattleView v,Entry e,out Origin result)
    {
        result=default;
        int side=(int)v.LocalPlayerBattleSlotId;
        if(side<=0 || side!=ctx.ChapterSlot || !ctx.PrivateRoster || ctx.RollbackFailed ||
           ctx.Battle._isMultiplayerGame || Battle.Instance?.Pointer!=ctx.Battle.Pointer ||
           (int)(ctx.Battle._battleParticipantSystem?.LocalBattleSlotId??default)!=side)return false;
        var view=v.UnitSystemActor;
        var actors=v.EntitySystemActor;
        int shown=view.TryGetUnitEntityId(e.Entity,out int shownId)?shownId:0;
        int squad=shown,host=shown;
        IntPtr member=IntPtr.Zero;
        var sim=ctx.Battle._unitSystem;
        if(sim!=null && sim.TryGetMember(e.Entity,out var m) && m!=null)
        {
            if(m.EntityId!=e.Entity || m.IsDead || m.IsDying || Candidate(m.Identifier)!=e.Style ||
               m.IsHero!=Commander(e.Style.Unit))return false;
            member=m.Pointer;
            host=m.UnitEntityId;
            squad=m.IsAttached?m.OriginalUnitEntityId:host;
            if(m.IsAttached && (squad<=0 || squad==host) &&
               sim.TryGetUnitEntityIds(e.Entity,out int current,out int original) && current==host)squad=original;
            if(m.IsAttached && (squad<=0 || squad==host))return false;
            if(shown>0 && shown!=host && shown!=squad)return false;
        }
        else if(shown==0 && sim!=null && sim.TryGetUnit(e.Entity,out KingArt.BattleLib.Entities.Unit body) &&
                body!=null && body.EntityId==e.Entity && body.Data?.IsHeroUnit==Commander(e.Style.Unit))
        {
            // A whole-vehicle puppet can use its unit ID instead of a member.
            squad=host=e.Entity;
        }
        else if(shown>0 && !Commander(e.Style.Unit) && actors.TryGetActor(shown,out var currentActor) && currentActor!=null &&
                Commander(ctx.Match(currentActor.Identifier)?.Id) && view.IsUnit(shown,out var handle))
        {
            // Read the view only when simulation membership is not available.
            // Merely sharing an officer's slot or squad archetype is not proof.
            var current=view.GetUnitActor(handle);
            if(current==null || current.EntityId!=shown || !current.IsAnotherUnitAttached)return false;
            var attached=current.AttachedMemberIds;
            if(attached==null || attached.Count>32)return false;
            bool listed=false;
            for(int i=0;i<attached.Count;i++)if(attached[i]==e.Entity){listed=true;break;}
            if(!listed)return false;
            squad=current.AttachedUnitEntityId;
        }
        if(host<=0 || squad<=0 || !actors.TryGetActor(host,out var hostActor) || hostActor==null ||
           hostActor.EntityId!=host || (int)hostActor.BattleSlotId!=side)return false;
        string? kind=ctx.Match(hostActor.Identifier)?.Id;
        if(host==squad)
        {
            if(kind!=e.Style.Unit)return false;
            if(sim!=null && sim.TryGetUnit(squad,out KingArt.BattleLib.Entities.Unit direct) && direct!=null &&
               (direct.EntityId!=squad || (int)direct.BattleSlotId!=side || direct.IsMarkedForDelayedDeath ||
                !FactionScope.IsTarget(direct.Data?.Faction) || ctx.Match(direct.Identifier)?.Id!=e.Style.Unit))return false;
        }
        else
        {
            if(!Commander(kind))return false;
            if(actors.TryGetActor(squad,out var source) && source!=null)
            {
                if(source.EntityId!=squad || (int)source.BattleSlotId!=side ||
                   ctx.Match(source.Identifier)?.Id!=e.Style.Unit)return false;
            }
            else if(sim!=null && sim.TryGetUnit(squad,out KingArt.BattleLib.Entities.Unit u) && u!=null)
            {
                if(u.EntityId!=squad || (int)u.BattleSlotId!=side || !FactionScope.IsTarget(u.Data?.Faction) ||
                   ctx.Match(u.Identifier)?.Id!=e.Style.Unit)return false;
            }
            else if(member==IntPtr.Zero || !origins.TryGetValue(e.Entity,out var old) || old.Member!=member ||
                    old.Side!=side || old.Style!=e.Style || old.Squad!=squad ||
                    Time.unscaledTime-old.Time is <0 or >4)return false;
        }
        result=new Origin(squad,host,side,e.Style,member,Time.unscaledTime);
        return true;
    }

    private bool Earned(BattleView v,Entry e,Origin now,out Style earned)
    {
        earned=e.Style;
        var id=e.Entity;
        bool same=origins.TryGetValue(id,out var previous) && previous.Squad==now.Squad &&
            previous.Side==now.Side && previous.Style==now.Style &&
            previous.Member==now.Member && now.Time-previous.Time is >=0 and <=4;
        if(e.Style==Guard && ctx.FirstGuard(now.Squad))
        {
            earned=Escort;
            if(origins.Count<512 || origins.ContainsKey(id))origins[id]=now with {Summoned=true};
            return true;
        }
        var live=Promotions.InstalledInBattle(ctx,now.Squad,now.Side,e.Style.Upgrade);
        bool installed=live ?? Promotions.Installed(v,now.Squad,e.Style.Upgrade);
        // A hidden slot is inconclusive, never override an explicit rejection.
        bool retained=same && !previous.Summoned && now.Member!=IntPtr.Zero && now.Squad!=now.Host &&
            (previous.Host==now.Squad || previous.Host==now.Host);
        if(!installed && live==null && retained)installed=true;
        if(!installed){origins.Remove(id);return false;}
        // Keep the family stable across model refreshes. Only the highest
        // completed promotion affects paint; a queued order or level alone
        // never outranks an installed first stage.
        var nextStyle=e.Style==Vanguard?ScoutElite:e.Style==Executioner?Macragge:e.Style==Line?Sternguard:e.Style==Assault?VanguardAssault:null;
        if(nextStyle!=null)
        {
            var advanced=Promotions.InstalledInBattle(ctx,now.Squad,now.Side,nextStyle.Upgrade);
            var status=Promotions.ResultFor(ctx,now.Squad,nextStyle.Upgrade);
            bool settled=status=="increased" || status=="checking" && same && previous.Elite;
            if(settled && (advanced==true || (advanced==null && live==null &&
                ((retained && previous.Elite) || Promotions.Installed(v,now.Squad,nextStyle.Upgrade)))))
            {
                earned=nextStyle;
                now=now with {Elite=true};
            }
        }
        if(!same || previous.Host!=now.Host || previous.Elite!=now.Elite)
        {
            if(now.Host!=now.Squad)
                ctx.Log($"[Paint] attached member={id} original={now.Squad} host={now.Host} option={earned.Upgrade} via={(now.Member!=IntPtr.Zero?"simulation":"attached-list")}");
            else if(same && previous.Host!=now.Squad)
                ctx.Log($"[Paint] detached member={id} original={now.Squad} priorHost={previous.Host}");
        }
        if(origins.Count>=512 && !origins.ContainsKey(id))
            foreach(var key in origins.Where(x=>now.Time-x.Value.Time>4).Select(x=>x.Key).ToArray())origins.Remove(key);
        if(origins.Count<512||origins.ContainsKey(id))origins[id]=now;
        return true;
    }


    private void Refresh(BattleView v,Entry e)
    {
        var m=e.Model;
        if(m.EntityInfo==null||m.EntityInfo.EntityId!=e.Entity||m.SchemeID==null)return;
        // Revalidate ownership even for a cached scheme. The equality check
        // below prevents repeated writes; a recycled puppet must not keep it.
        bool ours=ResolveOrigin(v,e,out var origin);
        var style=e.Style;
        bool veteran=ours && style.Upgrade!="" && Earned(v,e,origin,out style);
        string archetype=m.SchemeID.Archetype;
        FactionSchemeID target=default;
        if(!veteran && !(ours && ChapterBase(e,origin,archetype,out target)))
        {
            origins.Remove(e.Entity);
            if(e.Tinted)
            {
                unconfirmed++;
                Report("revoke/"+e.Entity,$"restoring native colour member={e.Entity}, unconfirmed ownership or upgrade");
            }
            Reset(e);return;
        }
        if(!veteran)style=ChapterBlue;
        if(string.IsNullOrEmpty(style.Id))
        {
            if(e.Tinted)Reset(e);
            return;
        }
        if(veteran && !Palette(style.Id,style.Title,archetype,out target))
        {
            // Preserve the highest verified available rank, then the actual
            // chapter colour if the optional paint provider is missing.
            // A summoned guard never bought the ordinary Victrix tier.
            if(style!=Escort && style!=e.Style && Palette(e.Style.Id,e.Style.Title,archetype,out target))style=e.Style;
            else if(ChapterBase(e,origin,archetype,out target))style=ChapterBlue;
            else {Reset(e);return;}
        }
        if(e.Tinted && !Equal(e.Applied,target))Reset(e);
        if(Equal(target,m.SchemeID.FactionScheme)){e.Confirmed=true;e.ConfirmedUpgrade=style.Upgrade;skippedConfirmed++;return;}
        if(e.RetryAt>Time.unscaledTime || !ReferenceEquals(this,Volatile.Read(ref active)))return;
        bool repair=e.Tinted;
        e.Old=m.SchemeID.FactionScheme; e.Applied=target; e.Tinted=true;
        SetScheme(m,target);
        if(m.SchemeID==null||!Equal(m.SchemeID.FactionScheme,target))
        {
            e.Tinted=false;
            e.RetryAt=Time.unscaledTime+Math.Min(8,1<<Math.Min(3,e.ConsecutiveFailures++));
            applyFailed++;
            Report("apply-fail/"+e.Entity,$"colour not confirmed member={e.Entity} -> {style.Id}; retrying");
            return;
        }
        e.ConsecutiveFailures=0;
        e.RetryAt=0;
        e.Confirmed=true;
        e.ConfirmedUpgrade=style.Upgrade;
        var message=$"local {e.Style.Unit}, unit={origin.Squad}, entity={e.Entity} -> {style.Id} (scheme ID verified) host={origin.Host} option={style.Upgrade} archetype={archetype}";
        applied++;
        string applyKey=e.Entity+"/"+style.Id+"/"+target.Index+(target.Dynamic?"d":"s");
        int count=applyCounts.TryGetValue(applyKey,out int seen)?seen+1:1;
        applyCounts[applyKey]=count;
        if(repair)
        {
            repaired++;
            if(Report("repair/"+e.Entity+"/"+origin.Host,"reapplied "+message))successLogs++;
            if(count>1 && count%ApplyLogEvery==0)
            {
                ctx.Log("[Paint] reapplied "+message+" [repeat="+count+"]");
                successLogs++;
            }
        }
        else if(count==1 || count%ApplyLogEvery==0)
        {
            ctx.Log("[Paint] "+message+(count>1?" [repeat="+count+"]":""));
            successLogs++;
        }
    }
    // A battle can still resolve the native default (Dark Angels) despite an
    // Ultramarines lobby choice. Never replace custom paint or borrow any
    // dedicated promotion colours for an ordinary, not-yet-promoted model.
    private bool ChapterBase(Entry e,Origin origin,string archetype,out FactionSchemeID target)
    {
        target=default;
        var shown=e.Model.SchemeID.FactionScheme;
        var source=e.Tinted?e.Old:shown;
        if(source.Dynamic || source.Index<0 || string.IsNullOrEmpty(archetype))return false;
        float now=Time.unscaledTime;
        if(now<e.NextBaseCheck && Equal(source,e.BaseSource))
        {
            if(!e.Tinted || e.ConfirmedUpgrade!=ChapterBlue.Upgrade || !Equal(shown,e.Applied))return false;
            target=e.Applied;
            return true;
        }
        e.BaseSource=source;
        e.NextBaseCheck=now+8;
        var svc=RunAndGunVisualPuppet.PuppetFactory?.ArmyPainterSchemeService?.TryCast<ArmyPainterSchemeService>();
        var built=svc?._builtInSchemes;
        if(svc==null || built==null || built.Count is <1 or >4096 || source.Index>=built.Count)return false;
        var native=built[source.Index];
        if(native==null || native.Identifier!="darkangels" || native.Faction!=Faction.SpaceMarine ||
           !Reverse(svc,source,archetype,native.Identifier,native.Pointer))return false;
        var sim=ctx.Battle._unitSystem;
        if(sim==null || !sim.TryGetUnit(origin.Squad,out KingArt.BattleLib.Entities.Unit unit) ||
           unit==null || unit.EntityId!=origin.Squad || (int)unit.BattleSlotId!=ctx.ChapterSlot ||
           unit.IsMarkedForDelayedDeath || unit.Data==null || unit.Data.Faction!=Faction.SpaceMarine ||
           unit.Data.IsHeroUnit!=Commander(e.Style.Unit) || ctx.Match(unit.Identifier)?.Id!=e.Style.Unit)return false;
        for(int i=0;i<built.Count;i++)
        {
            var row=built[i];
            if(row==null || row.Identifier!=ChapterBlue.Id || row.Faction!=Faction.SpaceMarine || row.BaseValues==null)continue;
            var candidate=new FactionSchemeID(i,false);
            if(!Reverse(svc,candidate,archetype,row.Identifier,row.Pointer))return false;
            target=candidate;
            return true;
        }
        return false;
    }

    private bool Report(string key,string message)
    {
        if(!reported.Add(key))return false;
        ctx.Log("[Paint] "+message);
        return true;
    }

    private bool Reverse(ArmyPainterSchemeService svc,FactionSchemeID id,string archetype,string name,IntPtr expected)
    {
        if(Equal(id,FactionSchemeID.Invalid) || id.Index<0)return false;
        try
        {
            return svc.TryGetScheme(new ModelSchemeID(id,archetype),out var data) &&
                data!=null && (data.Faction==Faction.SpaceMarine || FactionScope.IsTarget(data.Faction)) && data.Identifier==name &&
                data.Pointer==expected;
        }
        catch(Exception ex)
        {
            Report("reverse/"+name,"lookup rejected "+name+" for "+archetype+": "+ex.Message);
            return false;
        }
    }

    private void Drop(Lease lease)
    {
        // Never shift an index which another mod or the engine may be using.
        var list=lease.List;
        if(list.Count<=lease.Index || list[lease.Index]?.Pointer!=lease.Copy.Pointer){leaseKept++;return;}
        if(list.Count!=lease.Index+1)
        {
            leaseRefused++;
            ctx.Warn("[Paint] dynamic list grew outside this mod; refusing to shift other palette indices");
            return;
        }
        list.RemoveAt(lease.Index);
        leaseDropped++;
    }

    private bool Bind(ArmyPainterSchemeService svc,ArmyPainterSchemeData selected,string archetype,
                      string cacheKey,bool dedicated,out FactionSchemeID id)
    {
        id=default;
        string name=selected.Identifier;
        bool Confirm(FactionSchemeID candidate,ArmyPainterSchemeData row,string path)
        {
            if(!Reverse(svc,candidate,archetype,name,row.Pointer))return false;
            ids[cacheKey]=new Verified(svc.Pointer,candidate,name,row.Pointer);
            Report("bound/"+cacheKey,$"resolved {name} for {archetype} via {path}; index={candidate.Index}, dynamic={candidate.Dynamic}");
            return true;
        }
        // GetSchemeIdentifier takes a subfaction, not a custom preset's name.
        // A dictionary value is only a hint. Avoid IL2CPP Keys enumeration.
        try
        {
            var map=svc._schemeMapping;
            if(map!=null && map.TryGetValue(name,out var mapped) && Confirm(mapped,selected,"mapping"))
            {id=mapped;return true;}
        }
        catch(Exception ex){Report("mapping","native mapping unavailable: "+ex.Message);}

        bool InList(SchemeList? list,bool dynamic,string path,out FactionSchemeID result)
        {
            result=default;
            if(list==null || list.Count>4096)return false;
            for(int i=0;i<list.Count;i++)
            {
                var row=list[i];
                if(row==null || row.Identifier!=name || (row.Faction!=Faction.SpaceMarine && !FactionScope.IsTarget(row.Faction)))continue;
                var candidate=new FactionSchemeID(i,dynamic);
                if(!Confirm(candidate,row,path))continue;
                result=candidate;
                return true;
            }
            return false;
        }
        var built=svc._builtInSchemes;
        var current=svc._dynamicSchemeList;
        var custom=svc._customSchemes;
        if(InList(built,false,"built-in",out id) || InList(current,true,"dynamic",out id) ||
           InList(custom,true,"custom",out id))return true;
        Report("scan/"+cacheKey,$"{name} not mapped, built={built?.Count}, custom={custom?.Count}, dynamic={current?.Count}");

        // Astartes can add a preset after the lookup tables have been built.
        // Only a dedicated UM identifier may get a temporary tail slot; never
        // mutate the shared source, dictionary, active scheme or persistent list.
        if(!dedicated || current==null || current.Count>=4096 || current.Pointer==built?.Pointer ||
           current.Pointer==custom?.Pointer || leases.Count>=13 || !ReferenceEquals(Volatile.Read(ref active),this))return false;
        if(leases.Any(x=>x.List.Pointer==current.Pointer && x.Copy.Identifier==name))return false;
        var copy=new ArmyPainterSchemeData(selected);
        if(copy.Pointer==selected.Pointer || (copy.Faction!=Faction.SpaceMarine && !FactionScope.IsTarget(copy.Faction)) || copy.BaseValues==null)return false;
        copy.Identifier=name;
        int n=current.Count;
        var lease=new Lease(current,n,copy);
        bool keep=false;
        try
        {
            current.Add(copy);
            var candidate=new FactionSchemeID(n,true);
            if(current.Count!=n+1 || current[n]?.Pointer!=copy.Pointer ||
               !ReferenceEquals(Volatile.Read(ref active),this) || !Confirm(candidate,copy,"private tail"))return false;
            leases.Add(lease);
            keep=true;
            id=candidate;
            return true;
        }
        finally{if(!keep)Drop(lease);}
    }

    private bool Palette(string key,string title,string archetype,out FactionSchemeID id)
    {
        id=default;
        if(string.IsNullOrEmpty(archetype))return false;
        string cacheKey=key+"/"+archetype;
        float now=Time.unscaledTime;
        if(misses.TryGetValue(cacheKey,out float after))
        {
            if(now<after)return false;
            misses.Remove(cacheKey);
            cachedSchemes=null; // a late palette may have joined the same service
        }
        // The members of a single squad often share an archetype. Avoid one
        // native ModelSchemeID allocation per member on every visual update.
        if(verifiedThisTick.Contains(cacheKey) && ids.TryGetValue(cacheKey,out var sameFrame))
        {id=sameFrame.Id;return true;}
        var svc=RunAndGunVisualPuppet.PuppetFactory?.ArmyPainterSchemeService?.TryCast<ArmyPainterSchemeService>();
        if(svc==null)return false;
        if(ids.TryGetValue(cacheKey,out var cached))
        {
            if(cached.Service==svc.Pointer && Reverse(svc,cached.Id,archetype,cached.Name,cached.Data))
            {verifiedThisTick.Add(cacheKey); id=cached.Id;return true;}
            ids.Remove(cacheKey);
        }
        if(cachedSchemes==null || cachedSchemeSvc!=svc.Pointer)
        {
            var fresh=new SchemeList();
            svc.GetAllSchemesSorted(Faction.SpaceMarine,fresh);
            if(fresh.Count==0||fresh.Count>2000)return false;
            cachedSchemes=fresh;
            cachedSchemeSvc=svc.Pointer;
        }
        var list=cachedSchemes;
        ArmyPainterSchemeData? exact=null, named=null;
        int names=0;
        for(int i=0;i<list.Count;i++)
        {
            var s=list[i];
            if (s==null||(s.Faction!=Faction.SpaceMarine && !FactionScope.IsTarget(s.Faction))||string.IsNullOrWhiteSpace(s.Identifier))continue;
            if(string.Equals(s.Identifier,key,StringComparison.OrdinalIgnoreCase)||
               string.Equals(s.Identifier,"sm2_"+key,StringComparison.OrdinalIgnoreCase)){exact=s;break;}
            if(string.Equals(s.Title,title,StringComparison.OrdinalIgnoreCase)){named=s;names++;}
        }
        var selected=exact??(names==1?named:null);
        if(selected!=null && Bind(svc,selected,archetype,cacheKey,exact!=null,out id))
        {verifiedThisTick.Add(cacheKey);return true;}
        misses[cacheKey]=now+8f;
        refused++;
        Report("miss/"+cacheKey,"no confirmed "+title+" for "+archetype+"; kept original colours");
        return false;
    }
}
