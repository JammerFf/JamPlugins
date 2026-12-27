using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace JTweaks.Hair;

/// <summary>Optional conservative static back-hair drape. Edits only byte skin weights inside known V6 hair meshes.</summary>
public static class HairWeightDrape
{
    public record DrapeResult(byte[] Bytes,int Vertices,int Meshes,int Eligible,int MovedWeight);
    sealed record SkinMesh(int Index,int Count,int Position,int PositionStride,int PositionType,int Weight,int WeightStride,int Bone,int BoneStride,int Influences,string[] Palette);
    sealed record Candidate(SkinMesh Mesh,int Vertex,float Y,int[] Target,int SourceWeight);
    static void Check(bool ok,string msg="Unsupported native V6 hair mesh layout."){if(!ok)throw new InvalidDataException(msg);}
    static int U(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static int I(byte[] b,int at)=>checked((int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4)));
    static float F(byte[] b,int at)=>BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at,4)));
    static float H(byte[] b,int at)=>(float)BitConverter.UInt16BitsToHalf((ushort)U(b,at));
    static Dictionary<string,string> Anchors(byte[] phyb)
    {
        var f=PhybFile.Parse(phyb);
        Check(f.Version==PhybFile.CurrentVersion&&f.ToBytes().AsSpan().SequenceEqual(phyb),"Unsupported hair physics format.");
        var map=new Dictionary<string,string>(StringComparer.Ordinal);var forbidden=new HashSet<string>(StringComparer.Ordinal);
        foreach(var sim in f.Simulators)
        {
            for(int c=0;c<sim.Chains.Count;c++)
            {
                var nodes=sim.Chains[c].Nodes;
                for(int n=0;n<nodes.Count;n++)
                {
                    var name=nodes[n].Bone.Text;
                    if(string.IsNullOrEmpty(name))continue;
                    if(n==0||sim.Group is not (4 or 23)||(sim.Flags&PhybSimulatorFlags.Simulating)==0||sim.Pins.Any(p=>p.Chain==c&&p.Node==n)){forbidden.Add(name);continue;}
                    var targets=sim.Attracts.Where(a=>a.Chain==c&&a.Node==n&&a.Stiffness>0&&float.IsFinite(a.Stiffness)&&a.Offset.LengthSquared()<4f&&(a.Bone.Text is "j_sebo_a" or "j_sebo_b" or "j_sebo_c")).Select(a=>a.Bone.Text).Distinct().ToArray();
                    if(targets.Length!=1){forbidden.Add(name);continue;}
                    if(name.StartsWith("j_ex_",StringComparison.Ordinal)&&name.Contains("_ke_",StringComparison.Ordinal)||name.StartsWith("j_kami_",StringComparison.Ordinal))
                    {
                        if(map.TryGetValue(name,out var old)&&old!=targets[0])forbidden.Add(name);else map[name]=targets[0];
                    }
                }
            }
        }
        foreach(var x in forbidden)map.Remove(x);
        Check(map.Count>0,"No unambiguous named back-hair nodes with existing spine springs.");return map;
    }
    static SkinMesh[] Read(byte[] b)
    {
        try
        {
            Check(b.Length is >=68 and <=64*1024*1024&&I(b,0)==0x01000006&&b[64] is >=1 and <=3);
            int decl=U(b,12),vb=I(b,16),sh=checked(68+136*decl),str=sh+8,h=checked(str+I(b,sh+4));
            Check(decl is >0 and <=512&&vb==68+I(b,4)+I(b,8)&&h>=str&&h+56<=vb&&vb<=b.Length);
            int mc=U(b,h+4),ac=U(b,h+6),sc=U(b,h+8),mcnt=U(b,h+10),bc=U(b,h+12),tc=U(b,h+14),lod=h+56+32*U(b,h+24),mt=lod+180+((b[h+27]&16)!=0?120:0);
            Check(mc>0&&mc<=decl&&mcnt is >0 and <=256&&ac<=32&&bc is >0 and <=512&&tc is >0 and <=512&&mt+36*mc<=vb);
            int attr=mt+36*mc,subs=attr+4*ac+20*b[h+26],materials=subs+16*sc+12*U(b,h+38),bones=materials+4*mcnt,table=bones+4*bc,tableEnd=table+4*tc+2*U(b,h+44);Check(tableEnd<=vb);
            string Name(int o){int a=str+I(b,o);Check(a>=str&&a<h);int z=Array.IndexOf(b,(byte)0,a,h-a);Check(z>a&&z-a<256);return Encoding.UTF8.GetString(b,a,z-a);}
            var mats=Enumerable.Range(0,mcnt).Select(j=>Name(materials+4*j)).ToArray();var names=Enumerable.Range(0,bc).Select(j=>Name(bones+4*j)).ToArray();
            var ranges=new List<(int Start,int End)>();var seen=new HashSet<int>();var meshes=new List<SkinMesh>();var lodRanges=new List<(int Start,int End)>();
            for(int l=0;l<b[64];l++)
            {
                int baseV=I(b,16+4*l),sizeV=I(b,40+4*l),baseI=I(b,28+4*l),sizeI=I(b,52+4*l),first=U(b,lod+60*l),count=U(b,lod+60*l+2);
                Check(baseV>=vb&&sizeV>0&&baseI>=vb&&sizeI>0&&(long)baseV+sizeV<=b.Length&&(long)baseI+sizeI<=b.Length&&first+count<=mc);
                lodRanges.Add((baseV,baseV+sizeV));lodRanges.Add((baseI,baseI+sizeI));
                for(int j=first;j<first+count;j++)
                {
                    Check(seen.Add(j));int mo=mt+36*j,n=U(b,mo),mat=U(b,mo+8),streamCount=b[mo+35]&3;
                    Check(n>0&&mat<mats.Length&&streamCount is >=1 and <=3);int[] strides=new int[streamCount],starts=new int[streamCount];
                    for(int t=0;t<streamCount;t++)
                    {strides[t]=b[mo+32+t];starts[t]=checked(baseV+I(b,mo+20+4*t));Check(strides[t]>0&&starts[t]>=baseV&&(long)starts[t]+(long)n*strides[t]<=baseV+sizeV);ranges.Add((starts[t],starts[t]+n*strides[t]));}
                    // Do not edit accessory, hat, adornment or unknown materials. Only conventional hair material names.
                    if(!mats[mat].Contains("_hir_",StringComparison.OrdinalIgnoreCase)||!mats[mat].EndsWith(".mtrl",StringComparison.OrdinalIgnoreCase))continue;
                    var fields=new List<(int Usage,int Stream,int Offset,int Type,int Size)>();bool terminated=false;
                    for(int e=68+136*j;e<68+136*(j+1);e+=8)
                    {
                        if(b[e]==255){terminated=true;break;}int stream=b[e],off=b[e+1],type=b[e+2],usage=b[e+3];int sz=type switch{0=>4,1=>8,2=>12,3=>16,5 or 8=>4,14 or 17=>8,_=>0};
                        Check(stream<streamCount&&sz>0&&off+sz<=strides[stream],"Unsupported hair vertex declaration.");
                        Check(!fields.Any(x=>x.Stream==stream&&x.Offset<off+sz&&off<x.Offset+x.Size),"Overlapping hair vertex declarations.");fields.Add((usage,stream,off,type,sz));
                    }
                    Check(terminated);var poses=fields.Where(x=>x.Usage==0).ToArray();var weights=fields.Where(x=>x.Usage==1).ToArray();var indices=fields.Where(x=>x.Usage==2).ToArray();
                    Check(poses.Length==1&&weights.Length==1&&indices.Length==1);var po=poses[0];var w=weights[0];var bi=indices[0];Check(po.Type is 2 or 14&&w.Type is 5 or 8 or 17&&bi.Type is 5 or 8 or 17&&w.Size==bi.Size);
                    int bt=U(b,mo+14);Check(bt<tc);int offTable=table+4*bt,bs=offTable+4*U(b,offTable),bn=U(b,offTable+2);Check(bn>0&&bn<=256&&bs>=table+tc*4&&bs+2*bn<=tableEnd);
                    var palette=Enumerable.Range(0,bn).Select(i=>{int q=U(b,bs+2*i);Check(q<names.Length);return names[q];}).ToArray();Check(palette.Distinct(StringComparer.Ordinal).Count()==bn,"Ambiguous hair mesh bone palette.");
                    meshes.Add(new(j,n,starts[po.Stream]+po.Offset,strides[po.Stream],po.Type,starts[w.Stream]+w.Offset,strides[w.Stream],starts[bi.Stream]+bi.Offset,strides[bi.Stream],w.Size,palette));
                }
            }
            Check(seen.Count==mc,"Unsupported extra hair mesh categories.");
            bool Disjoint(List<(int Start,int End)> list){var sorted=list.OrderBy(x=>x.Start).ToArray();return sorted.Zip(sorted.Skip(1),(a,c)=>a.End<=c.Start).All(x=>x);}
            Check(Disjoint(ranges)&&Disjoint(lodRanges),"Overlapping model stream ranges.");Check(meshes.Count>0,"No conventional native hair material mesh found.");return meshes.ToArray();
        }catch(OverflowException){throw new InvalidDataException("Invalid native hair geometry offsets.");}catch(ArgumentOutOfRangeException){throw new InvalidDataException("Invalid native hair geometry offsets.");}catch(IndexOutOfRangeException){throw new InvalidDataException("Invalid native hair geometry offsets.");}
    }
    static float Smooth(float x){x=Math.Clamp(x,0f,1f);return x*x*(3f-2f*x);}
    /// <summary>Transfer at most amount of each eligible influence to its existing matching spine bone. Amount defaults to 0.20 and is capped at 0.40.</summary>
    public static DrapeResult Apply(byte[] model,byte[] phyb,float amount=.20f)
    {
        Check(float.IsFinite(amount)&&amount is >0 and <=.40f,"Drape amount must be above 0 and at most 0.40.");
        var anchors=Anchors(phyb);var meshes=Read(model);var candidates=new List<Candidate>();
        foreach(var m in meshes)
        {
            var targets=m.Palette.Select(x=>anchors.TryGetValue(x,out string? target)?Array.IndexOf(m.Palette,target):-1).ToArray();
            if(targets.All(x=>x<0))continue;
            for(int v=0;v<m.Count;v++)
            {
                int po=m.Position+v*m.PositionStride,wo=m.Weight+v*m.WeightStride,io=m.Bone+v*m.BoneStride;var wp=model.AsSpan(wo,m.Influences);var ip=model.AsSpan(io,m.Influences);
                int sum=0,eligible=0;var unique=new HashSet<int>();var to=new int[m.Influences];Array.Fill(to,-1);
                for(int i=0;i<wp.Length;i++){sum+=wp[i];if(wp[i]==0)continue;Check(ip[i]<m.Palette.Length&&unique.Add(ip[i]),"Invalid or ambiguous skin influences.");if(targets[ip[i]]>=0){to[i]=targets[ip[i]];eligible+=wp[i];}}
                // No normalization of artist's original data: refuse mixed sums/unknown layout.
                Check(sum==255,"Hair weights do not sum exactly to 255.");
                // Verify this point belongs predominantly to the matching back chain; leave roots/front blend intact.
                if(eligible<153)continue;
                var pos=m.PositionType==2?new Vector3(F(model,po),F(model,po+4),F(model,po+8)):new Vector3(H(model,po),H(model,po+2),H(model,po+4));
                Check(float.IsFinite(pos.LengthSquared())&&pos.LengthSquared()<100f,"Invalid hair rest position.");
                candidates.Add(new(m,v,pos.Y,to,eligible));
            }
        }
        Check(candidates.Count>=8,"Not enough compatible lower-back hair vertices with a matching existing spine slot.");
        float min=candidates.Min(x=>x.Y),max=candidates.Max(x=>x.Y);Check(max-min>.04f,"Back-hair region too short for a graduated drape.");
        var output=(byte[])model.Clone();var changed=new HashSet<int>();int changedVerts=0,moved=0;
        foreach(var c in candidates)
        {
            var m=c.Mesh;int wo=m.Weight+c.Vertex*m.WeightStride,io=m.Bone+c.Vertex*m.BoneStride;var wp=output.AsSpan(wo,m.Influences);var ip=output.AsSpan(io,m.Influences);
            // Fade from the top of the selected region toward its lower ends, and from mixed to fully back-driven.
            float fade=Smooth((max-c.Y)/(max-min))*Smooth((c.SourceWeight/255f-.55f)/.30f);int nMoved=0;
            for(int i=0;i<wp.Length;i++)
            {
                int target=c.Target[i];if(target<0)continue;int take=(int)MathF.Floor(wp[i]*amount*fade);if(take==0)continue;
                int slot=-1;for(int j=0;j<wp.Length;j++)if(wp[j]>0&&ip[j]==target){slot=j;break;}
                if(slot<0)for(int j=0;j<wp.Length;j++)if(wp[j]==0){slot=j;break;}
                if(slot<0)continue; // do not evict other active influences
                Check(slot!=i&&wp[slot]+take<=255,"Invalid drape transfer.");wp[i]-=(byte)take;wp[slot]+=(byte)take;ip[slot]=(byte)target;nMoved+=take;
            }
            if(nMoved>0){int sum=0;for(int i=0;i<wp.Length;i++)sum+=wp[i];Check(sum==255,"Drape normalization failed.");changed.Add(m.Index);changedVerts++;moved+=nMoved;}
        }
        Check(changedVerts>0,"No safe free influence slots to transfer.");return new(output,changedVerts,changed.Count,candidates.Count,moved);
    }
}
