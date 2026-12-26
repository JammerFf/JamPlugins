using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JamsOverlayTool;

namespace JTweaks.Seam;

// Read the bounded LOD0 position/UV/index, normal/tangent, and material-name fields. MDL v5/v6 layout
// documented by Lumina and Penumbra.GameData; no native hooks or hard-coded race/UV tables.
public static class SeamModels
{
    public record Frame(Vector3 Normal,Vector3 Tangent,Vector3 Bitangent);
    public record Vertex(Vector3 Position, Vector2 Uv, Vector2 InteriorUv) { public Vector2 Density { get; init; } public Frame? Basis {get;init;} public Vector2 SecondaryDensity {get;init;} }
    public record Mesh(string Material, Vertex[] Boundary, Vertex[][] Loops);
    public record Match(Vector3 Position, Vector2 Face, Vector2 Body, Vector2 FaceSample, Vector2 BodySample) { public Vector2 FaceDensity { get; init; } public Vector2 BodyDensity { get; init; } public Frame? FaceBasis {get;init;} public Frame? BodyBasis {get;init;} public Vector2 FaceTileDensity {get;init;} }
    public record Ring(Match[] Points, float Gap, bool RaceAdjusted=false);
    static ushort U16(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static uint U32(byte[] b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
    static int I32(byte[] b,int at)=>checked((int)U32(b,at));
    static float F(byte[] b,int at)=>BitConverter.Int32BitsToSingle((int)U32(b,at));
    static float H(byte[] b,int at)=>(float)BitConverter.UInt16BitsToHalf(U16(b,at));
    static void Check(bool valid) {if(!valid)throw new InvalidDataException("Unsupported or invalid neck model layout.");}
    static string Z(byte[] b,int at,int end)
    {
        Check(at>=0&&at<end&&end<=b.Length);int stop=Array.IndexOf(b,(byte)0,at,end-at);
        Check(stop>=at&&stop-at<256);return Encoding.UTF8.GetString(b,at,stop-at);
    }

    // Solve the surface gradients of U and V in world units on one non-degenerate triangle.
    // These are direction-independent frequencies, not image pixel dimensions.
    public static Vector2 UvDensity(Vector3 a,Vector3 b,Vector3 c,Vector2 u,Vector2 v,Vector2 w)
    {
        var e=b-a;var f=c-a;float ee=e.LengthSquared(),ff=f.LengthSquared(),ef=Vector3.Dot(e,f);
        float det=ee*ff-ef*ef;if(!float.IsFinite(det)||det<=1e-16f)return Vector2.Zero;
        var g=(ff*e-ef*f)/det;var h=(ee*f-ef*e)/det;
        var du=v-u;var dv=w-u;
        var value=new Vector2((du.X*g+dv.X*h).Length(),(du.Y*g+dv.Y*h).Length());
        return float.IsFinite(value.X)&&float.IsFinite(value.Y)&&value.X is >.001f and <10000f&&value.Y is >.001f and <10000f?value:Vector2.Zero;
    }

    // Native NByte4 bitangent is stored in [0,1] with W handedness.
    // Reconstruct tangent from B x N, rejecting unsupported/corrupted input.
    public static Frame? MakeFrame(Vector3 normal,Vector3 bitangent,float handedness)
    {
        static bool Valid(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z)&&v.LengthSquared()>.5f&&v.LengthSquared()<1.5f;
        if(!Valid(normal)||!Valid(bitangent)||!float.IsFinite(handedness)||MathF.Abs(handedness)<.8f)return null;
        var n=Vector3.Normalize(normal);var b=bitangent-Vector3.Dot(bitangent,n)*n;
        if(b.LengthSquared()<.5f)return null;
        b=Vector3.Normalize(b);var t=Vector3.Normalize(Vector3.Cross(b,n))*MathF.Sign(handedness);
        return new(n,t,b);
    }

    public static Mesh[] Read(byte[] b)
    {
        Check(b.Length>=68&&b.Length<=64*1024*1024&&U32(b,0) is 0x01000005 or 0x01000006);
        int decl=U16(b,12),vbase=I32(b,16),ibase=I32(b,28),vsize=I32(b,40),isize=I32(b,52);
        Check(decl is >0 and <=512&&b[64] is >=1 and <=3&&vbase>0&&ibase>0&&vsize>0&&isize>0&&
            (long)vbase+vsize<=b.Length&&(long)ibase+isize<=b.Length);
        int sh=68+136*decl;Check(sh+8<=vbase);
        int str=sh+8,end=checked(str+I32(b,sh+4)),mh=end;
        Check(end>=str&&mh+56<=vbase);
        int count=U16(b,mh+4),attrs=U16(b,mh+6),subs=U16(b,mh+8),mats=U16(b,mh+10);
        int lod=checked(mh+56+32*U16(b,mh+24));
        Check(lod+180<=vbase&&count>0&&count<=decl&&mats is >0 and <=64);
        int first=U16(b,lod),num=U16(b,lod+2),mesh=lod+180+((b[mh+27]&16)!=0?120:0);
        int materials=checked(mesh+36*count+4*attrs+20*b[mh+26]+16*subs+12*U16(b,mh+38));
        Check(first+num<=count&&num>0&&materials+4*mats<=vbase);
        var names=new string[mats];
        for(int i=0;i<mats;i++) names[i]=Z(b,checked(str+I32(b,materials+4*i)),end).TrimStart('/').ToLowerInvariant();
        List<Mesh> result=[];
        for(int j=first;j<first+num;j++)
        {
            int m=mesh+36*j,n=U16(b,m),ni=I32(b,m+4),mat=U16(b,m+8),start=I32(b,m+16);
            Check(mat<mats&&n>0&&ni is >0 and <=600000&&ni%3==0&&((long)start+ni)*2<=isize);
            if(!names[mat].EndsWith(".mtrl",StringComparison.Ordinal))continue;
            int pos=-1,uv=-1,normal=-1,bitangent=-1,secondUv=-1;
            for(int i=0;i<17;i++){int e=68+136*j+8*i;if(b[e]==255)break;if(b[e+3]==4&&b[e+4]==1)secondUv=e;if(b[e+4]!=0)continue;
                if(b[e+3]==0)pos=e;if(b[e+3]==4)uv=e;if(b[e+3]==3)normal=e;if(b[e+3]==6)bitangent=e;}
            if(pos<0||uv<0)continue;
            Vector4 ReadAttr(int e,int i)
            {
                int stream=b[e],type=b[e+2],off=b[e+1];Check(stream<3&&stream<(b[m+35]&3));
                int stride=b[m+32+stream],size=type switch{1=>8,2=>12,3=>16,8=>4,13=>4,14=>8,_=>0};
                Check(size>0&&off+size<=stride);
                int p=checked(vbase+I32(b,m+20+4*stream)+stride*i+off);Check(p>=vbase&&p+size<=vbase+vsize);
                return type switch{1=>new(F(b,p),F(b,p+4),0,0),2=>new(F(b,p),F(b,p+4),F(b,p+8),0),
                 3=>new(F(b,p),F(b,p+4),F(b,p+8),F(b,p+12)),8=>new Vector4(b[p],b[p+1],b[p+2],b[p+3])/255f,13=>new(H(b,p),H(b,p+2),0,0),
                 14=>new(H(b,p),H(b,p+2),H(b,p+4),H(b,p+6)),_=>default};
            }
            var p3=new Vector3[n];var uvs=new Vector2[n];var frames=new Frame?[n];bool packedUv2=b[uv+2] is 3 or 14;var uv2=packedUv2||secondUv>=0&&b[secondUv+2] is 1 or 3 or 13 or 14?new Vector2[n]:null;
            bool supportsFrame=normal>=0&&bitangent>=0&&(b[normal+2] is 2 or 3 or 14)&&b[bitangent+2]==8;
            for(int i=0;i<n;i++){var p=ReadAttr(pos,i);var u=ReadAttr(uv,i);
                p3[i]=new(p.X,p.Y,p.Z);uvs[i]=new(u.X,u.Y);if(uv2 is not null){var second=packedUv2?new Vector4(u.Z,u.W,0,0):ReadAttr(secondUv,i);uv2[i]=new(second.X,second.Y);}
                if(supportsFrame)
                {
                    var q=ReadAttr(normal,i);var v=ReadAttr(bitangent,i)*2-Vector4.One;
                    frames[i]=MakeFrame(new(q.X,q.Y,q.Z),new(v.X,v.Y,v.Z),v.W);
                }
                Check(float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z)&&p3[i].LengthSquared()<100&&float.IsFinite(u.X)&&float.IsFinite(u.Y));}
            var edges=new Dictionary<(int,int),int>();var inward=new Vector2[n];var uses=new int[n];var density=new Vector2[n];var densityWeight=new float[n];var density2=new Vector2[n];var densityWeight2=new float[n];
            for(int i=0;i<ni;i+=3)
            {
                int a=U16(b,ibase+2*(start+i)),c=U16(b,ibase+2*(start+i+1)),d=U16(b,ibase+2*(start+i+2));
                Check(a<n&&c<n&&d<n);if(a==c||a==d||c==d)continue;
                void Edge(int x,int y){var key=x<y?(x,y):(y,x);edges[key]=edges.GetValueOrDefault(key)+1;}
                Edge(a,c);Edge(c,d);Edge(d,a);
                var center=(uvs[a]+uvs[c]+uvs[d])/3;
                var metric=UvDensity(p3[a],p3[c],p3[d],uvs[a],uvs[c],uvs[d]);var metric2=uv2 is null?Vector2.Zero:UvDensity(p3[a],p3[c],p3[d],uv2[a],uv2[c],uv2[d]);
                float weight=Vector3.Cross(p3[c]-p3[a],p3[d]-p3[a]).Length();
                foreach(int v in new[]{a,c,d})
                {
                    inward[v]+=center;uses[v]++;
                    if(metric!=Vector2.Zero&&float.IsFinite(weight)&&weight>0){density[v]+=metric*weight;densityWeight[v]+=weight;} if(metric2!=Vector2.Zero&&float.IsFinite(weight)&&weight>0){density2[v]+=metric2*weight;densityWeight2[v]+=weight;}
                }
            }
            Vector2 Wrap(Vector2 a,Vector2 anchor)=>Vector2.Clamp(a-new Vector2(MathF.Floor(anchor.X),MathF.Floor(anchor.Y)),Vector2.Zero,Vector2.One);
            Vertex MakeVertex(int i){var inner=Vector2.Lerp(uvs[i],inward[i]/uses[i],.08f);return new Vertex(p3[i],Wrap(uvs[i],inner),Wrap(inner,inner)){Density=densityWeight[i]>0?density[i]/densityWeight[i]:Vector2.Zero,Basis=frames[i],SecondaryDensity=densityWeight2[i]>0?density2[i]/densityWeight2[i]:Vector2.Zero};}
            var boundary=edges.Where(e=>e.Value==1).SelectMany(e=>new[]{e.Key.Item1,e.Key.Item2}).Distinct()
                .Where(i=>uses[i]>0&&MathF.Abs(uvs[i].X)<=2&&MathF.Abs(uvs[i].Y)<=2)
                .Select(i=>MakeVertex(i)).ToArray();
            // Weld only spatially coincident boundary endpoints, cancelling UV island edges.
            // A real open neck rim remains a closed graph after UV duplicates are removed.
            (int,int,int) Key(int i)=>((int)MathF.Round(p3[i].X*10000),(int)MathF.Round(p3[i].Y*10000),(int)MathF.Round(p3[i].Z*10000));
            var welded=new Dictionary<((int,int,int),(int,int,int)),List<(int,int)>>();
            foreach(var e in edges.Where(e=>e.Value==1))
            {
                var a=Key(e.Key.Item1);var endpoint=Key(e.Key.Item2);if(a==endpoint)continue;
                var key=a.CompareTo(endpoint)<0?(a,endpoint):(endpoint,a);
                if(!welded.TryGetValue(key,out var l))welded[key]=l=[];
                l.Add(e.Key);
            }
            var graph=new Dictionary<(int,int,int),HashSet<(int,int,int)>>();
            var representatives=new Dictionary<(int,int,int),HashSet<int>>();
            foreach(var e in welded.Where(e=>e.Value.Count==1))
            {
                var (a,endpoint)=e.Key;
                if(!graph.TryGetValue(a,out var aa))graph[a]=aa=[];aa.Add(endpoint);
                if(!graph.TryGetValue(endpoint,out var bb))graph[endpoint]=bb=[];bb.Add(a);
                var (i,other)=e.Value[0];
                foreach(int v in new[]{i,other}){var k=Key(v);if(!representatives.TryGetValue(k,out var r))representatives[k]=r=[];r.Add(v);}
            }
            var visited=new HashSet<(int,int,int)>();var loops=new List<Vertex[]>();
            foreach(var startPoint in graph.Keys)
            {
                if(visited.Contains(startPoint))continue;
                var queue=new Queue<(int,int,int)>();queue.Enqueue(startPoint);visited.Add(startPoint);
                var group=new List<(int,int,int)>();bool closed=true;
                while(queue.TryDequeue(out var point))
                {
                    group.Add(point);if(graph[point].Count!=2)closed=false;
                    foreach(var next in graph[point])if(visited.Add(next))queue.Enqueue(next);
                }
                if(!closed||group.Count is <8 or >512)continue;
                var loop=group.SelectMany(k=>representatives[k]).Distinct().Where(i=>uses[i]>0)
                    .Select(i=>MakeVertex(i)).ToArray();
                if(loop.Length>0)loops.Add(loop);
            }
            if(boundary.Length>0)result.Add(new(names[mat],boundary,loops.ToArray()));
        }
        return result.ToArray();
    }

    // Only matched boundary vertices, within 5 mm in unposed model space. Reject small
    // clusters and obvious incompatible geometry rather than stretching skin across a gap.
    public static Ring? FindRing(Vertex[] face,Vertex[] body)
    {
        if(face.Length<8||body.Length<8||face.Length>40000||body.Length>40000)return null;
        const float gap=.005f;
        (int,int,int) Cell(Vector3 p)=>((int)MathF.Floor(p.X/gap),(int)MathF.Floor(p.Y/gap),(int)MathF.Floor(p.Z/gap));
        var bins=new Dictionary<(int,int,int),List<Vertex>>();
        foreach(var v in body){var key=Cell(v.Position);if(!bins.TryGetValue(key,out var l))bins[key]=l=[];l.Add(v);}
        var points=new List<(Match m,float d)>();
        float min=face.Min(v=>v.Position.Y);
        foreach(var f in face.Where(v=>v.Position.Y<=min+.06f))
        {
            var (x,y,z)=Cell(f.Position);Vertex? best=null;float dist=gap*gap;
            for(int i=-1;i<=1;i++)for(int j=-1;j<=1;j++)for(int k=-1;k<=1;k++)
                if(bins.TryGetValue((x+i,y+j,z+k),out var candidates))
                    foreach(var b in candidates){float d=Vector3.DistanceSquared(f.Position,b.Position);if(d<=dist){dist=d;best=b;}}
            if(best is not null)points.Add((new Match(f.Position,f.Uv,best.Uv,f.InteriorUv,best.InteriorUv){FaceDensity=f.Density,BodyDensity=best.Density,FaceBasis=f.Basis,BodyBasis=best.Basis,FaceTileDensity=f.SecondaryDensity},MathF.Sqrt(dist)));
        }
        // Keep full circumference and both UV islands if duplicate vertices are present.
        if(points.Count<8||points.Count>2048)return null;
        if(points.Max(p=>p.m.Position.X)-points.Min(p=>p.m.Position.X)<.035f||
           points.Max(p=>p.m.Position.Z)-points.Min(p=>p.m.Position.Z)<.025f)return null;
        var center=points.Aggregate(Vector3.Zero,(s,p)=>s+p.m.Position)/points.Count;
        var sorted=points.OrderBy(p=>MathF.Atan2(p.m.Position.Z-center.Z,p.m.Position.X-center.X)).ToArray();
        // Reject one-sided matches: a neck ring surrounds its center.
        var angles=sorted.Select(p=>MathF.Atan2(p.m.Position.Z-center.Z,p.m.Position.X-center.X)).ToArray();
        for(int i=0;i<angles.Length;i++)
            if((i==angles.Length-1?angles[0]+2*MathF.PI:angles[i+1])-angles[i]>MathF.PI*.8f)return null;
        return new(sorted.Select(p=>p.m).ToArray(),points.Max(p=>p.d));
    }

    // For race-deformed shared bodies, first find the actual outer body seam against the
    // vanilla face of the body model's base race. Then map that measured ring to the active
    // head's lowest closed neck rim by angular correspondence; never use the inner collar.
    public static Ring? AlignReference(Mesh face,Ring reference)
    {
        if(reference.Points.Length<8)return null;
        var rings=face.Loops.Where(l=>
        {
            float dx=l.Max(v=>v.Position.X)-l.Min(v=>v.Position.X),dz=l.Max(v=>v.Position.Z)-l.Min(v=>v.Position.Z);
            return dx is >.035f and <.23f&&dz is >.025f and <.23f&&MathF.Abs(l.Average(v=>v.Position.X))<.035f;
        }).OrderBy(l=>l.Average(v=>v.Position.Y)).ToArray();
        if(rings.Length==0)return null;
        var a=rings[0];var positions=reference.Points.Select(v=>v.Position).ToArray();
        static Vector3 Center(Vector3[] x)=>new((x.Max(v=>v.X)+x.Min(v=>v.X))/2,x.Average(v=>v.Y),(x.Max(v=>v.Z)+x.Min(v=>v.Z))/2);
        static Vector2 Ext(Vector3[] x)=>new(x.Max(v=>v.X)-x.Min(v=>v.X),x.Max(v=>v.Z)-x.Min(v=>v.Z));
        var apos=a.Select(v=>v.Position).ToArray();var ac=Center(apos);var bc=Center(positions);var ae=Ext(apos);var be=Ext(positions);var ratio=ae/be;
        if(ratio.X is <.65f or >1.5f||ratio.Y is <.65f or >1.5f||MathF.Abs(ac.Y-bc.Y)>.20f)return null;
        static float Angle(Vector3 p,Vector3 c,Vector2 d)=>MathF.Atan2((p.Z-c.Z)/d.Y,(p.X-c.X)/d.X);
        var anglesA=a.Select(v=>(v,angle:Angle(v.Position,ac,ae))).OrderBy(x=>x.angle).ToArray();
        var anglesB=reference.Points.Select(v=>(v,angle:Angle(v.Position,bc,be))).OrderBy(x=>x.angle).ToArray();
        static float Dist(float x,float y)=>MathF.Abs(MathF.Atan2(MathF.Sin(x-y),MathF.Cos(x-y)));
        var matches=new List<Match>();
        foreach(var f in anglesA)
        {
            var closest=anglesB.MinBy(v=>Dist(v.angle,f.angle));if(Dist(closest.angle,f.angle)>.80f)continue;
            matches.Add(new Match(f.v.Position,f.v.Uv,closest.v.Body,f.v.InteriorUv,closest.v.BodySample){FaceDensity=f.v.Density,BodyDensity=closest.v.BodyDensity,FaceBasis=f.v.Basis,BodyBasis=closest.v.BodyBasis,FaceTileDensity=f.v.SecondaryDensity});
        }
        foreach(var q in anglesB)
        {
            var closest=anglesA.MinBy(v=>Dist(v.angle,q.angle));if(Dist(closest.angle,q.angle)>.80f)continue;
            matches.Add(new Match(closest.v.Position,closest.v.Uv,q.v.Body,closest.v.InteriorUv,q.v.BodySample){FaceDensity=closest.v.Density,BodyDensity=q.v.BodyDensity,FaceBasis=closest.v.Basis,BodyBasis=q.v.BodyBasis,FaceTileDensity=closest.v.SecondaryDensity});
        }
        if(matches.Count<Math.Max(a.Length,reference.Points.Length)||matches.Count>2048)return null;
        return new(matches.Distinct().OrderBy(x=>MathF.Atan2(x.Position.Z-ac.Z,x.Position.X-ac.X)).ToArray(),reference.Gap,true);
    }
    // Standard face skin detail uses the packed secondary UV pair; ordinary
    // body skin uses the first. Keep texture correction UVs unchanged.
    public static bool HasFaceTileUv(Ring ring)=>ring.Points.Count(p=>p.FaceTileDensity.X>0&&p.FaceTileDensity.Y>0&&
        p.BodyDensity.X>0&&p.BodyDensity.Y>0)>=4;
    public static Ring PoreRing(Ring ring,bool secondary)=>secondary&&HasFaceTileUv(ring)?
        ring with{Points=ring.Points.Select(p=>p with{FaceDensity=p.FaceTileDensity}).ToArray()}:ring;
    public static bool SafeGamePath(string p,string extension)=>p.Length is >6 and <=240&&p.StartsWith("chara/")&&
        p.EndsWith(extension,StringComparison.Ordinal)&&!p.Contains("..")&&p.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '_' or '-' or '.');
    public static bool IsFaceModel(string p)=>SafeGamePath(p,".mdl")&&p.Contains("/obj/face/")&&p.Contains("/model/");
    public static bool IsBodyModel(string p)=>SafeGamePath(p,".mdl")&&p.EndsWith("_top.mdl")&&(p.Contains("/obj/body/")||p.StartsWith("chara/equipment/"));
}

public static class SeamBlend
{
    public enum Channels { Color, SkinTint, Mask, NormalDetail, Subsurface, BodyTileMask, MatteDiagnostic }
    public record Result(float DifferenceBefore, float EstimatedAfter, int ChangedPixels);
    static byte Byte(float f)=>(byte)Math.Clamp((int)MathF.Round(f),0,255);
    static Vector4 V(Rgba32 p)=>new(p.R,p.G,p.B,p.A);
    static Vector4 Sample(PngPixels p,Vector2 uv)
    {
        float x=Math.Clamp(uv.X*p.Width-.5f,0,p.Width-1),y=Math.Clamp(uv.Y*p.Height-.5f,0,p.Height-1);
        int a=(int)x,b=(int)y,c=Math.Min(a+1,p.Width-1),d=Math.Min(b+1,p.Height-1);
        return Vector4.Lerp(Vector4.Lerp(V(p[a,b]),V(p[c,b]),x-a),Vector4.Lerp(V(p[a,d]),V(p[c,d]),x-a),y-b);
    }
    static Vector4 Select(Vector4 v,Channels c)=>c switch
    {
        Channels.Color=>new(v.X,v.Y,v.Z,0),
        Channels.Mask=>new(v.X,v.Y,0,0),
        Channels.SkinTint=>new(0,0,v.Z,0),
        Channels.NormalDetail=>new(v.X,v.Y,0,0),Channels.Subsurface=>new(0,0,v.Z,0),Channels.BodyTileMask=>new(0,0,0,v.W),Channels.MatteDiagnostic=>new(v.X,v.Y,0,0),
        _=>throw new ArgumentOutOfRangeException(nameof(c))
    };
    static bool Valid(Vector2 uv)=>float.IsFinite(uv.X)&&float.IsFinite(uv.Y)&&uv.X>=0&&uv.X<=1&&uv.Y>=0&&uv.Y<=1;
    public static Result Apply(PngPixels target,PngPixels reference,SeamModels.Ring ring,bool editFace,Channels channels,
        float strength,float width,CancellationToken cancel=default)
        =>ApplyAdjusted(target,reference,ring,editFace,channels,strength,width,0,cancel);
    public static Result ApplyAdjusted(PngPixels target,PngPixels reference,SeamModels.Ring ring,bool editFace,Channels channels,
        float strength,float width,float bias,CancellationToken cancel=default)
    {
        if(ring.Points.Length is <8 or >2048||ring.Points.Any(p=>!Valid(p.Face)||!Valid(p.Body)||!Valid(p.FaceSample)||!Valid(p.BodySample))||!float.IsFinite(strength)||!float.IsFinite(width)||strength<0||strength>1||width<.005f||width>.06f||!float.IsFinite(bias)||MathF.Abs(bias)>64)
            throw new InvalidDataException("Invalid seam blend settings.");
        if(channels==Channels.BodyTileMask&&editFace)throw new InvalidDataException("Never edit the face lip mask when testing body tile response.");
        Vector2 U(SeamModels.Match p)=>editFace?p.Face:p.Body;
        Vector2 S(SeamModels.Match p)=>editFace?p.FaceSample:p.BodySample;
        Vector2 R(SeamModels.Match p)=>editFace?p.BodySample:p.FaceSample;
        var diffs=ring.Points.Select(p=>Select((channels==Channels.BodyTileMask?Vector4.Zero:channels==Channels.MatteDiagnostic?new Vector4(0,255,0,0):Sample(reference,R(p)))-Sample(target,S(p)),channels)).ToArray();
        // Median offset retains high-frequency original detail and avoids copying a tattoo
        // or a single outlier. Normal XY is never copied between different tangent spaces.
        float Med(Func<Vector4,float> f){var a=diffs.Select(f).Order().ToArray();return a[a.Length/2];}
        var delta=new Vector4(Med(x=>x.X),Med(x=>x.Y),Med(x=>x.Z),Med(x=>x.W));
        delta=Vector4.Clamp(delta,new(-96),new(96));
        delta+=channels switch{Channels.Color=>new Vector4(bias,bias,bias,0),Channels.Mask=>new Vector4(0,bias,0,0),_=>Vector4.Zero};
        var weights=new float[checked(target.Width*target.Height)];
        void Segment(Vector2 a,Vector2 b)
        {
            if(Vector2.Distance(a,b)>(editFace?.32f:.15f))return; // UV islands must not be joined across their atlas.
            int x0=Math.Clamp((int)MathF.Floor((MathF.Min(a.X,b.X)-width)*target.Width),0,target.Width-1);
            int x1=Math.Clamp((int)MathF.Ceiling((MathF.Max(a.X,b.X)+width)*target.Width),0,target.Width-1);
            int y0=Math.Clamp((int)MathF.Floor((MathF.Min(a.Y,b.Y)-width)*target.Height),0,target.Height-1);
            int y1=Math.Clamp((int)MathF.Ceiling((MathF.Max(a.Y,b.Y)+width)*target.Height),0,target.Height-1);
            var v=b-a;float len=v.LengthSquared();
            for(int y=y0;y<=y1;y++){cancel.ThrowIfCancellationRequested();for(int x=x0;x<=x1;x++)
            {
                var uv=new Vector2((x+.5f)/target.Width,(y+.5f)/target.Height);
                var q=a+v*(len>0?Math.Clamp(Vector2.Dot(uv-a,v)/len,0,1):0);
                float t=Math.Clamp(1-Vector2.Distance(uv,q)/width,0,1);t=t*t*(3-2*t);
                int index=y*target.Width+x;if(t>weights[index])weights[index]=t;
            }}
        }
        for(int i=0;i<ring.Points.Length;i++)
        {
            var a=ring.Points[i];var b=ring.Points[(i+1)%ring.Points.Length];Segment(U(a),U(a));
            if(Vector3.Distance(a.Position,b.Position)<.045f)Segment(U(a),U(b));
        }
        int changed=0;
        for(int y=0;y<target.Height;y++)
        {
            cancel.ThrowIfCancellationRequested();
            for(int x=0;x<target.Width;x++)
            {
                float w=weights[y*target.Width+x]*strength;if(w<=0)continue;
                var old=target[x,y];var adjust=channels==Channels.NormalDetail
                    ?new Vector4(128-old.R,128-old.G,0,0):channels==Channels.BodyTileMask?new Vector4(0,0,0,-old.A):channels==Channels.MatteDiagnostic?new Vector4(-old.R,255-old.G,0,0):delta;
                var p=V(old)+w*adjust;
                var next=new Rgba32(Byte(p.X),Byte(p.Y),Byte(p.Z),Byte(p.W));
                if(next!=old){target[x,y]=next;changed++;}
            }
        }
        float before=diffs.Average(v=>v.Length());
        float after=ring.Points.Average(p=>Select((channels==Channels.BodyTileMask?Vector4.Zero:channels==Channels.MatteDiagnostic?new Vector4(0,255,0,0):Sample(reference,R(p)))-Sample(target,S(p)),channels).Length());
        return new(before,after,changed);
    }

    public static void Export(IReadOnlyDictionary<string,string> files,string output)
    {
        if(files.Count is <1 or >16||!Path.IsPathFullyQualified(output)||output.StartsWith(@"\\")||
           !output.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase)||File.Exists(output)||new DriveInfo(Path.GetPathRoot(output)!).DriveType==DriveType.Network)throw new IOException("Choose a new local PMP filename.");
        string tmp=Path.Combine(Path.GetDirectoryName(output)!,Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))
            using(var zip=new ZipArchive(fs,ZipArchiveMode.Create))
            {
                var redirects=new Dictionary<string,string>();var entries=new Dictionary<string,string>(StringComparer.Ordinal);int i=0;
                foreach(var (target,source) in files)
                {
                    bool material=SeamModels.SafeGamePath(target,".mtrl")&&(target.Contains("/obj/face/")||target.Contains("/obj/body/"));
                    bool model=SeamModels.IsFaceModel(target)||SeamGeometry.IsConnector(target);if(!material&&!model&&!SeamModels.SafeGamePath(target,".tex"))throw new InvalidDataException("Invalid skin resource path.");
                    if(entries.TryGetValue(source,out var existing)){redirects.Add(target,existing);continue;}
                    string entry=material?$"materials/seam-{i++}.mtrl":model?$"models/seam-{i++}.mdl":$"textures/seam-{i++}.tex";redirects.Add(target,entry);entries.Add(source,entry);
                    using var input=File.OpenRead(source);
                    if(material)
                    {
                        if(input.Length is <28 or >65535)throw new InvalidDataException("Invalid material output.");
                        var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
                        var parsed=SeamMaterial.Parse(bytes);if(parsed is null||(parsed.Pores is null&&(!parsed.IsOrdinarySkinLighting||parsed.Lighting is null)))throw new InvalidDataException("Invalid skin material output.");
                        input.Position=0;
                    }
                    else if(model)
                    {
                        if(input.Length<68||input.Length>64*1024*1024)throw new InvalidDataException("Invalid face model output.");
                        var bytes=new byte[(int)input.Length];input.ReadExactly(bytes);
                        if(SeamModels.Read(bytes).Length==0||SeamGeometry.IsConnector(target)&&!SeamGeometry.VerifyConnector(bytes))
                            throw new InvalidDataException("Invalid repaired face model.");
                        input.Position=0;
                    }
                    else if(input.Length<=80)throw new InvalidDataException("Invalid texture output.");
                    using var dest=zip.CreateEntry(entry,CompressionLevel.Fastest).Open();input.CopyTo(dest);
                }
                void Write<T>(string entry,T content){using var s=zip.CreateEntry(entry).Open();JsonSerializer.Serialize(s,content);}
                Write("meta.json",new{FileVersion=3,Name=Path.GetFileNameWithoutExtension(output),Author="Local edit",Description="Local neck seam correction. Check the original artists' terms before sharing.",Version="1.0",Website="",ModTags=Array.Empty<string>(),Image=""});
                Write("default_mod.json",new{Files=redirects,FileSwaps=new Dictionary<string,string>(),Manipulations=Array.Empty<object>()});
            }
            File.Move(tmp,output,false);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
