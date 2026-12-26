using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using BepInEx;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Data;

namespace Ultramar;

// No campaign or third-party assembly references are needed for this skirmish chapter.
public static class V2Status
{
    private static readonly IReadOnlyDictionary<string,string> Empty=
        new ReadOnlyDictionary<string,string>(new Dictionary<string,string>());
    private static Battle? battle;
    internal static Rules? Profile { get; private set; }
    internal static Battle? ActiveBattle=>Volatile.Read(ref battle);
    internal static IReadOnlyDictionary<string,string> EnglishTitles {get;private set;}=Empty;
    internal static IReadOnlyDictionary<string,string> ChineseTitles {get;private set;}=Empty;
    public static bool Chinese=>Profile?.PreferChinese()==true;
    public static bool PackReady=>Profile!=null && V2Kit.Ready;
    public static bool HeroesReady=>PackReady && V2Heroes.Ready;
    public static bool EnsureHeroes()=>PackReady && V2Heroes.EnsureRegistered();
    public static int FactionValue=>FactionScope.Slot;
    internal static string? SourceOf(string? id)=>V2Heroes.SourceOf(id);

    internal static void Configure(Rules rules,string folder)
    {
        var hash=typeof(Plugin).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="Ultramar.PackSHA256").Value;
        var pack=V2Pack.Read(Path.Combine(Paths.PluginPath,V2Pack.RelativePath),hash??"");
        BindRoster(rules,pack,File.ReadAllText(Path.Combine(folder,"ui.zh.json")));
    }
    internal static void BindRoster(Rules rules,V2Pack pack,string localized)
    {
        using var doc=JsonDocument.Parse(pack.Source);
        var ops=doc.RootElement.GetProperty("ops").EnumerateArray().ToArray();
        var english=ops.Single(o=>o.GetProperty("op").GetString()=="setText").GetProperty("texts")
            .EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetString()!,StringComparer.Ordinal);
        var chinese=JsonSerializer.Deserialize<Dictionary<string,string>>(localized)
            ??throw new InvalidDataException("Missing chapter labels");
        var expected=new HashSet<string>(StringComparer.Ordinal);
        foreach(string id in new[]{"unit_um_calgar","unit_um_tigurius",pack.HQ})
            foreach(string suffix in new[]{"name","role","description"})expected.Add(id+"_"+suffix);
        if(!expected.SetEquals(chinese.Keys) || !expected.SetEquals(english.Keys) ||
           expected.Any(key=>string.IsNullOrWhiteSpace(english[key]) || string.IsNullOrWhiteSpace(chinese[key])))
            throw new InvalidDataException("Missing or non-private chapter labels");
        english.Add("faction_7_name","Ultramarines");
        chinese.Add("faction_7_name","极限战士");
        EnglishTitles=new ReadOnlyDictionary<string,string>(english);
        ChineseTitles=new ReadOnlyDictionary<string,string>(chinese);
        Profile=rules;
    }

    internal static void Install(Harmony h,Action<string> log,Action<string> warn)
    {
        V2Kit.Arm(h,log,warn,kit=>{
            V2Heroes.Install(kit,h,log,warn);
            V2AiSlots.Install(kit,h,log,warn);
        });
        V2Titles.Install(h,log,warn);
        ChapterPortraits.Install(h,log,warn);
        GuardArtwork.Install(h,log,warn);
        try{MacraggeGuard.Install(h,log,warn);}
        catch(Exception e){warn("[Chapter] native F2 retained: "+e.GetBaseException().Message);}
        try{ChapterProduction.Install(h,log,warn);}
        catch(Exception e){warn("[Chapter] native production prices retained: "+e.GetBaseException().Message);}
    }

    // Read-only exclusion. A strategic map in memory is not by itself a
    // tactical mission. Never write campaign, save or co-op state.
    internal static int ConquestMode()
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static;
        try
        {
            var pc=AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a=>a.GetName().Name=="DoW4.Conquest");
            if(pc==null)return 0;
            if(pc.GetName().Version?.ToString()!="0.22.5.0")return -1;
            Type Get(string name)=>pc.GetType("DoW4.Conquest."+name,true)!;
            var store=Get("Store");
            if(store.GetMethod("get_Mirror",flags)!.Invoke(null,null)!=null ||
               Get("CoopLobby").GetField("Fighting",flags)!.GetValue(null) is not false ||
               Get("Skirmish").GetField("JoinCoop",flags)!.GetValue(null) is not false)return -1;
            var campaign=store.GetMethod("get_Current",flags)!.Invoke(null,null);
            if(campaign==null)return 0;
            var battle=Get("Campaign").GetField("Battle",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!;
            return battle.GetValue(campaign)==null?0:1;
        }
        catch{return -1;}
    }

    internal static bool PublishedRoster()
    {
        // Native combat data, not a dependency on cloned buildings or units.
        if(!PackReady || !UnitSimulationData.TryGetEntry("unit_spm_intercessor_boltrifle_default",out var squad) ||
           squad==null || squad.Identifier!="unit_spm_intercessor_boltrifle_default" || !FactionScope.IsTarget(squad.Faction) ||
           !StructureSimulationData.TryGetEntry("bdg_spm_hq_s1",out var hq) || hq==null ||
           hq.Identifier!="bdg_spm_hq_s1" || !FactionScope.IsTarget(hq.Faction))return false;
        return true;
    }
    internal static void StartBattle(Context c)
    {
        if(!PublishedRoster() || c.ChapterSlot<=0 || c.Conquest || c.Battle._isMultiplayerGame || c.Rules.AuditOnly)
            throw new InvalidOperationException("The selected skirmish chapter is not ready for this battle.");
        var b=c.Battle;
        c.Undo(()=>Interlocked.CompareExchange(ref battle,null,b));
        Volatile.Write(ref battle,b);
        c.PrivateRoster=true;
        c.Undo(()=>c.PrivateRoster=false);
        if(c.ChapterHero=="unit_spm_termcptuniq_default" && c.Rules.EnableCommanders &&
           c.Rules.EnablePromotions && c.PrivateStats)
        {
            int mark=c.Count;
            try
            {
                // A delayed spawn notification can never stack the exclusive
                // profile with a previously paid Victrix order on a reused ID.
                c.IsFirstGuard=id=>UnpaidEscort(c,id);
                c.IsGuardReserved=id=>MacraggeGuard.IsReserved(c,id);
                c.Undo(()=>{c.IsFirstGuard=null;c.IsGuardReserved=null;});
                MacraggeGuard.Begin(c);
            }
            catch(Exception e)
            {
                c.Restore(mark);
                if(c.RollbackFailed)throw;
                c.Warn("[Chapter] cannot arm Calgar's guard: "+e.GetBaseException().Message);
            }
        }
        foreach(var profile in c.Rules.Units)
        {
            c.SetChannel(profile,false,c.PrivateStats?profile.Ranged:profile.BaseRanged);
            c.SetChannel(profile,true,c.PrivateStats?profile.Melee:profile.BaseMelee);
        }
        try{if(c.Rules.EnableEconomy)ChapterProduction.Begin(c);}
        catch(Exception e){c.Warn("[Chapter] using native production prices: "+e.GetBaseException().Message);}
        c.Log($"[Chapter] battle active slot={c.ChapterSlot}: native Space Marine HQ, units, tech and hero commands");
        if(c.Rules.EnableSkills)V2HeroSkills.Begin(c);
    }
    private static bool UnpaidEscort(Context c,int id)
    {
        if(!MacraggeGuard.IsGuard(c,id))return false;
        try
        {
            const string normal="upg_um_victrix";
            var side=(KingArt.BattleLib.Factions.BattleSlotId)c.ChapterSlot;
            return !Promotions.HasEntitlement(c,id,side,normal) &&
                Promotions.InstalledInBattle(c,id,c.ChapterSlot,normal)!=true;
        }
        catch{return false;}
    }
    internal static void Stop()
    {
        Volatile.Write(ref battle,null);
        V2Kit.Stop();
        V2Titles.Stop();
        ChapterPortraits.Stop();
        GuardArtwork.Stop();
        V2Heroes.Stop();
        Profile=null;
        EnglishTitles=ChineseTitles=Empty;
        SkirmishChapter.Forget();
    }
}
