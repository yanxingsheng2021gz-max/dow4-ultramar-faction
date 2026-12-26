using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Assets.Code;
using Assets.Code.GameSetup;
using Assets.Code.UI.com.kingart.dow.ui.Party;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.BattleLib.Config;
using KingArt.Ui.Public.MVVM;
using UnityEngine;
using UnityEngine.UI;
using UObject=UnityEngine.Object;
using HeroPicker=Assets.Code.UI.com.kingart.dow.ui.Party.PlayerSlotDropDownViewModel<KingArt.Ui.Public.MVVM.DropDownImageEntry>;

namespace Ultramar;

// The two private lobby cards and the original Marine cards share an atlas.
// Paint the owned dropdown Images only. Never replace sprites in the atlas,
// rewrite a game option, or fire another selection callback.
internal static class ChapterPortraits
{
    private const string Calgar="unit_um_calgar", Tigurius="unit_um_tigurius";
    private const int Limit=6*1024*1024;
    private static Session? active;

    internal static void Install(Harmony h,Action<string> info,Action<string> warn)
    {
        if(active!=null)return;
        try
        {
            var folder=Path.Combine(Paths.PluginPath,"DoW4.ModKit.Packs","Ultramarines");
            var a=Read(folder,"calgar.png",warn);
            var b=Read(folder,"tigurius.png",warn);
            if(a==null && b==null){info("[ChapterPortraits] no local art; native portraits retained");return;}
            var session=new Session(info,warn,a,b);
            var refresh=AccessTools.Method(typeof(PlayerSlotViewModel),nameof(PlayerSlotViewModel.RefreshFactionHeroes),new[]{typeof(bool)});
            var assign=AccessTools.Method(typeof(PlayerSlotViewModel),nameof(PlayerSlotViewModel.AssignGameSetupSlot),new[]{typeof(GameSetupSlot)});
            var slot=AccessTools.Method(typeof(PlayerSlotViewModel),nameof(PlayerSlotViewModel.RefreshSlotProperties),Type.EmptyTypes);
            var others=AccessTools.Method(typeof(PlayerSlotViewModel),nameof(PlayerSlotViewModel.OtherSlotPropertiesChanged),Type.EmptyTypes);
            if(refresh==null || assign==null || slot==null || others==null)throw new MissingMethodException("lobby hero refresh");
            var observer=new HarmonyMethod(typeof(ChapterPortraits),nameof(OnRefresh)){priority=Priority.Last};
            h.Patch(refresh,postfix:observer);
            h.Patch(assign,postfix:observer);
            h.Patch(slot,postfix:observer);
            h.Patch(others,postfix:observer);
            Volatile.Write(ref active,session);
            info($"[ChapterPortraits] local lobby observer armed; Calgar={a!=null}, Tigurius={b!=null}");
        }
        catch(Exception e){warn("[ChapterPortraits] native fallback: "+e.GetBaseException().Message);}
    }

    // Optional, fixed local files only. No paths supplied by a profile or UI.
    internal static byte[]? Read(string folder,string name,Action<string> warn)
    {
        if(name is not ("calgar.png" or "tigurius.png" or "macragge-f2.png" or "macragge-card.png"))return null;
        try
        {
            var file=new FileInfo(Path.Combine(folder,name));
            if(!file.Exists)return null;
            if((file.Attributes&FileAttributes.ReparsePoint)!=0 || file.Length is <45 or >Limit)
                throw new InvalidDataException("expected a small regular file");
            for(var dir=file.Directory;dir!=null;dir=dir.Parent)
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("linked directory");
            using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(stream.Length is <45 or >Limit)throw new InvalidDataException("unexpected file length");
            var bytes=new byte[(int)stream.Length];
            for(int offset=0;offset<bytes.Length;)
            {
                int read=stream.Read(bytes,offset,bytes.Length-offset);
                if(read<=0)throw new EndOfStreamException();
                offset+=read;
            }
            if(!Dimensions(bytes,out _,out _))throw new InvalidDataException("invalid PNG or dimensions");
            return bytes;
        }
        catch(Exception e){warn($"[ChapterPortraits] {name} ignored ({e.GetType().Name})");return null;}
    }

    internal static bool Dimensions(byte[] data,out int w,out int h)
    {
        w=h=0;
        if(data.Length is <45 or >Limit || BinaryPrimitives.ReadUInt64BigEndian(data)!=0x89504E470D0A1A0AUL ||
           BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(8))!=0x0000000D49484452UL)return false;
        w=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16));
        h=BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20));
        return w is >=32 and <=2048 && h is >=32 and <=2048;
    }

    // Unity's sprite origin is the lower left. These two authored windows are
    // valid only for their source images. Never modify or export the textures.
    internal static Rect Window(string key,int w,int h,string digest)
    {
        if(key==Calgar && w==1386 && h==1920 &&
           digest=="B75364AF646AFCA068EEC75B929232AD83780ACB8AF62BB31C33F9A1C9095DA2")
            return new Rect(128,808,1024,1024);
        if(key==Tigurius && w==600 && h==800 &&
           digest=="15EB0798081705C8634B7D4369F5A25BF2E48E651B668890A37BEB512B723741")
            return new Rect(225,412,112,112);
        int edge=Math.Min(w,h);
        return new Rect((w-edge)/2f,(h-edge)/2f,edge,edge);
    }

    internal static float Density(float width,float nativeWidth,float nativeDensity)
    {
        // Keep the native sprite's preferred UI width, not its texel count.
        if(float.IsFinite(nativeWidth) && nativeWidth is >=8 and <=8192 &&
           float.IsFinite(nativeDensity) && nativeDensity is >=1 and <=8192)
            return nativeDensity*(width/nativeWidth);
        return width*(100f/80f);
    }

    private static void OnRefresh(PlayerSlotViewModel __instance)
    {
        var s=Volatile.Read(ref active);
        if(s==null || __instance==null)return;
        try
        {
            if(s.Thread!=0 && s.Thread!=Environment.CurrentManagedThreadId)return;
            if(!__instance.IsLocalPlayerSlot)
            {
                // Editing a neighbouring row may rebuild the local dropdown.
                // This is only a wake-up; the other row is never a paint target.
                s.RequestCheck();
                if(s.View?.Pointer==__instance.Pointer)s.Refresh(false,true);
                return;
            }
            if(s.View!=null && s.View.Pointer!=__instance.Pointer)
            {
                if(Session.Owned(__instance)==null && Session.Owned(s.View)!=null){s.RequestCheck();return;}
                s.Forget();
            }
            s.View=__instance;
            s.RequestCheck();
            s.Refresh(false,true);
        }
        catch(Exception e){s.Note("observer",e);}
    }

    internal static void Tick()
    {
        var s=Volatile.Read(ref active);
        if(s?.View==null)return;
        try{s.Refresh(false);}
        catch(Exception e){s.Note("refresh",e);s.Forget();}
    }

    internal static void Stop()
    {
        var s=Interlocked.Exchange(ref active,null);
        if(s!=null && s.Thread==Environment.CurrentManagedThreadId)s.Dispose();
    }

    private sealed class Card
    {
        internal readonly string Key;
        private byte[]? bytes;
        private Texture2D? texture;
        private readonly Dictionary<float,Sprite> sprites=new();
        private Rect window;
        internal Card(string key,byte[]? source){Key=key;bytes=source;}

        internal Sprite? Resolve(Session session,Sprite? original)
        {
            if(bytes==null)return null;
            try
            {
                if(texture==null)
                {
                    if(!Dimensions(bytes,out int w,out int h))return null;
                    texture=new Texture2D(2,2){hideFlags=HideFlags.HideAndDontSave};
                    if(!ImageConversion.LoadImage(texture,new Il2CppStructArray<byte>(bytes),true) ||
                       texture.width!=w || texture.height!=h)throw new InvalidDataException("PNG decode failed");
                    texture.filterMode=FilterMode.Bilinear;
                    texture.wrapMode=TextureWrapMode.Clamp;
                    window=Window(Key,w,h,Convert.ToHexString(SHA256.HashData(bytes)));
                    session.Note($"{Key} source={w}x{h} window={window.x},{window.y}/{window.width}");
                }
                float density=original==null?Density(window.width,0,0):
                    Density(window.width,original.rect.width,original.pixelsPerUnit);
                if(sprites.TryGetValue(density,out var sprite) && sprite!=null)return sprite;
                if(sprites.Count>=8)return null;
                sprite=Sprite.Create(texture,window,new Vector2(.5f,.5f),density);
                if(sprite==null)throw new InvalidOperationException("sprite unavailable");
                sprites[density]=sprite;
                sprite.hideFlags=HideFlags.HideAndDontSave;
                sprite.name="Ultramar.Lobby."+Key;
                session.Note($"{Key} density={density:F1}");
                return sprite;
            }
            catch(Exception e){session.Note(Key,e);bytes=null;Dispose();return null;}
        }

        internal void Dispose()
        {
            foreach(var sprite in sprites.Values)
                try{if(sprite!=null)UObject.Destroy(sprite);}catch(Exception){}
            sprites.Clear();
            try{if(texture!=null)UObject.Destroy(texture);}catch(Exception){}
            texture=null;
        }
    }

    private sealed class Session
    {
        internal PlayerSlotViewModel? View;
        internal int Thread;
        internal readonly Card[] Cards;
        private readonly Action<string> info,warn;
        private readonly HashSet<string> notices=new();
        private readonly Dictionary<IntPtr,(Image Target,Sprite Applied,Sprite? Echo)> leases=new();
        private readonly List<IntPtr> retire=new();
        private readonly HashSet<IntPtr> current=new();
        private DropdownImageBinding? binding;
        private IntPtr picker,setup;
        private int attempts;
        private float searchAt;
        private float? suspendedAt;
        private bool inspectRow;
        private float nextInspection;
        internal void RequestCheck()=>inspectRow=true;
        private Canvas.WillRenderCanvases? beforeDraw;
        private float lastDraw=-10f,lastStable=-10f;
        private float selectedAt=-10f;
        private int selectedCard=-1;
        private bool running,unavailable;

        internal Session(Action<string> log,Action<string> warning,byte[]? a,byte[]? b)
        {
            info=log;warn=warning;Cards=new[]{new Card(Calgar,a),new Card(Tigurius,b)};
        }

        internal void Note(string key,Exception? error=null)
        {
            if(notices.Count<24 && notices.Add(key))
                (error==null?info:warn)("[ChapterPortraits] "+key+(error==null?"":": "+error.GetBaseException().Message));
        }

        internal static HeroPicker? Owned(PlayerSlotViewModel v)
        {
            if(!V2Status.HeroesReady || V2Status.ActiveBattle!=null || !v.IsLocalPlayerSlot)return null;
            var slot=v.AssignedSetupSlot;
            var service=v.GameSetupService;
            var game=service?.CurrentSetup;
            if(slot==null || !slot.IsOccupiedByLocalPlayer || slot.IsOccupiedByAI || slot.IsFree ||
               slot.Pointer==IntPtr.Zero || service?.LocalSetupSlot?.Pointer!=slot.Pointer ||
               slot.BattleSetup==null || (int)slot.BattleSetup.ChosenFaction!=7 ||
               game==null || game.SetupType!=GameSetupType.Skirmish || game.IsMultiplayer || game.IsRankedGame ||
               v.ActiveSetup?.Pointer!=game.Pointer)return null;
            var table=game.Scenario?.FactionsAvailableHeroes;
            if(table==null || !table.TryGetValue((Faction)7,out var heroes) || heroes==null || heroes.Count!=2 ||
               !(heroes[0]==Calgar && heroes[1]==Tigurius || heroes[0]==Tigurius && heroes[1]==Calgar))return null;
            return v.FactionHeroSetting;
        }

        private static int Identify(DropDownImageEntry? entry)
        {
            if(entry==null)return -1;
            int Match(string? text)
            {
                if(string.IsNullOrWhiteSpace(text))return -1;
                if(text==Calgar || text==Calgar+"_name")return 0;
                if(text==Tigurius || text==Tigurius+"_name")return 1;
                foreach(var titles in new[]{V2Status.ChineseTitles,V2Status.EnglishTitles})
                {
                    if(titles.TryGetValue(Calgar+"_name",out var a) && text==a)return 0;
                    if(titles.TryGetValue(Tigurius+"_name",out var b) && text==b)return 1;
                }
                return -1;
            }
            int owner=Match(entry.Text);
            return owner>=0?owner:Match(entry.TooltipTitle);
        }

        private static bool Linked(DropdownImageBinding? source,HeroPicker owner,PlayerSlotViewModel view)
        {
            if(source==null || !source.isActiveAndEnabled || source.Dropdown==null)return false;
            var target=source.Target;
            if(target?.Pointer==owner.Pointer)return true;
            // A list can be reused by a foreign dropdown. An explicit foreign
            // owner always wins over a coincidentally identical items source.
            return (target==null || target.Pointer==view.Pointer) && owner.AvailableEntries!=null &&
                   source._itemsSourceList?.Pointer==owner.AvailableEntries.Pointer;
        }

        private static DropdownImageBinding? Find(PlayerSlotViewModel v,HeroPicker owner,bool search)
        {
            var type=Il2CppType.Of<DropdownImageBinding>();
            foreach(var root in new[]{owner.RectTransform,v.RectTransform})
            {
                if(root==null)continue;
                var entries=root.GetComponentsInChildren(type,false);
                for(int i=0;i<entries.Length && i<32;i++)
                {
                    var item=entries[i]?.TryCast<DropdownImageBinding>();
                    if(Linked(item,owner,v))return item;
                }
            }
            if(!search)return null;
            // Some UI prefabs bind the dropdown outside this row's rect.
            // The scene query is bounded and only runs after a private refresh.
            var found=UObject.FindObjectsByType(type,FindObjectsInactive.Exclude,FindObjectsSortMode.None);
            for(int i=0;i<found.Length && i<256;i++)
            {
                var item=found[i]?.TryCast<DropdownImageBinding>();
                if(Linked(item,owner,v))return item;
            }
            return null;
        }

        private void BeforeDraw()
        {
            if(Thread!=Environment.CurrentManagedThreadId)return;
            try
            {
                if(Volatile.Read(ref active)!=this){Dispose();return;}
                Refresh(true);
            }
            catch(Exception e){Note("canvas refresh",e);Forget();}
        }

        private void ObserveCanvas()
        {
            if(beforeDraw!=null || unavailable)return;
            try
            {
                Canvas.WillRenderCanvases handler=(Action)BeforeDraw;
                Canvas.add_preWillRenderCanvases(handler);
                beforeDraw=handler;
                Note("local picker pre-render observer active");
            }
            catch(Exception e){unavailable=true;Note("pre-render unavailable; using UI frames",e);}
        }

        internal void Refresh(bool render,bool force=false)
        {
            if(running || View==null)return;
            float now=Time.unscaledTime;
            if(render)lastDraw=now;
            else if(!force && beforeDraw!=null && now-lastDraw<.18f)return;
            running=true;
            try{Step(now);}
            finally{running=false;}
        }

        private void Step(float now)
        {
            if(View==null)return;
            Thread=Environment.CurrentManagedThreadId;
            if(V2Status.ActiveBattle!=null){Forget();return;}
            var owner=Owned(View);
            if(owner==null)
            {
                // Assignment and the scenario hero table are rebuilt in
                // separate callbacks. Release immediately, but give this VM
                // a short window to prove ownership again without a click.
                var game=View.GameSetupService?.CurrentSetup;
                if(View.AssignedSetupSlot?.IsOccupiedByAI==true ||
                   game!=null && (game.SetupType!=GameSetupType.Skirmish || game.IsMultiplayer || game.IsRankedGame) ||
                   suspendedAt is { } since && now-since>=3f){Forget();return;}
                if(suspendedAt==null){Reset();suspendedAt=now;}
                return;
            }
            var currentSetup=View.ActiveSetup.Pointer;
            bool changed=picker!=owner.Pointer || setup!=currentSetup;
            // Conquest may reuse a skirmish lobby VM for its own battle.
            // Recheck on row edits, not via a global lobby Update patch.
            bool inspecting=changed || inspectRow && now>=nextInspection;
            if(inspecting)
            {
                nextInspection=now+.1f;
                if(V2Status.ConquestMode()!=0){Forget();return;}
            }
            if(changed)
            {
                Reset();
                picker=owner.Pointer;
                setup=currentSetup;
                inspectRow=true;
                ObserveCanvas();
            }
            if(suspendedAt!=null){suspendedAt=null;Note("local picker ownership revalidated");}
            var entries=owner.AvailableEntries;
            if(entries==null || entries.Count!=2)
            {
                if(entries?.Count>2 || !Linked(binding,owner,View) || now-lastStable>.12f)Release();
                return;
            }
            int first=Identify(entries[0]),second=Identify(entries[1]);
            if(first<0 || second<0 || first==second){Release();Note("unknown picker pair; keeping native art");return;}
            if(inspecting)
            {
                inspectRow=false;
                // The old component may still be alive during an AI refresh.
                // Prefer the replacement attached to the verified local row.
                var next=Find(View,owner,false);
                if(next!=null && binding?.Pointer!=next.Pointer)
                {
                    if(binding!=null)Note("local dropdown replaced; rebinding portraits");
                    Release();binding=next;attempts=0;searchAt=0;
                    Note("verified local two-card binding");
                }
            }
            if(!Linked(binding,owner,View))
            {
                Release();
                if(binding!=null){binding=null;searchAt=0;attempts=0;}
                if(now<searchAt)return;
                attempts=Math.Min(7,attempts+1);
                // Two scene searches at most per missing binding; never
                // permanently abandon the small local row after an async load.
                searchAt=now+(attempts<3?0f:attempts<=6?.25f:.5f);
                binding=Find(View,owner,attempts is 1 or 5);
                if(binding==null)
                {
                    if(attempts==6)Note("local binding delayed; waiting on the row only");
                    return;
                }
                attempts=0;
                Note("verified local two-card binding");
            }
            var box=binding!.Dropdown;
            if(box.options?.Count!=2)
            {
                if(box.options?.Count>2 || now-lastStable>.12f)Release();
                return;
            }
            lastStable=now;
            current.Clear();
            try
            {
                // The dropdown value and the VM update on different callbacks.
                // Prefer the known private identity; use the index only when
                // the native view has not assigned its selected entry yet.
                var selected=owner.SelectedEntry;
                int choice=Identify(selected);
                if(choice<0)
                {
                    int index=box.value switch {0=>first,1=>second,_=>-1};
                    int hero=-1;
                    if(View.AssignedSetupSlot?.BattleSetup?.ChosenHeroIdentifiers is { Count:1 } chosen)
                        hero=chosen[0] switch {Calgar=>0,Tigurius=>1,_=>-1};
                    if(selected==null)choice=hero>=0?hero:index;
                    // An old SelectedEntry may still reference the disposed
                    // list. Only trust the replacement index with slot proof.
                    else if(hero>=0 && hero==index && selected.Pointer!=entries[0].Pointer &&
                            selected.Pointer!=entries[1].Pointer)choice=hero;
                }
                if(choice>=0){selectedCard=choice;selectedAt=now;}
                else if(selected==null && now-selectedAt<=.12f)choice=selectedCard;
                else selectedCard=-1;
                if(choice is 0 or 1)
                {
                    var card=Cards[choice];
                    Paint(box.captionImage,card,"caption");
                    Paint(box.OpenStateCaptionImage,card,"caption");
                    Paint(box.DisabledStateCaptionImage,card,"caption");
                }
                var items=box.m_Items;
                if(items?.Count==2)
                {
                    Paint(items[0]?.image,Cards[first],"row");
                    Paint(items[1]?.image,Cards[second],"row");
                }
                else if(items?.Count==1 && items[0]?.image is { } partial && leases.ContainsKey(partial.Pointer))
                    current.Add(partial.Pointer);
            }
            finally{Sweep();}
        }

        private void Paint(Image? image,Card card,string where)
        {
            // Pre-paint both caption states, including the currently inactive
            // one. Closing/opening the dropdown swaps them before the next Tick.
            if(image==null || image.Pointer==IntPtr.Zero)return;
            var id=image.Pointer;
            var old=image.m_OverrideSprite;
            Sprite? echo=null;
            if(old!=null)
            {
                if(leases.TryGetValue(id,out var found) && old.Pointer==found.Applied.Pointer)echo=found.Echo;
                else
                {
                    // A native refresh may assign its own atlas sprite twice.
                    // Never replace an independent override owned by another mod.
                    if(image.sprite?.Pointer!=old.Pointer)return;
                    string key=old.name;
                    if(key.EndsWith("(Clone)",StringComparison.Ordinal))key=key[..^7];
                    if(key is not ("Square_UnitCard_SPM_DA_termcptuniq" or "Square_UnitCard_SPM_DA_chflibriuniq"))return;
                    echo=old;
                    Note("recovered native caption after lobby refresh");
                }
            }
            if(card.Resolve(this,image.sprite) is not { } next)return;
            current.Add(id);
            if(old==null || old.Pointer!=next.Pointer)image.overrideSprite=next;
            if(image.m_OverrideSprite?.Pointer!=next.Pointer)return;
            leases[id]=(image,next,echo);
            Note("verified "+where+" "+card.Key);
        }

        private void Sweep()
        {
            retire.Clear();
            foreach(var pair in leases)
            {
                if(current.Contains(pair.Key))continue;
                retire.Add(pair.Key);
                var (target,applied,echo)=pair.Value;
                try
                {
                    if(target!=null && target.m_OverrideSprite?.Pointer==applied.Pointer)
                        target.overrideSprite=echo!=null && target.sprite?.Pointer==echo.Pointer?echo:null!;
                }
                catch(Exception e){Note("released UI element",e);}
            }
            foreach(var id in retire)leases.Remove(id);
        }
        private void Release(){current.Clear();Sweep();selectedCard=-1;selectedAt=-10f;}
        private void Reset(){Release();picker=setup=IntPtr.Zero;binding=null;attempts=0;searchAt=0;lastStable=-10;}
        internal void Forget()
        {
            Reset();View=null;suspendedAt=null;inspectRow=false;nextInspection=0;
            if(beforeDraw==null)return;
            var handler=beforeDraw;
            beforeDraw=null;
            try{Canvas.remove_preWillRenderCanvases(handler);}
            catch(Exception e){Note("detaching pre-render observer",e);}
        }
        internal void Dispose()
        {
            Forget();
            foreach(var card in Cards)card.Dispose();
        }
    }
}
