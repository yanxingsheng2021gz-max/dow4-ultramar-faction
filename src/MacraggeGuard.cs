using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Actions;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Messages.Public;
using KingArt.BattleLib.Stratagem;
using KingArt.UI.DataBindingItems.InGameHud.Strategem;
using Skill=KingArt.BattleLib.Stratagem.Stratagem;
using Spawn=KingArt.BattleLib.Data.Actions.SpawnUnitActionConfigSimulationData;
using Steps=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Data.StratagemStepSimulationData>;
using Sequences=Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Data.StratagemSequenceSimulationData>;

namespace Ultramar;

// Keep the native stratagem ID, input mode, target, cooldown and payment.
// Only the verified local instance receives a detached spawn action.
internal static partial class MacraggeGuard
{
    private const string F2="strat_spm_reinforce_terminator";
    private const string Captain="unit_spm_termcptuniq_default";
    private const string Terminator="unit_spm_terminator_stormbolter_default";
    private const string Blade="unit_spm_bladeguard_default";
    private static Session? active;
    private static volatile bool installed;

    private sealed record Binding(Skill Skill,StratagemId Id,StratagemSimulationData Original,
        StratagemSimulationData Private,Spawn Action,IntPtr UnitData)
    {
        internal bool Intact(BattleSlotId side)=>Skill.BattleSlotId==side && Skill.Identifier==F2 &&
            Skill.StratagemId==Id && Skill.Data?.Pointer==Private.Pointer && Action.UnitIdentifier==Blade &&
            Action.SpawnedSource==EntitySpawnedSource.Stratagem;
        internal bool Routed()=>Private.Sequences?.Count==1 &&
            Private.Sequences[0]?.Steps is { Count:1 } steps && steps[0]?.Actions?.Length==1 &&
            steps[0].Actions[0]?.Pointer==Action.Pointer;
    }

    internal static void Install(Harmony h,Action<string> info,Action<string> warn)
    {
        try
        {
            void Hook(Type type,string name,int count,string? before=null,string? after=null,string? final=null)
            {
                var method=type.GetMethods(BindingFlags.Instance|BindingFlags.Public|BindingFlags.DeclaredOnly)
                    .Single(m=>m.Name==name && m.GetParameters().Length==count && !m.ContainsGenericParameters);
                var old=Harmony.GetPatchInfo(method);
                if(old!=null && old.Prefixes.Concat(old.Postfixes).Any(x=>x.owner==h.Id &&
                    x.PatchMethod.DeclaringType==typeof(MacraggeGuard)))return;
                static HarmonyMethod? Handler(string? fn)=>fn==null?null:new(typeof(MacraggeGuard),fn){priority=Priority.Last};
                h.Patch(method,prefix:Handler(before),postfix:Handler(after),finalizer:Handler(final));
            }
            Hook(typeof(Spawn),nameof(Spawn.SpawnUnit),5,before:nameof(Spawning),final:nameof(SpawnReturned));
            Hook(typeof(UnitSystem),nameof(UnitSystem.HandleUnitSpawned),1,after:nameof(Spawned));
            Hook(typeof(StratagemSkillViewModel),nameof(StratagemSkillViewModel.Update),1,after:nameof(Refresh));
            Hook(typeof(StratagemSkillViewModel),nameof(StratagemSkillViewModel.UpdateTooltip),0,after:nameof(Hint));
            Hook(typeof(StratagemSkillViewModel),nameof(StratagemSkillViewModel.OnHovered),1,after:nameof(Hover));
            Hook(typeof(StratagemSkillViewModel),nameof(StratagemSkillViewModel.Cleanup),0,before:nameof(Clean));
            Hook(typeof(StratagemSystem),nameof(StratagemSystem.RegisterStratagem),3,after:nameof(Registered));
            Hook(typeof(StratagemSystem),nameof(StratagemSystem.Plan),0,before:nameof(Plan));
            installed=true;
            info("[Macragge] Calgar reinforcement observers armed; native payment and targeting");
        }
        catch(Exception e)
        {
            installed=false;
            warn("[Macragge] native F2 retained: "+e.GetBaseException().Message);
        }
    }

    private static bool Allowed(Context c)=>installed && c.ChapterHero==Captain && c.ChapterSlot is >0 and <=32 &&
        c.PrivateStats && c.Rules.EnablePromotions && !c.Conquest && !c.RollbackFailed &&
        c.Rules.Enabled && c.Rules.EnableCommanders &&
        c.Rules.ReviewedBinary && c.Rules.StrictVersionLock && c.Rules.Build=="27447005" &&
        c.Rules.Version==Rules.Release && !c.Rules.AuditOnly && !c.Rules.ApplyToVanillaSpaceMarines &&
        c.Rules.UltramarinesFactionId==7 && ReferenceEquals(c.Rules,V2Status.Profile) &&
        V2Status.PackReady && c.Battle.Pointer!=IntPtr.Zero && V2Status.ActiveBattle?.Pointer==c.Battle.Pointer;

    internal static void Begin(Context c)
    {
        if(!Allowed(c) || c.Battle._isMultiplayerGame ||
           c.Match(Blade) is not {Id:Blade,BaseHp:2400,Hp:2640,Members:3})return;
        var session=new Session(c);
        if(Interlocked.CompareExchange(ref active,session,null)!=null)return;
        c.Undo(()=>{
            if(Interlocked.CompareExchange(ref active,null,session)==session)session.Close();
        });
        // Registration can precede the local chapter receipt or follow it.
        // The simulation callbacks below retry once the system becomes available.
        session.Note("begin",$"waiting for verified native Calgar F2, local slot={c.ChapterSlot}");
    }

    private static void Registered(StratagemSystem __instance,string __0,BattleSlotId __1)
    {
        var s=Volatile.Read(ref active);
        if(s==null || __0!=F2 || __1!=s.Side)return;
        try{s.Prepare(__instance,true);}
        catch(Exception e){s.Error("register",e);}
    }

    private static void Plan(StratagemSystem __instance)
    {
        var s=Volatile.Read(ref active);
        if(s==null)return;
        try{s.Prepare(__instance,false);}
        catch(Exception e){s.Error("prepare",e);}
    }

    private sealed partial class Session
    {
        internal readonly Context C;
        internal readonly BattleSlotId Side;
        internal Binding? Bound;
        private readonly ConcurrentDictionary<string,byte> notices=new();
        private int nextCheck;
        private int simulationThread;
        private bool failed;
        internal Session(Context c){C=c;Side=(BattleSlotId)c.ChapterSlot;}

        internal void Note(string key,string message,bool warning=false)
        {
            try
            {
                if(notices.Count>32 || !notices.TryAdd(key,0))return;
                if(warning)C.Warn("[Macragge] "+message);
                else C.Log("[Macragge] "+message);
            }
            catch(Exception){/* Never interrupt the native action. */}
        }
        internal void Error(string where,Exception e)=>Note(where,where+": "+e.GetBaseException().Message,true);

        internal bool Local()
        {
            if(!ReferenceEquals(this,Volatile.Read(ref active)) || !Allowed(C))return false;
            var b=C.Battle;
            const ScenarioModes allowed=ScenarioModes.Singleplayer|ScenarioModes.Skirmish|ScenarioModes.Implicit;
            return !b._isMultiplayerGame && Battle.Instance?.Pointer==b.Pointer &&
                (b.ScenarioModes&~allowed)==0 && (b.ScenarioModes&ScenarioModes.Skirmish)!=0 &&
                b._battleParticipantSystem is { } people && people.LocalBattleSlotId==Side &&
                people.GetFaction(Side)==Faction.SpaceMarine;
        }

        internal void Prepare(StratagemSystem system,bool registration)
        {
            if(failed || system==null || C.Battle._stratagemSystem?.Pointer!=system.Pointer)return;
            int tick=C.Battle.CurrentTick;
            if(Pending!=null)Confirm();
            if(arrival!=null)ReadArrival(tick);
            if(!registration && tick<nextCheck)return;
            nextCheck=tick+20;
            if(!Local())return;
            if(!system.TryGetStratagemForIdentifier(Side,F2,out var skill) || skill==null ||
               skill.Pointer==IntPtr.Zero || skill.StratagemId==StratagemId.Invalid ||
               skill.Identifier!=F2 || skill.BattleSlotId!=Side)
            {
                if(tick>100)Note("missing","no registered native reinforcement for this slot; no changes");
                return;
            }
            if(Bound is { } prior)
            {
                if(skill.Pointer==prior.Skill.Pointer && prior.Intact(Side) && prior.Routed())return;
                // Never chase another mod's replacement, or bind a new strategy
                // to a recycled ID in this battle.
                failed=true;
                Volatile.Write(ref Bound,null);
                Note("drift","native strategy ownership changed; no rebind",true);
                return;
            }
            if(skill.State!=StratagemState.ReadyToExecute || skill.CurrentCooldown>0 || skill.Data==null)return;
            if(!UnitSimulationData.TryGetEntry(Blade,out var troop) || troop==null || troop.Pointer==IntPtr.Zero ||
               troop.Faction!=Faction.SpaceMarine || troop.Identifier!=Blade || troop.IsHeroUnit || troop.GetMaxHealth()!=2400)
            {Note("troop","Bladeguard base entry unavailable; native F2 retained",true);return;}
            if(!StratagemSimulationData.TryGetEntry(F2,out var stock) || stock==null ||
               stock.Pointer==IntPtr.Zero || stock.Pointer!=skill.Data.Pointer)
            {Note("base","unverified native F2 template; no replacement",true);return;}
            Binding candidate;
            try
            {
                candidate=Build(skill,stock,troop.Pointer);
                if(!Local() || skill.Data.Pointer!=stock.Pointer || skill.BattleSlotId!=Side ||
                    !system.TryGetStratagemForIdentifier(Side,F2,out var same) || same?.Pointer!=skill.Pointer)return;
                bool ok=false;
                try
                {
                    skill._data=candidate.Private;
                    var steps=skill.GetSteps(0);
                    ok=candidate.Intact(Side) && candidate.Routed() && steps?.Count==1 &&
                        steps[0].Actions[0]?.Pointer==candidate.Action.Pointer &&
                        stock.Sequences[0].Steps[1].Actions[0].TryCast<Spawn>()?.UnitIdentifier==Terminator &&
                        skill.BaseCommandPointsCost==8;
                }
                finally
                {
                    if(!ok && skill.Data?.Pointer==candidate.Private.Pointer)skill._data=stock;
                }
                if(!ok)throw new InvalidOperationException("private F2 readback failed");
            }
            catch(Exception e)
            {
                failed=true;
                Error("native F2 retained",e);
                return;
            }
            simulationThread=Environment.CurrentManagedThreadId;
            Volatile.Write(ref Bound,candidate);
            Note("ready",$"verified local F2 slot={(int)Side}, native 8 CP / 240s, Bladeguard; first success only");
        }

        internal void Close()
        {
            var binding=Interlocked.Exchange(ref Bound,null);
            try
            {
                DropUi();
                if(binding!=null && simulationThread==Environment.CurrentManagedThreadId &&
                   Battle.Instance?.Pointer==C.Battle.Pointer && binding.Intact(Side) &&
                   C.Battle._stratagemSystem?.TryGetStratagemForIdentifier(Side,F2,out var current)==true &&
                   current?.Pointer==binding.Skill.Pointer)current._data=binding.Original;
            }
            catch(Exception e){Error("teardown",e);}
            Pending=null;
            arrival=null;
            Note("end",$"session ended; first successful guard={First!=null}");
        }
    }

    private static T Fork<T>(T original) where T:Il2CppSystem.Object
    {
        var copy=original.MemberwiseClone()?.TryCast<T>();
        if(copy==null || copy.Pointer==IntPtr.Zero || copy.Pointer==original.Pointer)
            throw new InvalidOperationException("non-private "+typeof(T).Name);
        return copy;
    }

    private static Binding Build(Skill skill,StratagemSimulationData stock,IntPtr troop)
    {
        // Fingerprint the Patch 2 sequence. No changes to a donor, a global
        // registry, the hero card, cost layers or any other player's strategy.
        if(stock.Identifier!=F2 || stock.ConnectedHeroIdentifier!=Captain || stock.CommandPointsCost!=8 ||
           skill.BaseCommandPointsCost!=8 || stock.Cooldown!=240f || stock.Type!=StratagemType.Hero ||
           stock.TargetType!=StratagemTargetType.Free || stock.InputType!=StratagemInputType.Regular ||
           stock.MultiSequenceExecution || stock.RunSequencesInParallel || stock.CampaignHeroOverride ||
           stock.Sequences?.Count!=1 || stock.Sequences[0]?.Steps is not { } steps || steps.Count!=2 ||
           steps[0]?.StepDelay!=0 || steps[0].Actions?.Length!=1 ||
           steps[0].Actions[0]?.TryCast<PlayVfxEffectActionConfigSimulationData>()==null ||
           steps[1]==null || !float.IsFinite(steps[1].StepDelay) || Math.Abs(steps[1].StepDelay-.2f)>.001f ||
           steps[1].Actions?.Length!=1 || steps[1].Actions[0]?.TryCast<Spawn>() is not { } original ||
           original.UnitIdentifier!=Terminator || original.SpawnedSource!=EntitySpawnedSource.Stratagem ||
           !original.LegalizePosition || original.Uncontrollable || original.RemoveUponLifeTimeEndSimulationData ||
           !string.IsNullOrEmpty(original.PrefabIdentifier))
            throw new InvalidOperationException("unrecognized Calgar strategy data");
        var root=Fork(stock);
        var sequence=Fork(stock.Sequences[0]);
        var second=Fork(steps[1]);
        var spawn=Fork(original);
        spawn.UnitIdentifier=Blade;
        second.Actions=new Il2CppReferenceArray<AbstractActionConfigData>(new AbstractActionConfigData[]{spawn});
        sequence.Steps=new Steps();
        // Step zero is the Terminator teleport effect, not the payment.
        // Omit it rather than injecting an empty step into the native runner.
        sequence.Steps.Add(second);
        root.Sequences=new Sequences();
        root.Sequences.Add(sequence);
        if(root.Sequences.Pointer==stock.Sequences.Pointer || sequence.Steps.Pointer==steps.Pointer ||
           second.Actions.Pointer==steps[1].Actions.Pointer || original.UnitIdentifier!=Terminator ||
           spawn.UnitIdentifier!=Blade || root.Sequences.Count!=1 || sequence.Steps.Count!=1 ||
           sequence.Steps[0].Pointer!=second.Pointer || second.Actions[0].Pointer!=spawn.Pointer ||
           steps.Count!=2 || steps[0].Actions.Length!=1 || steps[1].Actions[0].Pointer!=original.Pointer ||
           root.Identifier!=stock.Identifier || root.Cooldown!=stock.Cooldown || root.CommandPointsCost!=stock.CommandPointsCost)
            throw new InvalidOperationException("unverified Calgar strategy copy");
        return new Binding(skill,skill.StratagemId,stock,root,spawn,troop);
    }
}
