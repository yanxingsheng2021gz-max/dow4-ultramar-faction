using System;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UObject=UnityEngine.Object;

namespace Ultramar;

internal static partial class CodexDoctrines
{
    private sealed partial class Bar
    {
        private const int W=DoctrineDock.Width,H=DoctrineDock.Height,M=DoctrineDock.MenuWidth;
        private static readonly Color Night=new(.025f,.029f,.035f,.99f), Iron=new(.13f,.142f,.15f,1),
            Indigo=new(.045f,.126f,.265f,1), Ink=new(.022f,.055f,.108f,1), Blue=new(.085f,.232f,.46f,1),
            Cream=new(.966f,.936f,.848f,1), Brass=new(.681f,.531f,.321f,1), Gold=new(1,.835f,.445f,1),
            Silver=new(.774f,.804f,.854f,1), Ash=new(.544f,.569f,.587f,1), Ruby=new(.75f,.096f,.057f,1);
        private GameObject? root;
        private Font? face;
        private bool hasChinese;
        private RectTransform rail=null!,menu=null!,hint=null!;
        private RectTransform menuBody=null!,west=null!,east=null!,foot=null!;
        private Text heading=null!,summary=null!,tipTitle=null!,tipBody=null!;
        private readonly Cell[] tabs=new Cell[2],rows=new Cell[3];
        private Press? down;
        private bool showing;

        private readonly record struct Press(int Hit,CodexPage Page,CodexAction Action,BattleOfficer Issuer);
        private sealed class Cell
        {
            internal RectTransform Panel=null!;
            internal Button Button=null!;
            internal Image Frame=null!,Face=null!,Light=null!,Band=null!;
            internal Text Title=null!,Status=null!;
            internal Text? Detail;
            internal RectTransform? Symbol;
            internal (bool,bool,bool,bool)? Tint;
        }

        private static GameObject Go(string name,params Il2CppSystem.Type[] types)
        {
            var go=new GameObject("Ultramar.Codex."+name,new Il2CppReferenceArray<Il2CppSystem.Type>(types));
            go.layer=5;
            return go;
        }

        private static RectTransform Place(GameObject go,RectTransform parent,float x,float y,float w,float h)
        {
            var r=go.GetComponent<RectTransform>();
            r.SetParent(parent,false);
            r.anchorMin=r.anchorMax=r.pivot=new Vector2(0,1);
            r.sizeDelta=new Vector2(w,h);
            r.anchoredPosition=new Vector2(x,-y);
            return r;
        }

        private static RectTransform Group(RectTransform parent,string name,float x,float y,float w,float h)=>
            Place(Go(name,Il2CppType.Of<RectTransform>()),parent,x,y,w,h);

        private static Image Line(RectTransform parent,string name,float x,float y,float w,float h,Color color,float angle=0)
        {
            var item=Go(name,Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Image>());
            var r=Place(item,parent,x,y,w,h);
            if(angle!=0)
            {
                r.pivot=new Vector2(.5f,.5f);
                r.anchoredPosition=new Vector2(x+w/2,-y-h/2);
                r.localEulerAngles=new Vector3(0,0,angle);
            }
            var image=item.GetComponent<Image>();
            image.raycastTarget=false;
            image.color=color;
            return image;
        }

        private Text Label(RectTransform parent,string name,float x,float y,float w,float h,int size,
            Color color,TextAnchor align=TextAnchor.MiddleCenter)
        {
            var item=Go(name,Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),Il2CppType.Of<Text>());
            Place(item,parent,x,y,w,h);
            var t=item.GetComponent<Text>();
            t.font=face!;
            t.fontSize=size;
            t.alignment=align;
            t.supportRichText=false;
            t.horizontalOverflow=HorizontalWrapMode.Wrap;
            t.verticalOverflow=VerticalWrapMode.Truncate;
            t.raycastTarget=false;
            t.color=color;
            return t;
        }

        private void FontForHud()
        {
            foreach(var family in new[]{"SimHei","黑体","Microsoft YaHei UI","Microsoft YaHei","微软雅黑","DengXian","SimSun","Arial"})
            {
                try
                {
                    var f=Font.CreateDynamicFontFromOSFont(family,18);
                    if(f==null)continue;
                    hasChinese=f.HasCharacter('教') && f.HasCharacter('条') && f.HasCharacter('挥') && f.HasCharacter('知');
                    if(hasChinese || family=="Arial"){face=f;return;}
                    UObject.Destroy(f);
                }
                catch(Exception){/* Try another installed font. */}
            }
            throw new InvalidOperationException("no usable combat HUD font");
        }

        private static void Book(RectTransform p)
        {
            for(int k=0;k<2;k++)
            {
                float x=k==0?11:34, angle=k==0?-12:12;
                Line(p,"Binding",x-1,8,22,21,Brass,angle);
                Line(p,"Page",x,6,20,20,Cream,angle);
                Line(p,"Ink",x+3,11,13,2.3f,Ink,angle);
                Line(p,"Ink",x+3,16,13,1.5f,Ink,angle);
                Line(p,"Ink",x+4,20,9,1.5f,Ink,angle);
            }
            Line(p,"Spine",31.5f,8,3,23,Brass);
            Line(p,"Seal",29,18,8,8,Ruby,45);
            Line(p,"Seal pin",31.5f,20.5f,3,3,Gold,45);
        }

        private static void Sword(RectTransform p)
        {
            for(int k=0;k<2;k++)
            {
                int direction=k==0?-1:1;
                for(int j=0;j<3;j++)
                {
                    float len=20-4*j;
                    Line(p,"Wing",k==0?29-len:37,9+5*j,len,3.4f,j==0?Gold:Brass,direction*13);
                }
            }
            Line(p,"Blade",30.5f,6,5,17,Cream);
            Line(p,"Fuller",33.3f,6,2.2f,17,Silver);
            Line(p,"Point",31,4,4,4,Cream,45);
            Line(p,"Grip",31.5f,23,3,7,Brass);
            Line(p,"Guard",23,21,20,2.5f,Gold);
            Line(p,"Ruby",30.5f,19.5f,5,5,Ruby,45);
            Line(p,"Pommel",31,29,4,4,Gold,45);
        }

        private Cell Command(RectTransform parent,int hit,int x,int y,int w,int h)
        {
            var go=Go("Order"+hit,Il2CppType.Of<RectTransform>(),Il2CppType.Of<CanvasRenderer>(),
                Il2CppType.Of<Image>(),Il2CppType.Of<Button>());
            var p=Place(go,parent,x,y,w,h);
            var button=go.GetComponent<Button>();
            var frame=go.GetComponent<Image>();
            frame.raycastTarget=true; frame.color=Brass;
            button.targetGraphic=frame;
            button.transition=Selectable.Transition.None;
            var nav=button.navigation;nav.mode=Navigation.Mode.None;button.navigation=nav;
            button.onClick.AddListener((UnityEngine.Events.UnityAction)(Action)(()=>Confirm(hit)));
            Line(p,"Shadow",1,1,w-2,h-2,Night);
            var result=new Cell{
                Panel=p,Button=button,Frame=frame,
                Face=Line(p,"Enamel",2,2,w-4,h-4,Indigo),
                Light=Line(p,"Lip",3,2,w-6,1,Gold),
                Band=Line(p,"Inlay",2,h-4,w-4,2,Brass)
            };
            if(hit<2)
            {
                Line(p,"Caption",2,36,w-4,22,Ink);
                Line(p,"Rule",7,35,w-14,1,Brass);
                for(int i=0;i<2;i++)Line(p,"Stud",i==0?4:w-7,4,3,3,Brass,45);
                result.Symbol=Group(p,"Emblem",0,0,w,35);
                if(hit==0)Book(result.Symbol);else Sword(result.Symbol);
                result.Title=Label(p,"Label",2,35,w-4,24,17,Cream);
                result.Status=Label(p,"Cooldown",2,3,w-4,31,20,Gold);
            }
            else
            {
                result.Title=Label(p,"Command",13,1,205,27,17,Cream,TextAnchor.MiddleLeft);
                result.Status=Label(p,"Timer",218,1,w-231,27,15,Gold,TextAnchor.MiddleRight);
                result.Detail=Label(p,"Effect",13,23,w-26,24,14,Silver,TextAnchor.MiddleLeft);
            }
            return result;
        }

        private RectTransform Surface(string name,int h,bool catchMouse)
        {
            var p=Group(rail,name,0,-h-5,M,h);
            var shadow=Line(p,"Backdrop",0,0,M,h,Night);
            shadow.raycastTarget=catchMouse;
            Line(p,"Top",2,1,M-4,2,Brass);
            Line(p,"Top edge",5,3,M-10,1,Iron);
            var left=Line(p,"Left",1,2,1,h-4,Brass);
            var right=Line(p,"Right",M-2,2,1,h-4,Brass);
            var bottom=Line(p,"Bottom",2,h-3,M-4,2,Brass);
            if(catchMouse)
            {
                menuBody=shadow.rectTransform;
                west=left.rectTransform;
                east=right.rectTransform;
                foot=bottom.rectTransform;
            }
            return p;
        }

        private void Build()
        {
            FontForHud();
            root=Go("Orders",Il2CppType.Of<RectTransform>(),Il2CppType.Of<Canvas>(),Il2CppType.Of<GraphicRaycaster>());
            root.SetActive(false);
            var canvas=root.GetComponent<Canvas>();
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=26500;
            rail=Group(root.GetComponent<RectTransform>(),"Strategy",0,0,W,H);
            rail.anchorMin=rail.anchorMax=new Vector2(0,0);
            Line(rail,"Housing",0,0,W,H,Night).raycastTarget=true;
            Line(rail,"Top",1,1,W-2,1,Brass);
            Line(rail,"Rail",2,H-3,W-4,1,Brass);
            tabs[0]=Command(rail,0,4,4,DoctrineDock.CellWidth,DoctrineDock.CellHeight);
            tabs[1]=Command(rail,1,76,4,DoctrineDock.CellWidth,DoctrineDock.CellHeight);
            menu=Surface("Panel",DoctrineDock.MenuHeight,true);
            heading=Label(menu,"Title",14,4,207,31,18,Gold,TextAnchor.MiddleLeft);
            summary=Label(menu,"Status",221,4,125,31,15,Silver,TextAnchor.MiddleRight);
            for(int i=0;i<3;i++)rows[i]=Command(menu,2+i,8,36+i*55,M-16,51);
            hint=Surface("Hint",88,false);
            tipTitle=Label(hint,"Title",13,4,M-26,31,17,Gold,TextAnchor.MiddleLeft);
            tipBody=Label(hint,"Summary",13,31,M-26,48,15,Cream,TextAnchor.MiddleLeft);
            hint.gameObject.SetActive(false);menu.gameObject.SetActive(false);
        }

        private static void Show(GameObject item,bool visible)
        {
            if(item.activeSelf!=visible)item.SetActive(visible);
        }
        private static void Put(Text t,string text){if(t.text!=text)t.text=text;}

        private static void Tint(Cell c,bool available,bool active,bool hover,bool pressed)
        {
            if(c.Tint==(available,active,hover,pressed))return;
            c.Tint=(available,active,hover,pressed);
            c.Button.interactable=available;
            c.Frame.color=active || hover && available?Gold:available?Brass:Ash;
            c.Light.color=active?Gold:available?Silver:Iron;
            c.Face.color=pressed?Ink:active || hover && available?Blue:available?Indigo:Iron;
            c.Band.color=active?Gold:available?Brass:Ink;
            c.Title.color=active?Gold:available?Cream:Ash;
            c.Status.color=active?Gold:available?Cream:Silver;
        }

        private static string Clock(float sec)=>Mathf.CeilToInt(Math.Max(0f,sec))+"s";
        private string T(string zh,string en)=>chinese?zh:en;

        private string Name(CodexAction action)=>action switch{
            CodexAction.Devastator=>T("毁灭者教条","Devastator"),
            CodexAction.Tactical=>T("战术教条","Tactical"),
            CodexAction.Assault=>T("突击教条","Assault"),
            CodexAction.Adaptive=>T("灵活应变","Adaptive Strategy"),
            CodexAction.Contempt=>T("蔑视之甲","Armour of Contempt"),
            CodexAction.Oath=>T("预知打击","Prescient Strike"),
            CodexAction.Fortress=>T("先知之眼","Master of Prescience"),
            _=>""
        };

        private string Effect(CodexAction a)=>a switch{
            CodexAction.Devastator=>T("远程伤害 +10%，视野 +10%","Ranged damage +10%, sight +10%"),
            CodexAction.Tactical=>T("远近伤害 +6%，视野 +5%","Ranged and melee +6%, sight +5%"),
            CodexAction.Assault=>Owner.DualDoctrineRemaining>0 && Owner.Active==DoctrineKind.Assault?
                T("近战伤害 +18%，双教条期间无视野惩罚","Melee +18%, no sight penalty during dual"):
                T("近战伤害 +18%，视野 -5%","Melee damage +18%, sight -5%"),
            CodexAction.Adaptive=>T("同时激活两种教条，持续 20 秒","Two active doctrines for 20s"),
            CodexAction.Contempt=>T("未合编小队生命上限 +15%，持续 15 秒","Unmerged squads: +15% max HP for 15s"),
            CodexAction.Oath=>T("预判敌袭：远近伤害 +15%，持续 15 秒","Foresight: +15% ranged and melee for 15s"),
            CodexAction.Fortress=>T("预知：视野+25%，圣典冷却加速35%，15秒","Sight +25%, Codex recovery +35% for 15s"),
            _=>""
        };

        private string CommanderTitle()=>options.Officer.Calgar?T("马纽斯·卡尔加","Marneus Calgar"):
            options.Officer.Tigurius?T("提古里乌斯","Tigurius"):T("指挥官未就绪","Commander unavailable");

        private string CommandTimer(CodexAction a,bool active,float left,float cool)
        {
            if(a==CodexAction.Adaptive && !options.Doctrines)return T("教条关闭","Off");
            if(active)return T("生效 ","Active ")+Clock(left);
            if(cool>0)return T("冷却 ","Wait ")+Clock(cool);
            return T("就绪·冷却","Ready · ")+Clock(a switch {
                CodexAction.Adaptive=>CalgarF2CooldownSec,
                CodexAction.Contempt=>CalgarF3CooldownSec,
                CodexAction.Oath=>TiguriusF2CooldownSec,
                _=>TiguriusF3CooldownSec});
        }

        private void Row(int i,int hover)
        {
            var a=options.At(page,i);
            var row=rows[i];
            Show(row.Panel.gameObject,a!=CodexAction.None);
            if(a==CodexAction.None)return;
            bool active;
            string timer;
            if(page==CodexPage.Doctrines)
            {
                active=a==CodexOptions.Doctrine(Owner.Active) || Owner.DualDoctrineRemaining>0 &&
                    Owner.Secondary is { } other && a==CodexOptions.Doctrine(other);
                timer=active?T("生效中","Active"):Owner.DualDoctrineRemaining>0?T("双教条","Dual"):
                    Owner.DoctrineCd>0?Clock(Owner.DoctrineCd):T("可切换","Ready");
            }
            else
            {
                float remaining=a switch{
                    CodexAction.Adaptive=>Owner.DualDoctrineRemaining,
                    CodexAction.Contempt=>Owner.CalgarF3Remaining,
                    CodexAction.Oath=>Owner.TiguriusF2Remaining,
                    _=>Owner.TiguriusF3Remaining};
                active=remaining>0;
                timer=CommandTimer(a,active,remaining,i==0?options.FirstTime:options.SecondTime);
            }
            Put(row.Title,Name(a));Put(row.Status,timer);Put(row.Detail!,Effect(a));
            Tint(row,options.Can(page,i,a,options.Officer),active,hover==i+2,down?.Hit==i+2);
        }

        private void Tab(int i,int hover)
        {
            bool doctrine=i==0;
            var tab=tabs[i];
            bool available=options.Shows(doctrine?CodexPage.Doctrines:CodexPage.Command);
            bool focused=page==(doctrine?CodexPage.Doctrines:CodexPage.Command);
            float left=doctrine?Math.Max(Owner.DoctrineCd,Owner.DualDoctrineRemaining):
                options.Officer.Calgar && !options.Doctrines?options.SecondTime:Math.Min(options.FirstTime,options.SecondTime);
            Put(tab.Title,doctrine?T("教条","Codex"):T("指挥","Orders"));
            bool clock=available && left>0;
            Show(tab.Symbol!.gameObject,!clock);
            Put(tab.Status,clock?Clock(left):"");
            Tint(tab,available,focused,i==hover,down?.Hit==i);
        }

        private const int CommandHeight=155;
        private int PanelHeight=>page==CodexPage.Command?CommandHeight:DoctrineDock.MenuHeight;

        private void Content(int hover)
        {
            bool open=page!=CodexPage.None;
            Show(menu.gameObject,open);
            Show(hint.gameObject,!open && hover is 0 or 1 && nativeTip?.Show!=true);
            if(open)
            {
                bool commands=page==CodexPage.Command;
                int height=PanelHeight;
                if(menu.sizeDelta.y!=height)
                {
                    menu.sizeDelta=new Vector2(M,height);
                    menu.anchoredPosition=new Vector2(dock.MenuOffset,height+5);
                    FitFrame(height);
                }
                Put(heading,commands?CommanderTitle():T("战斗教条","Battle doctrines"));
                Put(summary,commands?T("指挥官战术","Orders"):
                    Owner.DualDoctrineRemaining>0?T("双教条 ","Dual ")+Clock(Owner.DualDoctrineRemaining):
                    Owner.DoctrineCd>0?T("冷却 ","Wait ")+Clock(Owner.DoctrineCd):T("切换冷却 45s","Switch: 45s"));
                for(int i=0;i<3;i++)Row(i,hover);
            }
            else if(hover==0)
            {
                var selected=CodexOptions.Doctrine(options.Current);
                Put(tipTitle,options.Doctrines?Name(selected):T("战斗教条已关闭","Doctrines disabled"));
                Put(tipBody,options.Doctrines?Effect(selected)+"\n"+
                    (Owner.DualDoctrineRemaining>0 && Owner.Secondary is { } other?
                        Name(CodexOptions.Doctrine(other))+" · "+Clock(Owner.DualDoctrineRemaining):
                        T("切换教条冷却 45 秒","Switch cooldown: 45s")):"");
            }
            else if(hover==1)
            {
                Put(tipTitle,!options.Commands?T("指挥官战术已关闭","Commander orders disabled"):
                    options.Officer.Tigurius?T("提古里乌斯 · 预见敌军行动","Tigurius · Read enemy intent"):CommanderTitle());
                Put(tipBody,!options.Commands?"":!options.Officer.Ready?
                    T("需要一位已部署且未倒地的本方指挥官。","Requires a living commander on the battlefield."):
                    Name(options.At(CodexPage.Command,0))+" · "+Name(options.At(CodexPage.Command,1)));
            }
            Tab(0,hover);Tab(1,hover);
        }

        private void FitFrame(int h)
        {
            menuBody.sizeDelta=new Vector2(M,h);
            west.sizeDelta=east.sizeDelta=new Vector2(1,h-4);
            foot.anchoredPosition=new Vector2(2,3-h);
        }

        private int Hit(float x,float y)
        {
            if(y>=4 && y<=66)
            {
                if(x>=4 && x<=70)return 0;
                if(x>=76 && x<=142)return 1;
            }
            if(page==CodexPage.None)return -1;
            x-=dock.MenuOffset;y+=PanelHeight+5;
            if(x<8 || x>M-8 || y<36)return -1;
            for(int i=0;i<options.Count(page);i++)if(y>=36+i*55 && y<=87+i*55)return i+2;
            return -1;
        }

        private void Render(DoctrineDock next)
        {
            if(root==null || face==null)
            {
                Dispose();
                Build();
            }
            if(!showing){root!.SetActive(true);showing=true;}
            chinese=hasChinese && Owner.C.Rules.PreferChinese();
            if(next!=dock)
            {
                if(Math.Abs(next.X-dock.X)>3 || Math.Abs(next.Bottom-dock.Bottom)>3)down=null;
                dock=next;
                rail.anchoredPosition=new Vector2(dock.X,dock.Bottom+H*dock.Scale);
                rail.localScale=new Vector3(dock.Scale,dock.Scale,1);
                menu.anchoredPosition=new Vector2(dock.MenuOffset,PanelHeight+5);
                hint.anchoredPosition=new Vector2(dock.MenuOffset,93);
            }
            var mouse=Mouse.current;
            if(mouse==null){Hide();return;}
            var v=mouse.position.ReadValue();
            int hover=Hit((v.x-dock.X)/dock.Scale,H-(v.y-dock.Bottom)/dock.Scale);
            if(mouse.rightButton.wasPressedThisFrame){page=CodexPage.None;down=null;}
            if(mouse.leftButton.wasPressedThisFrame)
            {
                down=hover<0?null:new Press(hover,page,options.At(page,hover-2),options.Officer);
                if(hover<0)page=CodexPage.None;
            }
            if(down?.Hit!=hover || (!mouse.leftButton.isPressed && !mouse.leftButton.wasReleasedThisFrame))down=null;
            Content(hover);
        }

        private void Confirm(int hit)
        {
            var intent=down;
            down=null;
            try
            {
                if(!showing || intent is not { } press || press.Hit!=hit || press.Page!=page ||
                   Mouse.current?.leftButton.wasReleasedThisFrame!=true || !Read(out var current) ||
                   Overlap(dock,page==CodexPage.None?0:PanelHeight))return;
                if(hit<2)
                {
                    var target=hit==0?CodexPage.Doctrines:CodexPage.Command;
                    if(current.Shows(target) && (hit==0 || current.Officer==press.Issuer))
                        page=page==target?CodexPage.None:target;
                }
                else Submit(hit-2,press.Action,press.Issuer);
            }
            catch(Exception e){Owner.C.Warn("[CodexBar] order skipped: "+e.GetBaseException().Message);}
        }

        private void Hide()
        {
            if(showing && root!=null)root.SetActive(false);
            showing=false;page=CodexPage.None;down=null;
        }

        internal void Dispose()
        {
            try
            {
                Hide();
                if(root!=null)UObject.Destroy(root);
                if(face!=null)UObject.Destroy(face);
            }
            catch(Exception){/* Unity may already have torn down the scene. */}
            root=null;face=null;dock=default;
        }
    }
}
