using System;

namespace Ultramar;

// Pixel coordinates, measured from the lower left as in RectTransformUtility.
internal readonly record struct StrategyBounds(float Left,float Bottom,float Right,float Top)
{
    internal bool Valid=>float.IsFinite(Left+Bottom+Right+Top) && Right-Left>=8 && Top-Bottom>=8;
    internal bool Usable(int w,int h)=>Valid && Left>=w*.43f && Bottom>=h*.11f && Right<=w+2 && Top<=h*.88f;
    internal bool Intersects(StrategyBounds other,float padding)=>Left<other.Right+padding &&
        Right>other.Left-padding && Bottom<other.Top+padding && Top>other.Bottom-padding;

    internal StrategyBounds Union(StrategyBounds other)=>new(
        Math.Min(Left,other.Left),Math.Min(Bottom,other.Bottom),
        Math.Max(Right,other.Right),Math.Max(Top,other.Top));
}

internal readonly record struct DoctrineDock(float X,float Bottom,float Scale,float MenuOffset)
{
    internal const int Width=146,Height=70,MenuWidth=360,MenuHeight=210;
    internal const int CellWidth=66,CellHeight=62;
    internal bool Covered(StrategyBounds? nativeTip,int popupHeight)
    {
        // A just-opened native tooltip may still be waiting for its first layout.
        if(nativeTip is not {Valid:true} tip)return true;
        float top=Bottom+Height*Scale;
        if(tip.Intersects(new(X,Bottom,X+Width*Scale,top),4*Scale))return true;
        float left=X+MenuOffset*Scale;
        return popupHeight>0 && tip.Intersects(new(left,top,left+MenuWidth*Scale,
            top+(popupHeight+5)*Scale),4*Scale);
    }
    internal static bool Locate(int w,int h,StrategyBounds? native,int nativeCount,out DoctrineDock dock)
    {
        dock=default;
        if(w<800 || h<480 || nativeCount is <0 or >32)return false;
        int extra=(Math.Max(3,nativeCount)-1)/3;
        float scale=Math.Clamp(Math.Min(w/2560f,h/1440f),.60f,3.2f);
        scale=Math.Min(scale,h/(900f+extra*76));
        var row=native.GetValueOrDefault();
        float margin=8*scale, width=Width*scale;
        float high=h-margin-(Height+MenuHeight+6)*scale;
        float x,y;
        if(native!=null && row.Usable(w,h))
        {
            // Keep the area above the native rail available to its tooltips.
            x=row.Left-width-margin;
            y=Math.Min(high,(row.Top+row.Bottom-Height*scale)/2);
        }
        else
        {
            x=w-(114+Math.Max(3,nativeCount)*68)*scale-width-margin;
            y=505*scale;
        }
        if(y<margin || y>high || x<margin || !float.IsFinite(x+y))return false;
        var menuLeft=x+(Width-MenuWidth)*scale;
        if(menuLeft<margin)return false;
        dock=new(x,y,scale,(menuLeft-x)/scale);
        return true;
    }
}

internal enum CodexPage { None,Doctrines,Command }
internal enum CodexAction { None,Devastator,Tactical,Assault,Adaptive,Contempt,Oath,Fortress }

// All policy is independent of Unity focus, geometry and native ability input.
// The checks are repeated immediately before dispatch, not just when rendering.
internal readonly record struct BattleOfficer(int Entity,string? Id)
{
    internal bool Calgar=>Entity>0 && Id=="unit_spm_termcptuniq_default";
    internal bool Tigurius=>Entity>0 && Id=="unit_spm_chflibruniq_default";
    internal bool Ready=>Calgar || Tigurius;
}

internal readonly record struct CodexOptions(bool Doctrines,bool Commands,BattleOfficer Officer,
    DoctrineKind Current,float DoctrineTime,float DualTime,float FirstTime,float SecondTime)
{
    internal bool Shows(CodexPage page)=>page switch{
        CodexPage.Doctrines=>Doctrines,
        CodexPage.Command=>Commands && Officer.Ready,
        _=>false
    };
    internal int Count(CodexPage page)=>!Shows(page)?0:page==CodexPage.Doctrines?3:2;
    internal CodexAction At(CodexPage page,int index)
    {
        if(index<0 || index>=Count(page))return CodexAction.None;
        if(page==CodexPage.Doctrines)return index switch {
            0=>CodexAction.Devastator,1=>CodexAction.Tactical,_=>CodexAction.Assault};
        return Officer.Calgar?(index==0?CodexAction.Adaptive:CodexAction.Contempt)
                               :(index==0?CodexAction.Oath:CodexAction.Fortress);
    }
    internal bool Can(CodexPage page,int index,CodexAction expected,BattleOfficer issuedBy)
    {
        if(expected==CodexAction.None || expected!=At(page,index))return false;
        if(page==CodexPage.Command)
            return issuedBy==Officer && (index==0?FirstTime:SecondTime)<=0 &&
                   (expected!=CodexAction.Adaptive || Doctrines && DualTime<=0);
        return DoctrineTime<=0 && DualTime<=0 && expected!=Doctrine(Current);
    }
    internal static CodexAction Doctrine(DoctrineKind kind)=>kind switch {
        DoctrineKind.Devastator=>CodexAction.Devastator,
        DoctrineKind.Assault=>CodexAction.Assault,
        _=>CodexAction.Tactical
    };
}
