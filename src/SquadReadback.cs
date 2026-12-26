using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KingArt.BattleLib.Combat;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Upgrades;

namespace Ultramar;

internal sealed partial class RankPanel
{
    private readonly SquadReadback readback=new();
    private readonly HashSet<(int,string,string)> requestedChecks=new();
    private long nextEscortRead;
    private (int Leader,int Squad,string? State) lastEscort;
    static partial void ObserveEscort(RankPanel panel,int id,BattleSlotId side,string unit)
    {
        if(unit is not ("unit_spm_chflibruniq_default" or "unit_spm_termcptuniq_default"))return;
        long now=Environment.TickCount64;
        if(now<panel.nextEscortRead)return;
        panel.nextEscortRead=now+700;
        try
        {
            var c=panel.context;
            var system=c.Battle._unitSystem;
            if(!system.IsAnotherUnitAttached(id,out int original,out var key) ||
               original<=0 || original==id || !system.TryGetUnit(original,out Unit squad) || squad==null ||
               squad.UnitId!=key || squad.EntityId!=original || squad.BattleSlotId!=side ||
               !FactionScope.IsTarget(squad.Data?.Faction))
            {
                panel.lastEscort=default;
                return;
            }
            var basis=c.Match(squad.Identifier);
            var rank=basis==null?null:panel.Stage(original,side,basis.Id,squad.Identifier);
            if(rank==null)return;
            string state=Promotions.TransferStatus(c,original,side,rank.Id)??"none";
            string previous=rank.Requires==""?"-":Promotions.TransferStatus(c,original,side,rank.Requires)??"none";
            string status=rank.Id+":"+previous+":"+state;
            if(panel.lastEscort==(id,original,status))return;
            panel.lastEscort=(id,original,status);
            c.Log($"[SquadReadback] commander={id} host={unit} original={original} squad={squad.Identifier} promotion={state} stage={rank.Id} prior={previous}");
        }
        catch(Exception ex){panel.Once("escort","escort readback unavailable: "+ex.GetBaseException().Message);}
    }
    static partial void ObserveSelected(RankPanel panel,int id,BattleSlotId side,string identifier,PromotionRule rule)
    {
        panel.readback.Sample(panel.context,id,side,identifier,rule);
        // Request one simulation-side check for a spawn preceding the hooks.
        if(panel.shown is {Status:State.Missing or State.Hidden} prev && prev.Entity==id && prev.Rule==rule &&
           !panel.requestedChecks.Contains((id,identifier,rule.Id)) &&
           Promotions.AskForCheck(panel.context,id,side,identifier,rule))
            panel.requestedChecks.Add((id,identifier,rule.Id));
    }
}

// Owned by one local selection observer. Keep no native objects past a sample.
internal sealed class SquadReadback
{
    private sealed class Trace
    {
        internal long Next;
        internal string? Signature, FullRoster;
    }

    private readonly Dictionary<(int Id,BattleSlotId Side),Trace> history=new();
    private readonly HashSet<string> warnings=new(StringComparer.Ordinal);

    private void Warn(Context c,string field,Exception e)
    {
        if (warnings.Add(field))
            c.Warn($"[SquadReadback] {field} unavailable: {e.GetBaseException().Message}");
    }

    private static string Hp(float value) => float.IsFinite(value) && value>0
        ? value.ToString("0.##",CultureInfo.InvariantCulture) : "?";

    private static string Defence(float value) => value==0 ? "0" : Hp(value);

    private static string Template(EntityType type,string id)
    {
        if (type==EntityType.Model && ModelSimulationData.TryGetEntry(id,out var model)
            && model!=null && model.Identifier==id) return Hp(model.MaxHealth);
        if (type==EntityType.Vehicle && VehicleSimulationData.TryGetEntry(id,out var vehicle)
            && vehicle!=null && vehicle.Identifier==id) return Hp(vehicle.MaxHealth);
        return "?";
    }

    private static string Equipment(Context c,int id,BattleSlotId side)
    {
        var upgrades=c.Battle._upgradeSystem;
        if (upgrades==null || !upgrades.TryGetEntityUpgrades(id,out var data) || data==null ||
            data.EntityId!=id || data.BattleSlotId!=side) return "?";
        var slots=data.UpgradeSlots;
        if (slots==null || slots.Length>64) return "?";
        var installed=new List<string>();
        for (int i=0;i<slots.Length;i++)
        {
            var slot=slots[i];
            if (slot==null || !slot.IsInstalled()) continue;
            var optionId=slot.SlottedUpgrade;
            if (optionId==UpgradeOptionId.Invalid) continue;
            var option=upgrades.GetUpgradeOption(side,optionId);
            string key=option!=null && option.ModelId==optionId ? option.Identifier : "#"+(int)optionId;
            installed.Add(slot.Id+":"+key);
        }
        return installed.Count==0?"none":string.Join(",",installed);
    }

    internal void Sample(Context context,int id,BattleSlotId side,string identifier,PromotionRule promotion)
    {
        if (id<=0 || string.IsNullOrEmpty(identifier)) return;
        long now=Environment.TickCount64;
        if (!history.TryGetValue((id,side),out var trace))
        {
            if (history.Count>=256) history.Remove(history.MinBy(p=>p.Value.Next).Key);
            history.Add((id,side),trace=new Trace());
        }
        if (now<trace.Next) return;
        trace.Next=now+700;
        try
        {
            var battle=context.Battle;
            if (battle==null || battle._isMultiplayerGame) return;
            var system=battle._unitSystem;
            if (system==null || !system.TryGetUnit(id,out Unit unit) || unit==null ||
                unit.EntityId!=id || unit.BattleSlotId!=side) return;
            var rule=context.Match(identifier);
            var unitData=unit.Data;
            if (rule==null || unitData==null || !FactionScope.IsTarget(unitData.Faction) ||
                (context.Match(unit.Identifier)!=rule && context.Match(unit.OriginalIdentifier)!=rule)) return;

            // The authoritative damage-model limit can differ from both the
            // unit template and the sum of instantiated member base values.
            string live="?", synced="?", noMult="?", unitTemplate="?", gear="?";
            string armor="?", contempt="?", poolState="?";
            try
            {
                var combat=battle._combatSystem;
                if (combat!=null && unit.DamageModelId!=DamageModelId.Invalid &&
                    combat.TryGetDamageModel(unit.DamageModelId,out var damage) && damage!=null &&
                    damage.EntityId==id && damage.BattleSlotId==side)
                {
                    live=Hp(damage.MaxHealth);
                    synced=Hp(damage.SyncMaxHealth);
                    noMult=Hp(damage.SyncMaxHealthWithoutMultiplicativeBuffs);
                    armor=Defence(damage.Armor);
                    float pool=damage.CurrentArmourOfContempt, cap=damage.MaxArmourOfContempt;
                    contempt=$"{Defence(pool)}/{Defence(cap)}";
                    // Report depletion and recovery, not every regeneration tick.
                    if(cap>0 && pool>=0) poolState=pool==0?"empty":"active";
                }
            }
            catch(Exception e) { Warn(context,"damage model",e); }
            try { unitTemplate=Hp(unitData.GetMaxHealth()); }
            catch(Exception e) { Warn(context,"unit template",e); }
            try { gear=Equipment(context,id,side); }
            catch(Exception e) { Warn(context,"installed upgrades",e); }

            // Unit-level readings, not the AP of a specific projectile or hit.
            string combatStats="";
            if (rule.Id is "unit_spm_repulsorexec_plasmainci_default" or "unit_spm_infiltrat_boltcarbine_default")
            {
                string syncMaxAP="?", combatAP="?", unitVision="?", combatVision="?";
                try { syncMaxAP=Defence(unit.SyncMaxArmorPenetration); }
                catch(Exception e) { Warn(context,"Unit.SyncMaxArmorPenetration",e); }
                try { unitVision=Defence(unit.VisionRange); }
                catch(Exception e) { Warn(context,"Unit.VisionRange",e); }
                try
                {
                    var combat=battle._combatSystem;
                    if (combat!=null) combatAP=Defence(combat.GetArmorPenetration(id));
                }
                catch(Exception e) { Warn(context,"CombatSystem.GetArmorPenetration",e); }
                try
                {
                    var combat=battle._combatSystem;
                    if (combat!=null) combatVision=Defence(combat.GetVisionRange(id));
                }
                catch(Exception e) { Warn(context,"CombatSystem.GetVisionRange",e); }
                combatStats=$" syncMaxAP={syncMaxAP} combatAP={combatAP} unitVision={unitVision} combatVision={combatVision}";
            }

            int alive=0,attached=0,dying=0,dead=0,unread=0,sum=0;
            string roster="?";
            int limit=unit.MaxMemberCount;
            bool complete=false;
            try
            {
                var members=unit.Members;
                if (members!=null && members.Count is >0 and <=64)
                {
                    int count=members.Count;
                    var groups=new SortedDictionary<string,int>(StringComparer.Ordinal);
                    for (int i=0;i<count;i++)
                    {
                        var m=members[i];
                        if (m==null) { unread++; continue; }
                        if (m.IsAttached || m.UnitEntityId!=id) { attached++; continue; }
                        if (m.IsDead) { dead++; continue; }
                        if (m.IsDying) { dying++; continue; }
                        alive++;
                        int baseHp=m.MaxHealth;
                        sum+=baseHp;
                        string modelId=m.Identifier??"?", configured="?";
                        try { configured=Template(m.EntityType,modelId); }
                        catch(Exception e) { Warn(context,"member template",e); }
                        string key=$"{modelId}(memberMax={Hp(baseHp)},templateMax={configured})";
                        groups[key]=groups.GetValueOrDefault(key)+1;
                    }
                    roster=string.Join("; ",groups.Select(g=>g.Value+"x"+g.Key));
                    complete=alive==rule.Members && dying==0 && dead==0 && unread==0;
                }
                else unread++;
            }
            catch(Exception e) { unread++; Warn(context,"members",e); }
            if (unit.EntityId!=id || unit.BattleSlotId!=side) return;

            // Damage, casualties and replacement entity IDs do not by themselves
            // trigger output. Detect a full equipment swap even if HP stays equal.
            string vet=Promotions.ReadVeterancy(context,id,out int level);
            string receipt=Promotions.TransferStatus(context,id,side,promotion.Id)??"none";
            string prior=promotion.Requires==""?"-":Promotions.TransferStatus(context,id,side,promotion.Requires)??"none";
            string signature=$"{unit.Identifier}|{gear}|{promotion.Id}|{prior}|{receipt}|{live}|{synced}|{noMult}|{unitTemplate}|{level}|{armor}|{poolState}{combatStats}";
            bool swapped=complete && roster!=trace.FullRoster;
            if (complete) trace.FullRoster=roster;
            if (!swapped && trace.Signature==signature) return;
            trace.Signature=signature;
            context.Log($"[SquadReadback] entity={id} side={(int)side} actor={identifier} unit={unit.Identifier} " +
                $"liveMax={live} syncMax={synced} syncNoMult={noMult} unitTemplateMax={unitTemplate} profileBaseTarget={rule.Hp} " +
                $"armor={armor} contempt={contempt} ownAlive={(unread==0?alive.ToString():"?")} unitLimit={limit} attachedExcluded={attached} dying={dying} dead={dead} unread={unread} " +
                $"aliveMemberMaxSum={(unread==0?sum.ToString():"?")} {vet} promotion={receipt} stage={promotion.Id} prior={prior} installed=[{gear}] members=[{roster}]{combatStats}");
        }
        catch(Exception e) { Warn(context,"selection",e); }
    }
}
