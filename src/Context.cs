using System;
using System.Collections.Generic;
using KingArt.BattleLib;

namespace Ultramar;

internal sealed class Context
{
    // Owned by the simulation thread. Only verified local squads enter this set.
    internal readonly HashSet<int> DoctrineSquads=new();
    internal float DoctrineRanged {get;set;}=1f;
    internal float DoctrineMelee {get;set;}=1f;
    internal float DoctrineSight {get;set;}=1f;
    internal Battle Battle { get; }
    internal Rules Rules { get; }
    internal HarmonyLib.Harmony Patches { get; }
    internal Action<string> Logger { get; }
    internal Action<string> Warning { get; }
    private readonly Stack<Action> changes = new();
    private readonly Dictionary<(UnitRule rule,bool melee),float?> channels = new();
    internal int Count => changes.Count;
    internal bool EconomyApplied { get; set; }
    internal int ChapterSlot { get; init; }
    internal string ChapterHero { get; init; }="";
    internal Func<int,bool>? IsFirstGuard {get;set;}
    internal Func<int,bool>? IsGuardReserved {get;set;}
    internal const int GuardHealth=4800;
    internal bool FirstGuard(int entity)=>IsFirstGuard?.Invoke(entity)==true;
    internal bool GuardReserved(int entity)=>IsGuardReserved?.Invoke(entity)==true;
    internal bool Conquest { get; init; }
    internal bool PrivateRoster { get; set; }
    internal bool PrivateStats=>PrivateRoster && Rules.EnableCombat && !Rules.AuditOnly;
    internal int Baseline(string id,int observed)
    {
        var u=Match(id);
        if(!PrivateStats || u==null || observed!=u.BaseHp || u.Hp<observed ||
            u.Hp>observed*1.5f || id.StartsWith("unit_spm_asintjumppack_",StringComparison.Ordinal))return observed;
        return u.Hp;
    }
    internal float PersonalWeapon(string id,bool melee)
    {
        if(!PrivateStats || Match(id) is not { } u)return 1;
        float basis=melee?u.BaseMelee:u.BaseRanged,target=melee?u.Melee:u.Ranged;
        // The Intercessor profile trades a little melee damage for rifle power.
        return basis>0 && target>=basis*.9f && target<=basis*1.5f ? target/basis : 1;
    }
    internal bool RollbackFailed { get; private set; }

    internal Context(Battle battle, Rules rules, HarmonyLib.Harmony patches, Action<string> logger, Action<string> warning)
    {
        Battle=battle; Rules=rules; Patches=patches; Logger=logger; Warning=warning;
    }
    internal void Log(string s)=>Logger(s);
    internal void Warn(string s)=>Warning(s);
    internal UnitRule? Match(string? id)=>Rules.Match(id);
    internal float? ReadChannel(UnitRule rule,bool melee) =>
        channels.TryGetValue((rule,melee),out var v)?v:null;
    internal void SetChannel(UnitRule rule,bool melee,float? value)
    {
        var key=(rule,melee);
        var had=channels.TryGetValue(key,out var previous);
        if(!Rules.AuditOnly) Undo(()=>{if(had)channels[key]=previous;else channels.Remove(key);});
        channels[key]=value;
    }
    internal void Undo(Action f)=>changes.Push(f);
    internal void Restore(int mark=0)
    {
        int failed=0;
        while(changes.Count>mark)
        {
            try { changes.Pop()(); }
            catch(Exception e) { if(++failed<=3) Warn("Rollback error: "+e.Message); }
        }
        if(failed>0) { RollbackFailed=true; Warn("Unrestored changes: "+failed+". Restart before another session."); }
    }
}
