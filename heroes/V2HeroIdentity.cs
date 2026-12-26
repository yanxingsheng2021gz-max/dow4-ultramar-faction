using System;
using System.Collections.Generic;

namespace Ultramar;

// Only these exact skirmish donors have verified Hero and Reviver pairs.
// A model name, a wildcard family or the base faction is never an identity.
internal static partial class V2Heroes
{
    private const int SideValue=7;
    private const string FactionId="ultramarines";
    private const string Headquarters="bdg_um_hq_s1";
    private const string DonorHQ="bdg_spm_hq_s1";
    private sealed record Hero(string Id,string Donor,string English,string Chinese)
    {
        internal readonly string NameKey=Id+"_name";
    }
    private static readonly Hero[] Officers={
        new("unit_um_calgar","unit_spm_termcptuniq_default","Marneus Calgar","马纽斯·卡尔加"),
        new("unit_um_tigurius","unit_spm_chflibruniq_default","Chief Librarian Tigurius","首席智库提古里乌斯")
    };

    internal static string? SourceOf(string? id)
    {
        foreach(var hero in Officers)if(hero.Id==id)return hero.Donor;
        return null;
    }

    internal static bool Owns(string? id)=>SourceOf(id)!=null;

    internal static bool OwnsCaption(string key)
    {
        foreach(var hero in Officers)if(hero.NameKey==key)return true;
        return false;
    }

    internal static string? PrivateId(string? stockId)
    {
        foreach(var hero in Officers)if(hero.Donor==stockId)return hero.Id;
        return null;
    }

}
