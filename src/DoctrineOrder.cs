namespace Ultramar;

internal enum DoctrineKind { Devastator, Tactical, Assault }

// Publish a whole order to the simulation thread, never Unity objects.
internal sealed record DoctrineOrder(float Ranged,float Melee,float Sight,bool Guard)
{
    internal static readonly DoctrineOrder None=new(1,1,1,false);
    internal static DoctrineOrder For(bool enabled,DoctrineKind active,DoctrineKind? second,
        bool guard,bool oath,bool fortress)
    {
        bool Has(DoctrineKind kind)=>enabled && (active==kind || second==kind);
        bool dev=Has(DoctrineKind.Devastator),tac=Has(DoctrineKind.Tactical),ass=Has(DoctrineKind.Assault);
        float both=(tac ? 0.06f : 0)+(oath ? 0.15f : 0);
        return new(1+both+(dev ? 0.10f : 0),1+both+(ass ? 0.18f : 0),
            1+(dev ? 0.10f : 0)+(tac ? 0.05f : 0)+(fortress ? 0.25f : 0)-(ass && second==null ? 0.05f : 0),guard);
    }
}
