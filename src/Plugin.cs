using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using KingArt.Application;
using KingArt.Application.ApplicationSequenceTasks;
using KingArt.BattleLib;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Overrides;
using KingArt.GameLib;
using UnityEngine;
using Game = KingArt.GameLib.Game;

[assembly: AssemblyVersion("2.0.5.1")]
[assembly: AssemblyInformationalVersion("2.0.5+hf1")]
namespace Ultramar;

[BepInPlugin(Id, "Ultramarines - Five Hundred Worlds", "2.0.5")]
[BepInProcess("DawnOfWar4.exe")]
[BepInDependency(McmSettings.McmPluginId, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BasePlugin
{
    internal const string Id="com.ultramar.fivehundredworlds";
    private const string GameHash="0D9BB04EAFC04D13FD4D30C9CCD1EA6B1A33DAD3E3CDCAE10D43EB1BAA45E900";
    public override void Load()
    {
        try
        {
            McmSettings.Bind(this,s=>Log.LogInfo(s),s=>Log.LogWarning(s));
            string root=Path.GetDirectoryName(Paths.ExecutablePath)!;
            string parent=Directory.GetParent(root)!.FullName;
            var lines=File.ReadAllLines(Path.Combine(parent,"version.txt"));
            if (lines.Length<2 || lines[0].Trim()!="7153.120364.2026-12-16T15-52-51" ||
                lines[1].Trim()!="2026_12_delivery_patch2")
            {
                throw new NotSupportedException("Not the reviewed version of Patch 2");
            }
            using(var file=File.Open(Path.Combine(root,"GameAssembly.dll"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var sha=SHA256.Create())
                if(Convert.ToHexString(sha.ComputeHash(file))!=GameHash)
                {
                    throw new NotSupportedException("Different GameAssembly; check Steam build before updating this mod.");
                }
            string? folder=Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            if(string.IsNullOrEmpty(folder))folder=Path.Combine(Paths.PluginPath,"Ultramar.Overhaul");
            var rules=Rules.Read(File.ReadAllText(Path.Combine(folder,"Ultramar.json")));
            rules.ReviewedBinary=true;
            McmSettings.ApplyTo(rules);
            if(rules.ApplyToVanillaSpaceMarines){Log.LogWarning("Standalone faction requires the reviewed build and a private faction.");return;}
            if(!rules.Enabled){ Log.LogInfo("Ultramar disabled in config/Ultramar.json");return; }
            V2Status.Configure(rules,folder);
            Host.Install(rules,s=>Log.LogInfo(s),s=>Log.LogWarning(s));
            if(!rules.AuditOnly)
            {
                try { AddComponent<UltramarViews>(); }
                catch(Exception e){ Log.LogWarning("Promotions UI unavailable; other modules remain active. "+e.Message); }
            }
        }
        catch(Exception e)
        {
            Log.LogError("Ultramar inactive: "+e);
            try{ Host.Shutdown(); }catch(Exception cleanup){ Log.LogError(cleanup); }
        }
    }
    public override bool Unload(){Host.Shutdown();return true;}
}

public sealed class UltramarViews : MonoBehaviour
{
    public UltramarViews(IntPtr pointer):base(pointer){}
    public void Start()=>Host.Views();
    public void Update()
    {
        McmSettings.PollLanguage(Environment.TickCount64);
        V2Heroes.Tick();ChapterPortraits.Tick();Promotions.RefreshLanguage();
        RankNames.Drain();HonoursPaint.Tick();CommanderVisuals.Tick();RankPanel.Update();CodexDoctrines.Tick();
    }
    public void LateUpdate(){RankNames.BeforeDraw();GuardArtwork.Tick();}
    public void OnGUI(){RankPanel.Draw();CodexDoctrines.Draw();}
    public void OnDestroy()=>Host.Shutdown();
}

internal static class Host
{
    private static readonly object Sync=new();
    private static Action<string> Info=_=>{}, Warn=_=>{};
    private static Rules config=null!;
    private static Harmony? patches;
    private static bool blocked, views, replay, reinforcementReady;
    private static Context? current;
    private static Game? sessionGame;
    private static bool colorsReady;
    private static string pendingHero="";
    private static int pendingHumanSlot;
    private static int unityThread;
    private static IntPtr localSetup, managerSetup, localGame, pendingSetup, pendingGame;
    private static IntPtr deniedSetup;
    private static bool freshLoad;
    private static BattleSetup? setupRecord;
    private static bool verifiedSession;
    private static int pendingMap;
    private static bool deniedLoad;
    private static int stages;

    internal static void Install(Rules rules,Action<string> info, Action<string> warning)
    {
        lock(Sync)
        {
            if(patches!=null) throw new InvalidOperationException("Already installed");
            ValidateEnums();
            config=rules; Info=info; Warn=warning;
            blocked=false;
            patches=new Harmony(Plugin.Id);
            if(!config.AuditOnly)V2Status.Install(patches,Info,Warn);
            // Lifecycle hooks do not replace game methods or skip the original.
            Hook(typeof(Battle),"Dispose",0,nameof(DisposeBattle));
            Hook(typeof(Game),"UnloadBattle",0,nameof(Leave));
            Hook(typeof(Game),"StartReplay",7,nameof(Replay));
            Hook(typeof(Game),"DisposeBattle",0,nameof(DisposeGame));
            Hook(typeof(Game),"StartClient",8,nameof(Network));
            Hook(typeof(Game),"StartClient",5,nameof(Network));
            Hook(typeof(Game),"StartLocal",8,nameof(Local),nameof(AfterLocal));
            Hook(typeof(Game),"SetupBattle",9,nameof(Setup),nameof(AfterSetup));
            Hook(typeof(Battle),"LinkBattlePlanSystem",5,nameof(Linked));
            Hook(typeof(Battle),"LinkPuppetSystem",1,nameof(Linked));
            Hook(typeof(Battle),"FinalizeGameStart",1,nameof(Finalizing));
            // Some optimized builds can inline StartLocal. A separately verified
            // single-player loading ticket is also acceptable, for this setup only.
            try {Hook(typeof(LoadingManager),"StartSinglePlayerScenarioInternal",2,nameof(Loading));}
            catch(Exception e){Warn("Secondary loading ticket unavailable: "+e.Message);}
            try {Hook(typeof(StartBattleTask),"StartBattle",0,nameof(Starting));}
            catch(Exception e){Warn("Start task unavailable: "+e.Message);}
            if(config.EnableReinforce && !config.AuditOnly)
            {
                try { Reinforcements.Install(patches); reinforcementReady=true; }
                catch(Exception ex){Warn("Reinforcement quotes disabled: "+ex.Message);}
            }
            if((config.EnableColors || config.EnableCommanders) && config.EnablePromotions && !config.AuditOnly)
            {
                try { HonoursPaint.Install(patches); colorsReady=true; }
                catch(Exception ex){Warn("Optional paint overlay unavailable: "+ex.Message);}
            }
            Info($"Ultramar {config.Version} ready | HF1 | Steam {config.Build} | skirmish chapter, awaiting lobby verification | audit={rules.AuditOnly}");
        }
    }
    private static void ValidateEnums()
    {
        int Value(string s)=>(int)Enum.Parse<ScenarioModes>(s);
        if (Value("Skirmish")!=Scope.Skirmish || Value("Singleplayer")!=Scope.Single ||
            Value("Multiplayer")!=Scope.Network || Value("Campaign")!=Scope.Campaign ||
            Value("Crusade")!=Scope.Crusade || Value("TheLastStand")!=Scope.LastStand || Value("Implicit")!=Scope.Implicit ||
            (int)Enum.Parse<Faction>("SpaceMarine")!=1) throw new NotSupportedException("Incompatible interop enums");
    }
    private static void Hook(Type type,string name,int arity,string prefix,string? postfix=null)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
        var method=type.GetMethods(flags).Single(m=>m.Name==name && m.GetParameters().Length==arity);
        static HarmonyMethod Callback(string n)=>new(typeof(Host).GetMethod(n,BindingFlags.Static|BindingFlags.NonPublic)!);
        patches!.Patch(method,Callback(prefix),postfix==null?null:Callback(postfix));
    }

    internal static void Views()
    {
        lock(Sync)
        {
            if(blocked||patches==null||views||!config.EnablePromotions||config.AuditOnly)return;
            unityThread=Environment.CurrentManagedThreadId;
            try{Promotions.PrepareViews(config,Warn);views=true;}
            catch(Exception e){Warn("Promotions view initialization skipped: "+e);}
        }
    }
    internal static void Shutdown()
    {
        lock(Sync)
        {
            if(patches==null)return;
            blocked=true;
            End("unload");
            try{V2Status.Stop();}catch(Exception e){Warn("[V2] teardown: "+e.GetBaseException().Message);}
            try{patches.UnpatchSelf();}
            catch(Exception e){Warn(e.Message);}
            patches=null;
            reinforcementReady=false;
            colorsReady=false;
            CodexDoctrines.Unload();
            RankPanel.Unload();
            RankNames.Drain();
            if(views)
            {
                try{Promotions.ReleaseViews();}catch(Exception e){Warn(e.Message);}
                views=false;
            }
        }
    }
    private static void Observe(string at,Action act)
    {
        lock(Sync)
        {
            if(patches==null || blocked)return;
            try { act(); }
            catch(Exception e)
            {
                Warn("Session closed at "+at+": "+e);
                End("error");
            }
        }
    }
    private static void ClearTicket(){ localGame=localSetup=managerSetup=IntPtr.Zero;freshLoad=false; }
    private static void End(string reason)
    {
        bool changed=current!=null;
        bool failed=false;
        pendingSetup=pendingGame=IntPtr.Zero;
        setupRecord=null; verifiedSession=false;
        pendingHero="";
        if(reason!="next session")SkirmishChapter.Forget();
        pendingHumanSlot=0;
        sessionGame=null;
        ClearTicket();
        stages=0;
        if(current!=null)
        {
            current.Restore();
            failed=current.RollbackFailed;
            current=null;
        }
        blocked|=failed;
        if(changed)Info($"Session end: {reason}, rollback={(failed?"check warnings":"complete")}");
    }
    private static void Leave()=>Observe("leave",()=>{End("leave");replay=false;deniedSetup=IntPtr.Zero;deniedLoad=false;});
    private static void Replay()=>Observe("replay",()=>{End("replay");replay=true;});
    private static void Network()=>Observe("network",()=>{End("network");deniedLoad=true;});
    private static void DisposeGame(Game __instance)=>Observe("game dispose",()=>{
        if(__instance.Pointer==pendingGame && current==null && __instance._battle?.BattleSetup?.Pointer==pendingSetup)End("incomplete setup disposed");
    });
    private static void DisposeBattle(Battle __instance)=>Observe("dispose",()=>{
        if((current!=null&&current.Battle.Pointer==__instance.Pointer) ||
           (current==null&&pendingSetup!=IntPtr.Zero&&__instance.BattleSetup?.Pointer==pendingSetup))End("battle dispose");
    });
    private static void Loading(LoadingManager __instance)=>Observe("loading",()=>{
        ClearTicket();
        deniedLoad=true;
        var setup=__instance.CurrentBattleSetup;
        deniedSetup=setup?.Pointer??IntPtr.Zero;
        var flags=__instance._currentScenarioFlags;
        const ScenarioFlags forbidden=ScenarioFlags.CampaignGame|ScenarioFlags.Multiplayer|ScenarioFlags.SaveGame|ScenarioFlags.Replay;
        Info($"[Gate] loading: flags={flags}, hasSetup={setup!=null}");
        if(__instance.IsMultiplayer||__instance.IsCampaignGame||__instance.IsLoadingSaveGame||(flags&forbidden)!=0)return;
        deniedLoad=false;
        deniedSetup=IntPtr.Zero;
        freshLoad=(flags&ScenarioFlags.FreshStart)!=0;
        managerSetup=setup?.Pointer??IntPtr.Zero;
    });
    private static void Starting(StartBattleTask __instance)=>Observe("start task",()=>{
        var manager=__instance._loadingManager;
        if(manager==null || deniedLoad || replay)return;
        if(manager.IsCampaignGame||manager.IsMultiplayer||manager.IsLoadingSaveGame)
        {
            deniedLoad=true; ClearTicket(); Info("[Gate] start task veto"); return;
        }
        freshLoad=true;
        managerSetup=manager.CurrentBattleSetup?.Pointer??IntPtr.Zero;
        Info($"[Gate] task: fresh local skirmish, hasSetup={managerSetup!=IntPtr.Zero}");
    });
    private static void Local(Game __instance, BattleSetup __3,bool __5)=>Observe("start local",()=>{
        localGame=localSetup=IntPtr.Zero;
        if(__5||__3==null){deniedLoad=true;return;}
        if(replay||deniedLoad||deniedSetup==__3.Pointer)return;
        localGame=__instance.Pointer; localSetup=__3.Pointer;
        if(V2Status.PackReady && !config.AuditOnly)SkirmishChapter.AtLocalStart(__3,Info);
        Info("[Gate] StartLocal observed");
    });
    private static void AfterLocal()=>Observe("after local",()=>{
        ClearTicket();
        if(current==null && pendingGame!=IntPtr.Zero && !Owns(sessionGame?._battle?.BattleSetup))
            End("abandoned local setup");
    });
    // An early local callback may be inlined. Inspect only the active setup,
    // never an identifier from an earlier game, a save, a log or the lobby.
    private static int HumanEvidence(BattleSetup setup)
    {
        try
        {
            var cfg=setup.OperatorsConfig;
            var list=cfg?.Operators;
            if(list==null || list.Count==0)return 0;
            if(list.Count>32)return -1;
            int humans=0;
            for(int i=0;i<list.Count;i++)
            {
                var op=list[i];
                if(op==null || op.TryCast<HumanOperatorConfig>()==null)continue;
                if(op.Id!=cfg!.LocalPlayerId || ++humans>1)return -1;
            }
            return humans;
        }
        catch(Exception e){Warn("[Gate] operator info unavailable: "+e.GetType().Name);return 0;}
    }
    private static bool Owns(BattleSetup? live)
    {
        if(live==null||pendingSetup==IntPtr.Zero||setupRecord==null)return false;
        if(!SkirmishChapter.Owns(live,pendingHumanSlot,pendingHero))return false;
        if(live.Pointer==pendingSetup)return true;
        if(!verifiedSession || (((int)live.ScenarioModes ^ (int)setupRecord.ScenarioModes)&~(Scope.Single|Scope.Implicit))!=0 ||
           !Scope.SameSession((int)live.ScenarioModes,pendingMap,false,false)|| HumanEvidence(live)<0)return false;
        var a=live.Slots;var b=setupRecord.Slots;
        if(a==null||b==null||a.Count!=b.Count||a.Count<1||a.Count>32)return false;
        for(int i=0;i<a.Count;i++)
            if(a[i]==null||b[i]==null||a[i].BattleSlotId!=b[i].BattleSlotId||
               a[i].ChosenTeam!=b[i].ChosenTeam||a[i].ChosenFaction!=b[i].ChosenFaction)return false;
        return true;
    }
    private static void Setup(Game __instance,ScenarioConfig __1,BattleSetup __4,bool __5,bool __6)=>Observe("setup",()=>{
        bool ticket=__4!=null && ((localGame==__instance.Pointer&&localSetup==__4.Pointer)||managerSetup==__4.Pointer);
        bool fresh=freshLoad;
        bool veto=deniedLoad||(__4!=null&&deniedSetup!=IntPtr.Zero&&deniedSetup==__4.Pointer);
        End("next session");
        if(blocked||__1==null||__4==null||__5||__6||replay||veto)
        {
            SkirmishChapter.Forget();
            Info($"[Gate] veto: ticket={ticket}, multiplayer={__5}, load={__6}, replay={replay}, loadingDenied={veto}, missingConfig={__1==null||__4==null}"); return;
        }
        var slots=__4.Slots;
        if(slots==null||slots.Count<1||slots.Count>32){Info("[Gate] no valid slots");return;}
        bool marine=false;
        int modeNone=0,modeSkirmish=0;
        for(int i=0;i<slots.Count;i++){
            var slot=slots[i];
            if(slot==null)continue;
            if(FactionScope.IsTarget(slot.ChosenFaction) || (int)slot.ChosenFaction==7)marine=true;
            if((int)slot.ChosenFaction<=0)continue;
            if(slot.AIType==AIType.Skirmish)modeSkirmish++;
            else if(slot.AIType==AIType.None)modeNone++;
        }
        int modes=(int)__4.ScenarioModes, supported=(int)__1.ScenarioType;
        int humans=HumanEvidence(__4);
        bool local=Scope.LocalEvidence(modes,supported,ticket,fresh,humans);
        bool allowed=Scope.Allowed(modes,supported,local,__5,__6,replay,marine,__1.MissionType==MissionType.TheLastStand);
        Info($"[Gate] modes={modes}, supported={supported}, mission={__1.MissionType}, ticket={ticket}, fresh={fresh}, localHuman={humans}, aiTypeNone={modeNone}, aiTypeSkirmish={modeSkirmish}, online={__5}, saved={__6}, hasMarineBase={marine}, eligible={allowed}");
        if(!allowed || !V2Status.PackReady){SkirmishChapter.Forget();return;}
        if(!McmSettings.BeginSkirmish(config)){SkirmishChapter.Forget();Info("[Gate] skirmish skipped: disabled in settings");return;}
        if(V2Status.ConquestMode()!=0)
        {SkirmishChapter.Forget();Info("[Chapter] not an ordinary skirmish; no changes");return;}
        // A late engine setup may be a different wrapper. Never authorize a
        // vanilla army from its chapter colours or its choice of commander.
        V2AiSlots.ProtectSetup(__4);
        if(!SkirmishChapter.Claim(__4,out pendingHumanSlot,out pendingHero))
        {
            Info("[Chapter] no verified local Ultramarines selection; stock rules only");
            return;
        }
        Info($"[V2] verified local commander slot={pendingHumanSlot} hero={pendingHero} via=chapter receipt");
        setupRecord=__4; verifiedSession=true;
        pendingGame=__instance.Pointer;pendingSetup=__4.Pointer;pendingMap=supported;
        sessionGame=__instance;
        Info("[Chapter] SpaceMarine battle confirmed; native construction, research, conversions and stratagems");
    });

    private static void Linked(Battle __instance)=>Observe("link",()=>Begin(__instance,"link"));
    private static void AfterSetup(Game __instance)=>Observe("after setup",()=>{
        if(__instance.Pointer!=pendingGame)return;
        if(!Owns(__instance._battle?.BattleSetup) || __instance._isMultiplayerGame || __instance._isLoadedGame)
        {Warn("[Gate] skipped: live game or setup mismatch");End("setup identity changed");return;}
        Begin(__instance._battle,"setup");
    });
    private static void Finalizing(Battle __instance,bool __0)=>Observe("finalize",()=>{
        if(__0){ End("saved game");return; }
        Begin(__instance,"finalize");
        if(current==null&&pendingSetup!=IntPtr.Zero){Warn("Skipped: no verified battle data at finalize");End("no data");}
    });

    private static void Begin(Battle? b,string at)
    {
        if(pendingSetup==IntPtr.Zero||b==null||!Owns(b.BattleSetup))return;
        if(current==null)Info($"[Gate] {at}: liveModes={(int)b.ScenarioModes}, gameMode={b.GameMode}, online={b._isMultiplayerGame}, copy={b.BattleSetup.Pointer!=pendingSetup}");
        if((at=="link" || at=="pack") && b.ScenarioModes==ScenarioModes.None && !b._isMultiplayerGame)return;
        if(!Scope.SameSession((int)b.ScenarioModes,pendingMap,b._isMultiplayerGame,b.GameMode==KingArt.BattleLib.BattlePlan.GameMode.TheLastStand))
        {
            Warn("[Gate] rejected by live battle modes");End("not local skirmish");return;
        }
        if(current!=null)return;
        if(!SkirmishOverrides.ShouldUseSkirmishOverrides() || UnitSimulationData.AllEntries()?.Count is not >0 || !V2Status.PublishedRoster())
        {
            if(stages++==0)Info("[V2] waiting for native Space Marine tables");
            return;
        }
        current=new Context(b,config,patches!,Info,Warn){ChapterSlot=pendingHumanSlot,ChapterHero=pendingHero};
        Info($"Begin local skirmish ({at})");
        if(!config.AuditOnly && !Run(current,"Skirmish chapter",V2Status.StartBattle))
        { End("private unit binding failed");return; }
        if(!config.AuditOnly && config.EnableCommanders && config.EnablePromotions)Run(current,"Guard artwork",c=>GuardArtwork.Begin(c,unityThread));
        if (reinforcementReady && !config.AuditOnly && !current.Conquest) Run(current,"Reinforce",c=>Reinforcements.Begin(c,sessionGame));
        if(config.AuditOnly)
        {
            Run(current,"Promotions audit",Promotions.Probe);
        }
        else
        {
            if(config.EnableTerminatorTeleport)Run(current,"Reserve teleport",PrivateReserve.Apply);
            if(config.EnablePromotions)
            {
                if(views)
                {
                    bool ready=Run(current,"Promotions",Promotions.Apply);
                    if(ready && sessionGame!=null && (config.EnablePanel || config.EnableDoctrines || config.EnableCommanders ||
                        current.PrivateStats || config.EnableSkills))
                    {
                        bool selection=Run(current,"Promotion panel",c=>RankPanel.Begin(c,sessionGame,unityThread));
                        if(selection && config.EnablePanel)
                            Run(current,"Promotion names",c=>RankNames.Begin(c,sessionGame,unityThread));
                        if(selection)Run(current,"Codex Doctrines",CodexDoctrines.Attach);
                    }
                    if(ready && colorsReady && sessionGame!=null)
                        Run(current,"Paint",c=>HonoursPaint.Begin(c,sessionGame,unityThread));
                }
                else Warn("Promotions skipped: Unity view pool not ready.");
            }
        }
        Info($"Local skirmish: {current.Count} rollback actions registered. Check module totals for coverage.");
    }
    private static bool Run(Context c,string module,Action<Context> run)
    {
        int mark=c.Count;
        bool ready=true;
        try{run(c);}
        catch(Exception e){ready=false;c.Restore(mark);Warn(module+" skipped: "+e);}
        if(c.RollbackFailed)throw new InvalidOperationException("Module could not restore: "+module);
        if(config.AuditOnly&&c.Count!=mark)throw new InvalidOperationException("Write in audit: "+module);
        return ready;
    }
}
