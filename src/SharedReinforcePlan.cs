using System;

namespace Ultramar;

internal static class ReinforcePlan
{
    internal static bool MatchesPrice(int members,int r,int p,int nr,int np)
    {
        if(members is not (3 or 5))return false;
        bool Normal(int price,int quote)
        {
            if(price==0)return quote==0;
            double native=.75*price/members;
            int expected=(int)Math.Ceiling(native);
            return quote==expected || (native==expected && quote==expected+1);
        }
        return Normal(r,nr)&&Normal(p,np);
    }
    // Only touch complete, vanilla-shaped one-member quotes. Keep healing,
    // free replacements, user discounts and different scenario rates intact.
    internal static bool Try(UnitRule u, int nr, int np, out int req, out int power)
    {
        req=nr;power=np;
        if(u.ReinforceReq<1 || u.ReinforcePower<0 || u.Members is not (3 or 5) ||
           u.Conversion || nr<=0 || np<0 || nr<u.ReinforceReq || np<u.ReinforcePower ||
           (nr==u.ReinforceReq && np==u.ReinforcePower))return false;
        int count = u.Members;
        if(!MatchesPrice(count,u.Req,u.Power,nr,np)&&!MatchesPrice(count,u.BaseReq,u.BasePower,nr,np))return false;
        req=u.ReinforceReq;
        power=u.ReinforcePower;
        return true;
    }
}
