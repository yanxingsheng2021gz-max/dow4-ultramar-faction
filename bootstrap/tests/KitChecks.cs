#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using HarmonyLib;
using KingArt.BattleLib.Config;

// Managed stand-ins for the adapter's contracts. No ModKit or game assembly is loaded.
namespace BepInEx
{
    public static class Paths
    {
        public static string PluginPath="",GameRootPath="";
    }
}
namespace KingArt.BattleLib.Config { public enum Faction { SpaceMarine=1, Ork=2 } }
namespace HarmonyLib
{
    public sealed class HarmonyMethod
    {
        public MethodInfo Method;
        public HarmonyMethod(MethodInfo method){Method=method;}
    }
    public sealed class Harmony
    {
        public List<(MethodBase Method,MethodInfo Callback)> Entries=new();
        public void Patch(MethodBase target,HarmonyMethod? prefix,HarmonyMethod? postfix,
            HarmonyMethod? transpiler,HarmonyMethod? finalizer,HarmonyMethod? ilmanipulator)
        {
            foreach(var m in new[]{prefix,postfix,transpiler,finalizer})
                if(m!=null)Entries.Add((target,m.Method));
        }
        public void Unpatch(MethodBase target,MethodInfo method)=>Entries.Remove((target,method));
    }
    public class CodeInstruction
    {
        public OpCode opcode;
        public object? operand;
        public List<int> labels=new(),blocks=new();
        public CodeInstruction(OpCode code,object? value=null){opcode=code;operand=value;}
    }
}
namespace DoW4.ModKit
{
    internal sealed class Plugin
    {
        public static object? Logger=null;
        public void Load(){}
    }
    namespace Diagnostics
    {
        internal static class GameBuild
        {
            public static string Current="7153.120364";
            public static bool IsCurrentAudited=>false;
        }
    }
    namespace Gate
    {
        internal static class SkirmishSetupGate
        {
            public static IntPtr _armedSetup=(IntPtr)100;
            public static bool OwnsOfflineReplay{get;set;}
            public static bool ContainsBattleFaction(Faction side)=>side==(Faction)7;
        }
        internal static class SinglePlayerGate
        {
            public static bool Local=true;
            public static bool IsLocalAtBattleCreation(out string why){why="test";return Local;}
        }
    }
    namespace Core
    {
        internal static class FactionHooks {public static bool Enabled{get;set;}=true;}
        internal static class IndependentFaction
        {
            public sealed class Row {public string Id="ultramarines";public Faction Base=Faction.SpaceMarine;}
            public static Row Def=new();
            public static bool TryGet(Faction f,out Row row){row=Def;return f==(Faction)7;}
        }
    }
    namespace Data
    {
        internal static class StartingStructures
        {
            public static string Home="";
            public static bool TryGetHq(Faction f,out string stock,out string id)
            {stock="bdg_spm_hq_s1";id=Home;return (int)f==7;}
        }
        internal static class UnitClones
        {
            public static bool AllOurs=true;
            public static bool IsOwnedDeclaration(string id,string path)=>AllOurs;
        }
        internal static class StructureClones
        {
            public static string FilePath="";
            public static readonly HashSet<string> BakedRegisterOverrides=new(){"unchanged"};
            private sealed class Clone
            {
                public string Id="",Template="",Pack="";
                public Faction? Faction=(Faction)7;
                public bool InheritUpgradeSlots=true;
            }
            internal static object Make(string id,string donor,string file,Faction side,bool inherit=true)=>
                new Clone{Id=id,Template=donor,Pack=file,Faction=side,InheritUpgradeSlots=inherit};
            internal static bool IsOwnedDeclaration(string id,string file)=>file==FilePath;
            private static Faction Prepare(Clone c,bool publish)=>default;
        }
    }
    namespace Packs
    {
        internal static class PackLoader
        {
            public static void Load(string file){}
            public static void ResolveAddedFaction(object a,object b,string c){}
            public static void ValidateDeclarations(object a,object b){}
            public static void ReadStartingUnits(object a,object b){}
            public static void ReadPointInfrastructure(object a,object b,string c){}
            // Ask Roslyn to generate a capturing local function, as in a compiled validator.
            public static Action<string> ValidateTech(string text)
            {
                void Require(string input){if(input==text)throw new Exception("test");}
                return Require;
            }
        }
    }
}
namespace Ultramar
{
    using DoW4.ModKit;
    using DoW4.ModKit.Data;
    using DoW4.ModKit.Core;
    using DoW4.ModKit.Gate;
    using DoW4.ModKit.Diagnostics;

    public static class BootstrapChecks
    {
        const BindingFlags S=BindingFlags.NonPublic|BindingFlags.Static;
        const BindingFlags I=BindingFlags.NonPublic|BindingFlags.Instance;
        static readonly Type Api=typeof(V2Kit),Session=Api.GetNestedType("Session",BindingFlags.NonPublic)!;
        static object? Call(string name,params object?[] args)=>Api.GetMethod(name,S)!.Invoke(null,args);
        static bool Accept(bool normal=false)=>(bool)Call("AcceptBuild",normal)!;
        static int checks;
        static void Check(bool value,string what){if(!value)throw new Exception(what);checks++;}
        static void Deny(Action action,string reason)
        {
            bool rejected=false;
            try{action();}
            catch(Exception e) when(e.GetBaseException() is InvalidDataException or InvalidOperationException){rejected=true;}
            Check(rejected,reason);
        }
        static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
        static V2Pack Load(string file,string text)
        {
            File.WriteAllText(file,text,new UTF8Encoding(false));
            return V2Pack.Read(file,Hash(text));
        }
        static object SessionFor(V2Pack pack,Harmony hooks)
        {
            var noop=new Action<string>(_=>{});
            var session=Activator.CreateInstance(Session,I,null,
                new object[]{hooks,pack,noop,noop,new Action<Assembly>(_=>{})},null)!;
            Api.GetField("active",S)!.SetValue(null,session);
            Session.GetMethod("Install",I)!.Invoke(session,new object[]{Api.Assembly});
            return session;
        }
        static object Enter(string file,bool expected=true)
        {
            object?[] args={file,null};
            Check((bool)Call("EnterPack",args)! == expected,"entry "+file);
            return args[1]!;
        }
        static void Leave(object state,Exception? fault=null)=>Call("LeavePack",state,fault);
        static CodeInstruction[] Rewrite(string method,params CodeInstruction[] instructions)=>
            ((IEnumerable<CodeInstruction>)Call(method,(object)instructions)!).ToArray();

        public static string Run(string source,string directory)
        {
            checks=0;
            var input=File.ReadAllText(source);
            var file=Path.Combine(directory,"local.modkit.json");
            var peer=Path.Combine(directory,"other.modkit.json");
            BepInEx.Paths.PluginPath=directory;
            var hooks=new Harmony();
            var registration=StructureClones.BakedRegisterOverrides;
            try
            {
                Check(!V2Kit.Ready&&!V2Kit.Loading&&!Accept()&&Accept(true),"standby");
                var verified=Load(file,input);
                Deny(()=>V2Pack.Read(file,Hash("wrong")),"digest mismatch");
                void Reject(Action<JsonNode> act,string why)
                {
                    JsonNode json=JsonNode.Parse(input)!;
                    act(json);
                    Deny(()=>Load(file,json.ToJsonString()),why);
                }
                Reject(j=>j["gameBuilds"]![0]="7153.120365","future build");
                Reject(j=>j["id"]="other","pack id");
                Reject(j=>j["schema"]=1,"schema");
                Reject(j=>j["ops"]!.AsArray().Single(x=>x!["op"]!.GetValue<string>()=="addFaction")!["value"]=8,"wrong slot");
                Reject(j=>j["ops"]!.AsArray().Add(new JsonObject{{"op","cloneUnit"}}),"no tactical unit clones");
                Reject(j=>j["ops"]![0]!["icon"]="../other.png","private icon");
                Reject(j=>j["ops"]![0]!["heroes"]![1]="unit_spm_chaplainuniq_default","no extra commanders");
                Reject(j=>j["ops"]![1]!["inheritUpgradeSlots"]=true,"no private upgrade slots");
                Reject(j=>j["ops"]!.AsArray().Add(new JsonObject{{"op","cloneResearch"}}),"native research");
                Reject(j=>j["ops"]!.AsArray().First(x=>x!["op"]!.GetValue<string>()=="cloneStructure")!["faction"]="SpaceMarine","foreign clone");
                Reject(j=>j["ops"]!.AsArray().Add(new JsonObject{{"op","setVoices"}}),"unreviewed operation");
                foreach(var invalid in new[]{
                    "{\"ops\":[{\"op\":\"addFaction\",\"value\":7}]}",
                    "{\"Ops\":[{\"Op\":\"addFaction\",\"Id\":\"Ultramarines\"}]}",
                    "{\"id\":\"ultramar-five-hundred-worlds\"}",
                    "{\"ops\":[{\"op\":\"cloneUnit\",\"unit\":\"unit_um_calgar\"}]}"})
                {
                    File.WriteAllText(peer,invalid);
                    Deny(()=>verified.CheckPeers(directory),"conflict not rejected");
                }
                File.WriteAllText(peer,"{\"ops\":[{\"op\":\"addFaction\",\"value\":6,\"id\":\"other\"}]}");
                verified.CheckPeers(directory);
                var pack=Load(file,input);
                StructureClones.FilePath=pack.FilePath;StartingStructures.Home=pack.HQ;
                Plugin.Logger=new object();
                Deny(()=>SessionFor(pack,hooks),"late registration");
                Check(hooks.Entries.Count==0,"late registration patched methods");
                V2Kit.Stop();Plugin.Logger=null;
                SessionFor(pack,hooks);
                Check(hooks.Entries.Count==7 && hooks.Entries.Select(e=>e.Method).Distinct().Count()==5 &&
                    !hooks.Entries.Any(e=>e.Method.DeclaringType==typeof(GameBuild)),"only the five scoped lobby targets");
                var audit=typeof(GameBuild).GetProperty("IsCurrentAudited")!.GetMethod!;
                var read=typeof(File).GetMethod("ReadAllText",new[]{typeof(string)})!;
                var il=Rewrite("AdaptValidation",new CodeInstruction(OpCodes.Call,audit));
                Check(il.Length==2 && ReferenceEquals(il[0].operand,audit) && ((MethodInfo)il[1].operand!).Name=="AcceptBuild","preserve ordinary validator");
                Deny(()=>Rewrite("AdaptValidation",new CodeInstruction(OpCodes.Nop)),"unrecognized validator");
                Deny(()=>Rewrite("AdaptValidation",new CodeInstruction(OpCodes.Call,audit),new CodeInstruction(OpCodes.Call,audit)),"ambiguous validator");
                var capture=Rewrite("ObserveSource",new CodeInstruction(OpCodes.Call,read));
                Check(capture.Length==3 && capture[1].opcode==OpCodes.Dup,"source identity");
                Check(!hooks.Entries.Any(e=>e.Method.Name=="Prepare"),"no changes to building or unit clone registration");
                var own=Enter(file);
                Check(!V2Kit.Loading&&!Accept(),"source not checked");
                Call("SourceRead",pack.Source);
                Check(V2Kit.Loading&&Accept()&&!V2Kit.Ready,"only verified parser in scope");
                bool leaked=true;
                var thread=new Thread(()=>leaked=Accept());
                thread.Start();thread.Join();
                Check(!leaked,"cross-thread admission");
                var inner=Enter(peer);
                Call("SourceRead",File.ReadAllText(peer));
                Check(!Accept()&&Accept(true),"nested pack inherited scope");
                Leave(inner);
                Check(Accept(),"finished nested pack");
                Leave(own);
                Check(!Accept()&&!V2Kit.Ready,"scope leak after parse");
                Call("AfterKitLoad");
                Check(V2Kit.Ready,"registered kit");
                Leave(Enter(file,false));
                Check(!Accept(),"duplicate registration");
                Check(registration.Count==1 && registration.Contains("unchanged"),"global allow-list mutated");
                V2Kit.Stop();
                Check(!V2Kit.Ready&&hooks.Entries.Count==0,"teardown");
                foreach(string trial in new[]{"skipped","throw","source","owner","wrong-base","hooks","build"})
                {
                    SessionFor(pack,hooks);
                    GameBuild.Current=trial=="build"?"9999.0":"7153.120364";
                    FactionHooks.Enabled=trial!="hooks";
                    IndependentFaction.Def.Base=trial=="wrong-base"?Faction.Ork:Faction.SpaceMarine;
                    StructureClones.FilePath=trial=="owner"?peer:pack.FilePath;
                    var state=Enter(file,trial!="build");
                    if(trial=="source")Deny(()=>Call("SourceRead","drift"),"replaced source");
                    else if(trial!="skipped")Call("SourceRead",pack.Source);
                    Leave(state,trial=="throw"?new Exception("partial registration"):null);
                    Call("AfterKitLoad");
                    Check(!V2Kit.Ready&&!Accept()&&Accept(true),"invalid registration "+trial);
                    V2Kit.Stop();
                    Check(hooks.Entries.Count==0,"residual adapters");
                }
                return $"PASS {checks} isolated V2 bootstrap checks; no framework or game code executed.";
            }
            finally
            {
                V2Kit.Stop();
                foreach(var path in new[]{file,peer})if(File.Exists(path))File.Delete(path);
            }
        }
    }
}
