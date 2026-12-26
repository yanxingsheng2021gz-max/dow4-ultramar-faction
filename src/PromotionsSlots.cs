using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Data;

namespace Ultramar;

internal static partial class Promotions
{
    // Shared within one local battle and one exact loadout. The original rows
    // are read-only references; the extended array is never put in DataByOwner.
    private sealed class SlotLayout
    {
        private readonly UnitSimulationData unit;
        private readonly UpgradeSlotsSimulationData? stock;
        private readonly IntPtr originalRows;
        private readonly int originalCount;
        internal readonly UpgradeSlotsSimulationData Owner;

        internal SlotLayout(Context c,UnitSimulationData unit,UpgradeSlotsSimulationData? stock)
        {
            this.unit=unit;
            this.stock=stock;
            var rows=stock?.UpgradeSlots;
            originalRows=rows?.Pointer??IntPtr.Zero;
            originalCount=rows?.Length??0;
            var source=PrivateReserve.Source(c,unit,stock)??stock;
            Owner=new UpgradeSlotsSimulationData{
                OwnerIdentifier=unit.Identifier,
                UpgradeSlots=source?.UpgradeSlots??new Il2CppReferenceArray<UpgradeSlotSimulationData>(0L)
            };
            Check(Owner.Pointer!=IntPtr.Zero && Owner.Pointer!=stock?.Pointer &&
                Owner.OwnerIdentifier==unit.Identifier,"detached slot owner unavailable: "+unit.Identifier);
        }

        internal bool Current(string key)
        {
            if(unit.Identifier!=key || unit.IsHeroUnit || !FactionScope.IsTarget(unit.Faction) ||
               !UnitSimulationData.TryGetEntry(key,out var now) || now?.Pointer!=unit.Pointer ||
               Owner.OwnerIdentifier!=key || Owner.UpgradeSlots==null ||
               Owner.UpgradeSlots.Length<=originalCount || FindSlots(unit)?.Pointer!=stock?.Pointer)return false;
            var current=stock?.UpgradeSlots;
            if((current?.Pointer??IntPtr.Zero)!=originalRows || (current?.Length??0)!=originalCount)return false;
            for(int i=0;i<originalCount;i++)
                if(current![i]==null || current[i].Pointer!=Owner.UpgradeSlots[i]?.Pointer)return false;
            return true;
        }

        internal bool Accepts(UpgradeSlotsSimulationData? supplied)=>
            supplied?.Pointer==stock?.Pointer || supplied?.Pointer==Owner.Pointer;

        internal void Append(Context c,UnitSimulationData target,UpgradeSlotsSimulationData? original,
            UpgradeSlotSimulationData added)
        {
            Check(target.Pointer==unit.Pointer && original?.Pointer==stock?.Pointer,
                "promotion changed template: "+target.Identifier);
            var saved=Owner.UpgradeSlots;
            int n=saved.Length;
            int priorCount=n==0?0:Owner.GetTotalSlotsCount();
            var expanded=new Il2CppReferenceArray<UpgradeSlotSimulationData>(n+1L);
            for(int i=0;i<n;i++)
            {
                var row=saved[i];
                Check(row!=null && row.SlotTag!=added.SlotTag,"invalid or duplicate slot on "+target.Identifier);
                expanded[i]=row!;
            }
            expanded[n]=added;
            // A rejected second tier must leave the first tier's layout intact.
            c.Undo(()=>{if(Owner.UpgradeSlots?.Pointer==expanded.Pointer)Owner.UpgradeSlots=saved;});
            Owner.UpgradeSlots=expanded;
            Check(Current(target.Identifier) && Owner.UpgradeSlots[n]?.Pointer==added.Pointer &&
                Owner.GetTotalSlotsCount()==priorCount+1,"private slot readback failed: "+target.Identifier);
        }
    }
}
