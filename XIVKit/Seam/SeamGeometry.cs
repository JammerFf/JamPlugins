using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace JTweaks.Seam;

// Native, bounded, in-place geometry updates. No runtime process-memory edits,
// no topology changes, no user-specific constants. Unsupported layouts skip safely.
public static class SeamGeometry
{
    public record RepairResult(byte[] Bytes,int Vertices,float GapBefore,float GapAfter);
    public record RelaxResult(byte[] Bytes,int Vertices,float StretchBefore,float StretchAfter);
    public static bool IsConnector(string path)=>SeamModels.SafeGamePath(path,".mdl")&&Regex.IsMatch(path,@"^chara/human/(c\d{4})/obj/body/(b000[26])/model/\1\2_top\.mdl$",RegexOptions.CultureInvariant);
    static void Check(bool b,string m="Unsupported native neck geometry."){if(!b)throw new InvalidDataException(m);}
    static int U(byte[] b,int o)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o,2));
    static uint UI(byte[] b,int o)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o,4));
    static int I(byte[] b,int o)=>checked((int)UI(b,o));
    static float F(byte[] b,int o)=>BitConverter.Int32BitsToSingle(unchecked((int)UI(b,o)));
    static void Put(byte[] b,int o,float f)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o,4),BitConverter.SingleToInt32Bits(f));
    static bool Finite(Vector2 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y);
    static bool Finite(Vector3 p)=>float.IsFinite(p.X)&&float.IsFinite(p.Y)&&float.IsFinite(p.Z);
    sealed record Attr(int Offset,int Stride,int Type);
    sealed record Native(byte[] Bytes,int Count,int[] Indices,Vector3[] P,Vector3[] N,Vector2[] Uv,Vector2[] Tile,Attr Position,Attr Normal,Attr UV,Attr? Weight,Attr? BoneIndex,string[] BoneNames,bool NeckAttribute);
    static Native Read(byte[] b,bool connector)
    {
        try{
        Check(b.Length is >=68 and <=64*1024*1024&&UI(b,0)==0x01000006&&b[64]==1);
        int decl=U(b,12),vb=I(b,16),ib=I(b,28),vs=I(b,40),ix=I(b,52),sh=68+136*decl,str=sh+8,h=checked(str+I(b,sh+4));
        Check(decl is >0 and <=512&&vb==68+I(b,4)+I(b,8)&&vb+vs<=b.Length&&ib+ix<=b.Length&&h+56<=vb);
        int mc=U(b,h+4),ac=U(b,h+6),sc=U(b,h+8),mcnt=U(b,h+10),bc=U(b,h+12),tc=U(b,h+14),lod=h+56+32*U(b,h+24),mt=lod+180+((b[h+27]&16)!=0?120:0);
        Check(mc>0&&mc<=decl&&mcnt is >0 and <=64&&ac<=32&&bc is >0 and <=512&&tc is >0 and <=512&&mt+36*mc<=vb);
        int attr=mt+36*mc,subs=attr+4*ac+20*b[h+26],materials=subs+16*sc+12*U(b,h+38),bones=materials+4*mcnt,table=bones+4*bc,tableEnd=table+4*tc+2*U(b,h+44);
        Check(tableEnd<=vb);
        string Name(int o){int a=str+I(b,o);Check(a>=str&&a<h);int z=Array.IndexOf(b,(byte)0,a,h-a);Check(z>a&&z-a<256);return Encoding.UTF8.GetString(b,a,z-a);}
        var names=Enumerable.Range(0,mcnt).Select(j=>Name(materials+4*j)).ToArray();var attrs=Enumerable.Range(0,ac).Select(j=>Name(attr+4*j)).ToArray();var boneNames=Enumerable.Range(0,bc).Select(j=>Name(bones+4*j)).ToArray();
        int first=U(b,lod),count=U(b,lod+2);Check(first+count<=mc);
        int jidx=-1;var neckAttribute=Array.IndexOf(attrs,"atr_cn_neck");
        for(int j=first;j<first+count;j++){
            int m=mt+36*j,mat=U(b,m+8);Check(mat<names.Length);int sf=U(b,m+10),sn=U(b,m+12);Check(sf+sn<=sc);
            bool neck=neckAttribute>=0&&sn>0&&Enumerable.Range(sf,sn).All(s=>(UI(b,subs+16*s+8)&(1u<<neckAttribute))!=0);
            bool selected=connector?neck:names[mat].EndsWith("_fac_a.mtrl",StringComparison.OrdinalIgnoreCase);
            if(selected){Check(jidx<0,"Multiple candidate neck meshes.");jidx=j;}
        }
        Check(jidx>=0,connector?"No verified neck connector mesh.":"No unique face skin mesh.");int mo=mt+36*jidx,n=U(b,mo),ni=I(b,mo+4),start=I(b,mo+16);
        Check(n>=8&&n<=(connector?256:20000)&&ni is >0 and <=600000&&ni%3==0&&(long)(start+ni)*2<=ix);
        Attr? Find(int usage){Attr? a=null;for(int e=68+136*jidx;e<68+136*(jidx+1);e+=8){if(b[e]==255)break;if(b[e+3]!=usage||b[e+4]!=0)continue;Check(a is null);int stream=b[e],stride=b[mo+32+stream],type=b[e+2],off=b[e+1];int size=type switch{1=>8,2=>12,3=>16,5 or 8=>4,14=>8,17=>8,_=>0};Check(stream<3&&stream<(b[mo+35]&3)&&size>0&&off+size<=stride);int absolute=vb+I(b,mo+20+4*stream)+off;Check(absolute>=vb&&(long)absolute+(n-1)*stride+size<=vb+vs);a=new(absolute,stride,type);}return a;}
        var pos=Find(0);var norm=Find(3);var uv=Find(4);var weight=Find(1);var bone=Find(2);Check(pos?.Type==2&&norm?.Type==2&&uv?.Type==3);
        Vector3 V(Attr a,int v){int o=a.Offset+a.Stride*v;return new(F(b,o),F(b,o+4),F(b,o+8));}
        var p=new Vector3[n];var normals=new Vector3[n];var primary=new Vector2[n];var tile=new Vector2[n];for(int i=0;i<n;i++){p[i]=V(pos!,i);normals[i]=V(norm!,i);int q=uv!.Offset+i*uv.Stride;primary[i]=new(F(b,q),F(b,q+4));tile[i]=new(F(b,q+8),F(b,q+12));Check(Finite(p[i])&&Finite(normals[i])&&Finite(primary[i])&&Finite(tile[i])&&p[i].LengthSquared()<100);}
        var indices=new int[ni];for(int i=0;i<ni;i++){indices[i]=U(b,ib+2*(start+i));Check(indices[i]<n);}
        int bt=U(b,mo+14);Check(bt<tc);int off=table+4*bt,bs=off+4*U(b,off),bn=U(b,off+2);Check(bn>0&&bn<=256&&bs>=table+tc*4&&bs+2*bn<=tableEnd);var slots=new string[bn];for(int i=0;i<bn;i++){int q=U(b,bs+2*i);Check(q<boneNames.Length);slots[i]=boneNames[q];}
        return new(b,n,indices,p,normals,primary,tile,pos!,norm!,uv!,weight,bone,slots,connector);
        }catch(OverflowException){throw new InvalidDataException("Invalid native geometry offsets.");}catch(ArgumentOutOfRangeException){throw new InvalidDataException("Invalid native geometry offsets.");}catch(IndexOutOfRangeException){throw new InvalidDataException("Invalid native geometry offsets.");}
    }
    static (int Neck,int Spine) Weights(Native m,int j)
    {
        var w=m.Weight;var bi=m.BoneIndex;Check(w is not null&&bi is not null);int n=w!.Type==17?8:4;Check(w.Type is 5 or 8 or 17&&bi!.Type is 5 or 8 or 17&&(bi.Type==17?8:4)==n);
        int neck=0,spine=0;for(int k=0;k<n;k++){int a=m.Bytes[w.Offset+j*w.Stride+k],i=m.Bytes[bi!.Offset+j*bi.Stride+k];if(a==0)continue;Check(i<m.BoneNames.Length);switch(m.BoneNames[i]){case "j_kubi":neck+=a;break;case "j_sebo_c":spine+=a;break;default:throw new InvalidDataException("Neck rim weights use additional bones.");}}
        Check(neck+spine==255);return(neck,spine);
    }
    static int[] RimVertices(Native m,SeamModels.Ring ring,float tolerance)
    {
        var hits=Enumerable.Range(0,m.Count).Where(i=>ring.Points.Any(p=>Vector3.DistanceSquared(p.Position,m.P[i])<=tolerance*tolerance)).ToArray();Check(hits.Length>=8&&hits.Length<=256);return hits;
    }
    public static bool VerifyConnector(byte[] source){try{_ = Read(source,true);return true;}catch(InvalidDataException){return false;}}
    public static RepairResult RepairConnector(byte[] face,byte[] connector,SeamModels.Ring ring)
    {
        Check(!ring.RaceAdjusted,"Connector needs direct same-race coordinates.");var f=Read(face,false);var c=Read(connector,true);Check(c.NeckAttribute);
        var rim=RimVertices(f,ring,.00005f);var output=(byte[])connector.Clone();var changed=new List<(int Connector,int Face)>();float max=0;
        for(int j=0;j<c.Count;j++){int k=rim.MinBy(k=>Vector3.DistanceSquared(c.P[j],f.P[k]));float d=Vector3.Distance(c.P[j],f.P[k]);if(d>.002f)continue;Check(Vector3.Dot(Vector3.Normalize(c.N[j]),Vector3.Normalize(f.N[k]))>.98f&&Weights(c,j)==Weights(f,k),"Connector weights or normals differ from the face.");changed.Add((j,k));max=Math.Max(max,d);}
        Check(changed.Count>=8&&changed.Count<c.Count&&rim.All(k=>changed.Any(j=>Vector3.DistanceSquared(f.P[k],f.P[j.Face])<.0000000025f)),"Connector does not match the entire face rim.");
        // Every edited vertex must be on the actual connector boundary. The remaining
        // geometry, UV, tangent, skinning, attributes and runtime metadata are unchanged.
        var edges=new Dictionary<(int,int),int>();for(int i=0;i<c.Indices.Length;i+=3){int a=c.Indices[i],b=c.Indices[i+1],d=c.Indices[i+2];void Edge(int x,int y){var key=x<y?(x,y):(y,x);edges[key]=edges.GetValueOrDefault(key)+1;}Edge(a,b);Edge(b,d);Edge(d,a);}var boundary=edges.Where(x=>x.Value==1).SelectMany(x=>new[]{x.Key.Item1,x.Key.Item2}).ToHashSet();Check(changed.All(x=>boundary.Contains(x.Connector)),"Matched connector vertices are not a boundary.");
        foreach(var (j,k) in changed){foreach(var (a,p) in new[]{(c.Position,f.P[k]),(c.Normal,f.N[k])}){int o=a.Offset+j*a.Stride;Put(output,o,p.X);Put(output,o+4,p.Y);Put(output,o+8,p.Z);}}
        var r=Read(output,true);for(int i=0;i<c.Indices.Length;i+=3){int a=c.Indices[i],b=c.Indices[i+1],d=c.Indices[i+2];var before=Vector3.Cross(c.P[b]-c.P[a],c.P[d]-c.P[a]);var after=Vector3.Cross(r.P[b]-r.P[a],r.P[d]-r.P[a]);Check(after.LengthSquared()>1e-14f&&Vector3.Dot(before,after)>0,"Connector repair would fold a triangle.");}
        Check(changed.All(x=>r.P[x.Connector]==f.P[x.Face]));return new(output,changed.Count,max,0);
    }
    record Gradient(double A,double B,double C,double D)
    {
        public (double Large,double Small) Singular(){double s=A*A+B*B+C*C+D*D,d=A*D-B*C,disc=Math.Sqrt(Math.Max(0,s*s-4*d*d));double large=Math.Sqrt(Math.Max(0,(s+disc)/2));return(large,large>1e-10?Math.Abs(d)/large:0);}
        public Gradient Orthogonal(double density){double det=A*D-B*C,x=det>=0?A+D:A-D,y=det>=0?C-B:C+B,l=Math.Sqrt(x*x+y*y);if(l<1e-8)return new(density,0,0,density);x*=density/l;y*=density/l;return det>=0?new(x,-y,y,x):new(x,y,y,-x);}
        public Gradient Lerp(Gradient b,double t)=>new(A+(b.A-A)*t,B+(b.B-B)*t,C+(b.C-C)*t,D+(b.D-D)*t);
        public Vector2 Apply(double x,double y)=>new((float)(A*x+B*y),(float)(C*x+D*y));
    }
    static bool Triangle(Native m,int a,int b,int c,Vector2[] u,out Gradient j,out double l,out double x,out double y){var e=m.P[b]-m.P[a];var v=m.P[c]-m.P[a];l=e.Length();x=l>1e-8?Vector3.Dot(e,v)/l:0;y=Math.Sqrt(Math.Max(0,v.LengthSquared()-x*x));if(l<1e-7||y<1e-7){j=default!;return false;}var p=u[b]-u[a];var q=u[c]-u[a];double A=p.X/l,C=p.Y/l;j=new(A,(q.X-A*x)/y,C,(q.Y-C*x)/y);return true;}
    static double Percentile(List<double> a,double p){a.Sort();return a[Math.Clamp((int)Math.Round((a.Count-1)*p),0,a.Count-1)];}
    static double[] Solve(double[,] a,double[] b){int n=b.Length;var l=new double[n,n];for(int i=0;i<n;i++)for(int j=0;j<=i;j++){double x=a[i,j];for(int k=0;k<j;k++)x-=l[i,k]*l[j,k];if(i==j){Check(x>1e-12&&double.IsFinite(x),"Pore chart has a singular solve.");l[i,j]=Math.Sqrt(x);}else l[i,j]=x/l[j,j];}double[] y=new double[n],v=new double[n];for(int i=0;i<n;i++){double x=b[i];for(int k=0;k<i;k++)x-=l[i,k]*y[k];y[i]=x/l[i,i];}for(int i=n-1;i>=0;i--){double x=y[i];for(int k=i+1;k<n;k++)x-=l[k,i]*v[k];v[i]=x/l[i,i];}return v;}
    public static RelaxResult RelaxPores(byte[] face,SeamModels.Ring ring,Vector2 faceScale,Vector2 bodyScale)
    {
        Check(Finite(faceScale)&&Finite(bodyScale)&&faceScale.X>0&&faceScale.Y>0&&bodyScale.X>0&&bodyScale.Y>0);var m=Read(face,false);var rim=RimVertices(m,ring,.00005f);
        var points=rim.Select(i=>m.P[i]).Distinct().ToArray();Check(points.Length>=8&&points.Length<=128);var center=points.Aggregate(Vector3.Zero,(s,v)=>s+v)/points.Length;points=points.OrderBy(p=>MathF.Atan2(p.Z-center.Z,p.X-center.X)).ToArray();
        var densityValues=ring.Points.Where(v=>v.BodyDensity.X>.001f&&v.BodyDensity.Y>.001f).Select(v=>Math.Sqrt(v.BodyDensity.X*bodyScale.X*v.BodyDensity.Y*bodyScale.Y)).Where(x=>double.IsFinite(x)&&x is >10 and <5000).ToList();Check(densityValues.Count>=8,"Body pore density unavailable.");double density=Percentile(densityValues,.5);
        const float width=.055f;var dist=new float[m.Count];for(int i=0;i<m.Count;i++){float d=float.PositiveInfinity;for(int k=0;k<points.Length;k++){var a=points[k];var e=points[(k+1)%points.Length]-a;float q=e.LengthSquared();if(q<1e-12f)continue;var x=m.P[i]-a;d=Math.Min(d,(x-e*Math.Clamp(Vector3.Dot(x,e)/q,0,1)).Length());}dist[i]=d;}
        var adjacency=new List<int>[m.Count];for(int i=0;i<m.Count;i++)adjacency[i]=[];for(int i=0;i<m.Indices.Length;i+=3){int a=m.Indices[i],b=m.Indices[i+1],c=m.Indices[i+2];void Edge(int x,int y){if(dist[x]<width&&dist[y]<width){adjacency[x].Add(y);adjacency[y].Add(x);}}Edge(a,b);Edge(b,c);Edge(c,a);}
        var reach=rim.ToHashSet();var qx=new Queue<int>(rim);while(qx.TryDequeue(out int j))foreach(int k in adjacency[j])if(reach.Add(k))qx.Enqueue(k);
        var free=reach.Order().ToArray();Check(free.Length is >=12 and <=512,"Pore relaxation mesh region is too small or large.");var id=free.Select((v,i)=>(v,i)).ToDictionary(x=>x.v,x=>x.i);int n=free.Length;var uv=m.Tile.Select(p=>p*faceScale).ToArray();var mat=new double[n,n];var bx=new double[n];var by=new double[n];
        void Add(int a,int b,Vector2 goal,double w){bool aa=id.TryGetValue(a,out int i),bb=id.TryGetValue(b,out int j);if(!aa&&!bb)return;double gx=goal.X,gy=goal.Y;if(!aa){gx+=uv[a].X;gy+=uv[a].Y;}if(!bb){gx-=uv[b].X;gy-=uv[b].Y;}double ww=w*w;if(aa){mat[i,i]+=ww;bx[i]-=ww*gx;by[i]-=ww*gy;}if(bb){mat[j,j]+=ww;bx[j]+=ww*gx;by[j]+=ww*gy;}if(aa&&bb){mat[i,j]-=ww;mat[j,i]-=ww;}}
        for(int i=0;i<m.Indices.Length;i+=3){int a=m.Indices[i],b=m.Indices[i+1],c=m.Indices[i+2];if(!id.ContainsKey(a)&&!id.ContainsKey(b)&&!id.ContainsKey(c))continue;if(!Triangle(m,a,b,c,uv,out var j,out double l,out double x,out double y))continue;double t=Math.Clamp(1-(dist[a]+dist[b]+dist[c])/(3*width),0,1);t=t*t*(3-2*t);var want=j.Lerp(j.Orthogonal(density),t);var e=want.Apply(l,0);var v=want.Apply(x,y);double area=Math.Sqrt(l*y/2);Add(a,b,e,area/Math.Max(.00001,Vector3.Distance(m.P[a],m.P[b])));Add(a,c,v,area/Math.Max(.00001,Vector3.Distance(m.P[a],m.P[c])));Add(b,c,v-e,area/Math.Max(.00001,Vector3.Distance(m.P[b],m.P[c])));}
        for(int k=0;k<n;k++){int i=free[k];double a=dist[i]/width,w=.02+.28*a*a,s=w*w;mat[k,k]+=s;bx[k]+=s*uv[i].X;by[k]+=s*uv[i].Y;}
        var xx=Solve(mat,bx);var yy=Solve(mat,by);var next=(Vector2[])uv.Clone();for(int k=0;k<n;k++){Check(double.IsFinite(xx[k])&&double.IsFinite(yy[k]));next[free[k]]=new((float)xx[k],(float)yy[k]);Check(Vector2.Distance(next[free[k]],uv[free[k]])<1000);}
        var oldAsp=new List<double>();var newAsp=new List<double>();for(int i=0;i<m.Indices.Length;i+=3){int a=m.Indices[i],b=m.Indices[i+1],c=m.Indices[i+2];if((dist[a]+dist[b]+dist[c])/3>.025f||!id.ContainsKey(a)&&!id.ContainsKey(b)&&!id.ContainsKey(c))continue;if(!Triangle(m,a,b,c,uv,out var j,out _,out _,out _)||!Triangle(m,a,b,c,next,out var k,out _,out _,out _))continue;var s=j.Singular();var t=k.Singular();if(s.Small<.00001||t.Small<.00001)continue;oldAsp.Add(s.Large/s.Small);newAsp.Add(t.Large/t.Small);}
        Check(oldAsp.Count>=8&&newAsp.Count==oldAsp.Count,"Too few measurable neck triangles.");double before=Percentile(oldAsp,.9),after=Percentile(newAsp,.9);Check(after<before*.96&&newAsp.Max()<=Math.Max(oldAsp.Max()*1.1,4),"Pore chart relaxation did not improve stretching.");var output=(byte[])face.Clone();foreach(int i in free){var p=next[i]/faceScale;Check(Finite(p));int o=m.UV.Offset+i*m.UV.Stride+8;Put(output,o,p.X);Put(output,o+4,p.Y);} _=Read(output,false);return new(output,free.Length,(float)before,(float)after);
    }
}