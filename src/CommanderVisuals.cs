using System;
using System.Collections.Generic;
using KingArt.Dow.Pool;
using UnityEngine;

namespace Ultramar;

// Reversible commander scale only (Calgar 1.07x, Tigurius 1.04x).
// Experimental helmet extraction and mesh trimming are excluded from V1.3.
internal static class CommanderVisuals
{
    private sealed class TrackedHero
    {
        internal ModelInstance Model = null!;
        internal Vector3 OriginalScale;
        internal bool Scaled;
        internal string Kind = "";
        internal int Entity;
    }

    private sealed class PendingAssign
    {
        internal ModelInstance Model = null!;
        internal Context Context = null!;
        internal int Entity;
        internal string? ArgId;
        internal int Attempts;
    }

    private static readonly Dictionary<IntPtr, TrackedHero> tracked = new();
    private static readonly Dictionary<IntPtr, PendingAssign> pendingAssigns = new();
    private const int MaxAssignAttempts = 12;

    internal static void ResetSession()
    {
        foreach (var entry in tracked.Values) RestoreHero(entry);
        tracked.Clear();
        pendingAssigns.Clear();
    }

    internal static string? ClassifyCommander(string? argId, string? descId)
    {
        if (MatchesCalgar(argId) || MatchesCalgar(descId)) return "calgar";
        if (MatchesTigurius(argId) || MatchesTigurius(descId)) return "tigurius";
        return null;
    }

    private static bool MatchesCalgar(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        return id.Contains("um_calgar", StringComparison.OrdinalIgnoreCase)
            || id.Contains("termcptuniq", StringComparison.OrdinalIgnoreCase)
            || id.Contains("terminatorcpt", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesTigurius(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        return id.Contains("um_tigurius", StringComparison.OrdinalIgnoreCase)
            || id.Contains("chflibruniq", StringComparison.OrdinalIgnoreCase)
            || id.Contains("chieflibrarian", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTransientModelName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.Contains("vfx", StringComparison.OrdinalIgnoreCase)
            || name.Contains("destruction", StringComparison.OrdinalIgnoreCase)
            || name.Contains("corpse", StringComparison.OrdinalIgnoreCase);
    }

    internal static void OnModelAssigned(ModelInstance model, int entityId, string? argId, Context ctx)
    {
        if (model == null || model.WasCollected) return;
        pendingAssigns.Remove(model.Pointer);
        Process(model, entityId, argId, ctx, false);
    }

    private static void Process(ModelInstance model, int entityId, string? argId, Context ctx, bool retry)
    {
        if (model == null) return;
        IntPtr key = model.Pointer;
        try
        {
            var tr = model.transform;
            if (tr == null || IsTransientModelName(tr.name) || !ctx.Rules.EnableCommanders ||
                ctx.Rules.AuditOnly || entityId <= 0 || ctx.Battle._isMultiplayerGame || ctx.Conquest ||
                !ctx.PrivateRoster || ctx.ChapterSlot<=0 || ctx.RollbackFailed ||
                KingArt.BattleLib.Battle.Instance?.Pointer!=ctx.Battle.Pointer)
            {
                OnModelReleased(model);
                return;
            }
            // The current unit can be a commander hosting several ordinary soldiers.
            // It proves ownership, not which of those soldiers this mesh represents.
            string? descId = model.Descriptor?.Identifier;
            string? kind = ClassifyCommander(descId, tr.name);
            if (kind == null || (ClassifyCommander(argId, null) is { } requested && kind != requested) ||
                (ClassifyCommander(tr.name, null) is { } body && body != kind) ||
                (ClassifyCommander(descId, null) is { } desc && desc != kind))
            {
                OnModelReleased(model);
                return;
            }

            var battle = ctx.Battle;
            var units = battle._unitSystem;
            int id = entityId;
            if (units.TryGetMember(entityId, out var member) && member != null)
            {
                if (member.EntityId != entityId || !member.IsHero || member.IsDead || member.IsDying ||
                    member.IsAttached || member.UnitEntityId <= 0)
                {
                    OnModelReleased(model);
                    return;
                }
                id = member.UnitEntityId;
            }
            if (!units.TryGetUnit(id, out KingArt.BattleLib.Entities.Unit unit) || unit == null || unit.EntityId != id)
            {
                if (tracked.ContainsKey(key)) OnModelReleased(model);
                if (!retry && pendingAssigns.Count < 64)
                    pendingAssigns[key] = new PendingAssign { Model=model, Entity=entityId, ArgId=argId, Context=ctx };
                return;
            }
            pendingAssigns.Remove(key);
            if (battle._battleParticipantSystem?.LocalBattleSlotId != unit.BattleSlotId ||
                (int)unit.BattleSlotId != ctx.ChapterSlot || unit.IsMarkedForDelayedDeath || unit.Data?.IsHeroUnit != true ||
                !FactionScope.IsTarget(unit.Data.Faction) || ctx.Match(unit.Identifier)==null ||
                ClassifyCommander(unit.Identifier, null) != kind)
            {
                OnModelReleased(model);
                return;
            }
            if (tracked.TryGetValue(key, out var old))
            {
                if (old.Entity == entityId && old.Kind == kind) return;
                OnModelReleased(model);
            }

            var entry = new TrackedHero
            {
                Model = model,
                OriginalScale = tr.localScale,
                Entity = entityId,
                Kind = kind,
                Scaled = true
            };
            float mult = kind == "calgar" ? 1.07f : 1.04f;
            tr.localScale = entry.OriginalScale * mult;
            tracked[key] = entry;
            ctx.Log($"[CommanderVisuals] local {kind} entity={entityId} scale={mult:0.00}{(retry ? " (retry)" : "")}");
        }
        catch (Exception e)
        {
            OnModelReleased(model);
            ctx.Warn("[CommanderVisuals] assign skipped: " + e.Message);
        }
    }

    internal static void OnModelReleased(ModelInstance? model)
    {
        if (model == null) return;
        IntPtr key = model.Pointer;
        pendingAssigns.Remove(key);
        if (tracked.Remove(key, out var entry))
            RestoreHero(entry);
    }

    internal static void Tick()
    {
        if (pendingAssigns.Count == 0) return;
        var keys = new List<IntPtr>(pendingAssigns.Keys);
        foreach (var key in keys)
        {
            if (!pendingAssigns.TryGetValue(key, out var p)) continue;
            if (p.Model == null || p.Model.WasCollected || p.Attempts >= MaxAssignAttempts)
            {
                pendingAssigns.Remove(key);
                continue;
            }
            p.Attempts++;
            Process(p.Model, p.Entity, p.ArgId, p.Context, retry: true);
        }
    }

    private static void RestoreHero(TrackedHero entry)
    {
        try
        {
            if (entry.Scaled && entry.Model != null && !entry.Model.WasCollected && entry.Model.transform != null && !entry.Model.transform.WasCollected)
                entry.Model.transform.localScale = entry.OriginalScale;
        }
        catch { }
    }
}
