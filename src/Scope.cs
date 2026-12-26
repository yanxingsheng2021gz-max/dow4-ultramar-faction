using System;

namespace Ultramar;

// Patch 2 ScenarioModes are flags. Selection is distinct from map capabilities:
// a stock map can support both single-player and multiplayer.
internal static class Scope
{
    internal const int Single=1, Network=2, Campaign=4, Skirmish=8, Crusade=16, LastStand=32;
    internal const int Implicit=unchecked((int)0x80000000);
    internal static bool LocalEvidence(int selected,int supported,bool ticket,bool freshLoad,int localHuman)
    {
        if(localHuman<0 || localHuman>1)return false;
        if(ticket)return true;
        // The live game supplies mode 9 even when both early callbacks use
        // different objects. Never use map names, map size or chapter paint.
        bool single=(selected&Single)!=0;
        bool skirmish=((selected|supported)&Skirmish)!=0;
        return skirmish && (single||freshLoad||localHuman==1);
    }
    internal static bool Allowed(int selected, int supported, bool provenLocal, bool online, bool loaded,
                                 bool replay, bool hasMarines, bool lastStand)
    {
        if(!provenLocal || online || loaded || replay || !hasMarines || lastStand) return false;
        if((selected & ~(Single|Skirmish|Implicit))!=0) return false;
        if((supported&~Implicit)==0 && (selected&(Single|Skirmish))==(Single|Skirmish))return true;
        if((supported & ~(Single|Network|Skirmish|Campaign|LastStand|Crusade|Implicit))!=0 ||
           (supported & (Single|Skirmish))==0 ||
           ((supported & Skirmish)==0 && (supported & (Campaign|LastStand|Crusade))!=0))return false;
        if((selected & Skirmish)!=0) return true;
        return (selected&Single)!=0 && (supported&Skirmish)!=0 &&
               (supported&(Campaign|Crusade|LastStand))==0;
    }

    internal static bool SameSession(int mode, int map, bool online, bool isLastStand) =>
        Allowed(mode,map,true,online,false,false,true,isLastStand);

    internal static bool TryIncome(float rawR, float rawP, int targetR, int targetP, out float req, out float power)
    {
        req=rawR; power=rawP;
        if (targetR is <280 or >375 || targetP is <10 or >20) return false;
        // Match the stock Medium values only. Do not override custom lobby sliders.
        if (rawR==1f && rawP==1f) { req=targetR/310f; power=targetP/15f; return true; }
        if (rawR==310f && rawP==15f) { req=targetR; power=targetP; return true; }
        return false;
    }
}
