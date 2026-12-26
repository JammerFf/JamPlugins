using System.Numerics;
using JamsOverlayTool;

namespace JTweaks.Seam;

// Match the direction encoded in the normal map, not the raw red/green bytes.
// In particular, mirrored face/body UV islands have different tangent frames.
public static class SeamSurface
{
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    static bool Valid(SeamModels.Frame? f)=>f is not null&&Finite(f.Normal)&&Finite(f.Tangent)&&Finite(f.Bitangent)&&
        MathF.Abs(f.Normal.LengthSquared()-1)<.01f&&MathF.Abs(f.Tangent.LengthSquared()-1)<.01f&&MathF.Abs(f.Bitangent.LengthSquared()-1)<.01f&&
        MathF.Abs(Vector3.Dot(f.Normal,f.Tangent))<.01f&&MathF.Abs(Vector3.Dot(f.Normal,f.Bitangent))<.01f&&MathF.Abs(Vector3.Dot(f.Tangent,f.Bitangent))<.01f;
    static float Dot(SeamModels.Frame a,SeamModels.Frame b)=>Math.Clamp(Vector3.Dot(a.Normal,b.Normal),-1f,1f);
    public static bool Available(SeamModels.Ring ring)=>ring.Points.Length is >=8 and <=2048&&
        ring.Points.All(p=>Valid(p.FaceBasis)&&Valid(p.BodyBasis)&&Dot(p.FaceBasis!,p.BodyBasis!)>=.94f);

    public static float MeshAngle(SeamModels.Ring ring)
    {
        if(!Available(ring))return float.NaN;
        return ring.Points.Max(p=>MathF.Acos(Dot(p.FaceBasis!,p.BodyBasis!))*180/MathF.PI);
    }

    static Vector3 Decode(Vector2 rg)
    {
        var xy=rg/127.5f-Vector2.One;
        if(xy.LengthSquared()>.999f)xy=Vector2.Normalize(xy)*MathF.Sqrt(.999f);
        return new(xy,MathF.Sqrt(Math.Max(0,1-xy.LengthSquared())));
    }

    // Shared race bodies are in bind-pose coordinates for another race.
    // First align the geometric normals, then transfer only the surface tilt.
    // Large discrepancies are rejected instead of forcing geometry to match.
    public static Vector2 Project(Vector2 reference,SeamModels.Frame from,SeamModels.Frame to)
    {
        if(!Valid(from)||!Valid(to)||Dot(from,to)<.94f||!float.IsFinite(reference.X)||!float.IsFinite(reference.Y)||
            reference.X<0||reference.X>255||reference.Y<0||reference.Y>255)
            throw new InvalidDataException("Incompatible neck tangent frames.");
        var r=Decode(reference);var world=from.Tangent*r.X+from.Bitangent*r.Y+from.Normal*r.Z;
        var q=Quaternion.Normalize(new Quaternion(Vector3.Cross(from.Normal,to.Normal),1+Dot(from,to)));
        world=Vector3.Transform(world,q);
        var xy=new Vector2(Vector3.Dot(world,to.Tangent),Vector3.Dot(world,to.Bitangent));
        if(Vector3.Dot(world,to.Normal)<=0||xy.LengthSquared()>1.001f)throw new InvalidDataException("Unsupported neck normal direction.");
        return Vector2.Clamp((xy+Vector2.One)*127.5f,Vector2.Zero,new(255));
    }

    static Vector2 Sample(PngPixels t,Vector2 uv)
    {
        float x=Math.Clamp(uv.X*t.Width-.5f,0,t.Width-1),y=Math.Clamp(uv.Y*t.Height-.5f,0,t.Height-1);
        int a=(int)x,b=(int)y,c=Math.Min(a+1,t.Width-1),d=Math.Min(b+1,t.Height-1);
        Vector2 V(int ix,int iy){var p=t[ix,iy];return new(p.R,p.G);}
        return Vector2.Lerp(Vector2.Lerp(V(a,b),V(c,b),x-a),Vector2.Lerp(V(a,d),V(c,d),x-a),y-b);
    }
    static bool UvValid(Vector2 u)=>float.IsFinite(u.X)&&float.IsFinite(u.Y)&&u.X>=0&&u.X<=1&&u.Y>=0&&u.Y<=1;
    static float Angle(Vector2 a,Vector2 b)=>MathF.Acos(Math.Clamp(Vector3.Dot(Decode(a),Decode(b)),-1,1))*180/MathF.PI;
    static byte Byte(float f)=>(byte)Math.Clamp((int)MathF.Round(f),0,255);

    public static SeamBlend.Result Apply(PngPixels target,PngPixels reference,SeamModels.Ring ring,bool editFace,float strength,float width,CancellationToken cancel=default)
    {
        if(!Available(ring)||!float.IsFinite(strength)||strength<0||strength>1||!float.IsFinite(width)||width<.005f||width>.06f||
            ring.Points.Any(p=>!UvValid(p.Face)||!UvValid(p.Body)||!UvValid(p.FaceSample)||!UvValid(p.BodySample)))
            throw new InvalidDataException("The selected neck does not have compatible shading directions.");
        Vector2 U(SeamModels.Match p)=>editFace?p.Face:p.Body;
        Vector2 S(SeamModels.Match p)=>editFace?p.FaceSample:p.BodySample;
        Vector2 R(SeamModels.Match p)=>editFace?p.BodySample:p.FaceSample;
        var desired=ring.Points.Select(p=>Project(Sample(reference,R(p)),editFace?p.BodyBasis!:p.FaceBasis!,editFace?p.FaceBasis!:p.BodyBasis!)).ToArray();
        var original=ring.Points.Select(p=>Sample(target,S(p))).ToArray();
        var delta=desired.Zip(original,(a,b)=>a-b).ToArray();
        // Reject abrupt, very large changes and conflicting mirrored UV samples.
        if(delta.Any(d=>d.Length()>64))throw new InvalidDataException("The selected shading mismatch is too large for a safe local blend.");
        for(int i=0;i<delta.Length;i++)for(int j=0;j<i;j++)
            if(Vector2.DistanceSquared(U(ring.Points[i]),U(ring.Points[j]))<1e-8f&&Vector2.Distance(delta[i],delta[j])>8)
                throw new InvalidDataException("Mirrored neck UVs require contradictory shading corrections.");
        // Store only touched pixels, not full-resolution float maps. Choose the closest
        // physical seam segment and smooth-fade its spatially varying correction.
        var changes=new Dictionary<int,(float Weight,Vector2 Delta)>();
        void Segment(int i,int j)
        {
            var a=U(ring.Points[i]);var b=U(ring.Points[j]);
            if(Vector2.Distance(a,b)>(editFace?.32f:.15f))return;
            int x0=Math.Clamp((int)MathF.Floor((MathF.Min(a.X,b.X)-width)*target.Width),0,target.Width-1);
            int x1=Math.Clamp((int)MathF.Ceiling((MathF.Max(a.X,b.X)+width)*target.Width),0,target.Width-1);
            int y0=Math.Clamp((int)MathF.Floor((MathF.Min(a.Y,b.Y)-width)*target.Height),0,target.Height-1);
            int y1=Math.Clamp((int)MathF.Ceiling((MathF.Max(a.Y,b.Y)+width)*target.Height),0,target.Height-1);
            var v=b-a;float len=v.LengthSquared();
            for(int y=y0;y<=y1;y++){cancel.ThrowIfCancellationRequested();for(int x=x0;x<=x1;x++)
            {
                var uv=new Vector2((x+.5f)/target.Width,(y+.5f)/target.Height);
                float t=len>1e-12f?Math.Clamp(Vector2.Dot(uv-a,v)/len,0,1):0;
                float w=Math.Clamp(1-Vector2.Distance(uv,a+t*v)/width,0,1);
                if(w<=0)continue;w=w*w*(3-2*w);
                int index=y*target.Width+x;
                if(!changes.TryGetValue(index,out var old)||w>old.Weight)
                    changes[index]=(w,Vector2.Lerp(delta[i],delta[j],t));
                if(changes.Count>1000000)throw new InvalidDataException("The neck shading correction would affect too much of the skin map. Reduce blend width.");
            }}
        }
        for(int i=0;i<delta.Length;i++)
        {
            int j=(i+1)%delta.Length;Segment(i,i);
            if(Vector3.Distance(ring.Points[i].Position,ring.Points[j].Position)<.045f)Segment(i,j);
        }
        int changed=0;
        foreach(var (index,c) in changes)
        {
            cancel.ThrowIfCancellationRequested();
            int x=index%target.Width,y=index/target.Width;var old=target[x,y];
            var rg=Vector2.Clamp(new Vector2(old.R,old.G)+c.Weight*strength*c.Delta,Vector2.Zero,new(255));
            var xy=rg/127.5f-Vector2.One;if(xy.LengthSquared()>.999f)rg=(Vector2.Normalize(xy)*MathF.Sqrt(.999f)+Vector2.One)*127.5f;
            var next=new Rgba32(Byte(rg.X),Byte(rg.Y),old.B,old.A);
            if(next!=old){target[x,y]=next;changed++;}
        }
        float before=desired.Zip(original,Angle).Average();
        float after=ring.Points.Select((p,i)=>Angle(desired[i],Sample(target,S(p)))).Average();
        return new(before,after,changed);
    }
}