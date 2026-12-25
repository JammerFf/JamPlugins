// SPDX-License-Identifier: GPL-3.0-or-later
using System.Numerics;
using System.Text.Json;
namespace JamsPoseTool;

internal sealed record Offset(Vector3 Position, Quaternion Rotation, Vector3 Scale, int Propagate, bool Ik);
internal sealed record BoneEdit(string Name, int Partial, int Slot, List<Offset> Stacks, bool Ik);
internal static class PoseInput
{
    internal static List<BoneEdit> Parse(string text)
    {
        if(text.Length > 4_000_000) throw new InvalidDataException("Pose file too large.");
        using var doc=JsonDocument.Parse(text);
        var root=doc.RootElement;
        if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("Data",out var a) || a.ValueKind!=JsonValueKind.Array)
            throw new InvalidDataException("Choose a .livepose file saved by Heels, not a full .pose snapshot.");
        if(root.TryGetProperty("TypeName",out var type) && type.GetString()!="Live Pose") throw new InvalidDataException("Not a Live Pose file.");
        var edits=new List<BoneEdit>(); var ids=new HashSet<(string,int,int)>();
        foreach(var b in a.EnumerateArray())
        {
            var id=b.GetProperty("BonePoseInfoId");
            var name=id.GetProperty("BoneName").GetString() ?? throw new InvalidDataException("Missing bone.");
            int partial=id.GetProperty("Partial").GetInt32(),slot=id.GetProperty("Slot").GetInt32();
            if(name.Length is <1 or >128 || partial<0 || slot<0 || !ids.Add((name,partial,slot))) throw new InvalidDataException("Invalid or duplicate bone.");
            var stacks=new List<Offset>(); bool ik=false;
            foreach(var s in b.GetProperty("Stacks").EnumerateArray())
            {
                bool stackIk=s.TryGetProperty("IK_Enabled",out var i)&&i.GetBoolean(); if(stackIk)ik=true;
                var t=s.GetProperty("Transform");
                var v=Vec(t,"Position",Vector3.Zero); var scale=Vec(t,"Scale",Vector3.Zero);
                Quaternion q=Quaternion.Identity;
                if(t.TryGetProperty("Rotation",out var rot))
                {
                    q=new Quaternion(Num(rot,"X"),Num(rot,"Y"),Num(rot,"Z"),Num(rot,"W"));
                    if(q.LengthSquared()<1e-8f || !float.IsFinite(q.LengthSquared()))throw new InvalidDataException("Invalid quaternion.");
                    q=Quaternion.Normalize(q);
                }
                int prop=s.TryGetProperty("Propogate",out var pp)?pp.GetInt32():3;
                if(prop<0 || prop>7 || v.Length()>5 || scale.Length()>5)throw new InvalidDataException("Offset out of range.");
                if(v.LengthSquared()>1e-12f || scale.LengthSquared()>1e-12f || Math.Abs(q.W)<0.9999999f || stackIk) stacks.Add(new(v,q,scale,prop,stackIk));
                if(stacks.Count>128)throw new InvalidDataException("Too many stacks.");
            }
            if(stacks.Count>0)edits.Add(new(name,partial,slot,stacks,ik));
            if(edits.Count>4096)throw new InvalidDataException("Too many bones.");
        }
        if(edits.Count==0)throw new InvalidDataException("This LivePose has no edits.");
        return edits;
    }
    // Older game animations use the model-qualified root name while current base SKLBs can use n_root or skeleton.
    // Only the base skeleton fetched for the PAP's own model may use this narrow alias.
    internal static bool SkeletonNameMatches(string? binding, string? skeleton, string? root, ushort model, bool automaticBase, bool completeTracks)
    {
        if(!string.IsNullOrEmpty(binding)&&binding==skeleton)return true;
        if(!automaticBase||root!="n_root"||model is <1 or >9999)return false;
        string legacy="c"+model.ToString("D4",System.Globalization.CultureInfo.InvariantCulture)+"_0:mdl:n_root";
        if(skeleton!="n_root"&&skeleton!="skeleton"&&skeleton!=legacy)return false;
        if(binding=="n_root"||binding=="skeleton"||binding==legacy)return true;
        // Unnamed author exports have no identity beyond the exact source model header.
        // Accept only a complete, validated base-bone binding; never guess a partial rig.
        return string.IsNullOrEmpty(binding)&&completeTracks;
    }
    internal static short[] TrackMap(ReadOnlySpan<short> map,int tracks,int slots)
    {
        if(tracks<0||slots<0||slots>4096||tracks>slots||(map.Length!=0&&map.Length!=tracks))
            throw new InvalidDataException("Animation track count doesn't fit the source skeleton.");
        var result=map.IsEmpty?Enumerable.Range(0,tracks).Select(i=>(short)i).ToArray():map.ToArray();
        var seen=new HashSet<short>();
        foreach(short slot in result)if(slot<0||slot>=slots||!seen.Add(slot))throw new InvalidDataException("Invalid or duplicate animation track mapping.");
        return result;
    }
    static float Num(JsonElement e,string p){var v=e.GetProperty(p).GetSingle();if(!float.IsFinite(v))throw new InvalidDataException("Non-finite pose value.");return v;}
    static Vector3 Vec(JsonElement e,string p,Vector3 fallback)=>e.TryGetProperty(p,out var v)?new(Num(v,"X"),Num(v,"Y"),Num(v,"Z")):fallback;
    internal static bool Protected(string n)=>n is "j_kubi" or "j_kao" or "j_atama" or "n_root" or "j_root" || n.StartsWith("j_f_",StringComparison.Ordinal) || n.Contains("head",StringComparison.OrdinalIgnoreCase) || n.Contains("neck",StringComparison.OrdinalIgnoreCase) || n.Contains("eye",StringComparison.OrdinalIgnoreCase);
}
