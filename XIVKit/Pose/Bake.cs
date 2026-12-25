// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;
using FFXIVClientStructs.Havok.Animation;
using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using FFXIVClientStructs.Havok.Common.Base.Types;
using InstantEdit.Services.Animations;
namespace JamsPoseTool;

internal static unsafe class Bake
{
    // Private loaded animation graph, never the active actor's pose.
    // The game-thread caller explicitly triggers this operation.
    internal static byte[] Run(AnimationNative native, byte[] input, byte[] skeletonFile, int entryIndex, List<BoneEdit> edits, string workDirectory, bool allEntries=false,bool automaticBase=true)
    {
        native.EnsureAvailable();
        var pap=new AnimationPap(input);
        if(pap.ModelType!=0 || entryIndex<0 || entryIndex>=pap.Entries.Length)throw new InvalidDataException("Choose a human body animation.");
        int index=pap.Entries[entryIndex].Binding;
        if(!allEntries&&pap.Entries.Count(x=>x.Binding==index)!=1)throw new InvalidDataException("Multiple PAP entries share this clip; use active configuration to edit all entries.");
        Directory.CreateDirectory(workDirectory);
        string file=Path.Combine(workDirectory,Guid.NewGuid().ToString("N")+".hkx"), motion=Path.Combine(workDirectory,Guid.NewGuid().ToString("N")+".hkx");
        using var doc=new AnimationNative.Document(pap.Havok);
        using var skelDoc=new AnimationNative.Document(AnimationPap.SkeletonHavok(skeletonFile));
        using var arena=new AnimationNative.Arena();
        var c=doc.Container;
        if(index<0||index>=c->Bindings.Length||index>=c->Animations.Length||skelDoc.Container->Skeletons.Length!=1)
            throw new InvalidDataException("Unexpected bindings or skeleton count.");
        var binding=c->Bindings[index].ptr;
        if(binding==null||binding->Animation.ptr==null)throw new InvalidDataException("Missing binding.");
        var original=binding->Animation.ptr;
        if(c->Animations[index].ptr!=original)throw new InvalidDataException("Binding is not aligned with the animation array.");
        for(int i=0;i<c->Bindings.Length;i++)if(i!=index && c->Bindings[i].ptr!=null && c->Bindings[i].ptr->Animation.ptr==original)throw new InvalidDataException("Shared animation is unsupported.");
        if(binding->BlendHint.Storage!=0)throw new InvalidDataException("Additive clips need a separate conversion method.");
        if(original->Type!=hkaAnimation.AnimationType.SplineCompressedAnimation && original->Type!=hkaAnimation.AnimationType.InterleavedAnimation)
            throw new InvalidDataException("First build supports spline and interleaved clips only (not predictive/quantized).");
        var skel=skelDoc.Container->Skeletons[0].ptr;
        if(skel==null||skel->Bones.Length is <1 or >4096)throw new InvalidDataException("Missing or invalid source skeleton.");
        AnimationNative.ValidateArray(skel->Bones,4096,"source skeleton bones");
        int n=skel->Bones.Length, tracks=original->NumberOfTransformTracks, floats=original->NumberOfFloatTracks;
        var sampleBinding=SamplingBinding(arena,binding,skel);
        AnimationNative.Sampler.Validate(skel,sampleBinding);
        if(!PoseInput.SkeletonNameMatches(binding->OriginalSkeletonName.String,skel->Name.String,skel->Bones[0].Name.String,pap.ModelId,automaticBase,tracks==n))
            throw new InvalidDataException($"Source skeleton name doesn't match this animation (PAP c{pap.ModelId:D4}: '{binding->OriginalSkeletonName.String ?? "<unnamed>"}', SKLB: '{skel->Name.String ?? "<unnamed>"}'; root '{skel->Bones[0].Name.String}'; {tracks}/{n} bone tracks).");
        var mapped=new bool[n];for(int t=0;t<tracks;t++)mapped[sampleBinding->TransformTrackToBoneIndices[t]]=true;
        var names=new Dictionary<string,int>(StringComparer.Ordinal);var protectedBones=new bool[n];
        for(int i=0;i<n;i++)
        {
            string name=skel->Bones[i].Name.String!;
            names.Add(name,i);
            var parent=skel->ParentIndices[i];
            // Protect face/head descendants, but do not protect the body just because the root is protected.
            protectedBones[i]=PoseInput.Protected(name) || (parent>=0 && protectedBones[parent] && skel->Bones[parent].Name.String is not ("n_root" or "j_root"));
        }
        var changes=new List<(int Bone,BoneEdit Edit)>();
        foreach(var edit in edits)
        {
            if(PoseInput.Protected(edit.Name))continue;
            if(edit.Slot!=0||edit.Partial!=0)continue; // do not touch face, gear, minions, or separate skeletons
            if(!names.TryGetValue(edit.Name,out int at))throw new InvalidDataException("Bone not in matching source skeleton: "+edit.Name);
            if(protectedBones[at])continue;
            if(edit.Stacks.Any(s=>s.Ik && s.Position.LengthSquared()>1e-12f))throw new InvalidDataException("This LivePose uses positional IK on "+edit.Name+". The first build does not bake IK; no output written.");
            if(!mapped[at])throw new InvalidDataException("This bone has no track in the original clip: "+edit.Name);
            changes.Add((at,edit));
        }
        if(changes.Count==0)throw new InvalidDataException("No supported body edits remain after head/neck/root protection.");
        changes.Sort((a,b)=>a.Bone.CompareTo(b.Bone));
        var prints=new string[c->Bindings.Length];var motions=new string[c->Bindings.Length];
        for(int i=0;i<prints.Length;i++){prints[i]=AnimationNative.Fingerprint(c->Bindings[i].ptr);motions[i]=AnimationNative.ExtractedMotionFingerprint(c->Bindings[i].ptr,motion);}
        string meta=AnimationNative.MetadataFingerprint(binding);
        // Reject extremely long or huge clips to keep a single explicit game-thread job bounded.
        int frames=Math.Max(2,AnimationNative.SourceFrameCount(original));
        if(frames>1800||original->Duration>60||tracks<1||(long)frames*n>300000)
            throw new InvalidDataException("Clip exceeds prototype size limit (60 seconds / 1800 frames).");
        var result=arena.Alloc<AnimationNative.Interleaved>();
        native.Initialize(result,original);
        result->Transforms=arena.Array<hkQsTransformf>(checked(frames*tracks));
        result->Floats=arena.Array<float>(checked(frames*floats));
        float Time(int f)=>original->Duration*(f/(float)(frames-1));
        using(var sampler=new AnimationNative.Sampler(skel,sampleBinding))
        {
            for(int f=0;f<frames;f++)
            {
                sampler.Sample(Time(f));
                var before=new ReadOnlySpan<hkQsTransformf>(sampler.Transforms,n).ToArray();
                foreach(var (bone,edit) in changes)
                {
                    foreach(var offset in edit.Stacks)
                    {
                        if(offset.Position.LengthSquared()>1e-12f)
                        {
                            var m=sampler.Pose->AccessBoneModelSpace(bone,(offset.Propagate&1)!=0?hkaPose.PropagateOrNot.Propagate:hkaPose.PropagateOrNot.DontPropagate);
                            m->Translation.X+=offset.Position.X;m->Translation.Y+=offset.Position.Y;m->Translation.Z+=offset.Position.Z;
                        }
                        if(Math.Abs(offset.Rotation.W)<0.9999999f)
                        {
                            var m=sampler.Pose->AccessBoneModelSpace(bone,(offset.Propagate&2)!=0?hkaPose.PropagateOrNot.Propagate:hkaPose.PropagateOrNot.DontPropagate);
                            AnimationNative.SetRotation(m,Quaternion.Normalize(AnimationNative.Rotation(*m)*offset.Rotation));
                        }
                        if(offset.Scale.LengthSquared()>1e-12f)
                        {
                            var m=sampler.Pose->AccessBoneModelSpace(bone,(offset.Propagate&4)!=0?hkaPose.PropagateOrNot.Propagate:hkaPose.PropagateOrNot.DontPropagate);
                            m->Scale.X+=offset.Scale.X;m->Scale.Y+=offset.Scale.Y;m->Scale.Z+=offset.Scale.Z;
                            if(m->Scale.X<=0||m->Scale.Y<=0||m->Scale.Z<=0)throw new InvalidDataException("Pose would produce a nonpositive scale.");
                        }
                    }
                }
                var local=sampler.Pose->GetSyncedPoseLocalSpace();
                if(local==null||local->Length!=n||local->Data==null)throw new InvalidDataException("Could not read the edited pose.");
                for(int i=0;i<n;i++)
                {
                    AnimationNative.CheckTransform(local->Data[i]);
                    if((!mapped[i]||protectedBones[i])&&!AnimationNative.Near(before[i],local->Data[i],0.0001f))
                        throw new InvalidDataException("The edit would change an unbound or protected bone: "+skel->Bones[i].Name.String);
                }
                for(int t=0;t<tracks;t++)
                {
                    int bone=sampleBinding->TransformTrackToBoneIndices[t];
                    result->Transforms[f*tracks+t]=protectedBones[bone]?before[bone]:local->Data[bone];
                }
                for(int t=0;t<floats;t++){var v=sampler.Floats[sampleBinding->FloatTrackToFloatSlotIndices[t]];if(!float.IsFinite(v))throw new InvalidDataException("Invalid float track.");result->Floats[f*floats+t]=v;}
            }
        }
        var replacement=arena.BorrowBinding(binding);
        hkaAnimation* compressed=null; bool redirected=false;
        try
        {
            hkaAnimation* final=&result->Animation;
            if(original->Type==hkaAnimation.AnimationType.SplineCompressedAnimation)
            {
                result->Animation.ExtractedMotion=default;result->Animation.AnnotationTracks=default;
                final=compressed=native.Compress(arena,result);
            }
            final->ExtractedMotion=original->ExtractedMotion;final->AnnotationTracks=original->AnnotationTracks;
            replacement->Animation=new hkRefPtr<hkaAnimation>{ptr=final};
            c->Animations[index]=new hkRefPtr<hkaAnimation>{ptr=final};
            c->Bindings[index]=new hkRefPtr<hkaAnimationBinding>{ptr=replacement};
            redirected=true;
            doc.Save(file);
            var bytes=File.ReadAllBytes(file);
            using var verify=new AnimationNative.Document(bytes);
            if(verify.Container->Bindings.Length!=prints.Length||verify.Container->Animations.Length!=c->Animations.Length)
                throw new InvalidDataException("Output changed binding layout.");
            for(int i=0;i<prints.Length;i++)
            {
                var b=verify.Container->Bindings[i].ptr;
                if(i!=index&&AnimationNative.Fingerprint(b)!=prints[i])throw new InvalidDataException("An unselected animation changed.");
                if(AnimationNative.ExtractedMotionFingerprint(b,motion)!=motions[i])throw new InvalidDataException("Extracted motion changed.");
            }
            var vb=verify.Container->Bindings[index].ptr;
            if(AnimationNative.MetadataFingerprint(vb)!=meta)throw new InvalidDataException("Animation duration, annotations or float binding changed.");
            if(vb->TransformTrackToBoneIndices.Length!=binding->TransformTrackToBoneIndices.Length)throw new InvalidDataException("Track count changed.");
            for(int t=0;t<binding->TransformTrackToBoneIndices.Length;t++)if(vb->TransformTrackToBoneIndices[t]!=binding->TransformTrackToBoneIndices[t])throw new InvalidDataException("Track binding changed.");
            using(var check=new AnimationNative.Sampler(skel,SamplingBinding(arena,vb,skel)))
            {
                for(int f=0;f<frames;f++)
                {
                    check.Sample(Time(f));
                    for(int t=0;t<tracks;t++)
                        if(!AnimationNative.Near(result->Transforms[f*tracks+t],check.Transforms[sampleBinding->TransformTrackToBoneIndices[t]],0.002f))
                            throw new InvalidDataException("Output failed sampled-pose verification (frame "+f+").");
                    for(int t=0;t<floats;t++)
                        if(Math.Abs(result->Floats[f*floats+t]-check.Floats[sampleBinding->FloatTrackToFloatSlotIndices[t]])>0.002f)
                            throw new InvalidDataException("Output changed a float channel.");
                }
            }
            var outPap=pap.ReplaceHavok(bytes); var parsed=new AnimationPap(outPap);
            if(!parsed.Timelines.SequenceEqual(pap.Timelines)||!parsed.Entries.SequenceEqual(pap.Entries))throw new InvalidDataException("Output changed timelines.");
            return outPap;
        }
        finally
        {
            if(redirected){c->Animations[index]=new hkRefPtr<hkaAnimation>{ptr=original};c->Bindings[index]=new hkRefPtr<hkaAnimationBinding>{ptr=binding};}
            if(compressed!=null){compressed->ExtractedMotion=default;compressed->AnnotationTracks=default;compressed->VirtDtor(0);}
            if(File.Exists(file))File.Delete(file);if(File.Exists(motion))File.Delete(motion);
        }
    }
    // Havok permits implicit identity channel mappings. Normalize only the temporary sampler copy;
    // the serialized binding keeps the original arrays and skeleton metadata byte-for-byte in meaning.
    static hkaAnimationBinding* SamplingBinding(AnimationNative.Arena arena,hkaAnimationBinding* binding,hkaSkeleton* skeleton)
    {
        var a=binding->Animation.ptr;
        AnimationNative.ValidateArray(binding->TransformTrackToBoneIndices,4096,"transform bindings");
        AnimationNative.ValidateArray(binding->FloatTrackToFloatSlotIndices,4096,"float bindings");
        var bones=PoseInput.TrackMap(new ReadOnlySpan<short>(binding->TransformTrackToBoneIndices.Data,binding->TransformTrackToBoneIndices.Length),a->NumberOfTransformTracks,skeleton->Bones.Length);
        var floats=PoseInput.TrackMap(new ReadOnlySpan<short>(binding->FloatTrackToFloatSlotIndices.Data,binding->FloatTrackToFloatSlotIndices.Length),a->NumberOfFloatTracks,skeleton->FloatSlots.Length);
        var copy=arena.BorrowBinding(binding);
        copy->OriginalSkeletonName=skeleton->Name;
        copy->TransformTrackToBoneIndices=arena.Copy<short>(bones);
        copy->FloatTrackToFloatSlotIndices=arena.Copy<short>(floats);
        return copy;
    }
}
