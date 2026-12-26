using System;
using System.Collections.Generic;
using System.Threading;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using HeroList=Il2CppSystem.Collections.Generic.List<string>;

namespace Ultramar;

// Faction 7 is a selection, not a new simulation ruleset. A receipt originates
// from a verified local lobby row, never from a Space Marine paint scheme.
internal static class SkirmishChapter
{
    internal const string Blue="ultramarines";
    private const string Calgar="unit_spm_termcptuniq_default", Tigurius="unit_spm_chflibruniq_default";
    private sealed record Receipt(BattleSetup Setup,int Slot,int Team,string Hero,long Created);
    private static Receipt? pending;
    internal static void Forget()=>Interlocked.Exchange(ref pending,null);

    private static bool Ordinary(BattleSetup setup)
    {
        const ScenarioModes ok=ScenarioModes.Singleplayer|ScenarioModes.Skirmish|ScenarioModes.Implicit;
        return setup!=null && setup.Pointer!=IntPtr.Zero && (setup.ScenarioModes&~ok)==0 &&
               (setup.ScenarioModes&(ScenarioModes.Singleplayer|ScenarioModes.Skirmish))!=0;
    }

    private static bool Human(BattleSetup setup,int known,out int slot)
    {
        slot=0;
        var cfg=setup.OperatorsConfig;
        var ops=cfg?.Operators;
        if(ops==null || ops.Count==0)
        {
            // The lobby may not have populated the operator list yet. Combat
            // never uses this fallback: it has to prove the typed human again.
            slot=known;
            return known>0;
        }
        if(cfg==null || ops.Count>32)return false;
        var ids=new HashSet<int>();
        var owners=new HashSet<int>();
        for(int i=0;i<ops.Count;i++)
        {
            var op=ops[i];
            if(op==null || !ids.Add(op.Id))return false;
            int value=(int)op.BattleSlotId;
            if(value>0 && !owners.Add(value))return false;
            if(op.TryCast<HumanOperatorConfig>()==null)
            {
                if(op.Id==cfg.LocalPlayerId)return false;
                continue;
            }
            if(slot!=0 || op.Id!=cfg.LocalPlayerId || value<1 || (known>0 && known!=value))return false;
            slot=value;
        }
        return slot>0;
    }

    private static BattleSetup.Slot? Find(BattleSetup setup,int id)
    {
        var slots=setup.Slots;
        if(slots==null || slots.Count is <1 or >32)return null;
        var seen=new HashSet<int>();
        BattleSetup.Slot? found=null;
        for(int i=0;i<slots.Count;i++)
        {
            var row=slots[i];
            if(row==null)return null;
            int key=(int)row.BattleSlotId;
            if(key>0 && !seen.Add(key))return null;
            if(key==id)found=row;
            else if((int)row.ChosenFaction==V2Pack.Slot)return null;
        }
        return found!=null && found.AIType is AIType.None or AIType.Skirmish?found:null;
    }

    private static string? NativeHero(string? id)=>id switch
    {
        "unit_um_calgar" or Calgar=>Calgar,
        "unit_um_tigurius" or Tigurius=>Tigurius,
        _=>null
    };

    // Some setup screens only finish populating the selected row on StartLocal.
    // Never infer a choice from stock troops, faction colours or a hero name.
    internal static void AtLocalStart(BattleSetup setup,Action<string> info)
    {
        if(!Ordinary(setup) || !Human(setup,0,out int id) || Find(setup,id) is not { } row ||
           (int)row.ChosenFaction!=V2Pack.Slot)return;
        if(Capture(setup,id,info))info("[Chapter] recovered explicit lobby choice at StartLocal");
    }

    // Called before ModKit decides which factions own a *battle*. Only touch
    // the final human row. A new list prevents writes through shared AI lists.
    internal static bool Capture(BattleSetup setup,int lobbySlot,Action<string>? info)
    {
        var last=Interlocked.Exchange(ref pending,null);
        if(!V2Status.PackReady || V2Status.ConquestMode()!=0 || !Ordinary(setup) ||
           !Human(setup,lobbySlot,out int id) || Find(setup,id) is not { } row)return false;
        if((int)row.ChosenFaction!=V2Pack.Slot)
        {
            if(last!=null && last.Setup.Pointer==setup.Pointer && last.Slot==id && Matches(row,last))
                Interlocked.Exchange(ref pending,last);
            return false;
        }
        var oldList=row.ChosenHeroIdentifiers;
        // A scenario with commanders turned off must remain commander-free.
        if(oldList?.Count>1)return false;
        string? hero=oldList is {Count:1}?NativeHero(oldList[0]):"";
        if(hero==null)return false;
        var ticket=new Receipt(setup,id,(int)row.ChosenTeam,hero,Environment.TickCount64);
        Translate(row,ticket);
        Interlocked.Exchange(ref pending,ticket);
        info?.Invoke($"[Chapter] lobby 7 -> SpaceMarine slot={id} hero={hero} scheme={Blue}; native HQ, upgrades, research and stratagems");
        return true;
    }

    private static void Translate(BattleSetup.Slot row,Receipt ticket)
    {
        var oldList=row.ChosenHeroIdentifiers;
        string? oldScheme=row.SetSchemeIdentifier, oldChapter=row.SubFactionOverride;
        var mapped=new HeroList();
        if(ticket.Hero.Length>0)mapped.Add(ticket.Hero);
        try
        {
            row.ChosenHeroIdentifiers=mapped;
            row.SetSchemeIdentifier=Blue;
            row.SubFactionOverride=Blue;
            row.ChosenFaction=Faction.SpaceMarine;
            if(!Matches(row,ticket) || row.ChosenHeroIdentifiers.Pointer!=mapped.Pointer)
                throw new InvalidOperationException("chapter selection readback failed");
        }
        catch
        {
            row.ChosenFaction=(Faction)V2Pack.Slot;
            row.SetSchemeIdentifier=oldScheme!;
            row.SubFactionOverride=oldChapter!;
            row.ChosenHeroIdentifiers=oldList!;
            throw;
        }
    }

    private static bool Matches(BattleSetup.Slot row,Receipt t)=>
        (int)row.ChosenTeam==t.Team && IsNative(row,t.Hero);
    private static bool IsNative(BattleSetup.Slot row,string hero)=>
        row.ChosenFaction==Faction.SpaceMarine && row.SetSchemeIdentifier==Blue && row.SubFactionOverride==Blue &&
        (hero.Length==0 ? (row.ChosenHeroIdentifiers?.Count??0)==0 :
         row.ChosenHeroIdentifiers is {Count:1} choices && choices[0]==hero);

    private static bool SameRoster(BattleSetup a,BattleSetup b,int translating=0)
    {
        if(a.Pointer==b.Pointer)return true;
        if(a.Slots==null || b.Slots==null || a.Slots.Count!=b.Slots.Count)return false;
        for(int i=0;i<a.Slots.Count;i++)
        {
            var first=a.Slots[i];var second=b.Slots[i];
            if(first==null || second==null || first.BattleSlotId!=second.BattleSlotId ||
               first.ChosenTeam!=second.ChosenTeam ||
               (first.ChosenFaction!=second.ChosenFaction && !(translating>0 && (int)first.BattleSlotId==translating &&
                 first.ChosenFaction==Faction.SpaceMarine && (int)second.ChosenFaction==V2Pack.Slot)))return false;
        }
        return true;
    }

    internal static bool Claim(BattleSetup setup,out int slot,out string hero)
    {
        slot=0;hero="";
        var t=Interlocked.Exchange(ref pending,null);
        if(t==null || Environment.TickCount64-t.Created is <0 or >180000 || !Ordinary(setup) ||
           !Human(setup,0,out int local) || local!=t.Slot || Find(setup,local) is not { } row)return false;
        // A loader can reconstruct a copy from its original lobby row. Match
        // the roster and commander before translating that second copy.
        if((int)row.ChosenFaction==V2Pack.Slot && setup.Pointer!=t.Setup.Pointer)
        {
            var choices=row.ChosenHeroIdentifiers;
            if((int)row.ChosenTeam!=t.Team || (choices?.Count??0)>1 ||
                (choices is { Count:1 }?NativeHero(choices[0]):"")!=t.Hero ||
                !SameRoster(t.Setup,setup,local))return false;
            Translate(row,t);
        }
        if(!Matches(row,t) || !SameRoster(t.Setup,setup))return false;
        slot=local;hero=t.Hero;
        return true;
    }
    internal static bool Owns(BattleSetup setup,int slot,string hero)=>
        Ordinary(setup) && slot>0 && (hero=="" || NativeHero(hero)==hero) &&
        Human(setup,0,out int now) && now==slot && Find(setup,slot) is { } row && IsNative(row,hero);
}
