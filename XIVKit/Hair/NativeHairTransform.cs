using System.Numerics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JTweaks.Hair;

internal static partial class NativeHairExport
{
    static string Unique(string basis,HashSet<string> occupied)
    {
        for(int i=0;i<100;i++){var n=i==0?basis:basis+"_"+i;if(n.Length<=31&&occupied.Add(n))return n;}
        throw new InvalidDataException("Too many existing native hair bone names.");
    }
    static Rig AddSquare(Rig rig,FitReport fit,HashSet<string> occupied,PhybSimulator sim,int chainIndex)
    {
        var list=rig.Bones.ToList();int idx=list.FindIndex(n=>n.Name==fit.Root);Check(idx>0&&list[idx].Parent==0,"Square root parent changed.");
        var chain=sim.Chains[chainIndex];Check(chain.Nodes[0].Bone.Text==fit.Root,"Source chain root changed.");
        var root=Local(list[idx]);var gp=V(fit.GuidePosition);var gq=Q(fit.GuideRotation);Check(Vector3.Distance(root.P,gp)<1e-6f,"Fit root position changed.");
        Check(fit.BendSign is -1 or 1,"Invalid square sign.");var bend=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,fit.BendSign*MathF.PI/2);
        var pre=Unit(gq*bend*bend*bend);var newRoot=Unit(Quaternion.Inverse(pre)*root.Q);
        var guides=Enumerable.Range(0,4).Select(i=>Unique("j_ex_h_xkturn_"+i,occupied)).ToArray();
        const float L=.10f;
        var added=new List<Bone>{new(guides[0],0,PoseBytes(gp,gq))};
        for(int j=1;j<4;j++)added.Add(new(guides[j],idx+j-1,PoseBytes(Vector3.UnitX*L,bend)));
        var output=new List<Bone>();
        for(int i=0;i<list.Count;i++){
            if(i==idx){output.AddRange(added);output.Add(new(list[i].Name,idx+3,PoseBytes(Vector3.UnitX*L,newRoot)));}
            else {int p=list[i].Parent;output.Add(list[i] with {Parent=p>=idx?p+4:p});}
        }
        var result=new Rig(rig.Prefix,output.ToArray());VerifyBind(rig,result);
        var world=World(result);var points=guides.Select(n=>world[n].P).Append(world[fit.Root].P).ToArray();
        Check(Vector3.Distance(points[0],points[^1])<1e-6f,"Square bind did not close.");
        for(int i=0;i<4;i++){var d=points[i+1]-points[i];Check(Math.Abs(d.Length()-L)<1e-6f,"Square link length changed.");if(i>0)Check(Math.Abs(Vector3.Dot(Unit(d),Unit(points[i]-points[i-1])))<1e-5f,"Square bend is not perpendicular.");}
        var axis=chain.Nodes[0].ConeAxisOffset;chain.Nodes[0].ConeAxisOffset=Vector3.Transform(axis,Quaternion.Inverse(pre));
        Check(Vector3.Distance(Vector3.Transform(chain.Nodes[0].ConeAxisOffset,pre),axis)<1e-6,"Original root cone rebase failed.");
        var ns=new List<PhybNode>();for(int i=0;i<4;i++)ns.Add(new(){Bone=PhybName.From(guides[i]),Radius=.01f,AttractByAnimation=0,WindScale=0,GravityScale=0,ConeMaxAngle=i==0?2.0943951f:.5f*MathF.PI/180,ConeAxisOffset=i==0?Vector3.Transform(Vector3.UnitX,gq):Vector3.UnitY*fit.BendSign,CollisionFlags=0,ContinuousCollisionFlags=0});
        chain.Nodes.InsertRange(0,ns);foreach(var x in sim.Attracts.Where(x=>x.Chain==chainIndex))x.Node+=4;
        Check(fit.Bones.Length==2&&fit.Offsets.Length==2&&fit.Weights.Length==2&&Math.Abs(fit.Weights.Sum()-1)<1e-5f&&fit.Weights.All(x=>x>0&&x<1),"Invalid turn anchor fit.");
        for(int i=0;i<2;i++)sim.Attracts.Add(new(){Bone=PhybName.From(fit.Bones[i]),Chain=(short)chainIndex,Node=1,Offset=V(fit.Offsets[i]),Stiffness=.04f*fit.Weights[i]});
        return result;
    }
    // Same-size replacement is intentionally simpler than a generalized MDL string-table
    // relocation. Only one original bone-name string changes; all vertices, indices,
    // palettes and offsets are preserved. Other name table references may not alias it.
    static byte[] RenameHairA(byte[] b,string name)
    {
        Check(name.Length==8&&Encoding.ASCII.GetByteCount(name)==8,"Same-size native bone name required.");
        var old=HairCollision.ModelBones(b);Check(old.Count(n=>n=="j_kami_a")==1&&!old.Contains(name),"Expected exactly one distinct Hair A model bone.");
        int vb=I(b,16),decl=U(b,12),sh=68+136*decl,str=sh+8,h=checked(str+I(b,sh+4));
        int mc=U(b,h+4),ac=U(b,h+6),sc=U(b,h+8),mcnt=U(b,h+10),bc=U(b,h+12);
        int mt=checked(h+56+32*U(b,h+24)+180+((b[h+27]&16)!=0?120:0));int attr=mt+36*mc,materials=attr+4*ac+20*b[h+26]+16*sc+12*U(b,h+38),bones=materials+4*mcnt;
        Check(I(b,0)==0x01000006&&bones+4*bc<=vb&&h<=vb,"Unsupported lift MDL layout.");
        int hairOffset=-1;var occurrences=0;
        for(int i=0;i<bc;i++){
            int off=I(b,bones+4*i);int loc=str+off;Check(loc>=str&&loc<h,"Invalid original bone name offset.");
            if(loc+9<=h&&b.AsSpan(loc,9).SequenceEqual("j_kami_a\0"u8)){hairOffset=off;occurrences++;}
        }
        Check(occurrences==1&&hairOffset>=0,"Ambiguous Hair A palette string.");
        for(int i=0;i<ac;i++)Check(I(b,attr+4*i)!=hairOffset,"Hair A string aliased by attribute.");
        for(int i=0;i<mcnt;i++)Check(I(b,materials+4*i)!=hairOffset,"Hair A string aliased by material.");
        // The known V6 per-shape fixed entry size is 16. Verify string offsets separately
        // before any rename; unknown shape table layout fails closed.
        int tc=U(b,h+14),table=bones+4*bc,tableEnd=table+4*tc+2*U(b,h+44),shapeCount=U(b,h+16);
        Check(tableEnd>=bones&&tableEnd+16*shapeCount<=vb,"Invalid native shape table.");
        for(int i=0;i<shapeCount;i++){int off=I(b,tableEnd+16*i);Check(off>=0&&off<h-str&&off!=hairOffset,"Invalid or aliased shape string.");}
        var x=(byte[])b.Clone();Encoding.ASCII.GetBytes(name).CopyTo(x,str+hairOffset);
        Check(HairCollision.ModelBones(x).SequenceEqual(old.Select(n=>n=="j_kami_a"?name:n)),"Hair A rename changed other palette names.");
        Check(x.AsSpan(vb).SequenceEqual(b.AsSpan(vb)),"Vertex/index data changed.");
        for(int i=0;i<b.Length;i++)if(i<str+hairOffset||i>=str+hairOffset+8)Check(x[i]==b[i],"Unexpected model edit.");
        return x;
    }
    static (Rig,byte[]) AddLift(Rig rig,byte[] model,LiftPlan plan,Assets assets,Capture cap,HashSet<string> occupied,PhybSimulator sim,PhybFile file,bool allowExperimentalLift)
    {
        Check(plan.CandidatePassed||(allowExperimentalLift&&plan.ExperimentalPreviewEligible),"Lift fit failed the offline gate; explicit partial-preview eligibility required.");
        Check(plan.ModelHash==Hash(assets.Model)&&plan.HairHash==Hash(assets.HairPhysics)&&plan.BodyHash==Hash(assets.BodyPhysics)&&plan.SkeletonHash==assets.SkeletonSha256&&plan.CaptureHash==cap.Hash,"Lift plan asset/capture mismatch.");
        Check(assets.BodySkeleton is not null&&assets.BodySkeletonSha256 is not null&&Hash(assets.BodySkeleton)==assets.BodySkeletonSha256&&plan.BodySkeletonHash==assets.BodySkeletonSha256,"Body reference skeleton is not verified.");
        var reference=NativeHairLiftFitter.ReadBodyReference(assets.BodySkeleton!,assets.BodyPhysics);
        Check(reference.SkeletonHash==plan.BodySkeletonHash&&reference.Provenance==plan.BindProvenance,"Lift bind provenance mismatch.");
        var gp=V(plan.GuideP);var gq=Q(plan.GuideQ);var hp=V(plan.HelperP);var hq=Q(plan.HelperQ);var tp=V(plan.TailLocalP);var tq=Q(plan.TailLocalQ);var tip=V(plan.TipOffset);
        Check(Vector3.Distance(hp,reference.HairAP)<1e-6f&&Angle(hq,reference.HairAQ)<.001f&&Vector3.Distance(tp,reference.HairBLocalP)<1e-6f&&Angle(tq,reference.HairBLocalQ)<.001f&&Vector3.Distance(tip,reference.TipOffset)<1e-6f,"Lift helper does not preserve exact native body bind.");
        Check(Vector3.Distance(hp,gp) is >.035f and <.45f&&tp.Length() is >.01f and <.25f&&tip.Length() is >.01f and <.25f,"Unsupported lift chain length.");
        Check(Vector3.Dot(Unit(hp-gp),Vector3.Transform(Vector3.UnitX,gq))>.9999f,"Lift guide axis does not match helper rest.");
        var name="j_hair_a";Check(occupied.Add(name),"Lift helper name collides with existing bone.");
        var guide=Unique("j_ex_h_xklift_g",occupied);var tail=Unique("j_ex_h_xklift_t",occupied);
        var helperLocal=Relative(new(hp,hq),new(gp,gq));var bones=rig.Bones.ToList();int idx=bones.Count;
        bones.Add(new(guide,0,PoseBytes(gp,gq)));bones.Add(new(name,idx,PoseBytes(helperLocal.P,helperLocal.Q)));bones.Add(new(tail,idx+1,PoseBytes(tp,tq)));
        var result=new Rig(rig.Prefix,bones.ToArray());VerifyBind(rig,result);
        var bmod=RenameHairA(model,name);int c=sim.Chains.Count;var source=sim.Chains[0];
        var chain=new PhybChain{Type=0,Dampening=.35f,MaxSpeed=source.MaxSpeed,Friction=source.Friction,CollisionDampening=source.CollisionDampening,RepulsionStrength=source.RepulsionStrength,LastBoneOffset=tip,
            Nodes=[new(){Bone=PhybName.From(guide),Radius=.01f,ConeMaxAngle=2.0943951f,ConeAxisOffset=Unit(hp-gp)},
                new(){Bone=PhybName.From(name),Radius=.01f,ConeMaxAngle=MathF.PI/2,AttractByAnimation=.005f,ConeAxisOffset=Unit(Vector3.Transform(Vector3.Transform(tp,hq),Quaternion.Inverse(gq)))},
                new(){Bone=PhybName.From(tail),Radius=.01f,ConeMaxAngle=MathF.PI,AttractByAnimation=.0025f,ConeAxisOffset=Unit(Vector3.Transform(tip,tq))},
                new(){Bone=PhybName.Empty,Radius=.01f,ConeMaxAngle=MathF.PI,AttractByAnimation=.0025f,ConeAxisOffset=Unit(tip)}]};
        sim.Chains.Add(chain);
        Check(plan.Anchors.Length is >=3 and <=12&&plan.Anchors.GroupBy(a=>a.Node).All(x=>x.Count()<=3)&&plan.Anchors.Select(a=>(a.Node,a.Bone)).Distinct().Count()==plan.Anchors.Length,"Invalid lift plan anchors.");
        foreach(var a in plan.Anchors){
            Check(a.Node is >=1 and <=3&&cap.Samples.All(s=>s.Baseline.ContainsKey(a.Bone))&&PhybName.IsValid(a.Bone)&&(a.Bone is "j_kao" or "j_kami_a" or "j_kubi" or "j_sebo_a" or "j_sebo_b" or "j_sebo_c" or "j_sako_l" or "j_sako_r" or "j_mune_l" or "j_mune_r")
                &&float.IsFinite(a.Stiffness)&&a.Stiffness>0&&a.Stiffness<=.15f&&V(a.Offset).Length()<.65f,"Unverified lift attraction.");
            // j_kao and j_kami_a are canonical body anchors even if head name exists in hair rig.
            sim.Attracts.Add(new(){Bone=PhybName.From(a.Bone),Chain=(short)c,Node=(short)a.Node,Offset=V(a.Offset),Stiffness=a.Stiffness});
        }
        if(plan.Alignment is { } align){
            Check(reference.AlignmentRadius is { } radius&&Math.Abs(radius-align.Radius)<.00001f&&align.StartBone=="j_kami_a"&&align.EndBone=="j_kami_a"&&align.Nodes.SequenceEqual(new[]{1,2})&&V(align.StartOffset).Length()<.5f&&V(align.EndOffset).Length()<.5f&&Vector3.Distance(V(align.StartOffset),V(align.EndOffset))>.02f,"Unverified native lift postalignment.");
            var names=file.Collision.Names.Select(n=>n.Text).ToHashSet(StringComparer.Ordinal);var cn=Unique("x_twist",names);
            file.Collision.Capsules.Add(new(){Name=PhybName.From(cn),StartBone=PhybName.From(align.StartBone),EndBone=PhybName.From(align.EndBone),StartOffset=V(align.StartOffset),EndOffset=V(align.EndOffset),Radius=align.Radius});
            foreach(var node in align.Nodes)sim.PostAlignments.Add(new(){Chain=(short)c,Node=(short)node,CollisionName=PhybName.From(cn)});
        }
        return(result,bmod);
    }
    internal static Result BuildCandidate(Assets assets,byte[] calibration,bool includeTurn,LiftPlan? lift,bool explicitTurnOnly=false,bool allowExperimentalLift=false,HairPoseSolver.HairALiftSettings? experimentalTurnPriorSettings=null)
    {
        Check(Hash(assets.Skeleton)==assets.SkeletonSha256,"Skeleton hash differs from captured binding.");
        Check(HairCollision.IsHairModel(assets.ModelPath)&&HairCollision.IsHairPhysics(assets.HairPath),"Unrecognized target resource path.");
        Check(assets.SkeletonPath==assets.HairPath.Replace("/phy_","/skl_").Replace(".phyb",".sklb"),"Hair skeleton resource path differs from resolved physics path.");
        var rig=ReadLegacyRig(assets.Skeleton);var original=rig;var cap=ReadCapture(calibration,assets);
        Check(includeTurn||lift is not null,"No requested native component.");
        Check(!cap.HasLift||lift is not null||explicitTurnOnly,"Captured lift requires a fitted lift plan. Explicitly choose a turn-only diagnostic to omit it.");
        Check(lift is null||cap.HasLift,"Capture has no lift correction.");
        var f=Strict(assets.HairPhysics);var (sim,chain)=FindOriginal(f,rig,cap,HairCollision.ModelBones(assets.Model));int simIndex=f.Simulators.IndexOf(sim);int originalChains=sim.Chains.Count;int originalCapsules=f.Collision.Capsules.Count;var originalCone=sim.Chains[chain].Nodes[0].ConeAxisOffset;int originalAttracts=sim.Attracts.Count;int originalAlignments=sim.PostAlignments.Count;
        var occupied=rig.Bones.Select(b=>b.Name).Concat(HairCollision.ModelBones(assets.Model)).ToHashSet(StringComparer.Ordinal);
        // Keep canonical targets separate from new-bone collision test; capture names
        // are checked below when selecting actual native anchors.
        FitReport? fit=null;var model=assets.Model;
        Check(experimentalTurnPriorSettings is null||includeTurn&&allowExperimentalLift&&lift is not null,"Combined experimental prior requires explicit preview and lift plan.");
        string? priorWarning=null;
        if(includeTurn){if(experimentalTurnPriorSettings is null){fit=FitTurn(assets,calibration);Check(fit.Passed,fit.Warning);}else{
          using var doc=JsonDocument.Parse(calibration);var sourceSettings=JsonSerializer.Deserialize<HairPoseSolver.HairALiftSettings>(doc.RootElement.GetProperty("Clips")[0].GetProperty("Binding").GetProperty("Lift").GetRawText());Check(sourceSettings==experimentalTurnPriorSettings,"Synthetic capture lift/turn settings differ from requested export.");
          var prior=FitExperimentalTurnPrior(assets,experimentalTurnPriorSettings);Check(prior.PreviewEligible&&prior.Fit.Root==cap.Chain[0],"Experimental turn prior failed native bounds or source chain mismatch.");fit=prior.Fit;priorWarning=prior.Warning;
        }rig=AddSquare(rig,fit,occupied,sim,chain);}
        if(lift is not null){(rig,model)=AddLift(rig,model,lift,assets,cap,occupied,sim,f,allowExperimentalLift);}
        var skeleton=WriteRig(rig);VerifyBind(original,ReadLegacyRig(skeleton));var phyb=f.ToBytes();var proof=Strict(phyb);var ps=proof.Simulators[simIndex];if(lift is not null){ps.Chains.RemoveAt(originalChains);ps.Attracts.RemoveAll(x=>x.Chain==originalChains);ps.PostAlignments.RemoveRange(originalAlignments,ps.PostAlignments.Count-originalAlignments);proof.Collision.Capsules.RemoveRange(originalCapsules,proof.Collision.Capsules.Count-originalCapsules);}if(includeTurn){ps.Attracts.RemoveRange(originalAttracts,2);foreach(var x in ps.Attracts.Where(x=>x.Chain==chain))x.Node-=4;ps.Chains[chain].Nodes.RemoveRange(0,4);ps.Chains[chain].Nodes[0].ConeAxisOffset=originalCone;}Check(proof.ToBytes().SequenceEqual(assets.HairPhysics),"Original physics bytes failed exact restoration.");
        string warning=lift is not null&&!lift.CandidatePassed?"EXPERIMENTAL partial lift preview: "+lift.PreviewWarning:cap.HasLift&&lift is null?"TURN ONLY diagnostic; recorded lift intentionally omitted.":"Private native candidate.";return new(model,skeleton,phyb,fit,lift is not null,includeTurn,cap.Hash,(priorWarning is null?warning:priorWarning+" "+warning)+" Not verified equivalent; test idle, turns, prone and recovery in game before sharing.");
    }
    // Caller must verify the ID is unused both in game resources and all installed
    // mod metadata. Deliberately refuse if no occupancy check is supplied.
    internal static void ExportCandidate(Assets assets,Result result,ushort id,string path,Func<ushort,bool> isOccupied)
    {
        Check(id is >=9700 and <=9999&&!isOccupied(id),"Choose an unused isolated hair skeleton ID.");
        var m=Regex.Match(assets.ModelPath,@"^chara/human/(c([0-9]{4}))/obj/hair/h([0-9]{4})/model/",RegexOptions.CultureInvariant);
        Check(m.Success,"Model path cannot be converted to EST.");int raceCode=int.Parse(m.Groups[2].Value),set=int.Parse(m.Groups[3].Value);
        Check(raceCode%100==1&&raceCode/100 is >=1 and <=18&&set>0,"Unsupported player race/hair slot.");
        string[] races=["Midlander","Highlander","Elezen","Miqote","Roegadyn","Lalafell","AuRa","Hrothgar","Viera"];
        var race=races[(raceCode/100-1)/2];var gender=(raceCode/100)%2==1?"Male":"Female";string c=m.Groups[1].Value,h=$"h{id:D4}";
        // Keep the exporter local and non-overwriting, like existing HairCollision.Export.
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\")||!path.EndsWith(".pmp",StringComparison.OrdinalIgnoreCase)||File.Exists(path)||new DriveInfo(Path.GetPathRoot(path)!).DriveType==DriveType.Network)throw new IOException("Choose a new local PMP filename.");
        string parent=Path.GetDirectoryName(path)!;for(DirectoryInfo? d=new(parent);d is not null;d=d.Parent)if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose a folder outside linked locations.");
        string tmp=Path.Combine(parent,Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write))using(var zip=new ZipArchive(fs,ZipArchiveMode.Create)){
                void Bytes(string n,byte[] b){using var entry=zip.CreateEntry(n,CompressionLevel.Fastest).Open();entry.Write(b);}
                void Json<T>(string n,T v){using var entry=zip.CreateEntry(n).Open();JsonSerializer.Serialize(entry,v);}
                Bytes("physics/hair.phyb",result.Physics);Bytes("skeleton/hair.sklb",result.Skeleton);
                var redirects=new Dictionary<string,string>{{ $"chara/human/{c}/skeleton/hair/{h}/phy_{c}{h}.phyb","physics/hair.phyb"},{ $"chara/human/{c}/skeleton/hair/{h}/skl_{c}{h}.sklb","skeleton/hair.sklb"}};
                if(result.IncludesLift){Bytes("models/hair.mdl",result.Model);redirects.Add(assets.ModelPath,"models/hair.mdl");}
                Json("meta.json",new{FileVersion=3,Name=Path.GetFileNameWithoutExtension(path),Author="Local edit",Description=result.Warning+" Keep original mods enabled; respect original artists' terms.",Version="1.0",Website="",ModTags=Array.Empty<string>(),Image=""});
                Json("default_mod.json",new{Files=redirects,FileSwaps=new Dictionary<string,string>(),Manipulations=new[]{new{Type="Est",Manipulation=new{Gender=gender,Race=race,SetId=set,Slot="Hair",Entry=(int)id}}}});
            }File.Move(tmp,path,false);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
