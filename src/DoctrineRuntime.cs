using System;
using System.Threading;
using KingArt.BattleLib;
using KingArt.BattleLib.Combat;

namespace Ultramar;

/// <summary>
/// Codex Astartes Combat Doctrines (Devastator / Tactical / Assault) and
/// differentiated Commander active abilities:
///   - Marneus Calgar: Adaptive Strategy (20s Dual Doctrine), Armour of Contempt (15s)
///   - Chief Librarian Varro Tigurius: Prescient Strike (15s), Master of Prescience (15s)
/// The UI only publishes orders. No shared unit or weapon templates are edited.
/// </summary>
internal static partial class CodexDoctrines
{
    private const float DoctrineCooldownSec = 45f;
    private const float CalgarF2DurationSec = 20f;
    private const float CalgarF2CooldownSec = 60f;
    private const float CalgarF3DurationSec = 15f;
    private const float CalgarF3CooldownSec = 60f;
    private const float TiguriusF2DurationSec = 15f;
    private const float TiguriusF2CooldownSec = 55f;
    private const float TiguriusF3DurationSec = 15f;
    private const float TiguriusF3CooldownSec = 65f;

    private sealed class State
    {
        internal readonly Context C;
        internal int ThreadId;
        internal DoctrineKind Active = DoctrineKind.Tactical;
        internal DoctrineKind? Secondary;
        internal float DoctrineCd;
        internal float DualDoctrineRemaining;
        internal float CalgarF2Cd;
        internal float CalgarF3Remaining;
        internal float CalgarF3Cd;
        internal float TiguriusF2Remaining;
        internal float TiguriusF2Cd;
        internal float TiguriusF3Remaining;
        internal float TiguriusF3Cd;
        internal int LastTick;
        internal readonly int Frequency=SimulationConversionUtil.SecondsToTicks(1f);
        internal DoctrineOrder Order=DoctrineOrder.None;
        internal int RefreshAt;
        internal bool GuardError;
        internal DoctrineOrder? LastApplied;
        internal readonly Il2CppSystem.Collections.Generic.List<int> Units=new();
        internal Officer? Commander;

        internal State(Context c)
        {
            C = c;
            LastTick=c.Battle.CurrentTick;
        }
    }

    // Publish an immutable identity, never an IL2CPP object shared with the HUD.
    private sealed record Officer(int Entity,string Key);
    private static State? live;
    static partial void HookBar(State s);
    static partial void UpdateBar(State? s);
    static partial void RetireBar(State? s);
    internal static void Attach(Context c)
    {
        if (!c.Rules.EnableDoctrines && !c.Rules.EnableCommanders && !c.PrivateStats &&
            !(c.PrivateRoster && c.Rules.EnableSkills))return;
        if (c.Rules.AuditOnly || c.ChapterSlot<=0 || c.Conquest || c.Battle._isMultiplayerGame) return;
        var s = new State(c);
        Volatile.Write(ref live, s);
        ApplyModifiers(s);
        c.Undo(()=>{if(Interlocked.CompareExchange(ref live,null,s)==s)RetireBar(s);});
        if(c.Rules.EnableDoctrines || c.Rules.EnableCommanders)HookBar(s);
        c.Log("[CodexDoctrines] local instances initialized (Doctrines=" + c.Rules.EnableDoctrines +
              ", Commanders=" + c.Rules.EnableCommanders + ", ZERO DamageModel hooks)");
    }

    internal static void Unload()
    {
        RetireBar(Interlocked.Exchange(ref live,null));
    }

    internal static void Tick()
    {
        var s = Volatile.Read(ref live);
        if (s == null) { UpdateBar(null);return; }
        // The battle publication callback can run before the first Unity frame.
        if (s.ThreadId==0)Interlocked.CompareExchange(ref s.ThreadId,Environment.CurrentManagedThreadId,0);
        if (Environment.CurrentManagedThreadId != s.ThreadId) return;
        UpdateBar(s);
        int now=s.C.Battle.CurrentTick;
        float dt=(now-s.LastTick)/(float)Math.Max(1,s.Frequency);
        s.LastTick=now;
        if(dt<=0f)return;

        // Tigurius F3 Master of Prescience accelerates cooldown recovery by 35%
        float cooldownElapsed=dt+0.35f*Math.Min(dt,s.TiguriusF3Remaining);
        bool changed = false;

        if (s.DoctrineCd > 0f) s.DoctrineCd = Math.Max(0f, s.DoctrineCd - cooldownElapsed);
        if (s.CalgarF2Cd > 0f) s.CalgarF2Cd = Math.Max(0f, s.CalgarF2Cd - cooldownElapsed);
        if (s.CalgarF3Cd > 0f) s.CalgarF3Cd = Math.Max(0f, s.CalgarF3Cd - cooldownElapsed);
        if (s.TiguriusF2Cd > 0f) s.TiguriusF2Cd = Math.Max(0f, s.TiguriusF2Cd - cooldownElapsed);
        if (s.TiguriusF3Cd > 0f) s.TiguriusF3Cd = Math.Max(0f, s.TiguriusF3Cd - cooldownElapsed);

        if (s.DualDoctrineRemaining > 0f)
        {
            s.DualDoctrineRemaining = Math.Max(0f, s.DualDoctrineRemaining - dt);
            if (s.DualDoctrineRemaining == 0f) { s.Secondary = null; changed = true; }
        }
        if (s.CalgarF3Remaining > 0f)
        {
            s.CalgarF3Remaining = Math.Max(0f, s.CalgarF3Remaining - dt);
            if (s.CalgarF3Remaining == 0f) changed = true;
        }
        if (s.TiguriusF2Remaining > 0f)
        {
            s.TiguriusF2Remaining = Math.Max(0f, s.TiguriusF2Remaining - dt);
            if (s.TiguriusF2Remaining == 0f) changed = true;
        }
        if (s.TiguriusF3Remaining > 0f)
        {
            s.TiguriusF3Remaining = Math.Max(0f, s.TiguriusF3Remaining - dt);
            if (s.TiguriusF3Remaining == 0f) changed = true;
        }

        if (changed) ApplyModifiers(s);
    }

    internal static void SwitchDoctrine(DoctrineKind next)
    {
        var s = Volatile.Read(ref live);
        if (s == null || !s.C.Rules.EnableDoctrines) return;
        if (s.Active == next || s.DoctrineCd > 0f || s.DualDoctrineRemaining>0f) return;
        s.Active = next;
        s.DoctrineCd = DoctrineCooldownSec;
        ApplyModifiers(s);
        s.C.Log("[CodexDoctrines] Switched to " + next);
    }

    internal static void TriggerCalgarF2()
    {
        var s = Volatile.Read(ref live);
        if (s == null || !s.C.Rules.EnableCommanders || !s.C.Rules.EnableDoctrines || s.CalgarF2Cd > 0f) return;
        s.Secondary = s.Active switch
        {
            DoctrineKind.Devastator => DoctrineKind.Tactical,
            DoctrineKind.Tactical => DoctrineKind.Devastator,
            _ => DoctrineKind.Tactical
        };
        s.DualDoctrineRemaining = CalgarF2DurationSec;
        s.CalgarF2Cd = CalgarF2CooldownSec;
        ApplyModifiers(s);
        s.C.Log($"[CodexDoctrines] Calgar Adaptive Strategy active: {s.Active} + {s.Secondary} ({CalgarF2DurationSec}s)");
    }

    internal static void TriggerCalgarF3()
    {
        var s = Volatile.Read(ref live);
        if (s == null || !s.C.Rules.EnableCommanders || s.CalgarF3Cd > 0f) return;
        s.CalgarF3Remaining = CalgarF3DurationSec;
        s.CalgarF3Cd = CalgarF3CooldownSec;
        ApplyModifiers(s);
        s.C.Log($"[CodexDoctrines] Calgar Armour of Contempt active ({CalgarF3DurationSec}s)");
    }

    internal static void TriggerTiguriusF2()
    {
        var s = Volatile.Read(ref live);
        if (s == null || !s.C.Rules.EnableCommanders || s.TiguriusF2Cd > 0f) return;
        s.TiguriusF2Remaining = TiguriusF2DurationSec;
        s.TiguriusF2Cd = TiguriusF2CooldownSec;
        ApplyModifiers(s);
        s.C.Log($"[CodexDoctrines] Tigurius Prescient Strike active ({TiguriusF2DurationSec}s)");
    }

    internal static void TriggerTiguriusF3()
    {
        var s = Volatile.Read(ref live);
        if (s == null || !s.C.Rules.EnableCommanders || s.TiguriusF3Cd > 0f) return;
        s.TiguriusF3Remaining = TiguriusF3DurationSec;
        s.TiguriusF3Cd = TiguriusF3CooldownSec;
        ApplyModifiers(s);
        s.C.Log($"[CodexDoctrines] Tigurius Master of Prescience active ({TiguriusF3DurationSec}s)");
    }

    private static void ApplyModifiers(State s)
    {
        var order=DoctrineOrder.For(s.C.Rules.EnableDoctrines,s.Active,
            s.DualDoctrineRemaining>0?s.Secondary:null,s.CalgarF3Remaining>0,
            s.TiguriusF2Remaining>0,s.TiguriusF3Remaining>0);
        Volatile.Write(ref s.Order,order);
    }

    internal static void Simulate(Context c,PromotionHealth health,int tick)
    {
        var state=Volatile.Read(ref live);
        if(state==null || state.C!=c || c.RollbackFailed || c.Battle._isMultiplayerGame ||
           c.Rules.AuditOnly || !c.Rules.Enabled)return;
        var order=Volatile.Read(ref state.Order);
        var units=c.Battle._unitSystem;
        var side=c.Battle._battleParticipantSystem.LocalBattleSlotId;
        if((int)side<=0 || (int)side!=c.ChapterSlot)
        {
            Volatile.Write(ref state.Commander,null);
            c.DoctrineSquads.Clear();
            c.DoctrineSight=c.DoctrineMelee=c.DoctrineRanged=1;
            state.LastApplied=null;
            return;
        }
        if(tick<state.RefreshAt && state.LastApplied==order)return;
        state.RefreshAt=tick+Math.Max(1,state.Frequency/2);
        Officer? commander=null;
        bool multiple=false;
        var ids=state.Units;
        ids.Clear();
        units.GetAllUnitEntityIds(ids);
        if(ids.Count>8192)throw new InvalidOperationException("invalid roster count");
        c.DoctrineSquads.Clear();
        for(int i=0;i<ids.Count;i++)
        {
            int id=ids[i];
            if(id<=0 || !units.TryGetUnit(id,out KingArt.BattleLib.Entities.Unit unit) || unit==null || unit.EntityId!=id ||
               unit.BattleSlotId!=side || (int)unit.UnitId==(int)UnitId.Invalid || unit.IsMarkedForDelayedDeath ||
               !FactionScope.IsTarget(unit.Data?.Faction) || c.Match(unit.Identifier)==null ||
               unit.DamageModelId==DamageModelId.Invalid ||
               !c.Battle._combatSystem.TryGetDamageModel(unit.DamageModelId,out var dm) || dm==null ||
               dm.DamageModelId!=unit.DamageModelId || dm.EntityId!=id || dm.BattleSlotId!=side || !(dm.CurrentHealth>0))continue;
            c.DoctrineSquads.Add(id);
            if(c.Rules.EnableCommanders &&
               unit.Identifier is "unit_spm_termcptuniq_default" or "unit_spm_chflibruniq_default" &&
               unit.Data?.IsHeroUnit==true && unit.Data.Identifier==unit.Identifier)
            {
                if(commander!=null && commander.Entity!=id)multiple=true;
                commander=new Officer(id,unit.Identifier);
            }
            try
            {
                if(c.PrivateStats)health.ApplyPrivateBase(dm,unit);
                if(c.PrivateRoster && c.Rules.EnableSkills &&
                    unit.Identifier is "unit_spm_termcptuniq_default" or "unit_spm_chflibruniq_default")V2HeroSkills.Check(c,id);
                if(!order.Guard && !health.HasGuard(id))continue;
                health.SetGuard(dm,order.Guard);
            }
            catch(Exception e)
            {
                if(!state.GuardError)c.Warn("[CodexGuard] instance unavailable: "+e.GetBaseException().Message);
                state.GuardError=true;
            }
        }
        Volatile.Write(ref state.Commander,multiple?null:commander);
        health.RetireGuards(tick);
        c.DoctrineRanged=order.Ranged;
        c.DoctrineMelee=order.Melee;
        c.DoctrineSight=order.Sight;
        if(state.LastApplied!=order)
            c.Log($"[CodexDoctrines] local slot={(int)side} units={c.DoctrineSquads.Count} ranged={order.Ranged} melee={order.Melee} sight={order.Sight} guard={order.Guard}");
        state.LastApplied=order;
    }
}

internal static partial class Promotions
{
    static partial void ApplyLocalDoctrines(Context c,PromotionHealth health,int tick)
        =>CodexDoctrines.Simulate(c,health,tick);
}
