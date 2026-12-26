using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Conditions;
using KingArt.BattleLib.Data.Overrides;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Systems;
using UiUpgrade = KingArt.Data.UpgradeData;

namespace Ultramar;

// Definitions are private; stock templates, their owner indexes and UI slots are
// never modified. The native upgrade system still owns payments and training.
internal static partial class Promotions
{
    private const string Prefix = "[Promotions] ";
    private static readonly string[] IconCandidates = {
        "upg_spm_intercessor_autoboltrifle", "upg_spm_asintercessorsgt_hmrplasma",
        "upg_spm_infiltrat_cp", "upg_spm_intercessorsgt_hmrplasma"
    };
    private sealed record Offer(string Unit,PromotionRule Rule,UpgradeSimulationData Model,
        SlotLayout Layout,UpgradeSlotSimulationData Slot,Boost Scale,int BaseHp,int TargetHp,
        Offer? Previous)
    {
        internal UpgradeSlotsSimulationData Owner=>Layout.Owner;
    }
    static partial void Connect(Context c,List<Offer> offers);

    internal static void Probe(Context c) => Process(c, false);

    internal static void Apply(Context c)
    {
        if (!c.Rules.EnablePromotions) return;
        Process(c, !c.Rules.AuditOnly);
    }

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    private static UnitSimulationData RequireUnit(string id)
    {
        if (!UnitSimulationData.TryGetEntry(id, out var u) || u == null ||
            u.Identifier != id || !FactionScope.IsTarget(u.Faction) || u.IsHeroUnit)
            throw new InvalidOperationException("missing or ineligible unit "+id);
        return u;
    }

    private static string ResolveGate(PromotionRule p)
    {
        string id=GateId(p.Gate);
        if (!StructureSimulationData.TryGetEntry(id,out var structure) ||
            structure == null || structure.Identifier != id || !FactionScope.IsTarget(structure.Faction))
            throw new InvalidOperationException("missing Space Marine stage II gate "+id);
        return id;
    }

    // Patch 2 converts the squad while another upgrade may still be paid
    // for and in flight. These three templates share the assault line, not
    // its ground HP. Never approve a conversion based on an alias alone.
    private const string JumpUnit="unit_spm_asintjumppack_jump";
    private const string JumpHammer=JumpUnit+"_sgt_hammer", JumpSword=JumpUnit+"_sgt_powerswd";
    private static bool VerifiedJump(PromotionRule p,UnitSimulationData u,int hp)
    {
        if(p.Id is not ("upg_um_assault" or "upg_um_vanguard_assault") || p.Unit!="unit_spm_asintercessor_chainswd_default" ||
           hp!=2000 || !FactionScope.IsTarget(u.Faction) || u.IsHeroUnit ||
           u.Identifier is not (JumpUnit or JumpHammer or JumpSword))return false;
        var roster=u.Models;
        if(roster==null || roster.Length is <2 or >8)return false;
        int marines=0,leader=0;
        for(int i=0;i<roster.Length;i++)
        {
            var part=roster[i];
            if(part==null || part.Amount==0)continue;
            if(part.Amount<1 || part.Amount>4)return false;
            switch(part.ModelDataIdentifier)
            {
                case "spm_asintjumppack_chainswd": marines+=part.Amount;break;
                case "md_spm_asintjumppacksgt_chainswd":
                case "spm_asintjumppacksgt_hmrplasma":
                case "spm_asintjumppacksgt_pwrflame": leader+=part.Amount;break;
                default:return false;
            }
        }
        return marines==4 && leader==1;
    }

    private static UiUpgrade StockIcon(PromotionRule rule)
    {
        string preferred=rule.Id switch {
            "upg_um_assault" or "upg_um_vanguard_assault"=>"upg_spm_asintercessorsgt_hmrplasma",
            "upg_um_breach"=>"upg_spm_terminator_assaultcannon",
            "upg_um_honoured"=>"upg_spm_dreadnoughtrdm_onsgatling",
            "upg_um_vanguard" or "upg_um_scoutelite"=>"upg_spm_infiltrat_cp",
            "upg_um_executioner" or "upg_um_macragge"=>"upg_spm_repulsorexec_lasdestroyer",
            "upg_um_marksman"=>"upg_spm_eliminator_lasfusil",
            "upg_um_fusilier"=>"upg_spm_eradic_heavymeltarifle",
            _=>IconCandidates[0]
        };
        if(UiUpgrade.TryGetData(preferred,out var icon) && icon!=null &&
           !string.IsNullOrWhiteSpace(icon.Icon))return icon;
        for(int i=0;i<IconCandidates.Length;i++)
        {
            var id=IconCandidates[i];
            if (UiUpgrade.TryGetData(id, out var source) && source is not null &&
                !string.IsNullOrWhiteSpace(source.Icon)) return source;
        }
        throw new InvalidOperationException("stock UI upgrades not ready");
    }

    // Some Patch 2 loadouts belong to a different base group. A wildcard
    // in the economy rules alone must never attach a paid slot to them.
    private static bool KnownLoadout(PromotionRule p,UnitSimulationData u)
    {
        if(p.Id is "upg_um_executioner" or "upg_um_macragge")
        {
            string expected=u.Identifier switch {
                "unit_spm_repulsorexec_base"=>"spm_repulsorexec_plasmainci",
                "unit_spm_repulsorexec_lasdestroyer"=>"spm_repulsorexec_lasdestroyer",
                _=>""
            };
            return expected!="" && u.Vehicles is {Length:1} && u.Vehicles[0]?.Amount==1 &&
                u.Vehicles[0].VehicleDataIdentifier==expected;
        }
        (string member,string leader,int size) layout=(p.Id,u.Identifier) switch
        {
            ("upg_um_line" or "upg_um_sternguard","unit_spm_intercessor_auto_boltrifle" or "unit_spm_intercessor_auto_boltrifle_auxgrenade")
                =>("spm_intercessor_auxgrenade_autobolt","spm_intercessorsgt_autoboltrifle",4),
            ("upg_um_vanguard" or "upg_um_scoutelite","unit_spm_infiltrat_base")
                =>("spm_infiltrat_boltcarbine","spm_infiltratsgt_boltcarbine",4),
            ("upg_um_marksman","unit_spm_eliminator_base" or "unit_spm_eliminator_mixed_a")
                =>("spm_eliminator_boltsniper","spm_eliminatorsgt_boltsniper",2),
            ("upg_um_marksman","unit_spm_eliminator_boltsniper_one_shot")
                =>("spm_eliminator_boltsniper","md_spm_eliminatorsgt_boltsniper_one_shot",2),
            ("upg_um_marksman","unit_spm_eliminator_lasfusil")
                =>("spm_eliminator_lasfusil","spm_eliminatorsgt_lasfusil",2),
            ("upg_um_fusilier","unit_spm_eradic_base" or "unit_spm_eradic_mixed_a")
                =>("spm_eradic_meltarifle","spm_eradicsgt_meltarifle",2),
            ("upg_um_fusilier","unit_spm_eradic_heavymeltarifle")
                =>("spm_eradic_heavymeltarifle","spm_eradicsgt_heavymeltarifle",2),
            _=>("","",0)
        };
        if(layout.size==0)return false;
        var roster=u.Models;
        if(roster==null || roster.Length is <2 or >8)return false;
        int members=0,leaders=0;
        for(int i=0;i<roster.Length;i++)
        {
            var slot=roster[i];
            if(slot==null || slot.Amount==0)continue;
            if(slot.Amount<0 || slot.Amount>layout.size)return false;
            if(slot.ModelDataIdentifier==layout.member)members+=slot.Amount;
            else if(slot.ModelDataIdentifier==layout.leader)leaders+=slot.Amount;
            else return false;
        }
        return members==layout.size && leaders==1;
    }

    private static void Process(Context c, bool write)
    {
        if (c.Battle._isMultiplayerGame || c.Conquest ||
            write && (!c.PrivateRoster || c.ChapterSlot<=0 || !c.Rules.Enabled || !c.Rules.ReviewedBinary)) return;
        var all=UnitSimulationData.AllEntries();
        Check(all!=null && all.Count>0 && all.Count<20000,"unit registry unavailable");
        var units=new List<UnitSimulationData>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        var owners=new Dictionary<IntPtr,int>();
        for (int i=0;i<all!.Count;i++)
        {
            var d=all[i];
            if(d?.SystemData is { } systems)
                owners[systems.Pointer]=owners.GetValueOrDefault(systems.Pointer)+1;
            if (d!=null && FactionScope.IsTarget(d.Faction) && !d.IsHeroUnit &&
                c.Match(d.Identifier)!=null && seen.Add(d.Identifier)) units.Add(d);
        }
        var beforeSession=c.Count;
        if(write) BeginSession(c);
        var watched=new List<WatchedGate>();
        var offers=new List<Offer>();
        int count=0, unitCount=0;
        foreach (var p in c.Rules.Promotions)
        {
            var mark=c.Count;
            try
            {
                Check(p.Id.StartsWith("upg_um_",StringComparison.Ordinal) &&
                      p.Id.Length<=40 && p.Id.All(x=>x=='_' || x is >= 'a' and <= 'z' or >= '0' and <= '9'),
                      "unsafe identifier");
                var baseline=c.Match(p.Unit) ?? throw new InvalidOperationException("no base rule");
                var previous=p.Requires==""?null:c.Rules.Promotions.Single(r=>r.Id==p.Requires);
                Check(!write || previous==null || offers.Any(x=>x.Unit==p.Unit && x.Rule==previous),
                    "previous stage unavailable");
                var primary=RequireUnit(p.Unit);
                var hp=c.Baseline(primary.Identifier,primary.GetMaxHealth());
                Check(hp>0 && (hp==baseline.Hp || hp==baseline.BaseHp), "unrecognized base HP "+hp);
                var gate=ResolveGate(p);
                var views=StockIcon(p);
                var eligible=units.Where(u=>ReferenceEquals(c.Match(u.Identifier),baseline) &&
                    (u.Identifier==primary.Identifier || u.BaseUnitIdentifier==primary.Identifier ||
                     (!string.IsNullOrWhiteSpace(primary.BaseUnitIdentifier) &&
                      primary.BaseUnitIdentifier==u.BaseUnitIdentifier) || KnownLoadout(p,u) ||
                      (c.PrivateRoster && baseline.Aliases.Contains(u.Identifier)))).ToArray();
                Check(eligible.Any(u=>u.Identifier==p.Unit),"primary missing from iteration");
                Check(!UpgradeSimulationData.HasEntry(p.Id) && !UiUpgrade.DataByName.ContainsKey(p.Id),
                      "upgrade id already registered");
                var ranged=c.ReadChannel(baseline,false);
                var melee=c.ReadChannel(baseline,true);
                if(write && (ranged==null || melee==null))
                    c.Warn(Prefix+p.Id+" unknown weapon coverage. Conservatively scaling unknown channels; verify actual DPS.");
                if(write && (ranged>p.Ranged || melee>p.Melee))
                    c.Warn(Prefix+p.Id+" stronger existing channel retained (positive increments only)");
                var scale=GetBoost(p,baseline,hp,ranged,melee);
                var plan=new List<(UnitSimulationData Unit, UpgradeSlotsSimulationData? Slots)>();
                foreach (var u in eligible.OrderByDescending(u=>u.Identifier==p.Unit)
                             .ThenBy(u=>u.Identifier,StringComparer.Ordinal))
                {
                    int current=TerminatorKit.Baseline(c,u,u.GetMaxHealth());
                    bool jump=u.Identifier.Contains("jump",StringComparison.OrdinalIgnoreCase);
                    if(jump && !VerifiedJump(p,u,current))
                    {
                        c.Log($"{Prefix}excluded unverified jump template {u.Identifier} HP={current}");
                        continue;
                    }
                    if (!jump && current!=hp)
                    {
                        c.Warn(Prefix+"variant skipped (different HP): "+u.Identifier);
                        continue;
                    }
                    if(write && previous!=null && !offers.Any(x=>x.Unit==u.Identifier && x.Rule==previous))continue;
                    var slots=FindSlots(u);
                    if(slots==null)
                        Check(owners.GetValueOrDefault(u.SystemData.Pointer)==1,
                              "shared system list: "+u.Identifier);
                    plan.Add((u,slots));
                    c.Log($"{Prefix}{(write?"plan":"audit")} {u.Identifier}: currentHP={current}, " +
                          $"existingSlots={slots?.UpgradeSlots?.Length??0}, gate={gate}, " +
                          $"candidate={p.Id}, R/P/s={p.Req}/{p.Power}/{p.Seconds}, " +
                          (jump?"jump conversion: retained 4+1, shared paid slot":
                           $"relative HP/ranged/melee={scale.Hp:F5}/{scale.Ranged:F5}/{scale.Melee:F5}"));
                }
                Check(plan.Count>0,"no eligible squads");
                if(write)
                {
                    var tag="um_"+p.Id;
                    var model=CreateModel(p,tag,previous?.Hp??hp);
                    // A UI getter may derive its key from the registered
                    // simulation identifier. Wire the simulation first.
                    RegisterModel(c,p,model);
                    RegisterView(c,p,model,views);
                    var staged=new List<WatchedGate>();
                    var line=new List<Offer>();
                    for(int index=0;index<plan.Count;index++)
                    {
                        var (unit,slots)=plan[index];
                        var slot=SlotFor(p,tag,unit.Identifier,gate,index);
                        var prior=previous==null?null:offers.Single(x=>x.Unit==unit.Identifier && x.Rule==previous);
                        var layout=prior?.Layout ?? new SlotLayout(c,unit,slots);
                        layout.Append(c,unit,slots,slot);
                        var owner=layout.Owner;
                        if(unit.Identifier.StartsWith(JumpUnit,StringComparison.Ordinal))
                        {
                            // Same tag and option ID, but a different slot object per
                            // template. The engine owns transfer of the paid progress.
                            var ground=line[0];
                            Check(ground.Unit==p.Unit && ground.Model.Pointer==model.Pointer &&
                                  model.TransferAfterConversion && !model.Removable &&
                                  slot.Pointer!=ground.Slot.Pointer && slot.SlotTag==ground.Slot.SlotTag &&
                                  slot.AvailableUpgradeOptions[0].UpgradeDataIdentifier==p.Id &&
                                  slot.AvailableUpgradeOptions[0].OwnerIdentifier==unit.Identifier &&
                                  owner.UpgradeSlots[owner.UpgradeSlots.Length-1].Pointer==slot.Pointer &&
                                  unit.GetMaxHealth()==2000,"invalid jump promotion link: "+unit.Identifier);
                            c.Log($"{Prefix}conversion slot {unit.Identifier} tag={slot.SlotTag} " +
                                  $"shared={p.Id} stockHP=2000 slotCount={owner.GetTotalSlotsCount()}");
                        }
                        int baseHp=TerminatorKit.Baseline(c,unit,unit.GetMaxHealth());
                        // The pack's own +100 is independent of the paid
                        // veteran increment. Ground 1900+300, air 2000+300.
                        line.Add(new Offer(unit.Identifier,p,model,layout,slot,scale,baseHp,baseHp+(p.Hp-hp),prior));
                        var condition=slot.AvailableUpgradeOptions[0].Conditions[0];
                        staged.Add(new WatchedGate(condition.Pointer,p.Id,gate));
                    }
                    c.Log(Prefix+p.Id+" prepared for local side only: "+string.Join(", ",plan.Select(x=>x.Unit.Identifier)));
                    watched.AddRange(staged);
                    offers.AddRange(line);
                }
                count++;
                unitCount+=plan.Count;
            }
            catch(Exception ex)
            {
                c.Restore(mark);
                if(c.RollbackFailed)throw;
                c.Warn(Prefix+"SKIP "+p.Id+": "+ex.GetType().Name+" "+ex.Message);
            }
        }
        if(write && count==0)c.Restore(beforeSession);
        if(write && count>0)
        {
            ObservePromotions(c,watched);
            Connect(c,offers);
        }
        c.Log($"{Prefix}{(write?"registered":"audited")} {count}/{c.Rules.Promotions.Length} lines, {unitCount} unit definitions. " +
              "This is NOT confirmation of purchase, UI or live combat effects.");
    }

    private static UpgradeSimulationData CreateModel(PromotionRule p, string tag, int hp)
    {
        var costs=new Il2CppStructArray<ResourceCost>(new[] {
            new ResourceCost(ResourceType.Requisition,p.Req), new ResourceCost(ResourceType.Power,p.Power)
        });
        var effects=BuildEffects(p,hp);
        // Every form of this unit shares one paid promotion, but no stock
        // wargear item and no other promotion is a valid transfer source.
        var origins=new Il2CppStringArray(1L);
        origins[0]=p.Id;
        var modelFaction=Faction.SpaceMarine;
        var model=new UpgradeSimulationData(modelFaction,tag,p.Seconds,false,costs,effects) {
            AltersTheStructure=false, ReplacesMember=false, AvailableIfAnyEffectCanExecute=false,
            TransferAfterConversion=true, ExecuteEffectsAfterTransfer=false, ReinstallOnReplace=false,
            PauseUpgradeConditions=new Il2CppReferenceArray<AbstractConditionData>(0L),
            TransferableFromUpgradeIdentifiers=origins,
            InterchangeableUpgradeIdentifiers=new Il2CppStringArray(0L),
            RevertEffects=new Il2CppReferenceArray<AbstractActionConfigData>(0L)
        };
        model._skirmishOverrides ??= new SkirmishOverrideCollection();
        Check(model.TransferableFromUpgradeIdentifiers[0]==p.Id,"transfer source missing: "+p.Id);
        model.SystemData ??= new Il2CppSystem.Collections.Generic.List<AbstractSystemData>();
        var actual=model.UpgradeCost;
        Check(actual!=null && actual.Length==2 && actual[0].TypeOfResource==ResourceType.Requisition &&
              actual[0].Amount==p.Req && actual[1].TypeOfResource==ResourceType.Power && actual[1].Amount==p.Power &&
              model.UpgradeTime==p.Seconds && !model.Removable && model.SlotTag==tag &&
              model.UpgradeEffects?.Length==effects.Length, "native upgrade creation/readback failed");
        return model;
    }

    private static void RegisterModel(Context c, PromotionRule p, UpgradeSimulationData model)
    {
        c.Undo(() => {
            if(!UpgradeSimulationData.TryGetEntry(p.Id,out var registered) || registered==null)return;
            Check(registered.Pointer==model.Pointer, "simulation data replaced by another mod: "+p.Id);
            model.Unregister();
            Check(!UpgradeSimulationData.HasEntry(p.Id),"could not unregister "+p.Id);
        });
        model.Register(p.Id);
        Check(UpgradeSimulationData.TryGetEntry(p.Id,out var read) && read!=null &&
              read.Pointer==model.Pointer && read.Identifier==p.Id,
              $"registration mismatch requested={p.Id}, actual={read?.Identifier??"<null>"}");
    }

    private static UpgradeSlotSimulationData SlotFor(PromotionRule p,string tag,string unitId,string gate,int index)
    {
        // Keep generated identifiers short enough for the native fixed strings.
        var stage=new HasStructureConditionSimulationData {
            UniqueId=p.Id+"_stage_"+index, StructureIdentifier=gate,
            Amount=1, IncludesAllStructuresPhases=false, Inverse=false, ValidateTargetInstead=false
        };
        stage._finishedStructures ??= new Il2CppSystem.Collections.Generic.List<StructureId>();
        var condition=new IsRetreatingConditionSimulationData {
            UniqueId=p.Id+"_station_"+index, Inverse=true
        };
        var conditions=new List<AbstractConditionData>{stage,condition};
        if(p.MinLevel>0)
        {
            var level=new HasVeterancyLevelConditionSimulationData {
                UniqueId=p.Id+"_rank_"+index, Level=p.MinLevel, CheckExactLevel=false,
                Inverse=false, ValidateTargetInstead=false
            };
            Check(level.Level==p.MinLevel && !level.CheckExactLevel && !level.Inverse,"invalid veterancy condition");
            conditions.Add(level);
        }
        var option=new UpgradeOptionSimulationData {
            UpgradeDataIdentifier=p.Id, Conditions=new Il2CppReferenceArray<AbstractConditionData>(conditions.ToArray()),
            OwnerIdentifier=unitId
        };
        var slot=new UpgradeSlotSimulationData {
            SlotTag=tag, SlotType=UpgradeSlotType.Single, PreInstalledUpgradeIdentifier="",
            IgnoreUpgradeActions=false,
            AvailableUpgradeOptions=new Il2CppSystem.Collections.Generic.List<UpgradeOptionSimulationData>()
        };
        slot.AvailableUpgradeOptions.Add(option);
        Check(stage.StructureIdentifier==gate && stage.Amount==1 && !stage.IncludesAllStructuresPhases &&
              !stage.Inverse && !stage.ValidateTargetInstead && option.Conditions[0].Pointer==stage.Pointer &&
              option.Conditions[1].Pointer==condition.Pointer && condition.Inverse,"gate readback failed: "+unitId);
        return slot;
    }

    private static UpgradeSlotsSimulationData? FindSlots(UnitSimulationData unit)
    {
        var systems=unit.SystemData;
        if(systems==null || systems.Count>512)throw new InvalidOperationException("missing unit system list");
        UpgradeSlotsSimulationData? found=null;
        for(int i=0;i<systems.Count;i++)
        {
            var candidate=systems[i]?.TryCast<UpgradeSlotsSimulationData>();
            if(candidate==null)continue;
            Check(found==null,"ambiguous slot owners for "+unit.Identifier);
            found=candidate;
        }
        var has=UpgradeSlotsSimulationData.TryGetFirstEntry(unit.Identifier,out var stored);
        Check(has==(found!=null) && (!has || stored?.Pointer==found!.Pointer),
              "different unit/slot registry owners for "+unit.Identifier);
        if(found!=null)
        {
            Check(found.OwnerIdentifier==unit.Identifier,
                  "shared slot owner: "+unit.Identifier);
            Check((found.UpgradeSlots?.Length??0)<32,"unexpected slot count");
        }
        return found;
    }

}
