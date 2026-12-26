using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Config;
using KingArt.Data;

namespace Ultramar;

internal static partial class V2Heroes
{
    // The pinned framework already knows how to handle paired IL2CPP owner
    // indexes. Reuse that installed service, not its ordinary recruit clone
    // path, which intentionally drops the hero component.
    private sealed class Kit
    {
        private const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic;
        private readonly MethodInfo real,copy,bindUi,dropTags,add,remove,verify,owners;
        private readonly ConstructorInfo rowCtor;
        internal readonly MethodInfo Select,Preflight,Ensure;

        internal Kit(Assembly kit)
        {
            Type Data(string name)=>kit.GetType("DoW4.ModKit.Data."+name,true)!;
            static MethodInfo Method(Type type,string name,int count,bool instance=false)
            {
                var flags=All|(instance?BindingFlags.Instance:BindingFlags.Static);
                return type.GetMethods(flags).Single(m=>m.Name==name && !m.ContainsGenericParameters &&
                    m.GetParameters().Length==count);
            }
            var factions=Data("Factions");
            Select=Method(factions,"MakeSelectable",3);
            Preflight=Method(Data("StartingStructures"),"Preflight",2);
            Ensure=Method(factions,"EnsureHeroes",2);
            if(Select.GetParameters()[0].ParameterType!=typeof(Faction) ||
               Select.GetParameters()[1].ParameterType!=typeof(IEnumerable<string>) ||
               Ensure.GetParameters()[0].ParameterType!=typeof(ScenarioConfig) ||
               Preflight.ReturnType!=typeof(bool))
                throw new NotSupportedException("unexpected ModKit picker or recruit surface");
            var tree=Data("EffectTree");
            real=Method(tree,"AsRealType",1);
            copy=Method(tree,"CloneAs",1);
            dropTags=Method(Data("UnitClones"),"DropStarterTags",2);
            bindUi=Method(kit.GetType("DoW4.ModKit.Visuals.Texts",true)!,"BindCloneUi",3);
            var entry=Data("ComponentEntry");
            rowCtor=entry.GetConstructors(All|BindingFlags.Instance).Single(f=>f.GetParameters().Length==5);
            add=Method(entry,"Add",0,true);
            remove=Method(entry,"Remove",0,true);
            verify=Method(entry,"Verify",0,true);
            owners=Method(entry,"SnapshotOwners",3);
        }

        internal Il2CppObjectBase Real(Il2CppObjectBase from)
        {
            if(from==null || from.Pointer==IntPtr.Zero ||
               real.Invoke(null,new object[]{from}) is not Il2CppObjectBase typed ||
               typed.Pointer!=from.Pointer)throw new InvalidOperationException("unresolved native component");
            return typed;
        }

        internal Il2CppObjectBase Copy(Il2CppObjectBase from)
        {
            var typed=Real(from);
            if(copy.Invoke(null,new object[]{typed}) is not Il2CppObjectBase result ||
               result.Pointer==IntPtr.Zero || result.Pointer==from.Pointer || result.GetType()!=typed.GetType())
                throw new InvalidOperationException("unresolved or shared native component");
            return result;
        }

        internal void Prepare(UnitSimulationData sim,UnitData card,Hero hero,Stack<Action> undo)
        {
            // These cards exist only in the selector. Never price an HQ menu.
            dropTags.Invoke(null,new object[]{sim,hero.Id});
        }

        internal void Localize(UIEntityData ui,Hero hero)=>
            bindUi.Invoke(null,new object[]{ui,hero.Donor,hero.Id});

        internal object Entry(Hero hero,Il2CppObjectBase original,Il2CppObjectBase fresh,bool display)=>
            rowCtor.Invoke(new object[]{fresh,original,display?"DataByIdentifier":"DataByOwner",hero.Donor,hero.Id});

        internal Action Protect(Hero hero,List<object> rows)
        {
            var typed=Array.CreateInstance(rowCtor.DeclaringType!,rows.Count);
            for(int i=0;i<rows.Count;i++)typed.SetValue(rows[i],i);
            return (Action)owners.Invoke(null,new object[]{typed,hero.Donor,hero.Id})!;
        }

        internal void PublishRows(List<object> rows,int simulationCount,Stack<Action> undo)
        {
            for(int i=0;i<rows.Count;i++)
            {
                object entry=rows[i];
                undo.Push(()=>remove.Invoke(entry,null));
                // The simulation indexes are created by UnitSimulationData.Register.
                if(i>=simulationCount)add.Invoke(entry,null);
            }
        }

        internal void VerifyRows(List<object> rows)
        {
            foreach(var item in rows)verify.Invoke(item,null);
        }
    }
}
