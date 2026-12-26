#nullable disable
using System;
using System.Collections.Generic;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Public.Stats;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Systems;
using KingArt.BattleLib.Combat;
using Il2CppInterop.Runtime.InteropTypes;

namespace KingArt.BattleLib.Public.Stats
{
    internal record struct Identity(int Id,ushort Generation);
    internal record struct Entity(Identity _Identity_k__BackingField)
    {
        internal bool IsNone=>_Identity_k__BackingField.Id==0;
        internal bool IsAny=>_Identity_k__BackingField.Id<0;
    }
    internal record struct StatsHandle(Entity Entity);
    internal sealed class Option{internal byte hasValue=1;internal StatsHandle value=default;}
    internal sealed class StatsSystem
    {
        internal sealed class ArchetypeTable { internal int[] Meta=new int[512]; }
        internal sealed class WorldView { internal ArchetypeTable _archetypes=new(); }
        internal WorldView World=new();
        internal readonly HashSet<StatsHandle> Handles=new();
        internal bool IsAlive(ref StatsHandle handle)
        {
            if((uint)handle.Entity._Identity_k__BackingField.Id>=512)throw new IndexOutOfRangeException();
            return Handles.Contains(handle);
        }
    }
}
namespace KingArt.BattleLib.Combat
{
    internal enum UnitId{Invalid=-1}
    internal enum DamageModelId{Invalid=-1}
    internal sealed class DamageModel:Il2CppObjectBase
    {
        internal DamageModelId DamageModelId;
        internal int EntityId,BattleSlotId=1;
        internal float CurrentHealth=100;
        internal StatsHandle StatsHandle;
    }
    internal sealed class CombatSystem
    {
        internal DamageModel Owner;
        internal bool TryGetDamageModel(DamageModelId id,out DamageModel model)
        {model=Owner;return model?.DamageModelId==id;}
    }
}
namespace KingArt.BattleLib.Entities
{
    internal sealed class Unit:Il2CppObjectBase
    {
        internal UnitId UnitId;
        internal int EntityId,BattleSlotId=1;
        internal DamageModelId DamageModelId;
        internal bool IsMarkedForDelayedDeath=false;
        internal UnitSimulationData Data;
        internal string Identifier;
        internal StatsHandle StatsHandle;
    }
    internal sealed class Units
    {
        internal Unit Client;
        internal bool Merged=false,BadUnitId=false;
        internal bool TryGetUnitId(int id,out UnitId key){key=BadUnitId?UnitId.Invalid:Client.UnitId;return Client.EntityId==id;}
        internal bool TryGetUnit(int id,out Unit unit){unit=Client;return Client?.EntityId==id;}
        internal bool IsUnitAttachedToAnotherUnit(int id,out int parent,out UnitId handle){parent=-1;handle=UnitId.Invalid;return false;}
        internal bool IsAnotherUnitAttached(int id,out int guest,out UnitId handle){guest=-1;handle=UnitId.Invalid;return Merged;}
    }
}
namespace KingArt.BattleLib.Abilities
{
    internal enum AbilityType{Buff,MultiStep}
    internal enum AbilityState{ReadyToExecute,Executing,Pending,Cooldown,Paused}
    internal class AbstractAbilityState:Il2CppObjectBase
    {
        internal int OwnerEntityId;
        internal bool Enabled=true,IsAttached=false;
        internal string Identifier;
        internal AbilityState State=AbilityState.ReadyToExecute;
        internal float CurrentCooldown=0,MaxCooldownRandomness=0,AbilityCooldownSpeedMultiplier=1;
        internal float MaxCooldownBaseValue;
        private float cooldown;
        internal bool Reject=false,ThrowOnce=false;
        internal float MaxCooldown
        {
            get=>cooldown;
            set{
                if(Reject)return;
                cooldown=value;
                if(ThrowOnce){ThrowOnce=false;throw new InvalidOperationException("partial cooldown write");}
            }
        }
        internal AbstractAbilitySimulationData SimulationData;
        internal Option OwnerHandle=>throw new IndexOutOfRangeException("optional owner");
        internal Option Handle=>throw new IndexOutOfRangeException("optional ability");
    }
    internal sealed class MultiStepAbilityState:AbstractAbilityState
    {
        internal float ActiveDuration,CurrentDuration=0;
    }
    internal sealed class BuffAbilityState:AbstractAbilityState
    {
        internal int MaxDurationBaseValue,CurrentDuration=0,Bonus=0;
        internal int MaxDuration=>MaxDurationBaseValue+Bonus;
    }
}
namespace KingArt.BattleLib.Data
{
    internal class AbstractAbilitySimulationData:Il2CppObjectBase
    {
        internal string Identifier;
        internal AbilityType Type;
        internal float Cooldown,CooldownRandomness=0;
    }
    internal class MultiStepAbilitySimulationData:AbstractAbilitySimulationData {internal float ActiveDuration;}
    internal class BuffAbilitySimulationData:AbstractAbilitySimulationData {internal float Duration;}
}
namespace KingArt.BattleLib.Systems
{
    internal enum AbilityId{Invalid=-1}
    internal sealed class AbilitySystem
    {
        internal AbstractAbilityState Card;
        internal int Transient,Reads;
        internal bool Executing=false,Detached=false,BadId=false,OtherInstance=false,Pending=false;
        internal bool IsExecutingAbility(AbilityType kind,AbilityId id,bool includePending)=>Executing;
        internal bool TryGetAbilitySubSystem(AbilityType kind,out AbilitySystem sub)
        {
            Reads++;
            if(Transient>0){Transient--;throw new InvalidOperationException("subsystem pending");}
            sub=this;
            return !Detached;
        }
        internal bool IsExecutingAbility(AbilityId id,bool includePending)=>Pending;
        internal bool HasAbility(int owner,string key,out AbilityId id,bool ignoreAttachment)
        {
            id=(AbilityId)(BadId?46:45);return Card?.Identifier==key && owner==Card.OwnerEntityId && ignoreAttachment;
        }
        internal bool TryGetAbility(AbilityId id,out AbstractAbilityState state)
        {state=OtherInstance?new AbstractAbilityState():Card;return id==(AbilityId)45;}
        internal bool HasAbility(AbilityType kind,int owner,string key,out AbilityId id,bool ignoreAttachment){
            id=(AbilityId)45;
            return Card?.Identifier==key && ignoreAttachment;
        }
        internal bool TryGetAbility(AbilityType kind,AbilityId id,out AbstractAbilityState state)
        {state=Card;return id==(AbilityId)45 && state!=null;}
    }
}
namespace KingArt.BattleLib
{
    internal static class SimulationConversionUtil {internal static int SecondsToTicks(float seconds)=>(int)(seconds*30);}
    internal sealed class Participant {public int LocalBattleSlotId=1;}
    internal sealed class Battle:Il2CppObjectBase
    {
        internal static Battle Instance;
        internal int CurrentTick=0;
        internal bool _isMultiplayerGame=false;
        internal Units _unitSystem=new();
        internal Participant _battleParticipantSystem=new();
        internal CombatSystem _combatSystem=new();
        internal AbilitySystem _abilitySystem=new();
        internal StatsSystem _statsSystem=new();
    }
}
