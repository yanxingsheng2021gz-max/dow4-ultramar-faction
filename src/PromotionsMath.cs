using System;

namespace Ultramar;

internal static partial class Promotions
{
    internal readonly record struct Boost(float Hp,float Ranged,float Melee);

    internal static string GateId(string gate) => gate switch {
        "BarracksII" => "bdg_spm_production1_s2",
        // Patch 2 ground production lists: 2 has tanks, 3 has Bladeguard
        // and Terminators. Both can train a Redemptor.
        "SanctumII" => "bdg_spm_production3_s2",
        "ArmouryII" => "bdg_spm_production2_s2",
        _ => throw new InvalidOperationException("unsupported building gate "+gate)
    };

    // Increments over unbuffed squad values, not new shared weapon definitions.
    internal static Boost GetBoost(PromotionRule rule,UnitRule unit,int currentHp,float? ranged,float? melee)
    {
        static float Delta(float target,float basis)
        {
            if(!float.IsFinite(target)||!float.IsFinite(basis)||basis<0||target<0)
                throw new ArgumentOutOfRangeException(nameof(target));
            if(target==basis)return 0;
            if(basis<=0)throw new InvalidOperationException("cannot add a missing damage channel");
            float d=target/basis-1f;
            if(!float.IsFinite(d)||d<-.35f||d>1f)
                throw new InvalidOperationException("unsafe promotion scale");
            // A paid promotion never nerfs a channel that was left at stock.
            return MathF.Max(0,d);
        }
        if(!string.Equals(rule.Unit,unit.Id,StringComparison.OrdinalIgnoreCase) ||
           currentHp<=0 || (currentHp!=unit.Hp && currentHp!=unit.BaseHp))
            throw new InvalidOperationException("incorrect squad or unsupported baseline");
        // Partially covered variants can sit between the overhaul and stock
        // channels. Use the smaller uplift rather than stacking both changes.
        return new Boost(Delta(rule.Hp,currentHp),
            Delta(rule.Ranged,ranged??MathF.Max(unit.Ranged,unit.BaseRanged)),
            Delta(rule.Melee,melee??MathF.Max(unit.Melee,unit.BaseMelee)));
    }
}
