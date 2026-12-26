using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using BepInEx;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using KingArt.Ui.Public.MVVM;
using UnityEngine;
using UnityEngine.UI;
using Card=KingArt.UI.DataBindingItems.InGameHud.UnitCardViewModel;
using Tactic=KingArt.UI.DataBindingItems.InGameHud.Strategem.StratagemSkillViewModel;
using UObject=UnityEngine.Object;

namespace Ultramar;

// The two local Images are leased, never the atlas or the button itself.
// Cooldown, availability, input and selection decorations remain native.
internal static class GuardArtwork
{
    private const string Blade="unit_spm_bladeguard_default";
    private const string CardKey="UnitCardSpriteAtlas$$Icon_UnitCard_SPM_DA_BladeGuard";
    private const string Square="Square_UnitCard_SPM_DA_BladeGuard",Tall="Icon_UnitCard_SPM_DA_BladeGuard";
    private const string Stock="Icon_strat_spm_reinforce_terminator";
    private static bool Supports(bool square,string? key)=>square?
        key is MacraggeGuard.GuardIcon or MacraggeGuard.OriginalIcon or Square or Stock:key is CardKey or Tall;
    private static Session? active;
    private static readonly ConcurrentQueue<Session> retired=new();
    private static byte[]? buttonBytes,cardBytes;

    internal static void Install(Harmony h,Action<string> log,Action<string> warn)
    {
        try
        {
            var folder=Path.Combine(Paths.PluginPath,"DoW4.ModKit.Packs","Ultramarines");
            var f2=ChapterPortraits.Read(folder,"macragge-f2.png",warn);
            var card=ChapterPortraits.Read(folder,"macragge-card.png",warn);
            if(f2==null && card==null){log("[GuardArtwork] native Bladeguard pictures");return;}
            void Hook(Type t,string name,Type[] args,string method,bool before=false)
            {
                var target=AccessTools.Method(t,name,args)??throw new MissingMethodException(name);
                var callback=new HarmonyMethod(typeof(GuardArtwork),method){priority=Priority.Last};
                h.Patch(target,prefix:before?callback:null,postfix:before?null:callback);
            }
            Hook(typeof(ImageBinding),nameof(ImageBinding.AssignSprite),new[]{typeof(Sprite)},nameof(Assigned));
            Hook(typeof(ImageBinding),nameof(ImageBinding.DeInitialize),Type.EmptyTypes,nameof(Unbound),true);
            if(card!=null)
            {
                Hook(typeof(Card),nameof(Card.Update),new[]{typeof(KingArt.GameCore.Services.UpdateInfo)},nameof(CardUpdated));
                Hook(typeof(Card),nameof(Card.Cleanup),Type.EmptyTypes,nameof(CardGone),true);
            }
            buttonBytes=f2;cardBytes=card;
            log($"[GuardArtwork] optional local files F2={f2!=null}, roster={card!=null}");
        }
        catch(Exception e){warn("[GuardArtwork] native pictures retained: "+e.GetBaseException().Message);}
    }

    internal static void Begin(Context c,int main)
    {
        if(buttonBytes==null && cardBytes==null || main<=0 || c.ChapterHero!="unit_spm_termcptuniq_default" ||
           !c.PrivateStats || c.ChapterSlot<=0 || c.Conquest || c.RollbackFailed || c.Battle._isMultiplayerGame)return;
        var s=new Session(c,main);
        if(Interlocked.CompareExchange(ref active,s,null)!=null)return;
        c.Undo(()=>{if(Interlocked.CompareExchange(ref active,null,s)==s)retired.Enqueue(s);});
    }

    private static Session? Current()
    {
        var s=Volatile.Read(ref active);
        return s!=null && s.Main && !s.Disabled?s:null;
    }

    private static void Assigned(ImageBinding __instance,Sprite __0)
    {
        if(Current() is not { } s || __instance==null)return;
        try
        {
            if(__0==null){s.Clear(__instance);return;}
            string key=__instance._value;
            if(Supports(true,key) || Supports(false,key))
                s.Attached(__instance);
            else s.Clear(__instance);
        }
        catch(Exception e){s.Fail(e);}
    }
    private static void Unbound(ImageBinding __instance)
    {
        if(Current() is not { } s || __instance==null)return;
        try{s.Clear(__instance);}
        catch(Exception e){s.Fail(e);}
    }
    private static void CardUpdated(Card __instance)
    {
        if(Current() is not { } s || __instance==null)return;
        try{s.Observe(__instance);}
        catch(Exception e){s.Fail(e);}
    }
    private static void CardGone(Card __instance)
    {
        if(Current() is not { } s || __instance==null)return;
        try{s.Forget(__instance);}
        catch(Exception e){s.Fail(e);}
    }
    internal static void Tick()
    {
        while(retired.TryPeek(out var old) && old.Main && retired.TryDequeue(out var done))done.Dispose();
        if(Current() is not { } s)return;
        try{s.Step();}
        catch(Exception e){s.Fail(e);}
    }
    internal static void Stop()
    {
        buttonBytes=cardBytes=null;
        var s=Interlocked.Exchange(ref active,null);
        if(s!=null)retired.Enqueue(s);
        Tick();
    }

    internal static Rect Window(bool f2,int w,int h,string digest)
    {
        if(f2 && w==1920 && h==1357 && digest=="79EA557FF13566CFBC57522CACE9877D38B45737C4B6A644B72F768EC6C5FC59")
            return new Rect(775,753,380,380);
        if(!f2 && w==1367 && h==1920 && digest=="19C4587495ED6EA3C6555D62B628BD7FBC48B584E9517EF3C4E7B97BCFC0EE41")
            return new Rect(317,746,496,824);
        float aspect=f2?1f:124f/206f;
        float width=Math.Min(w,h*aspect),height=width/aspect;
        return new Rect((w-width)/2f,(h-height)/2f,width,height);
    }

    private sealed class Tile
    {
        private readonly bool f2;
        private byte[]? source;
        private Sprite? sprite;
        private Texture2D? texture;
        private ImageBinding? binding;
        private Image? image;
        private IntPtr owner,nativePointer;
        private float retry;
        private int searches;
        private bool reported;
        internal Tile(bool square,byte[]? data){f2=square;source=data;}
        internal bool Available=>source!=null || sprite!=null;
        private bool Eligible(ImageBinding b,IntPtr target)
        {
            if(b==null || b.m_CachedPtr==IntPtr.Zero || b.Target?.Pointer!=target ||
               b.PropertyName!=(f2?"Icon":"ImageIcon") || !b.UseSpriteAtlas)return false;
            string k=b._value;
            // Some pooled bindings clear their cached identifier once the
            // atlas is loaded. We still require the exact native sprite below.
            return string.IsNullOrEmpty(k) || Supports(f2,k);
        }
        private void Decode(Sprite original)
        {
            if(source==null)return;
            var bytes=source;
            source=null;
            if(!ChapterPortraits.Dimensions(bytes,out int w,out int h))return;
            var rect=Window(f2,w,h,Convert.ToHexString(SHA256.HashData(bytes)));
            texture=new Texture2D(2,2){hideFlags=HideFlags.HideAndDontSave};
            if(!ImageConversion.LoadImage(texture,new Il2CppStructArray<byte>(bytes),true) ||
                texture.width!=w || texture.height!=h)throw new InvalidDataException("bad local PNG");
            texture.filterMode=FilterMode.Bilinear;
            texture.wrapMode=TextureWrapMode.Clamp;
            var density=ChapterPortraits.Density(rect.width,original.rect.width,original.pixelsPerUnit);
            sprite=Sprite.Create(texture,rect,new Vector2(.5f,.5f),density);
            if(sprite==null)throw new InvalidDataException("empty portrait");
            sprite.hideFlags=HideFlags.HideAndDontSave;
            sprite.name=f2?"Ultramar.Macragge.F2":"Ultramar.Macragge.Card";
        }
        internal void Release()
        {
            if(image!=null && image.m_CachedPtr!=IntPtr.Zero && sprite!=null &&
               image.m_OverrideSprite?.Pointer==sprite.Pointer)image.overrideSprite=null!;
            binding=null;image=null;owner=nativePointer=IntPtr.Zero;retry=0;searches=0;
        }
        internal void Clear(ImageBinding b){if(binding?.Pointer==b.Pointer)Release();}
        internal void Track(ImageBinding b,IntPtr target)
        {
            if(!Available || target==IntPtr.Zero || !Eligible(b,target))return;
            if(binding?.Pointer==b.Pointer && owner==target && image?.Pointer==b.Image?.Pointer)return;
            Release();
            binding=b;image=b.Image;owner=target;
        }
        internal void Display(Context c,IntPtr target,RectTransform? root,int entity)
        {
            if(!Available)return;
            if(target==IntPtr.Zero){Release();return;}
            if(target!=owner || binding!=null && (!Eligible(binding,target) || image?.Pointer!=binding.Image?.Pointer))
            {Release();owner=target;}
            // The binding may have resolved before the private spawn receipt
            // or be pooled from another row. Search this one row, never a scene.
            if(binding==null && root!=null && searches<24 && Time.unscaledTime>=retry)
            {
                searches++;retry=Time.unscaledTime+.25f;
                var items=root.GetComponentsInChildren(Il2CppType.Of<ImageBinding>(),true);
                for(int i=0;i<items.Length && i<48;i++)
                {
                    var b=items[i]?.TryCast<ImageBinding>();
                    if(b!=null && Eligible(b,target)){Track(b,target);break;}
                }
                if(searches==24)c.Warn($"[GuardArtwork] no compatible {(f2?"F2":"roster")} binding, keeping native picture");
            }
            if(image==null || image.m_CachedPtr==IntPtr.Zero || !image.isActiveAndEnabled ||
               image.sprite is not { } native || native.m_CachedPtr==IntPtr.Zero)return;
            if(image.m_OverrideSprite is { } existing &&
               (existing.Pointer!=sprite?.Pointer || nativePointer==native.Pointer))return;
            string actual=native.name;
            if(actual.EndsWith("(Clone)",StringComparison.Ordinal))actual=actual[..^7];
            if(!Supports(f2,actual)){Release();return;}
            if(image.m_OverrideSprite!=null)return;
            if(sprite==null)Decode(native);
            if(sprite==null || image.m_OverrideSprite!=null || !Eligible(binding!,target))return;
            nativePointer=native.Pointer;
            image.overrideSprite=sprite;
            if(!reported && image.m_OverrideSprite?.Pointer==sprite.Pointer)
            {
                reported=true;
                c.Log($"[GuardArtwork] slot={c.ChapterSlot} verified {(f2?"F2":"roster")} entity={entity} source={actual}");
            }
        }
        internal void Dispose()
        {
            Release();
            if(sprite!=null)UObject.Destroy(sprite);
            if(texture!=null)UObject.Destroy(texture);
            sprite=null;texture=null;source=null;
        }
    }

    private sealed class Session
    {
        private readonly Context c;
        private readonly int thread;
        private readonly Tile f2=new(true,buttonBytes),roster=new(false,cardBytes);
        private Card? card;
        private int faults;
        internal bool Disabled;
        internal bool Main=>thread==Environment.CurrentManagedThreadId;
        internal Session(Context context,int main){c=context;thread=main;}
        internal void Fail(Exception e)
        {
            if(++faults<=2)c.Warn("[GuardArtwork] "+e.GetBaseException().Message);
            if(faults>=4 && !Disabled){Disabled=true;Dispose();}
        }
        internal void Clear(ImageBinding b){f2.Clear(b);roster.Clear(b);}
        internal void Forget(Card v)
        {
            if(card?.Pointer==v.Pointer){roster.Release();card=null;}
        }
        private bool Owns(Card v,int id)=>id>0 && v.EntityId==id && (int)v.BattleSlotId==c.ChapterSlot &&
            v.EntityIdentifier==Blade && Supports(false,v.ImageIcon) && c.FirstGuard(id);
        internal void Observe(Card v)
        {
            if(!roster.Available)return;
            int id=MacraggeGuard.CardEntity(c);
            if(id<=0)return;
            if(v.EntityId!=id){Forget(v);return;}
            if(card?.Pointer==v.Pointer)return; // Step rechecks ownership after native callbacks.
            if(Owns(v,id))card=v;
            else Forget(v);
        }
        internal void Attached(ImageBinding b)
        {
            var target=b.Target;
            if(target==null)return;
            if(target.TryCast<Tactic>() is { } skill && MacraggeGuard.ArtButton(c)?.Pointer==skill.Pointer &&
               MacraggeGuard.IsFirstPending(c))f2.Track(b,skill.Pointer);
            else if(target.TryCast<Card>() is { } v && Owns(v,MacraggeGuard.CardEntity(c)))
            {card=v;roster.Track(b,v.Pointer);}
            else Clear(b);
        }
        internal void Step()
        {
            if(!c.PrivateStats || c.Conquest || c.Battle._isMultiplayerGame || c.RollbackFailed)
            {roster.Release();f2.Release();card=null;return;}
            if(f2.Available && MacraggeGuard.IsFirstPending(c) && MacraggeGuard.ArtButton(c) is { } button &&
               Supports(true,button.Icon))
                f2.Display(c,button.Pointer,button.RectTransform,0);
            else f2.Release();
            if(card==null)return;
            int id=MacraggeGuard.CardEntity(c);
            if(!Owns(card,id)){Forget(card);return;}
            roster.Display(c,card.Pointer,card.RectTransform,id);
        }
        internal void Dispose()
        {
            card=null;
            try{f2.Dispose();}catch(Exception e){c.Warn("[GuardArtwork] F2 release: "+e.Message);}
            try{roster.Dispose();}catch(Exception e){c.Warn("[GuardArtwork] roster release: "+e.Message);}
        }
    }
}
