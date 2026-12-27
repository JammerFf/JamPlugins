using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace JTweaks.Hair;

/// <summary>Read-only, bounded sampling of the native LOD0 hair mesh and its verified named bone weights.
/// No game pointers, no model edits. Local envelopes approximate strongly weighted vertices at unit scale;
/// skinning can use all of a sample's influences when both complete reference and posed frames are known.</summary>
public static class HairMeshClearance
{
    public record Influence(string Bone,float Weight);
    public record Sample(string Target,Vector3 Position,Influence[] Influences);
    public record BoundInfluence(string Bone,float Weight,Vector3 Local);
    public record BoundSample(BoundInfluence[] Influences,float LiftWeight);
    public static BoundSample[] BindWeighted(IEnumerable<Sample> samples,IReadOnlyDictionary<string,HairPoseSolver.PoseFrame> rest,IReadOnlySet<string> affected)
    {
        var result=new List<BoundSample>();
        foreach(var s in samples.Take(1024)){
            if(!Finite(s.Position)||s.Influences.Length is <1 or >8)continue;
            var influences=new List<BoundInfluence>();float sum=0,lift=0;bool valid=true;
            foreach(var w in s.Influences){
                if(!float.IsFinite(w.Weight)||w.Weight<=0||w.Weight>1||!rest.TryGetValue(w.Bone,out var r)||!Valid(r)||!HairPoseSolver.SupportedScale(r.Scale)){valid=false;break;}
                var local=Vector3.Transform(s.Position-r.Position,Quaternion.Conjugate(Quaternion.Normalize(r.Rotation)))/r.Scale;
                if(!Finite(local)||local.LengthSquared()>4){valid=false;break;}
                influences.Add(new(w.Bone,w.Weight,local));sum+=w.Weight;if(affected.Contains(w.Bone))lift+=w.Weight;
            }
            if(valid&&Math.Abs(sum-1)<=.001f&&lift>=.05f&&lift<=1.001f){result.Add(new(influences.ToArray(),Math.Clamp(lift,0,1)));if(result.Count>=384)break;}
        }
        return result.ToArray();
    }
    public static HairPoseSolver.WeightedPoint[] SkinWeighted(IEnumerable<BoundSample> samples,IReadOnlyDictionary<string,HairPoseSolver.PoseFrame> posed)
    {
        var result=new List<HairPoseSolver.WeightedPoint>();
        foreach(var s in samples.Take(384)){
            Vector3 p=default;bool valid=true;
            foreach(var w in s.Influences){if(!posed.TryGetValue(w.Bone,out var f)||!Valid(f)||!HairPoseSolver.SupportedScale(f.Scale)){valid=false;break;}p+=w.Weight*(f.Position+Vector3.Transform(w.Local*f.Scale,Quaternion.Normalize(f.Rotation)));}
            if(valid&&Finite(p))result.Add(new(p,s.LiftWeight));
        }
        return result.ToArray();
    }
    const int MaxTotalVertices=400000;
    static readonly Vector3[] Axes=[Vector3.UnitX,-Vector3.UnitX,Vector3.UnitY,-Vector3.UnitY,Vector3.UnitZ,-Vector3.UnitZ,
        new(1,1,1),new(-1,1,1),new(1,-1,1),new(-1,-1,1),new(1,1,-1),new(-1,1,-1),new(1,-1,-1),new(-1,-1,-1)];
    static void Check(bool ok,string reason="Hair mesh layout is unsupported."){if(!ok)throw new InvalidDataException(reason);}
    static int U(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static uint UI(byte[] b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
    static int I(byte[] b,int at)=>checked((int)UI(b,at));
    static float F(byte[] b,int at)=>BitConverter.Int32BitsToSingle(unchecked((int)UI(b,at)));
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z)&&float.IsFinite(v.LengthSquared());
    static bool Valid(HairPoseSolver.PoseFrame f)=>Finite(f.Position)&&f.Position.LengthSquared()<100&&float.IsFinite(f.Rotation.LengthSquared())&&Math.Abs(f.Rotation.LengthSquared()-1)<.01f;
    static uint Hash(uint x){unchecked{x^=x>>16;x*=0x7feb352du;x^=x>>15;x*=0x846ca68bu;x^=x>>16;return x;}}
    sealed record Attr(int Offset,int Stride,int Type,int Size);
    // Deterministic min-hash subset plus axial and diagonal extremes. We prefer strongly weighted
    // points, but keep the exact blend influences for optional multi-bone skinning. The heap and
    // extrema cache are bounded independent of model size, and coincident extrema deduplicate.
    sealed class Bucket(int capacity)
    {
        readonly PriorityQueue<Sample,uint> heap=new();
        readonly Sample?[] extrema=new Sample?[Axes.Length];
        readonly float[] scores=Enumerable.Repeat(float.NegativeInfinity,Axes.Length).ToArray();
        int Reservoir=>capacity-Axes.Length;
        public bool Wants(Vector3 p,uint key)
        {
            if(heap.Count<Reservoir||heap.TryPeek(out _,out var worst)&&key>worst)return true;
            for(int i=0;i<Axes.Length;i++)if(Vector3.Dot(Axes[i],p)>scores[i])return true;
            return false;
        }
        public void Add(Sample p,uint key)
        {
            if(heap.Count<Reservoir)heap.Enqueue(p,key);
            else if(heap.TryPeek(out _,out var worst)&&key>worst){heap.Dequeue();heap.Enqueue(p,key);}
            for(int i=0;i<Axes.Length;i++){var score=Vector3.Dot(Axes[i],p.Position);if(score>scores[i]){scores[i]=score;extrema[i]=p;}}
        }
        public IEnumerable<Sample> Items()=>extrema.OfType<Sample>().Concat(heap.UnorderedItems.OrderByDescending(x=>x.Priority).Select(x=>x.Element)).Distinct();
    }

    /// <summary>Sample vertices referenced by LOD0 indices, not unused shape replacement vertices or lower LODs.
    /// A target is the strongest of the requested bones on the vertex; only a target carrying >= 35% weight qualifies.
    /// Relevant meshes must use Float3 positions and matching packed 4/8 BYTE weight/index declarations.</summary>
    public static Sample[] Read(byte[] native,IEnumerable<string> targetBones,int maxPerBone=64,float minTargetWeight=.35f)
    {
        Check(native is not null&&targetBones is not null&&maxPerBone is >=16 and <=128&&float.IsFinite(minTargetWeight)&&minTargetWeight is >=.05f and <=.5f,"Invalid hair sampling request.");
        var targets=targetBones!.Distinct(StringComparer.Ordinal).Take(65).ToHashSet(StringComparer.Ordinal);
        Check(targets.Count is >0 and <=64&&targets.All(s=>!string.IsNullOrEmpty(s)&&s.Length<=31&&s.All(c=>c is >= ' ' and <= '~')),"Invalid target bone set.");
        var b=native!;
        try{
            Check(b.Length is >=68 and <=64*1024*1024&&UI(b,0)==0x01000006&&b[64] is >=1 and <=3,"Mesh sampling supports native V6 models with a valid LOD0.");
            int decl=U(b,12),vb=I(b,16),ib=I(b,28),vs=I(b,40),ix=I(b,52),sh=checked(68+136*decl),str=checked(sh+8);
            Check(decl is >0 and <=512&&vb==checked(68+I(b,4)+I(b,8))&&str<=vb&&vb>0&&vs>0&&ib>0&&ix>0&&(long)vb+vs<=b.Length&&(long)ib+ix<=b.Length);
            int h=checked(str+I(b,sh+4));Check(h>=str&&h+56<=vb);
            int mc=U(b,h+4),ac=U(b,h+6),sc=U(b,h+8),mcnt=U(b,h+10),bc=U(b,h+12),tc=U(b,h+14),lod=checked(h+56+32*U(b,h+24)),mt=checked(lod+180+((b[h+27]&16)!=0?120:0));
            Check(mc>0&&mc<=decl&&mcnt is >0 and <=256&&ac<=64&&bc is >0 and <=512&&tc is >0 and <=512&&mt+36*mc<=vb);
            int attr=checked(mt+36*mc),subs=checked(attr+4*ac+20*b[h+26]),materials=checked(subs+16*sc+12*U(b,h+38)),bones=checked(materials+4*mcnt),table=checked(bones+4*bc),tableEnd=checked(table+4*tc+2*U(b,h+44));
            Check(table>=mt&&tableEnd<=vb);
            string Name(int o){int a=checked(str+I(b,o));Check(a>=str&&a<h);int z=Array.IndexOf(b,(byte)0,a,h-a);Check(z>a&&z-a<=31);for(int i=a;i<z;i++)Check(b[i] is >=32 and <=126);return Encoding.ASCII.GetString(b,a,z-a);}
            var boneNames=Enumerable.Range(0,bc).Select(j=>Name(bones+4*j)).ToArray();
            int first=U(b,lod),count=U(b,lod+2);Check(count>0&&first+count<=mc);
            var buckets=targets.ToDictionary(t=>t,_=>new Bucket(maxPerBone),StringComparer.Ordinal);int total=0;
            Span<int> si=stackalloc int[8];Span<int> sw=stackalloc int[8];
            for(int j=first;j<first+count;j++){
                int mo=checked(mt+36*j),n=U(b,mo),ni=I(b,mo+4),start=I(b,mo+16),bt=U(b,mo+14);
                // Optional mesh parts may retain a declaration, palette or unused vertices.
                // With no indexed triangles there is nothing to sample. Still reject malformed
                // index spans, including nonempty indices on a mesh without vertices.
                if(ni==0){Check((long)start*2<=ix,"Empty hair mesh index start is out of bounds.");continue;}
                Check(n>0&&ni is >0 and <=600000&&ni%3==0&&((long)start+ni)*2<=ix);
                total=checked(total+n);Check(total<=MaxTotalVertices,"Hair mesh exceeds the bounded sampling size.");
                // BoneTableIndex 255 marks an unskinned mesh. Do not assign named influences to it.
                if(bt==255)continue;
                Check(bt<tc);int off=table+4*bt,bs=checked(off+4*U(b,off)),bn=U(b,off+2);
                Check(bn>0&&bn<=256&&bs>=table+tc*4&&(long)bs+2*bn<=tableEnd);
                var slots=new string[bn];for(int i=0;i<bn;i++){int q=U(b,bs+2*i);Check(q<boneNames.Length);slots[i]=boneNames[q];}
                if(!slots.Any(targets.Contains))continue;
                Attr? Find(int usage){Attr? a=null;for(int e=68+136*j;e<68+136*(j+1);e+=8){if(b[e]==255)break;if(b[e+3]!=usage||b[e+4]!=0)continue;Check(a is null,"Duplicate hair vertex element.");int stream=b[e],type=b[e+2],offset=b[e+1];int size=type switch{2=>12,5 or 8=>4,17=>8,_=>0};Check(stream<3&&stream<(b[mo+35]&3)&&size>0);int stride=b[mo+32+stream];Check(stride>0&&offset+size<=stride);int absolute=checked(vb+I(b,mo+20+4*stream)+offset);Check(absolute>=vb&&(long)absolute+(n-1L)*stride+size<=(long)vb+vs);a=new(absolute,stride,type,size);}return a;}
                var pos=Find(0);var weight=Find(1);var index=Find(2);
                Check(pos?.Type==2&&weight is {Type:5 or 8 or 17}&&index is {Type:5 or 17}&&weight.Size==index.Size,"Hair vertex format is not supported (need Float3 position and matching byte skin weights/indices).");
                // Only base triangles are sampled; shade/hat-hidden submesh state is not encoded by the parser.
                bool[] used=new bool[n];for(int q=0;q<ni;q++){int v=U(b,checked(ib+2*(start+q)));Check(v<n);used[v]=true;}
                for(int v=0;v<n;v++){
                    if(!used[v])continue;int po=checked(pos!.Offset+v*pos.Stride),wo=checked(weight!.Offset+v*weight.Stride),io=checked(index!.Offset+v*index.Stride),sum=0,ninf=0;
                    for(int t=0;t<weight.Size;t++){
                        int w=b[wo+t];if(w==0)continue;int s=b[io+t];Check(s<slots.Length,"Hair mesh has a weighted invalid bone slot.");sum+=w;
                        int duplicate=-1;for(int x=0;x<ninf;x++)if(StringComparer.Ordinal.Equals(slots[si[x]],slots[s])){duplicate=x;break;}
                        if(duplicate>=0)sw[duplicate]+=w;else{si[ninf]=s;sw[ninf]=w;ninf++;}
                    }
                    Check(sum is >=250 and <=260,"Hair mesh's byte blend weights do not sum to a supported total.");
                    int best=-1;
                    for(int t=0;t<ninf;t++)if(targets.Contains(slots[si[t]])&&(best<0||sw[t]>sw[best]))best=t;
                    if(best<0||sw[best]<sum*minTargetWeight)continue;
                    var point=new Vector3(F(b,po),F(b,po+4),F(b,po+8));Check(Finite(point)&&point.LengthSquared()<100,"Hair position is invalid.");
                    var target=slots[si[best]];var bucket=buckets[target];uint key=uint.MaxValue-Hash((uint)(j*65536+v));
                    if(!bucket.Wants(point,key))continue;var influences=new Influence[ninf];
                    for(int t=0;t<ninf;t++)influences[t]=new(slots[si[t]],sw[t]/(float)sum);
                    bucket.Add(new(target,point,influences),key);
                }
            }
            return buckets.OrderBy(kv=>kv.Key,StringComparer.Ordinal).SelectMany(kv=>kv.Value.Items()).ToArray();
        }catch(OverflowException){throw new InvalidDataException("Invalid hair mesh offsets.");}catch(ArgumentOutOfRangeException){throw new InvalidDataException("Invalid hair mesh offsets.");}catch(IndexOutOfRangeException){throw new InvalidDataException("Invalid hair mesh offsets.");}
    }

    /// <summary>Approximate a bone envelope only with vertices for which it has >= 50% of total weight.
    /// Offsets are measured in that bone's reference space (not current animation). Missing, invalid,
    /// or poorly aligned reference frames give no envelope rather than an invented large correction.</summary>
    public static Dictionary<string,Vector3[]> BuildEnvelopes(Sample[] samples,IReadOnlyDictionary<string,HairPoseSolver.PoseFrame> restFrames)
    {
        var result=new Dictionary<string,Vector3[]>(StringComparer.Ordinal);
        foreach(var group in samples.GroupBy(x=>x.Target,StringComparer.Ordinal).Take(64)){
            if(!restFrames.TryGetValue(group.Key,out var rest)||!Valid(rest))continue;
            var candidates=group.Where(p=>p.Influences.Any(w=>w.Bone==group.Key&&w.Weight>=.5f)).Take(128).ToArray();
            var inverse=Quaternion.Conjugate(Quaternion.Normalize(rest.Rotation));
            var offsets=candidates.Select(p=>Vector3.Transform(p.Position-rest.Position,inverse)).Where(p=>Finite(p)&&p.LengthSquared()<=.75f*.75f).ToArray();
            // Reject most-outlying groups (usually the wrong partial-skeleton reference frame).
            if(offsets.Length>=3&&offsets.Length*2>=candidates.Length)result[group.Key]=offsets;
        }
        return result;
    }

    /// <summary>Linear blend skin a sample with complete unit-scale reference/posed frames.
    /// Returns null if any nonzero influence is missing, invalid or misaligned. Never adds missing
    /// influence to a different bone or renormalizes around unavailable frame data.</summary>
    public static Vector3? Skin(Sample s,IReadOnlyDictionary<string,HairPoseSolver.PoseFrame> restFrames,IReadOnlyDictionary<string,HairPoseSolver.PoseFrame> poseFrames)
    {
        if(!Finite(s.Position)||s.Influences.Length is <1 or >8)return null;
        Vector3 p=Vector3.Zero;float sum=0;
        foreach(var w in s.Influences){if(!float.IsFinite(w.Weight)||w.Weight<=0||w.Weight>1||!restFrames.TryGetValue(w.Bone,out var rest)||!poseFrames.TryGetValue(w.Bone,out var pose)||!Valid(rest)||!Valid(pose))return null;
            Vector3 local=Vector3.Transform(s.Position-rest.Position,Quaternion.Conjugate(Quaternion.Normalize(rest.Rotation)));if(!Finite(local)||local.LengthSquared()>4)return null;
            p+=w.Weight*(pose.Position+Vector3.Transform(local,Quaternion.Normalize(pose.Rotation)));sum+=w.Weight;
        }
        return Math.Abs(sum-1)<=.001f&&Finite(p)?p:null;
    }
}
