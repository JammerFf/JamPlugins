using System.Numerics;
namespace JTweaks.Hair;
internal static partial class NativeHairExport
{
    // Private next hypothesis: keep HairA a MOVING NONROOT node.
    // Replace only the generated unweighted physical tail with a virtual tip.
    internal static Result BuildSameChainVirtualCandidate(Assets assets,byte[] calibration,LiftPlan plan,
        HairPoseSolver.HairALiftSettings settings,float virtualLeverMultiplier,bool explicitlyAllowPreview,bool zeroTipAnimation=false,bool includeTurn=true)
    {
        Check(explicitlyAllowPreview&&plan.ExperimentalPreviewEligible&&!plan.CandidatePassed,
            "The same-chain virtual orientation design is experimental only.");
        Check(float.IsFinite(virtualLeverMultiplier)&&virtualLeverMultiplier is >=1 and <=4,"Unsupported virtual tip lever.");
        Check(plan.Anchors.All(x=>x.Node is 1 or 2)&&plan.Anchors.Any(x=>x.Node==1)&&plan.Anchors.Any(x=>x.Node==2),
            "Need a fitted carrier and orientation ray, with no third-node force.");
        var built=BuildCandidate(assets,calibration,includeTurn,plan,allowExperimentalLift:true,experimentalTurnPriorSettings:includeTurn?settings:null);
        var rig=ReadLegacyRig(built.Skeleton);var source=Strict(built.Physics);
        var cap=ReadCapture(calibration,assets);var original=Strict(assets.HairPhysics);var oldRig=ReadLegacyRig(assets.Skeleton);
        var (oldSim,_)=FindOriginal(original,oldRig,cap,HairCollision.ModelBones(assets.Model));
        int si=original.Simulators.IndexOf(oldSim);var sim=source.Simulators[si];int index=sim.Chains.Count-1;
        Check(index==oldSim.Chains.Count&&sim.Chains[index].Nodes.Count==4&&sim.Pins.Count==0&&sim.Connectors.Count==0&&sim.Springs.Count==0&&sim.CollisionConnectors.Count==0,"Unexpected generated carrier topology.");
        var old=sim.Chains[index].Clone();string guide=old.Nodes[0].Bone.Text,ha=old.Nodes[1].Bone.Text,tail=old.Nodes[2].Bone.Text;
        Check(old.Nodes[3].Bone.IsEmpty&&old.Collisions.Count==0&&old.Nodes.All(n=>n.GravityScale==0&&n.WindScale==0&&n.CollisionFlags==0&&n.ContinuousCollisionFlags==0),"Generated lift chain has unsupported constraints.");
        var modelNames=HairCollision.ModelBones(built.Model);Check(modelNames.Contains(ha)&&!modelNames.Contains(guide)&&!modelNames.Contains(tail),"Only HA may have mesh weights; tail must remain unweighted.");
        int g=Array.FindIndex(rig.Bones,x=>x.Name==guide),h=Array.FindIndex(rig.Bones,x=>x.Name==ha),t=Array.FindIndex(rig.Bones,x=>x.Name==tail);
        Check(g>=0&&h>g&&t>h&&rig.Bones[h].Parent==g&&rig.Bones[t].Parent==h,"Original lift guide hierarchy differs.");
        var reference=NativeHairLiftFitter.ReadBodyReference(assets.BodySkeleton!,assets.BodyPhysics);var targetTip=reference.HairBLocalP*virtualLeverMultiplier;
        Check(targetTip.Length() is >.01f and <.36f,"Independent orientation virtual tip outside bounds.");
        var p0=sim.PostAlignments.Select(x=>x.Clone()).ToArray();
        Check(sim.Attracts.Where(x=>x.Chain==index).All(x=>x.Node is 1 or 2)&&p0.Where(x=>x.Chain==index).Select(x=>x.Node).SequenceEqual(new short[]{1,2}),"Unexpected lift attraction/postalignment refs.");
        var modified=old.Clone();modified.Nodes=[old.Nodes[0].Clone(),old.Nodes[1].Clone(),old.Nodes[2].Clone()];modified.Nodes[2].Bone=PhybName.Empty;modified.Nodes[2].ConeMaxAngle=MathF.PI;modified.Nodes[2].ConeAxisOffset=Unit(reference.HairBLocalP);if(zeroTipAnimation)modified.Nodes[2].AttractByAnimation=0;
        modified.LastBoneOffset=targetTip;sim.Chains[index]=modified;
        sim.PostAlignments.RemoveAll(x=>x.Chain==index&&x.Node==2);
        var ph=source.ToBytes();var proof=Strict(ph);var ps=proof.Simulators[si];
        Check(ps.Chains.Count==index+1&&ps.Chains[index].Nodes.Select(x=>x.Bone.Text).SequenceEqual(new[]{guide,ha,""})&&ps.Chains[index].LastBoneOffset==targetTip,"Virtual-tip chain did not serialize correctly.");
        Check(ps.Attracts.Where(x=>x.Chain==index).All(x=>x.Node is 1 or 2)&&ps.PostAlignments.Where(x=>x.Chain==index).Select(x=>x.Node).SequenceEqual(new short[]{1}),"Unexpected same-chain alignment/anchor refs.");
        ps.Chains[index]=old;ps.PostAlignments.Clear();ps.PostAlignments.AddRange(p0);
        Check(proof.ToBytes().SequenceEqual(built.Physics),"Same-chain reversal did not restore original combined candidate.");
        return built with{Physics=ph,Warning="EXPERIMENTAL one moving HairA node and virtual orientation tip. This avoids the second-root reset but native position/orientation coupling remains unverified. "+built.Warning};
    }
}
