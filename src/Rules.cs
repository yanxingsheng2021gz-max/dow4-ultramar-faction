using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Ultramar;

internal class CostRule
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string[] Aliases { get; set; } = Array.Empty<string>();
    public int Req { get; set; }
    public int Power { get; set; }
    public int Seconds { get; set; }
    public int BaseReq { get; set; }
    public int BasePower { get; set; }
    public int BaseSeconds { get; set; }
}

internal sealed class UnitRule : CostRule
{
    public int Hp { get; set; }
    public int BaseHp { get; set; }
    public int Members { get; set; }
    public int Vision { get; set; }
    public float Ranged { get; set; }
    public float Melee { get; set; }
    public float BaseRanged { get; set; }
    public float BaseMelee { get; set; }
    public int Upkeep { get; set; }
    public int BaseUpkeep { get; set; }
    public int BasePopulation { get; set; }
    public int Population { get; set; }
    public int ReinforceReq { get; set; } = -1;
    public int ReinforcePower { get; set; } = -1;
    public bool Conversion { get; set; }
}
internal sealed class SkillRule
{
    public string Unit { get; set; } = "";
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Stat { get; set; } = "";
    public float Before { get; set; }
    public float After { get; set; }
}
internal sealed class PromotionRule : CostRule
{
    // Fixed normal-shot target, separate from the Gatling gun's additive bonus.
    internal const int HonouredPlasmaAP=10;
    internal string Title(bool zh)=>zh?Name:Id switch {
        "upg_um_line"=>"Veteran Intercessors",
        "upg_um_assault"=>"Assault Veterans",
        "upg_um_victrix"=>"Victrix Guard",
        "upg_um_breach"=>"Breach Terminators",
        "upg_um_honoured"=>"Honoured Redemptor",
        "upg_um_vanguard"=>"10th Co. Vanguard Elite",
        "upg_um_marksman"=>"10th Co. Eliminator Elite",
        "upg_um_fusilier"=>"Veteran Tank Hunters",
        "upg_um_scoutelite"=>"10th Co. Veteran Infiltrators",
        "upg_um_sternguard"=>"1st Co. Sternguard Veterans",
        "upg_um_vanguard_assault"=>"1st Co. Vanguard Veterans",
        "upg_um_executioner"=>"Honoured Executioner",
        "upg_um_macragge"=>"The Spear of Macragge",
        "upg_um_outrider"=>"Veteran Outriders",
        "upg_um_invictor"=>"Veteran Invictor",
        "upg_um_gladiator_reaper"=>"Reaper Ace",
        "upg_um_gladiator_valiant"=>"Valiant Ace",
        _=>Name
    };
    public string Requires { get; set; } = "";
    public int MinLevel { get; set; }
    public bool Unique { get; set; }
    public string Unit { get; set; } = "";
    public string Gate { get; set; } = "";
    public int Penetration { get; set; }
    public int Hp { get; set; }
    public float Ranged { get; set; }
    public float Melee { get; set; }
    public int Limit { get; set; }
}

internal sealed class Rules
{
    public string Build { get; set; } = "";
    internal const string Release="2.0.5";
    // Host-derived only. A relaxed version lock must not authorize build-specific writes.
    internal bool ReviewedBinary { get; set; } = true;
    public string Version { get; set; } = Release;
    public int UltramarinesFactionId { get; set; } = 7;
    public bool ApplyToVanillaSpaceMarines { get; set; }
    public bool EnableDoctrines { get; set; } = true;
    public bool EnableCommanders { get; set; } = true;
    public bool Enabled { get; set; }
    public bool AuditOnly { get; set; }
    public bool EnableEconomy { get; set; }
    public bool EnableCombat { get; set; }
    public bool EnableSkills { get; set; }
    public bool EnablePromotions { get; set; }
    public bool EnableColors { get; set; }
    public bool EnablePanel { get; set; } = true;
    public bool EnablePopulation { get; set; }
    public bool EnableReinforce { get; set; }
    public bool EnableIncome { get; set; }
    public bool EnableTerminatorTeleport { get; set; } = true;
    public bool StrictVersionLock { get; set; } = true;
    private volatile string language="en";
    private volatile string? gameTextLanguage;
    private readonly bool fallbackChinese=System.Globalization.CultureInfo.CurrentUICulture
        .TwoLetterISOLanguageName.Equals("zh",StringComparison.OrdinalIgnoreCase);
    public string UiLanguage { get=>language; set=>language=value; }
    public int BaseReqIncome { get; set; }
    public int BasePowerIncome { get; set; }
    public UnitRule[] Units { get; set; } = Array.Empty<UnitRule>();
    public CostRule[] Buildings { get; set; } = Array.Empty<CostRule>();
    public CostRule[] Gear { get; set; } = Array.Empty<CostRule>();
    public CostRule[] Tech { get; set; } = Array.Empty<CostRule>();
    public SkillRule[] Skills { get; set; } = Array.Empty<SkillRule>();
    public PromotionRule[] Promotions { get; set; } = Array.Empty<PromotionRule>();

    internal bool AutomaticLanguage=>string.Equals(UiLanguage?.Trim(),"auto",StringComparison.OrdinalIgnoreCase);

    internal bool ObserveTextLanguage(string? id)
    {
        if(string.IsNullOrWhiteSpace(id) || id.Length>48)return false;
        var tag=id.Trim().Replace('_','-');
        if(tag.Length<2 || string.Equals(tag,gameTextLanguage,StringComparison.OrdinalIgnoreCase))return false;
        gameTextLanguage=tag;
        return true;
    }

    internal bool PreferChinese(string? sample = null)
    {
        // A translated unit caption is not a language setting. All HUD and
        // localization callbacks consume one snapshot, including worker calls.
        string? lang=AutomaticLanguage?gameTextLanguage:UiLanguage?.Trim();
        if(string.IsNullOrEmpty(lang))return fallbackChinese;
        return lang.Equals("zh",StringComparison.OrdinalIgnoreCase) ||
               lang.StartsWith("zh-",StringComparison.OrdinalIgnoreCase) ||
               lang.Equals("cn",StringComparison.OrdinalIgnoreCase);
    }

    internal UnitRule? Match(string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        string canon = id;
        string key = canon.StartsWith("spm_",StringComparison.OrdinalIgnoreCase) ? "unit_"+canon : canon;
        if (!key.StartsWith("unit_spm_",StringComparison.OrdinalIgnoreCase)) return null;
        foreach(var name in Excluded) if(key.Contains(name,StringComparison.OrdinalIgnoreCase))return null;
        foreach(var u in Units)
        {
            if (key.Equals(u.Id,StringComparison.OrdinalIgnoreCase)) return u;
            foreach(var a in u.Aliases)
                if(key.Equals(a,StringComparison.OrdinalIgnoreCase)) return u;
        }
        return null;
    }

    private static readonly string[] Excluded = {"_tls","_laststand","_tutorial","_campaign","_cutscene","_crusade","_coop","_story","_dummy"};
    private static void RequireFields(string json)
    {
        using var d=JsonDocument.Parse(json);
        var root=d.RootElement;
        static void Inspect(JsonElement obj,string fields)
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in obj.EnumerateObject())
                if(!seen.Add(entry.Name)||entry.Value.ValueKind==JsonValueKind.Null)
                    throw new FormatException("Duplicate or null: "+entry.Name);
            foreach(string f in fields.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                if(!obj.TryGetProperty(f,out _)) throw new FormatException("Missing field: "+f);
        }
        Inspect(root,"Version Build Enabled AuditOnly EnableEconomy EnableCombat EnableSkills EnablePromotions EnableColors EnablePopulation EnableReinforce EnableIncome BaseReqIncome BasePowerIncome Units Buildings Gear Tech Skills Promotions");
        string costs="Id Name Req Power Seconds BaseReq BasePower BaseSeconds Aliases";
        foreach(var k in new[]{"Units","Buildings","Gear","Tech","Skills","Promotions"})
        foreach(var item in root.GetProperty(k).EnumerateArray())
            Inspect(item,k switch{
                "Units"=>costs+" Members BaseHp Hp Vision BaseRanged Ranged BaseMelee Melee BasePopulation Population BaseUpkeep Upkeep Conversion",
                "Promotions"=>"Id Unit Name Gate Req Power Seconds Hp Ranged Melee Limit Penetration",
                "Skills"=>"Id Name Unit Stat Before After", _=>costs
            });
    }

    internal static Rules Read(string json)
    {
        RequireFields(json);
        var r=JsonSerializer.Deserialize<Rules>(json) ?? throw new FormatException("Empty rules");
        if(r.Version!=Release)throw new FormatException("Ultramar.json and Ultramar.Overhaul.dll must both be "+Release);
        if(r.UltramarinesFactionId!=7 || r.ApplyToVanillaSpaceMarines || r.EnableIncome)
            throw new FormatException("This release requires the Ultramarines lobby choice and native income");
        if(r.Build!="27447005" || r.Units.Length!=15 || r.Promotions.Length!=17 || r.Buildings.Length!=8 ||
           r.Gear.Length!=13 || r.Tech.Length!=6 || r.Skills.Length!=13) throw new FormatException("Wrong build or incomplete roster");
        var commanders=r.Units.Where(u=>!r.Promotions.Any(p=>p.Unit==u.Id)).Select(u=>u.Id).ToHashSet(StringComparer.Ordinal);
        if(!commanders.SetEquals(new[]{"unit_spm_termcptuniq_default","unit_spm_chflibruniq_default"}))
            throw new FormatException("The skirmish chapter requires exactly Calgar and Tigurius");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in r.Units)
        {
            if (!ids.Add(u.Id) || u.Id.Length<12 || !u.Id.StartsWith("unit_spm_",StringComparison.Ordinal) || r.Match(u.Id)!=u
                || u.Hp is <100 or >50000 || u.BaseHp<=0 || u.Members is <1 or >10 || u.Vision is <0 or >180
                || u.Upkeep is <0 or >500 || u.Population is <0 or >50 || u.Ranged is <0 or >900 || u.Melee is <0 or >900
                || !float.IsFinite(u.Ranged)||!float.IsFinite(u.Melee)||!float.IsFinite(u.BaseMelee)||!float.IsFinite(u.BaseRanged)
                || u.BaseMelee<0 || u.BaseRanged<0 || u.Aliases.Any(a=>!a.StartsWith("unit_spm_",StringComparison.Ordinal) ||
                      a.Length<15 || a.Contains('*') || r.Match(a)!=u))
                throw new FormatException("Invalid unit: "+u.Id);
        }
        var unique=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in r.Units.Cast<CostRule>().Concat(r.Buildings).Concat(r.Gear).Concat(r.Tech))
            foreach(var a in c.Aliases.Append(c.Id))
                if(string.IsNullOrWhiteSpace(a)||!unique.Add(a)) throw new FormatException("Duplicate or empty key "+a);
        if(r.Skills.Select(x=>(x.Unit,x.Id,x.Stat)).Distinct().Count()!=r.Skills.Length)
            throw new FormatException("Duplicate skill rule");
        foreach(var c in r.Units.Cast<CostRule>().Concat(r.Buildings).Concat(r.Gear).Concat(r.Tech).Concat(r.Promotions))
            if(string.IsNullOrWhiteSpace(c.Id)||c.Power is <0 or >1000||c.Req is <0 or >5000||c.Seconds is <1 or >1200||c.Aliases==null)
                throw new FormatException("Invalid cost: "+c.Id);
        foreach(var s in r.Skills)
            if(!ids.Contains(s.Unit)||!float.IsFinite(s.After)||!float.IsFinite(s.Before)||s.After<0||s.After>5000||s.Before<=0||s.Id.Length<2)
                throw new FormatException("Invalid skill: "+s.Id);
        var seen=new Dictionary<string,PromotionRule>(StringComparer.Ordinal);
        var stages=new HashSet<(string,bool)>();
        foreach(var p in r.Promotions)
        {
            var prerequisite=p.Id switch {
                "upg_um_scoutelite"=>"upg_um_vanguard",
                "upg_um_macragge"=>"upg_um_executioner",
                "upg_um_sternguard"=>"upg_um_line",
                "upg_um_vanguard_assault"=>"upg_um_assault",
                _=>""
            };
            if(!ids.Contains(p.Unit)||!stages.Add((p.Unit,p.Requires!=""))||!p.Id.StartsWith("upg_um_")||
               !seen.TryAdd(p.Id,p)||p.Hp<=r.Match(p.Unit)!.Hp || p.Requires!=prerequisite ||
               p.MinLevel is <0 or >10 || p.Unique!=(p.Id=="upg_um_macragge") ||
               (p.Id is "upg_um_executioner" or "upg_um_vanguard" && p.Penetration!=1) ||
               (p.Id is "upg_um_scoutelite" or "upg_um_sternguard" or "upg_um_vanguard_assault" && p.Penetration!=2) ||
               (p.Id=="upg_um_macragge" && (p.Penetration!=2 || p.Limit!=1)) ||
               (p.Id is "upg_um_executioner" or "upg_um_macragge" &&
                  (p.Unit!="unit_spm_repulsorexec_plasmainci_default" || p.MinLevel==0 || p.Melee!=0)) ||
               (p.Requires!="" && (!seen.TryGetValue(p.Requires,out var previous) ||
                   previous.Unit!=p.Unit || (previous.Gate!=p.Gate && !(previous.Gate=="BarracksII" && p.Gate=="SanctumII")) || p.MinLevel<=previous.MinLevel ||
                   p.Hp<=previous.Hp || p.Ranged<previous.Ranged || p.Melee<previous.Melee || p.Penetration<=previous.Penetration))
               ||p.Hp>25000||p.Ranged is <0 or >600||p.Melee is <0 or >600||p.Limit<1||p.Req<1||p.Power<1
               || p.Penetration<0 || p.Penetration>(p.Id is "upg_um_fusilier" or "upg_um_honoured" or "upg_um_macragge" or "upg_um_scoutelite" or "upg_um_sternguard" or "upg_um_vanguard_assault"?2:1)
               || p.Gate is not ("BarracksII" or "SanctumII" or "ArmouryII")) throw new FormatException("Invalid promotion: "+p.Id);
        }
        if(!seen.ContainsKey("upg_um_macragge") || !seen.ContainsKey("upg_um_scoutelite") ||
           !seen.ContainsKey("upg_um_sternguard") || !seen.ContainsKey("upg_um_vanguard_assault") ||
           seen["upg_um_scoutelite"].Unit!="unit_spm_infiltrat_boltcarbine_default")
            throw new FormatException("Missing elite promotion");
        return r;
    }
}
