using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using KingArt.GameCore;
using KingArt.Localization.Public;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;

namespace Ultramar;

// Standard BepInEx / DoW4 MCM presentation attributes (no hard API dependency).
internal sealed class ConfigurationManagerAttributes
{
    public string? Category;
    public string? DispName;
    public int? Order;
    public bool IsAdvanced;
}

internal static class McmSettings
{
    internal const string McmPluginId = "com.cowboyjohn21.dow4.modmanager";
    private const string AppliesImmediatelyTag = "DoW4.MCM.AppliesImmediately";

    private static readonly Dictionary<string, int> CategoryOrder = new(StringComparer.Ordinal)
    {
        ["General"] = 10,
        ["Modules"] = 20,
        ["Compatibility"] = 30
    };

    private static ConfigEntry<bool>? enabled;
    private static ConfigEntry<string>? uiLanguage;
    private static Rules? activeRules;
    private static long nextLanguageRead;
    private static Action<string>? languageLog;
    private static string? reportedMode;
    private static bool languageWarned;
    private sealed record Options(bool Economy,bool Combat,bool Skills,bool Panel,
        bool Doctrines,bool Teleport);
    private static Options? baseline;
    private static ConfigEntry<bool>? auditOnly;
    private static ConfigEntry<bool>? enableEconomy;
    private static ConfigEntry<bool>? enableCombat;
    private static ConfigEntry<bool>? enableSkills;
    private static ConfigEntry<bool>? enablePromotions;
    private static ConfigEntry<bool>? enableColors;
    private static ConfigEntry<bool>? enablePanel;
    private static ConfigEntry<bool>? enableReinforce;
    private static ConfigEntry<bool>? enableTerminatorTeleport;
    private static ConfigEntry<bool>? enableDoctrines, enableCommanders;

    private static ConfigDescription Desc(string text, string category, int order, string label, bool nextMatch = false, bool advanced = false)
    {
        var attr = new ConfigurationManagerAttributes
        {
            Category = category,
            Order = order,
            DispName = label,
            IsAdvanced = advanced
        };
        return new ConfigDescription(text+(nextMatch?" Applies to the next new skirmish.":" Restart required."), null, new object[]{attr});
    }

    internal static void Bind(BasePlugin plugin, Action<string> info, Action<string> warn)
    {
        var cfg = plugin.Config;
        languageLog=info;
        languageWarned=false;
        reportedMode=null;
        Interlocked.Exchange(ref nextLanguageRead,0);
        enabled = cfg.Bind("General", "Enabled", true,
            Desc("Enable the overhaul. If disabled at launch, restart to load the plugin.", "General", 100, "Enable Ultramar Overhaul", nextMatch: true));
        uiLanguage = cfg.Bind("General", "UiLanguage", "en",
            new ConfigDescription("Mod text: en (English), zh (中文), auto (game text language / 跟随游戏文字). Reopen cached tooltips to refresh.",
                new AcceptableValueList<string>("en", "zh", "auto"),
                new object[]
                {
                    new ConfigurationManagerAttributes { Category = "General", Order = 95, DispName = "UI Language" },
                    AppliesImmediatelyTag
                }));
        auditOnly = cfg.Bind("General", "AuditOnly", false,
            Desc("Read-only diagnostic mode; logs planned changes without modifying data.", "General", 90, "Audit Only (Read-Only)", advanced: true));

        enableEconomy = cfg.Bind("Modules", "EnableEconomy", true,
            Desc("Use local Ultramarines costs and times for verified regular recruits. Original Space Marine templates stay unchanged.", "Modules", 100, "Economy Tuning", nextMatch:true));
        enableCombat = cfg.Bind("Modules", "EnableCombat", true,
            Desc("Apply the elite health and ordinary weapon profiles to verified local Ultramarines.", "Modules", 90, "Combat & Vision Tuning", nextMatch:true));
        enableSkills = cfg.Bind("Modules", "EnableSkills", true,
            Desc("Tune verified local commander ability states in ordinary single-player skirmishes only.", "Modules", 80, "Ability Tuning", nextMatch:true));
        enablePromotions = cfg.Bind("Modules", "EnablePromotions", true,
            Desc("Enable veteran promotions and the unit runtime used by doctrines, commanders and paint.", "Modules", 70, "Veteran Promotions"));
        enableColors = cfg.Bind("Modules", "EnableColors", true,
            Desc("Show 14 chapter schemes. Native HUD colours are preserved. Honour paint requires Veteran Promotions and SM2 Chapter Decals.", "Modules", 60, "Chapter Colours"));
        enablePanel = cfg.Bind("Modules", "EnablePanel", true,
            Desc("Show promotion controls and rank titles. Commander controls are independent.", "Modules", 50, "Promotion HUD & Rank Titles", nextMatch:true));
        enableReinforce = cfg.Bind("Modules", "EnableReinforce", true,
            Desc("Discount supported local squad reinforcement quotes. The game handles payment.", "Modules", 30, "Reinforcement Quotes"));
        enableTerminatorTeleport = cfg.Bind("Modules", "EnableTerminatorTeleport", true,
            Desc("Grant private Terminators emergency reserve deployment; retain the native cooldown.", "Modules", 20, "Terminator Teleport", nextMatch:true));

        enableDoctrines = cfg.Bind("Modules", "EnableDoctrines", true,
            Desc("Enable combat doctrines. Requires Veteran Promotions, not the promotion HUD.", "Modules", 18, "Codex Combat Doctrines", nextMatch:true));
        enableCommanders = cfg.Bind("Modules", "EnableCommanders", true,
            Desc("Enable commander orders and scale. Calgar's first Guard reinforcement also requires Veteran Promotions and Combat Tuning.", "Modules", 16, "Ultramarines Commanders"));


        uiLanguage.SettingChanged += (_, _) =>
        {
            if (activeRules != null && !string.IsNullOrWhiteSpace(uiLanguage.Value))
            {
                activeRules.UiLanguage = uiLanguage.Value.Trim();
                Interlocked.Exchange(ref nextLanguageRead,0);
            }
        };
        ConnectWhenLoaded(plugin, info, warn);
    }

    // Called from the existing Unity update, never from a config event or
    // inside LocalizeString. Do not change the game's speech/text settings.
    internal static void PollLanguage(long now)
    {
        var r=activeRules;
        if(r==null)return;
        if(reportedMode!=r.UiLanguage)
        {
            reportedMode=r.UiLanguage;
            languageLog?.Invoke("[UM Language] mode="+(r.AutomaticLanguage?"auto":r.PreferChinese()?"zh":"en"));
        }
        if(!r.AutomaticLanguage || now<Interlocked.Read(ref nextLanguageRead))return;
        Interlocked.Exchange(ref nextLanguageRead,now+500);
        try
        {
            if(ServiceLocator.Instance==null)return;
            var id=ServiceLocator.GetService<ILocalizationService>()?.CurrentTextLanguage?.LanguageId;
            if(r.ObserveTextLanguage(id))
                languageLog?.Invoke($"[UM Language] auto follows game text: {id} => {(r.PreferChinese()?"zh":"en")}");
        }
        catch(Exception e)
        {
            if(languageWarned)return;
            languageWarned=true;
            languageLog?.Invoke("[UM Language] game text not ready; keeping one fallback: "+e.GetType().Name);
        }
    }

    internal static void ApplyTo(Rules rules)
    {
        activeRules = rules;
        if (enabled == null) return;
        baseline=new Options(rules.EnableEconomy,rules.EnableCombat,rules.EnableSkills,rules.EnablePanel,
            rules.EnableDoctrines,rules.EnableTerminatorTeleport);
        rules.Enabled = rules.Enabled && enabled.Value;
        rules.AuditOnly = rules.AuditOnly || (auditOnly?.Value == true);
        if (!string.IsNullOrWhiteSpace(uiLanguage?.Value)) rules.UiLanguage = uiLanguage.Value.Trim();
        rules.StrictVersionLock = true;
        rules.EnablePromotions = rules.EnablePromotions && (enablePromotions?.Value ?? true);
        rules.EnableColors = rules.EnableColors && (enableColors?.Value ?? true);
        rules.EnableCommanders = rules.EnableCommanders && (enableCommanders?.Value ?? true);
        rules.EnableReinforce = rules.EnableReinforce && (enableReinforce?.Value ?? true);
        BeginSkirmish(rules);
    }

    // Called only after the old context has been fully retired. Never change
    // registration or combat math underneath a live battle.
    internal static bool BeginSkirmish(Rules rules)
    {
        if(!rules.Enabled || rules.ApplyToVanillaSpaceMarines || rules.UltramarinesFactionId!=7)return false;
        if(!ReferenceEquals(activeRules,rules) || baseline==null)return true;
        if(enabled?.Value==false)return false;
        rules.EnableEconomy=baseline.Economy && enableEconomy?.Value!=false;
        rules.EnableCombat=baseline.Combat && enableCombat?.Value!=false;
        rules.EnableSkills=baseline.Skills && enableSkills?.Value!=false;
        rules.EnablePanel=baseline.Panel && enablePanel?.Value!=false;
        rules.EnableDoctrines=baseline.Doctrines && enableDoctrines?.Value!=false;
        rules.EnableTerminatorTeleport=baseline.Teleport && enableTerminatorTeleport?.Value!=false;
        return true;
    }

    private static void ConnectWhenLoaded(BasePlugin plugin, Action<string> info, Action<string> warn)
    {
        try
        {
            var chainloader = IL2CPPChainloader.Instance;
            if (chainloader == null) return;
            chainloader.Finished += () => Connect(plugin, info, warn);
        }
        catch (Exception ex)
        {
            warn("[MCM] chainloader hook skipped: " + ex.GetBaseException().Message);
        }
    }

    private static void Connect(BasePlugin plugin, Action<string> info, Action<string> warn)
    {
        try
        {
            var plugins = IL2CPPChainloader.Instance?.Plugins;
            if (plugins == null || !plugins.TryGetValue(McmPluginId, out var mcm) || mcm?.Instance == null)
                return;
            var method = mcm.Instance.GetType().GetMethod("GetMcmPresentationRegistration", new[] { typeof(int), typeof(int) });
            if (method?.Invoke(mcm.Instance, new object[] { 1, 1 }) is not Func<object, ConfigEntryBase, IReadOnlyDictionary<string, object>, bool> register)
            {
                info("[MCM] DoW4 MCM detected without presentation API; settings remain accessible in alphabetical order.");
                return;
            }
            int ordered = 0;
            foreach (ConfigEntryBase entry in plugin.Config.Values)
            {
                string cat = entry.Description?.Tags?.OfType<ConfigurationManagerAttributes>().LastOrDefault()?.Category
                    ?? entry.Definition.Section;
                if (CategoryOrder.TryGetValue(cat, out int ord) &&
                    register(plugin, entry, new Dictionary<string, object> { ["CategoryOrder"] = ord }))
                    ordered++;
            }
            info($"[MCM] DoW4 MCM connected: {ordered} setting(s) ordered.");
        }
        catch (Exception ex)
        {
            warn("[MCM] layout registration skipped: " + ex.GetBaseException().Message);
        }
    }
}
