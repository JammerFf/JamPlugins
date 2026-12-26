using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace JTweaks.Seam;

// Restore only missing face-connection table metadata in compatible native V6 models.
// This is an independently implemented conservative transfer of the game's own reference
// records, not a reconstruction or a mesh edit. Native layout references: Lumina MdlFile,
// XIV Instant Edit's SkinModel neck morph table documentation and MdlOffsets.cs.
public static class SeamNeckConnection
{
    const int RecordSize=32;
    const uint ConnectionFlag=0x6699;
    const float PositionTolerance=.00005f; // 0.05 mm; refuse modified rim geometry.
    const float NormalDotTolerance=.9995f;
    sealed record Layout(int Header,int Lod,int Insertion,int VertexStart,int Count,string[] Bones,int[] FirstTable);
    sealed record Connection(Vector3 Position,Vector3 Normal,byte Neck,byte Spine,byte[] Raw);

    static void Check(bool b,string message){if(!b)throw new InvalidDataException(message);}
    static int V(ushort v)=>v;
    static int U16(byte[] b,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at,2));
    static uint U32(byte[] b,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at,4));
    static int I32(byte[] b,int at)=>checked((int)U32(b,at));
    static float F(byte[] b,int at)=>BitConverter.Int32BitsToSingle(unchecked((int)U32(b,at)));
    static Vector3 XYZ(byte[] b,int at)=>new(F(b,at),F(b,at+4),F(b,at+8));
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    static bool Normal(Vector3 v)=>Finite(v)&&v.LengthSquared() is >.9f and <1.1f;
    static void Put32(byte[] b,int at,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at,4),n);

    static Layout Read(byte[] b,bool target)
    {
        Check(b.Length>=68&&b.Length<=64*1024*1024&&U32(b,0)==0x01000006,"Neck connection restoration requires a V6 model.");
        int decl=U16(b,12),stack=I32(b,4),runtime=I32(b,8),vertexStart=checked(68+stack+runtime),levels=b[64];
        Check(decl is >0 and <=512&&stack==136*decl&&levels is >=1 and <=3&&vertexStart==I32(b,16)&&vertexStart<b.Length,"Invalid MDL runtime/vertex offsets.");
        if(target)Check(levels==1,"Connection restoration currently supports single-LOD sculpt models only.");
        int strings=68+stack+8;
        Check(strings<=vertexStart,"Missing MDL strings.");
        int h=checked(strings+I32(b,strings-4));
        Check(h>=strings&&h+56<=vertexStart,"Invalid MDL mesh header.");
        int mc=U16(b,h+4),ac=U16(b,h+6),sc=U16(b,h+8),mat=U16(b,h+10),bc=U16(b,h+12),tc=U16(b,h+14);
        int shapes=U16(b,h+16),shapeMesh=U16(b,h+18),shapeValues=U16(b,h+20),n=b[h+43];
        Check(mc>0&&mc<=decl&&mat is >0 and <=64&&bc is >0 and <=512&&tc is >0 and <=512,"Invalid model table counts.");
        if(target)Check(n==0&&shapes==0&&shapeMesh==0&&shapeValues==0&&U32(b,h+48)==0&&b[h+26]==0&&U16(b,h+38)==0&&(b[h+27]&16)==0,
            "Sculpt already has connection data or requires an unsupported geometry/morph table.");
        int l=checked(h+56+32*U16(b,h+24));
        int mesh=checked(l+180+((b[h+27]&16)!=0?120:0));
        int materials=checked(mesh+36*mc+4*ac+20*b[h+26]+16*sc+12*U16(b,h+38));
        int boneTable=checked(materials+4*mat),table=checked(boneTable+4*bc),tableEnd=checked(table+4*tc+2*U16(b,h+44));
        Check(l+180<=vertexStart&&tableEnd<=vertexStart,"Unsupported MDL table layout.");
        var names=new string[bc];
        for(int i=0;i<bc;i++)
        {
            int p=checked(strings+I32(b,boneTable+4*i));Check(p>=strings&&p<h,"Invalid bone name offset.");
            int e=Array.IndexOf(b,(byte)0,p,h-p);Check(e>p&&e-p<=128,"Invalid bone name.");names[i]=Encoding.UTF8.GetString(b,p,e-p);
        }
        Check(names.Distinct(StringComparer.Ordinal).Count()==names.Length,"Ambiguous model bone names.");
        int firstStart=checked(table+4*U16(b,table)),firstCount=U16(b,table+2);
        Check(firstCount is >0 and <=256&&firstStart>=table+tc*4&&firstStart+2*firstCount<=tableEnd,"Invalid first bone table.");
        var first=new int[firstCount];
        for(int i=0;i<first.Length;i++){first[i]=U16(b,firstStart+2*i);Check(first[i]<names.Length,"Invalid bone index.");}
        Check(first.Distinct().Count()==first.Length,"Ambiguous first bone table.");
        int o=checked(tableEnd+16*shapes+12*shapeMesh+4*shapeValues);
        Check(o+4<=vertexStart,"Invalid submesh bone table.");
        int subMap=I32(b,o);Check(subMap%2==0,"Invalid submesh bone map size.");o=checked(o+4+subMap);
        int pad=checked(o+n*RecordSize+16*I32(b,h+48));
        Check(o>=mesh&&pad<vertexStart,"Invalid neck connection table.");
        int metadataEnd=checked(pad+1+b[pad]+32*(4+bc));
        Check(metadataEnd==vertexStart,"Unsupported model runtime padding or bounding boxes.");
        for(int i=0;i<3;i++)
        {
            int a=l+60*i;
            foreach(var pos in new[]{16+4*i,28+4*i,a+32,a+52,a+56})
            {
                int p=I32(b,pos);Check(p==0||p>=vertexStart&&p<=b.Length,"Invalid geometry relocation offset.");
            }
            // The MDL stores unused LOD offsets at the end of LOD0 as well.
            if(i<levels)
            {
                int vo=I32(b,16+4*i),io=I32(b,28+4*i),vs=I32(b,40+4*i),ix=I32(b,52+4*i);
                Check(vo==I32(b,a+52)&&io==I32(b,a+56)&&vo>0&&io>0&&(long)vo+vs<=b.Length&&(long)io+ix<=b.Length,"Mismatched geometry ranges.");
            }
        }
        Check(b[l+40]==0&&b[l+41]==n,"Unexpected LOD0 neck connection count.");
        return new(h,l,o,vertexStart,n,names,first);
    }

    static int BoneSlot(Layout l,string name)
    {
        int i=Array.IndexOf(l.Bones,name);return i<0?-1:Array.IndexOf(l.FirstTable,i);
    }
    static string BoneAt(Layout l,int slot)
    {
        Check(slot>=0&&slot<l.FirstTable.Length,"Connection refers to an invalid bone slot.");return l.Bones[l.FirstTable[slot]];
    }
    static Connection[] Records(byte[] b,Layout l)
    {
        var rows=new Connection[l.Count];
        for(int i=0;i<rows.Length;i++)
        {
            int p=l.Insertion+i*RecordSize;var pos=XYZ(b,p);var norm=XYZ(b,p+16);
            Check(Finite(pos)&&pos.LengthSquared()<100&&Normal(norm)&&U32(b,p+12)==ConnectionFlag&&U16(b,p+30)==0,
                "Unsupported neck connection record.");
            byte a=b[p+28],c=b[p+29];
            Check(BoneAt(l,a)=="j_kubi"&&BoneAt(l,c)=="j_sebo_c","Unexpected neck connection bone mapping.");
            rows[i]=new(pos,norm,a,c,b.AsSpan(p,RecordSize).ToArray());
        }
        return rows;
    }

    // Cheap read-only metadata check for use during scanning. Only restoration uses
    // the much stricter model-layout verifier. V5 has no supported V6 connection table.
    public static int Count(byte[] source)
    {
        try
        {
            Check(source.Length>=68&&source.Length<=64*1024*1024&&U32(source,0) is 0x01000005 or 0x01000006,"Invalid model header.");
            int decl=U16(source,12),stack=I32(source,4),runtime=I32(source,8);
            int end=checked(68+stack+runtime),str=checked(68+decl*136+8);
            Check(decl is >0 and <=512&&stack>=136*decl&&end<=source.Length&&str<=end,"Invalid model runtime bounds.");
            int h=checked(str+I32(source,str-4));Check(h>=str&&h+56<=end,"Invalid mesh header bounds.");
            return U32(source,0)==0x01000006?source[h+43]:0;
        }
        catch(OverflowException ex){throw new InvalidDataException("Invalid model header size.",ex);}
        catch(ArgumentOutOfRangeException ex){throw new InvalidDataException("Invalid model header offset.",ex);}
    }

    static SeamModels.Vertex[] CompatibleLoop(byte[] b,Connection[] rows)
    {
        var matches=new List<SeamModels.Vertex[]>();
        // Both models must have one unique actual open skin rim containing all
        // reference positions. UV seam duplicates are accepted only at same position.
        foreach(var mesh in SeamModels.Read(b).Where(m=>m.Material.EndsWith("_fac_a.mtrl",StringComparison.Ordinal)))
        foreach(var loop in mesh.Loops)
        {
            if(loop.Length<rows.Length||loop.Length>rows.Length*3)continue;
            if(loop.Any(v=>v.Basis is null)||loop.Any(v=>!rows.Any(r=>Vector3.Distance(v.Position,r.Position)<=PositionTolerance)))continue;
            if(rows.Any(r=>!loop.Any(v=>Vector3.Distance(v.Position,r.Position)<=PositionTolerance&&
                Vector3.Dot(v.Basis!.Normal,Vector3.Normalize(r.Normal))>=NormalDotTolerance)))continue;
            if(loop.Any(v=>!rows.Any(r=>Vector3.Distance(v.Position,r.Position)<=PositionTolerance&&
                Vector3.Dot(v.Basis!.Normal,Vector3.Normalize(r.Normal))>=NormalDotTolerance)))continue;
            matches.Add(loop);
        }
        Check(matches.Count==1,"Face neck rim differs from the reference connection points or is ambiguous.");
        return matches[0];
    }

    // Native connection records refer to slots in the face's first bone table.
    // Do not repair a sculpt whose actual neck vertices don't also use the
    // vanilla 60/40 neck/spine blend. Check every UV duplicate at each rim point.
    static void CheckWeights(byte[] b,Layout l,Connection[] rows)
    {
        int h=l.Header,decl=U16(b,12),str=68+136*decl+8,count=U16(b,h+4);
        int mesh=checked(l.Lod+180+((b[h+27]&16)!=0?120:0));
        int materials=checked(mesh+36*count+4*U16(b,h+6)+20*b[h+26]+16*U16(b,h+8)+12*U16(b,h+38));
        int skinCount=0;var seen=new bool[rows.Length];
        for(int i=U16(b,l.Lod);i<U16(b,l.Lod)+U16(b,l.Lod+2);i++)
        {
            Check(i<count&&i<decl,"Invalid face mesh index.");int m=mesh+36*i,mat=U16(b,m+8);
            Check(mat<U16(b,h+10),"Invalid face material index.");
            int name=checked(str+I32(b,materials+mat*4));Check(name>=str&&name<h,"Invalid face material string.");
            int end=Array.IndexOf(b,(byte)0,name,h-name);Check(end>name,"Invalid face material string.");
            if(!Encoding.UTF8.GetString(b,name,end-name).EndsWith("_fac_a.mtrl",StringComparison.OrdinalIgnoreCase))continue;
            skinCount++;Check(U16(b,m+14)==0,"Face skin does not use the first bone table.");
            int pos=-1,weights=-1,indices=-1;
            for(int j=0;j<17;j++)
            {
                int p=68+136*i+j*8;if(b[p]==255)break;if(b[p+4]!=0)continue;
                switch(b[p+3]){case 0:Check(pos<0,"Duplicate position attribute.");pos=p;break;
                    case 1:Check(weights<0,"Duplicate weight attribute.");weights=p;break;
                    case 2:Check(indices<0,"Duplicate bone-index attribute.");indices=p;break;}
            }
            Check(pos>=0&&weights>=0&&indices>=0&&b[pos+2]==2,"Unsupported face position/weight format.");
            int N(int e)=>b[e+2] switch{5 or 8=>4,17=>8,_=>0};
            int n=N(weights);Check(n>0&&n==N(indices),"Unsupported face bone weight/index packing.");
            int vertices=U16(b,m),vsize=I32(b,40);
            int Attr(int e,int v,int size)
            {
                int stream=b[e],offset=b[e+1];Check(stream<3&&stream<(b[m+35]&3),"Unsupported face vertex stream.");
                int stride=b[m+32+stream];Check(offset+size<=stride,"Invalid face vertex stride.");
                int p=checked(l.VertexStart+I32(b,m+20+4*stream)+stride*v+offset);
                Check(p>=l.VertexStart&&(long)p+size<=l.VertexStart+(long)vsize,"Vertex outside model data.");return p;
            }
            for(int v=0;v<vertices;v++)
            {
                var p=XYZ(b,Attr(pos,v,12));
                for(int r=0;r<rows.Length;r++)
                {
                    if(Vector3.Distance(p,rows[r].Position)>PositionTolerance)continue;
                    seen[r]=true;int wa=Attr(weights,v,n),ia=Attr(indices,v,n),neck=0,spine=0;
                    for(int j=0;j<n;j++)
                    {
                        int w=b[wa+j];if(w==0)continue;
                        string bone=BoneAt(l,b[ia+j]);
                        if(bone=="j_kubi")neck+=w;
                        else if(bone=="j_sebo_c")spine+=w;
                        else throw new InvalidDataException("Face uses a different bone at the neck edge.");
                    }
                    Check(neck==153&&spine==102,"Face neck vertices do not have the vanilla 60/40 bone weights.");
                }
            }
        }
        Check(skinCount==1&&seen.All(v=>v),"Cannot establish exact neck-edge skin weights.");
    }

    public static byte[] Restore(byte[] source,byte[] reference)
    {
        var target=Read(source,true);var vanilla=Read(reference,false);
        Check(vanilla.Count is >=8 and <=32,"Reference does not have recognizable vanilla neck connection records.");
        var rows=Records(reference,vanilla);
        for(int i=0;i<rows.Length;i++)for(int j=0;j<i;j++)Check(Vector3.Distance(rows[i].Position,rows[j].Position)>PositionTolerance,"Duplicate reference connection point.");
        // Verify material race and exact matching neck geometry in each model.
        string? Race(byte[] b)=>SeamModels.Read(b).Where(m=>m.Material.EndsWith("_fac_a.mtrl",StringComparison.Ordinal))
            .Select(m=>m.Material).Where(s=>s.Length>8&&s.StartsWith("mt_c",StringComparison.Ordinal)&&s.AsSpan(4,4).ToString().All(char.IsAsciiDigit))
            .Select(s=>s.Substring(3,5)).Distinct().SingleOrDefault();
        var targetRace=Race(source);Check(targetRace is not null&&targetRace==Race(reference),"Vanilla face reference is for a different race.");
        _=CompatibleLoop(source,rows); // validated source's actual skin geometry, not a filename guess.
        _=CompatibleLoop(reference,rows);
        CheckWeights(source,target,rows);CheckWeights(reference,vanilla,rows);
        int a=BoneSlot(target,"j_kubi"),c=BoneSlot(target,"j_sebo_c");
        Check(a is >=0 and <=255&&c is >=0 and <=255&&a!=c,"Sculpt does not expose required neck and spine bones in its first table.");
        int extra=checked(rows.Length*RecordSize),at=target.Insertion;
        var result=new byte[checked(source.Length+extra)];
        Array.Copy(source,0,result,0,at);Array.Copy(source,at,result,at+extra,source.Length-at);
        for(int i=0;i<rows.Length;i++)
        {
            // Transfer byte-identical reference position/normal/flags; only remap bone slots.
            int p=at+i*RecordSize;rows[i].Raw.CopyTo(result,p);result[p+28]=(byte)a;result[p+29]=(byte)c;
        }
        Put32(result,8,checked(U32(source,8)+(uint)extra));
        result[target.Header+43]=(byte)rows.Length;
        for(int i=0;i<3;i++)
        {
            int l=target.Lod+60*i;
            foreach(var p in new[]{16+i*4,28+i*4,l+32,l+52,l+56})
            {
                uint old=U32(source,p);if(old!=0)Put32(result,p,checked(old+(uint)extra));
            }
            // Preserve unused LOD ranges; only LOD0 owns these records.
            result[l+40]=(byte)(i==0?0:rows.Length);result[l+41]=(byte)(i==0?rows.Length:0);
        }
        // Reparse the result and ensure the complete undisplaced model payload is unchanged.
        var checkedResult=Read(result,false);
        Check(checkedResult.Count==rows.Length&&checkedResult.VertexStart==target.VertexStart+extra&&checkedResult.Insertion==at&&
            source.AsSpan(at).SequenceEqual(result.AsSpan(at+extra)),"Restored model failed independent layout/payload verification.");
        _=Records(result,checkedResult);
        return result;
    }
}