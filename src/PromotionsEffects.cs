using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Data;
using KingArt.BattleLib.Data.Actions;

namespace Ultramar;

internal static partial class Promotions
{
    // The private action identifies the intended increment to the native
    // upgrade system. Settlement uses this squad's verified Health component.
    private static IncreaseStatActionConfigSimulationData HealthAction(int baseline,int target)
    {
        Check(baseline>0 && target>baseline && target<=2*baseline,"invalid promotion health increment");
        var action=new IncreaseStatActionConfigSimulationData {
            StatToIncrease=IncreaseStatType.Health,AbsoluteModifier=target-baseline,RelativeModifier=0
        };
        Check(action.StatToIncrease==IncreaseStatType.Health && action.AbsoluteModifier==target-baseline &&
              action.RelativeModifier==0 && action.MultiplicativeModifier is 0f or 1f,
              "unsupported health action");
        return action;
    }

    private static Il2CppReferenceArray<AbstractActionConfigData> BuildEffects(PromotionRule p,int baseline) =>
        new(new AbstractActionConfigData[]{HealthAction(baseline,p.Hp)});
}
