using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using BepInEx;
using HarmonyLib;
using KingArt.BattleLib.Config;

namespace Ultramar;

// Managed-only adapter for the reviewed 0.5.0 loader. It never modifies
// GameBuild, the ModKit assembly on disk, or a process-wide allow-list.
internal static class V2Kit
{
    private const BindingFlags Static=BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    private const BindingFlags Instance=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string KitName="DoW4.ModKit", Mvid="f0edf2f0-e23d-4b5c-b683-352094d8873d";
    private static readonly object Sync=new();
    private static Session? active;
    [ThreadStatic] private static Scope? scope;
    internal static bool Ready=>Volatile.Read(ref active)?.Ready==true;
    internal static bool Loading=>scope is { Verified:true } load && ReferenceEquals(load.Owner,Volatile.Read(ref active));

    private sealed class Scope
    {
        internal readonly Session Owner;
        internal readonly Scope? Previous;
        internal bool Verified;
        internal Scope(Session owner,Scope? previous){Owner=owner;Previous=previous;}
    }

    internal static void Arm(Harmony patches,Action<string> info,Action<string> warn,Action<Assembly> kitReady)
    {
        lock(Sync)
        {
            if(active!=null)throw new InvalidOperationException("ModKit adapter already armed");
            try
            {
                var meta=typeof(V2Kit).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                    .Single(x=>x.Key=="Ultramar.PackSHA256").Value;
                var pack=V2Pack.Verify(Paths.GameRootPath,Paths.PluginPath,meta??"");
                var state=new Session(patches,pack,info,warn,kitReady);
                Volatile.Write(ref active,state);
                AppDomain.CurrentDomain.AssemblyLoad+=Loaded;
                var kit=AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(x=>x.GetName().Name==KitName);
                if(kit!=null)Attach(kit);
                else info("[V2Kit] verified Patch 2 and pack digest; waiting for ModKit 0.5.0");
            }
            catch(Exception e)
            {
                Stop();
                warn("[V2Kit] disabled: "+e.GetBaseException().Message);
            }
        }
    }

    private static void Loaded(object? sender,AssemblyLoadEventArgs args)
    {
        try
        {
            if(args.LoadedAssembly.GetName().Name==KitName)Attach(args.LoadedAssembly);
        }
        catch(Exception e){Volatile.Read(ref active)?.Warn("[V2Kit] assembly event: "+e.GetBaseException().Message);}
    }
    private static void Attach(Assembly kit)
    {
        lock(Sync)
        {
            var state=active;
            if(state==null || state.Attached)return;
            AppDomain.CurrentDomain.AssemblyLoad-=Loaded;
            try
            {
                state.Attached=true;
                if(kit.ManifestModule.ModuleVersionId.ToString()!=Mvid || string.IsNullOrWhiteSpace(kit.Location) ||
                   V2Pack.Digest(kit.Location)!=V2Pack.KitHash)
                    throw new InvalidDataException("loaded ModKit is not the audited 0.5.0 binary");
                state.Install(kit);
                state.KitReady(kit);
                state.Info("[V2Kit] early adapters armed before ModKit.Load; awaiting private declarations");
            }
            catch(Exception e)
            {
                Stop();
                state.Warn("[V2Kit] adapter inactive: "+e.GetBaseException().Message);
            }
        }
    }

    internal static void Stop()
    {
        lock(Sync)
        {
            AppDomain.CurrentDomain.AssemblyLoad-=Loaded;
            var state=Interlocked.Exchange(ref active,null);
            scope=null;
            if(state==null)return;
            state.Ready=false;
            for(int i=state.Installed.Count-1;i>=0;i--)
            {
                var hook=state.Installed[i];
                try{state.Patches.Unpatch(hook.Method,hook.Callback);}
                catch(Exception e){state.Warn("[V2Kit] detach failed: "+e.GetBaseException().Message);}
            }
        }
    }

    private static MethodInfo Callback(string name)=>typeof(V2Kit).GetMethod(name,Static)!;
    private static MethodInfo Method(Type type,string name,int args,bool instance=false)=>
        type.GetMethods(instance?Instance:Static).Single(m=>m.Name==name && m.GetParameters().Length==args && !m.ContainsGenericParameters);

    private sealed class Session
    {
        internal readonly Harmony Patches;
        internal readonly V2Pack Pack;
        internal readonly Action<string> Info,Warn;
        internal readonly Action<Assembly> KitReady;
        internal readonly List<(MethodInfo Method,MethodInfo Callback)> Installed=new();
        internal bool Attached,Declared,Attempted;
        internal volatile bool Ready;
        internal FieldInfo Current=null!;
        private MethodInfo ownedBuilding=null!,tryGet=null!,tryHq=null!;
        private PropertyInfo enabled=null!;
        internal Session(Harmony harmony,V2Pack pack,Action<string> info,Action<string> warn,Action<Assembly> callback)
        {Patches=harmony;Pack=pack;Info=info;Warn=warn;KitReady=callback;}

        private void Hook(MethodInfo target,string? before=null,string? after=null,string? rewrite=null,string? end=null)
        {
            HarmonyMethod? Bind(string? name)
            {
                if(name==null)return null;
                var callback=Callback(name);
                Installed.Add((target,callback));
                return new HarmonyMethod(callback);
            }
            Patches.Patch(target,prefix:Bind(before),postfix:Bind(after),transpiler:Bind(rewrite),
                finalizer:Bind(end),ilmanipulator:null);
        }
        internal void Install(Assembly a)
        {
            Type Kit(string name)=>a.GetType(KitName+"."+name,true)!;
            var plugin=Kit("Plugin");
            if(plugin.GetField("Logger",Static) is not { } logger || logger.GetValue(null)!=null)
                throw new InvalidOperationException("too late: ModKit already started; no second registration attempted");
            Current=Kit("Diagnostics.GameBuild").GetField("Current",Static)!;
            var loader=Kit("Packs.PackLoader");
            var buildings=Kit("Data.StructureClones");
            enabled=Kit("Core.FactionHooks").GetProperty("Enabled",Static)!;
            tryGet=Method(Kit("Core.IndependentFaction"),"TryGet",2);
            tryHq=Method(Kit("Data.StartingStructures"),"TryGetHq",3);
            ownedBuilding=Method(buildings,"IsOwnedDeclaration",2);

            // Only the validators used by this package get the narrow call-site
            // adapter. Keep balance, visual, native combat and other gates intact.
            Hook(Method(loader,"ResolveAddedFaction",3),rewrite:nameof(AdaptValidation));
            Hook(Method(loader,"ValidateDeclarations",2),rewrite:nameof(AdaptValidation));
            var tech=loader.GetNestedTypes(BindingFlags.NonPublic).SelectMany(t=>t.GetMethods(Instance))
                .Single(m=>m.Name.StartsWith("<ValidateTech>g__Require|",StringComparison.Ordinal));
            Hook(tech,rewrite:nameof(AdaptValidation));
            Hook(Method(loader,"Load",1),before:nameof(EnterPack),rewrite:nameof(ObserveSource),end:nameof(LeavePack));
            Hook(Method(plugin,"Load",0,true),after:nameof(AfterKitLoad));
        }

        internal bool OwnsDeclarations()
        {
            var def=new object?[]{(Faction)V2Pack.Slot,null};
            if(tryGet.Invoke(null,def) is not true || def[1] is not { } row ||
               row.GetType().GetField("Id",Instance)?.GetValue(row) as string!=V2Pack.Id ||
               row.GetType().GetField("Base",Instance)?.GetValue(row) is not Faction.SpaceMarine)return false;
            var hq=new object?[]{(Faction)V2Pack.Slot,null,null};
            if(tryHq.Invoke(null,hq) is not true || hq[1] as string!=Pack.StockHQ || hq[2] as string!=Pack.HQ)return false;
            return ownedBuilding.Invoke(null,new object[]{Pack.HQ,Pack.FilePath}) is true;
        }
        internal void Complete()
        {
            try
            {
                Ready=Declared && enabled.GetValue(null) is true && OwnsDeclarations();
                if(Ready)Info($"[V2Kit] registered {V2Pack.Id}/{V2Pack.Slot}: lobby only; battles use native Space Marines");
                else Warn("[V2Kit] registration not verified; check pack settings and ModKit errors");
            }
            catch(Exception e){Ready=false;Warn("[V2Kit] registration check failed: "+e.GetBaseException().Message);}
        }
    }

    private static bool EnterPack(string __0,out Scope? __state)
    {
        var s=Volatile.Read(ref active);
        __state=null;
        if(s==null)return true;
        __state=new Scope(s,scope);
        scope=null; // a nested, unrelated file cannot inherit admission
        try
        {
            if(!V2Pack.SamePath(__0,s.Pack.FilePath))return true;
            if(s.Attempted || s.Current.GetValue(null) as string!=V2Pack.Build)
                throw new InvalidOperationException("duplicate load or changed game build");
            s.Attempted=true;
            s.Pack.CheckPeers(Paths.PluginPath);
            scope=__state;
            return true;
        }
        catch(Exception e){s.Warn("[V2Kit] refused pack: "+e.GetBaseException().Message);return false;}
    }
    private static void SourceRead(string source)
    {
        if(scope is not { } load || !ReferenceEquals(load.Owner,Volatile.Read(ref active)))return;
        if(!string.Equals(source,load.Owner.Pack.Source,StringComparison.Ordinal))
            throw new InvalidDataException("Ultramar pack changed after the package check");
        load.Verified=true;
    }
    private static void LeavePack(Scope? __state,Exception? __exception)
    {
        if(__state==null)return;
        var own=ReferenceEquals(scope,__state);
        scope=__state.Previous;
        if(!own)return;
        var s=__state.Owner;
        s.Declared=__exception==null && __state.Verified;
        if(!s.Declared)s.Warn("[V2Kit] pack rejected: "+(__exception?.GetBaseException().Message??"not authenticated"));
    }
    private static void AfterKitLoad()=>Volatile.Read(ref active)?.Complete();
    private static bool AcceptBuild(bool stock)=>stock || Loading;
    private static IEnumerable<CodeInstruction> ObserveSource(IEnumerable<CodeInstruction> instructions)
    {
        int found=0;
        foreach(var code in instructions)
        {
            yield return code;
            if(code.opcode!=OpCodes.Call || code.operand is not MethodInfo m || m.DeclaringType!=typeof(File) ||
               m.Name!=nameof(File.ReadAllText) || m.GetParameters().Length!=1)continue;
            found++;
            yield return new CodeInstruction(OpCodes.Dup);
            yield return new CodeInstruction(OpCodes.Call,Callback(nameof(SourceRead)));
        }
        if(found!=1)throw new InvalidOperationException("unexpected pack parser signature");
    }
    private static IEnumerable<CodeInstruction> AdaptValidation(IEnumerable<CodeInstruction> instructions)
    {
        int found=0;
        foreach(var code in instructions)
        {
            yield return code;
            if(code.opcode!=OpCodes.Call || code.operand is not MethodInfo m ||
               m.DeclaringType?.FullName!="DoW4.ModKit.Diagnostics.GameBuild" || m.Name!="get_IsCurrentAudited")continue;
            found++;
            yield return new CodeInstruction(OpCodes.Call,Callback(nameof(AcceptBuild)));
        }
        if(found!=1)throw new InvalidOperationException("unexpected build validation signature");
    }
}
