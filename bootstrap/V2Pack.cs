using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ultramar;

// An offline-reviewed content file, not a general permission to load arbitrary
// packs on a newer game. Nothing here writes game, pack or framework files.
internal sealed class V2Pack
{
    internal const string KitHash="77F7D7B90C1A842F05EF7135263FD644FD6E7DDAED740B61EE0B114F2FFDA4DC";
    internal const string GameHash="0D9BB04EAFC04D13FD4D30C9CCD1EA6B1A33DAD3E3CDCAE10D43EB1BAA45E900";
    internal const string Build="7153.120364", PackId="ultramar-five-hundred-worlds", Id="ultramarines";
    internal const int Slot=7;
    internal const string RelativePath="DoW4.ModKit.Packs/Ultramarines/ultramarines.modkit.json";
    internal readonly string FilePath,Source;
    internal const string Emblem="ultramarines-icon.png";
    internal readonly string HQ, StockHQ;
    private static readonly JsonDocumentOptions Json=new(){AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip};

    private static void Check(bool ok,string message)
    {
        if(!ok)throw new InvalidDataException(message);
    }
    private static string Text(JsonElement obj,string key)=>
        obj.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()!:"";
    private static void NoDuplicateKeys(JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.Object)
        {
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in value.EnumerateObject())
            {
                Check(keys.Add(item.Name),"duplicate JSON field "+item.Name);
                NoDuplicateKeys(item.Value);
            }
        }
        else if(value.ValueKind==JsonValueKind.Array)
            foreach(var item in value.EnumerateArray())NoDuplicateKeys(item);
    }
    internal static bool SamePath(string? path,string expected)=>
        !string.IsNullOrEmpty(path) && string.Equals(Path.GetFullPath(path),expected,StringComparison.OrdinalIgnoreCase);
    internal static string Digest(string file)
    {
        using var input=File.OpenRead(file);
        using var sha=SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(input));
    }

    internal static V2Pack Verify(string game,string plugins,string hash)
    {
        var root=new DirectoryInfo(game);
        var delivery=root.Parent ?? throw new InvalidDataException("missing version directory");
        var version=File.ReadAllLines(Path.Combine(delivery.FullName,"version.txt"));
        Check(version.Length>=2 && version[0].Trim()==Build+".2026-12-16T15-52-51" &&
              version[1].Trim()=="2026_12_delivery_patch2","unreviewed delivery");
        var steam=Path.GetFullPath(Path.Combine(delivery.FullName,"..","..","appmanifest_2272360.acf"));
        if(File.Exists(steam))
        {
            var keys=File.ReadLines(steam).Select(line=>line.Split('"')).Where(f=>f.Length==5).ToArray();
            Check(keys.Any(row=>row[1]=="appid" && row[3]=="2272360") &&
                  keys.Single(row=>row[1]=="buildid")[3]=="27447005","Steam build mismatch");
        }
        Check(Digest(Path.Combine(game,"GameAssembly.dll"))==GameHash,"GameAssembly mismatch");
        var kit=Directory.GetFiles(plugins,"DoW4.ModKit.dll",SearchOption.AllDirectories).Single();
        Check(Digest(kit)==KitHash,"requires unmodified ModKit 0.5.0");
        var pack=Read(Path.GetFullPath(Path.Combine(plugins,RelativePath)),hash);
        pack.CheckPeers(plugins);
        return pack;
    }

    internal static V2Pack Read(string path,string expected)
    {
        var file=new FileInfo(path);
        Check(file.Exists && file.Length is >0 and <=4194304 && (file.Attributes & FileAttributes.ReparsePoint)==0,
            "missing or invalid Ultramar pack");
        var bytes=File.ReadAllBytes(path);
        Check(Convert.ToHexString(SHA256.HashData(bytes))==expected,"pack and DLL differ; install the matching pair");
        var raw=new UTF8Encoding(false,true).GetString(bytes);
        return new V2Pack(Path.GetFullPath(path),raw.StartsWith("\uFEFF",StringComparison.Ordinal)?raw[1..]:raw);
    }

    private V2Pack(string path,string source)
    {
        FilePath=path;Source=source;
        using var doc=JsonDocument.Parse(source,Json);
        var root=doc.RootElement;
        NoDuplicateKeys(root);
        var builds=root.GetProperty("gameBuilds");
        Check(root.GetProperty("schema").GetInt32()==2 && Text(root,"id")==PackId &&
            builds.GetArrayLength()==1 && builds[0].GetString()==Build,"expected one reviewed Patch 2 schema-2 roster");
        var required=root.GetProperty("requires").EnumerateArray().Select(x=>x.GetString());
        Check(Text(root,"version")=="2.0.5" && required.SequenceEqual(new[]{"addFaction","structureUpgradeSlots"}),
            "unexpected lobby adapter capabilities");
        var ops=root.GetProperty("ops").EnumerateArray().ToArray();
        Check(ops.Length==4 && ops.Select(x=>Text(x,"op")).SequenceEqual(
            new[]{"addFaction","cloneStructure","startingStructureOverride","setText"}),"expected a lobby-only pack");
        var row=ops[0];
        Check(Text(row,"id")==Id && row.GetProperty("value").GetInt32()==Slot && Text(row,"baseFaction")=="SpaceMarine" &&
            Text(row,"armyPainter")=="ultramarines" && Text(row,"icon")==Emblem &&
            row.GetProperty("heroes").EnumerateArray().Select(x=>x.GetString()).SequenceEqual(new[]{"unit_um_calgar","unit_um_tigurius"}),
            "unexpected lobby identity");
        // ModKit requires this non-playable HQ declaration to offer the lobby row.
        // No unit, technology, construction menu or stat clone is declared.
        HQ="bdg_um_hq_s1"; StockHQ="bdg_spm_hq_s1";
        foreach(var op in ops.Skip(1).Take(2))
            Check(Text(op,"faction")==Id && Text(op,"structure")==HQ && Text(op,"template")==StockHQ,
                "unexpected lobby HQ");
        Check(!ops[1].GetProperty("inheritUpgradeSlots").GetBoolean(),"lobby HQ cannot own upgrades");
        foreach(var item in ops[3].GetProperty("texts").EnumerateObject())
            Check(item.Name.StartsWith("unit_um_calgar_",StringComparison.Ordinal) ||
                  item.Name.StartsWith("unit_um_tigurius_",StringComparison.Ordinal) ||
                  item.Name.StartsWith(HQ+"_",StringComparison.Ordinal),"not a private lobby label");
    }

    internal void CheckPeers(string plugins)
    {
        foreach(var peer in Directory.GetFiles(plugins,"*.modkit.json",SearchOption.AllDirectories))
        {
            if(SamePath(peer,FilePath))continue;
            Check(new FileInfo(peer).Length<=16777216,"cannot establish ownership of an oversized peer pack");
            using var doc=JsonDocument.Parse(File.ReadAllText(peer),Json);
            var root=doc.RootElement;
            static bool EqualsId(string? a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
            static string Get(JsonElement e,string key)
            {
                foreach(var p in e.EnumerateObject())if(EqualsId(p.Name,key))return p.Value.ToString();
                return "";
            }
            Check(!EqualsId(Get(root,"id"),PackId),"duplicate pack ID");
            foreach(var prop in root.EnumerateObject())
            {
                if(!EqualsId(prop.Name,"ops") || prop.Value.ValueKind!=JsonValueKind.Array)continue;
                foreach(var op in prop.Value.EnumerateArray())
                {
                    if(op.ValueKind!=JsonValueKind.Object)continue;
                    var kind=Get(op,"op");
                    if(EqualsId(kind,"addFaction"))
                        Check(!EqualsId(Get(op,"id"),Id) && (!int.TryParse(Get(op,"value"),out int value) || value!=Slot),
                            "faction slot 7 or ultramarines ID already claimed");
                    Check(!EqualsId(Get(op,"faction"),Id) && Get(op,"faction")!=Slot.ToString() &&
                          !EqualsId(Get(op,"structure"),HQ) &&
                            !new[]{"unit_um_calgar","unit_um_tigurius"}.Any(x=>EqualsId(Get(op,"unit"),x)),
                            "another pack targets an Ultramar declaration");
                }
            }
        }
    }
}
