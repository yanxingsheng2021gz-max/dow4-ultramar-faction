using System;
using System.Reflection;
using HarmonyLib;
using KingArt.Localization.Internal.Text;

namespace Ultramar;

// ModKit 0.5.0 answers its private keys in a postfix. A prefix alone is
// overwritten, and would mask the separate paid-promotion prefix owned by Host.
internal static class V2Titles
{
    private static volatile bool active;

    internal static void Install(Harmony patches,Action<string> info,Action<string> warn)
    {
        if(active)return;
        try
        {
            const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
            static HarmonyMethod Last(string name)=>new(typeof(V2Titles).GetMethod(name,flags)!)
            {
                priority=Priority.Last,
                after=new[]{"dow4.modkit.texts"}
            };
            var localize=AccessTools.Method(typeof(LocalizationTextManager),nameof(LocalizationTextManager.LocalizeString),
                new[]{typeof(string),typeof(string),typeof(bool)});
            var has=AccessTools.Method(typeof(LocalizationTextManager),nameof(LocalizationTextManager.HasKey),
                new[]{typeof(string),typeof(bool)});
            if(localize==null || has==null || localize.ReturnType!=typeof(string) || has.ReturnType!=typeof(bool))
                throw new NotSupportedException("unexpected localization signature");
            patches.Patch(localize,postfix:Last(nameof(Localized)));
            patches.Patch(has,postfix:Last(nameof(Available)));
            active=true;
            info("[UM Titles] private bilingual captions armed after ModKit");
        }
        catch(Exception e)
        {
            active=false;
            warn("[UM Titles] using pack defaults: "+e.GetBaseException().Message);
        }
    }

    private static string? Lookup(string? key)
    {
        if(!active || !V2Kit.Ready || string.IsNullOrEmpty(key) || key.Length>160)return null;
        bool unit=key.StartsWith("unit_um_",StringComparison.Ordinal);
        if(!unit && key!="faction_7_name" && !key.StartsWith("bdg_um_",StringComparison.Ordinal) &&
            !key.StartsWith("res_um_",StringComparison.Ordinal))return null;
        if(!V2Status.EnglishTitles.TryGetValue(key,out string? english) || string.IsNullOrWhiteSpace(english))return null;
        if(unit && !V2Heroes.Ready && V2Heroes.OwnsCaption(key))return null;
        return V2Status.Chinese && V2Status.ChineseTitles.TryGetValue(key,out string? chinese) &&
               !string.IsNullOrWhiteSpace(chinese)?chinese:english;
    }

    private static void Available(string __0,ref bool __result)
    {
        if(__result)return;
        try{if(Lookup(__0)!=null)__result=true;}
        catch(Exception){/* Do not interrupt unrelated localization calls during teardown. */}
    }

    private static void Localized(string __0,ref string __result)
    {
        try{__result=Lookup(__0)??__result;}
        catch(Exception){/* Keep the native or previous provider's result. */}
    }

    internal static void Stop()=>active=false;
}
