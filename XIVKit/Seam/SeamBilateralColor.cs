using System.Numerics;
using JamsOverlayTool;

namespace JTweaks.Seam;

// Apply one half of a bilateral correction. Call once per side, always using
// the two original textures. Only the RGB offset is feathered; pixel detail
// and the diffuse alpha payload are never averaged with the opposite texture.
public static class SeamBilateralColor
{
    const int PixelLimit=1_000_000;
    const long WorkLimit=64_000_000;

    static bool Valid(Vector2 uv)=>float.IsFinite(uv.X)&&float.IsFinite(uv.Y)&&uv.X>=0&&uv.X<=1&&uv.Y>=0&&uv.Y<=1;
    static bool Valid(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    static Vector3 Rgb(Rgba32 p)=>new(p.R,p.G,p.B);
    static byte Byte(float f)=>(byte)Math.Clamp((int)MathF.Round(f),0,255);

    static Vector3 Sample(PngPixels t,Vector2 uv)
    {
        float x=Math.Clamp(uv.X*t.Width-.5f,0,t.Width-1),y=Math.Clamp(uv.Y*t.Height-.5f,0,t.Height-1);
        int a=(int)x,b=(int)y,c=Math.Min(a+1,t.Width-1),d=Math.Min(b+1,t.Height-1);
        return Vector3.Lerp(Vector3.Lerp(Rgb(t[a,b]),Rgb(t[c,b]),x-a),
            Vector3.Lerp(Rgb(t[a,d]),Rgb(t[c,d]),x-a),y-b);
    }

    public static SeamBlend.Result Apply(PngPixels target,PngPixels reference,SeamModels.Ring ring,bool editFace,float strength,float width,CancellationToken cancel=default)
    {
        if(ring.Points.Length is <8 or >2048||!float.IsFinite(strength)||strength<0||strength>1||
            !float.IsFinite(width)||width<.005f||width>.06f||
            ring.Points.Any(p=>!Valid(p.Face)||!Valid(p.Body)||!Valid(p.FaceSample)||!Valid(p.BodySample)||!Valid(p.Position)))
            throw new InvalidDataException("Invalid bilateral neck colour blend settings.");
        cancel.ThrowIfCancellationRequested();

        Vector2 U(SeamModels.Match p)=>editFace?p.Face:p.Body;
        Vector2 S(SeamModels.Match p)=>editFace?p.FaceSample:p.BodySample;
        Vector2 R(SeamModels.Match p)=>editFace?p.BodySample:p.FaceSample;

        var original=ring.Points.Select(p=>Sample(target,S(p))).ToArray();
        var midpoint=ring.Points.Select((p,i)=>(original[i]+Sample(reference,R(p)))*.5f).ToArray();
        var delta=midpoint.Zip(original,(a,b)=>a-b).ToArray();
        float before=delta.Average(v=>v.Length());
        if(strength==0||before<.001f)return new(before,before,0);

        // A shared/mirrored UV may represent multiple neck vertices. Do not silently
        // choose one side if two required corrections disagree at the same texel.
        int[] group=Enumerable.Range(0,delta.Length).ToArray();
        int Root(int i){while(i!=group[i]){group[i]=group[group[i]];i=group[i];}return i;}
        for(int i=0;i<delta.Length;i++)
        {
            cancel.ThrowIfCancellationRequested();
            for(int j=0;j<i;j++)
            {
                if(Vector2.DistanceSquared(U(ring.Points[i]),U(ring.Points[j]))>=1e-8f)continue;
                if(Vector3.Distance(delta[i],delta[j])>8)
                    throw new InvalidDataException("Mirrored neck UVs require contradictory colour corrections.");
                group[Root(i)]=Root(j);
            }
        }
        var totals=new Vector3[delta.Length];var counts=new int[delta.Length];
        for(int i=0;i<delta.Length;i++){int g=Root(i);totals[g]+=delta[i];counts[g]++;}
        for(int i=0;i<delta.Length;i++){int g=Root(i);delta[i]=totals[g]/counts[g];}

        // Keep only touched pixels, not a full-resolution floating-point RGB map.
        // Each pixel receives the interpolated offset of its closest seam segment.
        var changes=new Dictionary<int,(float Weight,Vector3 Delta,int Anchor)>();
        long work=0;
        void Segment(Vector2 a,Vector2 b,Vector3 da,Vector3 db,int anchor)
        {
            // Physical neighbours on disconnected UV islands must not be joined.
            if(Vector2.Distance(a,b)>(editFace?.32f:.15f))return;
            int x0=Math.Clamp((int)MathF.Floor((MathF.Min(a.X,b.X)-width)*target.Width),0,target.Width-1);
            int x1=Math.Clamp((int)MathF.Ceiling((MathF.Max(a.X,b.X)+width)*target.Width),0,target.Width-1);
            int y0=Math.Clamp((int)MathF.Floor((MathF.Min(a.Y,b.Y)-width)*target.Height),0,target.Height-1);
            int y1=Math.Clamp((int)MathF.Ceiling((MathF.Max(a.Y,b.Y)+width)*target.Height),0,target.Height-1);
            work+=(long)(x1-x0+1)*(y1-y0+1);
            if(work>WorkLimit)throw new InvalidDataException("The selected neck colour blend is too large. Reduce blend width.");
            var v=b-a;float len=v.LengthSquared();
            for(int y=y0;y<=y1;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=x0;x<=x1;x++)
                {
                    var uv=new Vector2((x+.5f)/target.Width,(y+.5f)/target.Height);
                    float t=len>1e-12f?Math.Clamp(Vector2.Dot(uv-a,v)/len,0,1):0;
                    float weight=Math.Clamp(1-Vector2.Distance(uv,a+t*v)/width,0,1);
                    if(weight<=0)continue;
                    weight=weight*weight*(3-2*weight);
                    var d=Vector3.Lerp(da,db,t);
                    int index=y*target.Width+x;
                    if(changes.TryGetValue(index,out var old))
                    {
                        // Reject overlapping, strongly conflicting seam trajectories
                        // before writing anything, rather than editing one island twice.
                        if(weight>.95f&&old.Weight>.95f&&Vector3.Distance(d,old.Delta)>16&&
                            Vector3.Distance(ring.Points[anchor].Position,ring.Points[old.Anchor].Position)>.045f)
                            throw new InvalidDataException("Overlapping neck UVs require contradictory colour corrections.");
                        if(weight<=old.Weight)continue;
                    }
                    changes[index]=(weight,d,anchor);
                    if(changes.Count>PixelLimit)
                        throw new InvalidDataException("The colour correction would affect too much of the skin map. Reduce blend width.");
                }
            }
        }

        for(int i=0;i<delta.Length;i++)
        {
            int j=(i+1)%delta.Length;
            var a=U(ring.Points[i]);var b=U(ring.Points[j]);
            // Extend the constant local offset just inside the chart to the
            // sampled skin point, avoiding padding/wrapped atlas boundaries.
            var sample=S(ring.Points[i]);
            Segment(a,Vector2.Distance(a,sample)<=.02f?sample:a,delta[i],delta[i],i);
            if(Vector3.Distance(ring.Points[i].Position,ring.Points[j].Position)<.045f)
                Segment(a,b,delta[i],delta[j],i);
        }

        int changed=0;
        foreach(var (index,c) in changes)
        {
            cancel.ThrowIfCancellationRequested();
            int x=index%target.Width,y=index/target.Width;
            var old=target[x,y];var rgb=Rgb(old)+c.Weight*strength*c.Delta;
            var next=new Rgba32(Byte(rgb.X),Byte(rgb.Y),Byte(rgb.Z),old.A);
            if(next!=old){target[x,y]=next;changed++;}
        }
        // Both independently rendered sides report their remaining distance
        // to the same original midpoint, rather than to an unmodified texture.
        float after=ring.Points.Select((p,i)=>Vector3.Distance(midpoint[i],Sample(target,S(p)))).Average();
        return new(before,after,changed);
    }
}