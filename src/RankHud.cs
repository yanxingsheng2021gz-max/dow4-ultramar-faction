using System;
using System.Threading;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UObject=UnityEngine.Object;

namespace Ultramar;

internal sealed partial class RankPanel
{
    private static Hud? hud;
    private bool hudUnavailable;

    // Leave all keyboard bindings to the game. Both UI paths require a
    // deliberate mouse press and release on the same squad's button.
    static partial void RefreshHud(RankPanel? p)
    {
        if(p==null){if(hud!=null)ReleaseHud();return;}
        p.nativeVisible=false;
        try
        {
            if(hud!=null && (hud.Owner!=p || hud.Root==null))ReleaseHud();
            var row=p.shown;
            if(row==null || !p.InSession())
            {
                hud?.Hide();
                return;
            }
            if(p.hudUnavailable)return;
            if(EventSystem.current==null || Mouse.current==null){hud?.Hide();return;}
            if(hud==null)
            {
                hud=new Hud(p);
                hud.Build(row);
            }
            hud.Show(row);
            p.nativeVisible=true;
        }
        catch(Exception e)
        {
            p.hudUnavailable=true;
            ReleaseHud();
            p.Once("hud-error","native HUD failed, switching to GUI.Box: "+e.GetBaseException());
        }
    }

    static partial void ReleaseHud()
    {
        var prev=hud;
        hud=null;
        try
        {
            if(prev?.Root!=null){prev.Root.SetActive(false);UObject.Destroy(prev.Root);}
        }
        catch(Exception) { /* Unity may already have released the scene. */ }
        finally{prev?.ReleaseFace();}
    }

    private sealed class Hud
    {
        private const int TooltipWidth=348;
        internal readonly RankPanel Owner;
        internal GameObject Root=null!;
        private RectTransform panel=null!;
        private Image plate=null!,rim=null!,inlay=null!,jewel=null!;
        private readonly Image[] insignia=new Image[10];
        private (State Status,bool Hover,bool Pressed,bool Second)? colours;
        private GameObject tip=null!,ribbon=null!;
        private RectTransform hint=null!;
        private Text title=null!,price=null!,caption=null!,effects=null!,piercing=null!,tier=null!;
        private Button button=null!;
        private Row? displayed;
        private bool? displayedChinese;
        private Font? latin;
        private Row? down;
        private Dock previous;
        private bool open;
        private bool hovering;
        internal Hud(RankPanel p){Owner=p;}

        private static GameObject Element(string name,params Il2CppSystem.Type[] types)
        {
            var obj=new GameObject("Ultramar."+name,new Il2CppReferenceArray<Il2CppSystem.Type>(types));
            obj.layer=5;
            return obj;
        }
        private static RectTransform Place(GameObject child,RectTransform parent,float x,float y,float width,float h)
        {
            var rect=child.GetComponent<RectTransform>();
            rect.SetParent(parent,false);
            rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(0,1);
            rect.anchoredPosition=new Vector2(x,-y);
            rect.sizeDelta=new Vector2(width,h);
            return rect;
        }
        private static Text Label(RectTransform parent,string name,Font face,int size,float y,float h,float w,Color ink)
        {
            var cell=Element(name,Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Text>());
            Place(cell,parent,0,y,w,h);
            var text=cell.GetComponent<Text>();
            text.font=face;
            text.fontSize=size;
            text.alignment=TextAnchor.MiddleCenter;
            text.supportRichText=false;
            text.horizontalOverflow=HorizontalWrapMode.Overflow;
            text.verticalOverflow=VerticalWrapMode.Overflow;
            text.raycastTarget=false;
            text.color=ink;
            return text;
        }
        // Flat UI geometry stays crisp at the same scale as the Wargear row.
        // Only the underlying command accepts pointer events.
        private static Image Line(RectTransform parent,string name,float x,float y,float w,float h,Color tint,float angle=0)
        {
            var item=Element(name,Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Image>());
            var r=Place(item,parent,x,y,w,h);
            if(angle!=0)
            {
                r.pivot=new Vector2(.5f,.5f);
                r.anchoredPosition=new Vector2(x+w/2,-y-h/2);
                r.localEulerAngles=new Vector3(0,0,angle);
            }
            var image=item.GetComponent<Image>();
            image.raycastTarget=false;
            image.color=tint;
            return image;
        }
        private void Insignia()
        {
            var shadow=new Color(.012f,.021f,.036f,1);
            var metal=new Color(.64f,.48f,.24f,1);
            inlay=Line(panel,"Enamel",4,4,82,25,shadow);
            Line(panel,"Lip",4,4,82,1,new Color(1,.97f,.78f,.4f));
            Line(panel,"Foot",3,55,84,2,shadow);
            Line(panel,"Rule",19,29,52,1,new Color(.82f,.67f,.42f,.55f));
            for(int i=0;i<2;i++)
            {
                int s=i==0?1:-1;
                for(int k=0;k<2;k++)
                    insignia[2*i+k]=Line(panel,"Rank"+i+k,i==0?29:44,10+7*k,17,3.5f,metal,26*s);
                for(int k=0;k<3;k++)
                    insignia[4+3*i+k]=Line(panel,"Wing"+i+k,i==0?9+k*4:63,12+4*k,18-k*4,2.4f,metal);
                Line(panel,"Edge"+i,i==0?4:85,6,1,47,new Color(.86f,.68f,.33f,.48f));
                Line(panel,"Stud"+i,i==0?6:81,50,3,3,metal,45);
            }
            jewel=Line(panel,"Gem",43,23,4,4,new Color(.81f,.13f,.07f,1),45);
        }
        private void Tint(Row row,bool over,bool pressed)
        {
            bool second=row.Rule.Requires!="";
            var status=row.Status;
            if(colours==(status,over,pressed,second))return;
            colours=(status,over,pressed,second);
            bool earned=status==State.Installed;
            bool ready=status==State.Ready;
            bool busy=status is State.Training or State.Pending or State.Checking;
            var gilt=new Color(.97f,.78f,.39f,1);
            var silver=new Color(.83f,.87f,.91f,1);
            var pale=new Color(1,.93f,.69f,1);
            var ink=earned?gilt:ready?(over?pale:gilt):busy?silver:new Color(.56f,.59f,.62f,1);
            rim.color=earned?pale:ready?(over?pale:new Color(.79f,.61f,.33f,1)):
                busy?new Color(.53f,.71f,.84f,1):new Color(.33f,.36f,.38f,1);
            plate.color=earned?new Color(.06f,.11f,.18f,1):ready&&over&&!pressed?
                new Color(.07f,.21f,.37f,1):new Color(.028f,.053f,.09f,1);
            inlay.color=earned?new Color(.13f,.27f,.48f,1):ready&&!pressed?
                (over?new Color(.12f,.39f,.71f,1):new Color(.07f,.22f,.45f,1)):
                busy?new Color(.09f,.21f,.32f,1):new Color(.09f,.115f,.14f,1);
            for(int i=0;i<insignia.Length;i++)
                insignia[i].color=i<4&&earned?pale:ink;
            // Keep the first honour visible as a red gem while tier II is locked.
            jewel.color=earned||second?new Color(1,.23f,.12f,1):busy?silver:ink;
            if(second && !earned && !busy && !ready)
                for(int i=0;i<4;i+=2)insignia[i].color=gilt;
            caption.color=earned?pale:ready||busy?Color.white:
                status==State.Funds?new Color(1,.68f,.50f,1):silver;
        }
        private Font Face(bool zh)
        {
            if(zh && font!=null)return font;
            if(latin==null)latin=Font.CreateDynamicFontFromOSFont("Arial",18);
            if(latin!=null)return latin;
            if(font!=null)return font;
            throw new InvalidOperationException("no suitable runtime font");
        }
        internal void ReleaseFace()
        {
            try{if(latin!=null && latin!=font)UObject.Destroy(latin);}
            catch(Exception){/* Unity may already have released the scene. */}
            latin=null;
        }
        internal void Build(Row row)
        {
            _=Owner.TextFor(row);
            var face=Face(Owner.context.Rules.PreferChinese());
            Root=Element("SquadOrder",Il2CppType.Of<RectTransform>(),Il2CppType.Of<Canvas>(),Il2CppType.Of<GraphicRaycaster>());
            Root.SetActive(false);
            var canvas=Root.GetComponent<Canvas>();
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder=27000;
            var back=Element("Plate",Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Image>());
            panel=Place(back,Root.GetComponent<RectTransform>(),0,0,Dock.W,Dock.H);
            panel.pivot=new Vector2(1,.5f);
            panel.anchorMin=panel.anchorMax=new Vector2(1,0);
            rim=back.GetComponent<Image>();
            rim.raycastTarget=false;
            var cmd=Element("Promote",Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),
                Il2CppType.Of<Image>(),Il2CppType.Of<Button>());
            Place(cmd,panel,2,2,Dock.W-4,Dock.H-4);
            plate=cmd.GetComponent<Image>();
            plate.raycastTarget=true;
            button=cmd.GetComponent<Button>();
            button.targetGraphic=plate;
            button.transition=Selectable.Transition.None;
            button.onClick.AddListener((UnityEngine.Events.UnityAction)(Action)Click);
            Insignia();
            caption=Label(panel,"Action",face,font!=null?18:14,29,26,Dock.W,Color.white);
            tip=Element("Tooltip",Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Image>());
            const int width=TooltipWidth;
            hint=Place(tip,panel,Dock.W-width,-134,width,124);
            var ink=tip.GetComponent<Image>();
            ink.color=new Color(.018f,.033f,.058f,.98f);
            ink.raycastTarget=false;
            var brass=new Color(.81f,.64f,.34f,1);
            Line(hint,"Bar",0,2,width,32,new Color(.058f,.138f,.25f,1));
            Line(hint,"Trim",0,0,width,2,brass);
            Line(hint,"Underline",0,122,width,2,brass);
            Line(hint,"InlayL",12,17,44,2,brass);
            Line(hint,"InlayR",width-56,17,44,2,brass);
            title=Label(hint,"Title",face,18,3,30,width,new Color(1,.87f,.54f,1));
            effects=Label(hint,"Effects",face,font!=null?16:15,35,31,width,Color.white);
            piercing=Label(hint,"Piercing",face,16,63,24,width,new Color(1,.87f,.54f,1));
            price=Label(hint,"Quote",face,15,89,27,width,new Color(.78f,.85f,.94f,1));
            ribbon=Element("Stage",Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Image>());
            var band=Place(ribbon,hint,0,122,width,28);
            var paint=ribbon.GetComponent<Image>();
            paint.raycastTarget=false;
            paint.color=new Color(.058f,.138f,.25f,1);
            tier=Label(band,"Tier",face,font!=null?15:13,0,26,width,new Color(1,.87f,.54f,1));
            Line(band,"StageBase",0,26,width,2,brass);
            ribbon.SetActive(false);
            tip.SetActive(false);
        }
        internal void Hide()
        {
            if(open && Root!=null)Root.SetActive(false);
            if(hovering)tip.SetActive(false);
            hovering=open=false;down=displayed=null;
        }
        internal void Show(Row row)
        {
            if(!open){Root.SetActive(true);open=true;}
            var dock=Owner.Position(row);
            if(previous!=dock)
            {
                panel.anchoredPosition=new Vector2(-dock.Right,dock.Bottom);
                panel.localScale=new Vector3(dock.Scale,dock.Scale,1);
                if(Math.Abs(previous.Right-dock.Right)>3 || Math.Abs(previous.Bottom-dock.Bottom)>3)down=null;
                previous=dock;
            }
            bool wantChinese=Owner.context.Rules.PreferChinese();
            if(displayed!=row || displayedChinese!=wantChinese || title.font==null)
            {
                down=null;
                var copy=Owner.TextFor(row);
                bool zh=wantChinese && font!=null;
                var face=Face(zh);
                if(displayedChinese!=wantChinese || title.font!=face)
                {
                    title.font=price.font=caption.font=effects.font=piercing.font=tier.font=face;
                    effects.fontSize=zh?16:15;
                    tier.fontSize=zh?15:13;
                }
                title.text=copy.Title;
                price.text=copy.Price;
                effects.text=copy.Effects;
                piercing.text=copy.Piercing;
                tier.text=copy.Tier;
                bool staged=copy.Tier!="";
                ribbon.SetActive(staged);
                hint.anchoredPosition=new Vector2(Dock.W-TooltipWidth,staged?160:134);
                bool can=row.Status==State.Ready;
                button.interactable=can;
                caption.text=copy.Caption;
                caption.fontSize=zh?(copy.Caption.Length>=4?15:18):14;
                displayed=row;displayedChinese=wantChinese;
                Owner.Once("gear-hud:"+row.Rule.Id,"Wargear button: "+row.Rule.Id+" / "+row.Status+
                    $" right={dock.Right:F0} bottom={dock.Bottom:F0} font={(zh?"zh":"en")}");
            }
            var mouse=Mouse.current;
            if(mouse==null || !Application.isFocused)
            {
                down=null;
                if(hovering){tip.SetActive(false);hovering=false;}
                Tint(row,false,false);
                return;
            }
            var point=mouse.position.ReadValue();
            bool inside=dock.Hit.Contains(new Vector2(point.x,Screen.height-point.y));
            if(hovering!=inside){hovering=inside;tip.SetActive(inside);}
            if(mouse.leftButton.wasPressedThisFrame)
                down=inside && row.Status==State.Ready ? row : null;
            if(!inside)down=null;
            Tint(row,inside,down!=null && mouse.leftButton.isPressed);
        }
        private void Click()
        {
            var intent=down;
            down=null;
            try
            {
                if(intent!=null && open && intent==displayed && Owner.shown==intent &&
                   ReferenceEquals(hud,this) && Application.isFocused)Owner.Order(intent);
            }
            catch(Exception e){Owner.Once("click","order failed: "+e.GetBaseException().Message);}
        }
    }
}
