using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JTweaks.Hair;

internal readonly record struct HairBoneBroadcastOffset(string Name,int Partial,Vector3 Position,float RedDegrees);
internal sealed record HairBoneSyncFrame(ulong ObjectId,ushort Timeline,ushort SecondaryTimeline,long SampledAt,HairBoneBroadcastOffset[] Edits);

/// <summary>Compose a bounded outgoing copy of the LivePose v2 character data. Never edits local saved poses.
/// Schema verified against LivePose a15782d12: LivePoseData.cs, IPC/IpcService.cs, and model-space transforms.</summary>
internal static class HairBoneBroadcastCodec
{
    internal const int MaxJson=1_000_000,MaxTag=131072;
    static readonly UTF8Encoding Utf8=new(false,true);
    static readonly JsonSerializerOptions Compact=new(){WriteIndented=false};
    static readonly string[] Fields=["BodyPoses","FacePoses","MinionPoses","Frozen","MinionLock","AnimationSpeedMultiplier","MinionAnimationSpeedMultiplier","AnimationState","CursedPose"];
    static bool Finite(Vector3 v)=>float.IsFinite(v.X)&&float.IsFinite(v.Y)&&float.IsFinite(v.Z);
    static bool HairName(string name)=>name.Length is >0 and <=96 &&
        name.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')&&
        (name.StartsWith("j_ex_h",StringComparison.Ordinal)||name.StartsWith("j_kami_",StringComparison.Ordinal)||name.StartsWith("hair_",StringComparison.Ordinal)||name.StartsWith("xk_hair",StringComparison.Ordinal));

    internal static bool TryBase(string? json,out JsonObject? root)
    {
        root=null;if(string.IsNullOrWhiteSpace(json)||json.Length>MaxJson)return false;
        try{
            if(JsonNode.Parse(json,documentOptions:new JsonDocumentOptions{MaxDepth=32}) is not JsonObject value)return false;
            if(value.Any(p=>!Fields.Contains(p.Key,StringComparer.Ordinal)))return false;
            foreach(string k in new[]{"BodyPoses","FacePoses","MinionPoses","AnimationState"})if(value.ContainsKey(k)&&value[k] is not JsonArray)return false;
            if(value["CursedPose"] is not null&&value["CursedPose"] is not JsonArray)return false;
            if(value["Frozen"] is not null)_=value["Frozen"]!.GetValue<bool>();
            root=value;return true;
        }catch(Exception e)when(e is JsonException or InvalidOperationException or ArgumentException or FormatException){return false;}
    }
    internal static bool IsNeutral(JsonObject root)
    {
        try{
            if(root["Frozen"]?.GetValue<bool>()==true||root["MinionLock"] is not null||root["CursedPose"] is not null)return false;
            foreach(string k in new[]{"BodyPoses","FacePoses","MinionPoses","AnimationState"})if(root[k] is JsonArray a&&a.Count!=0)return false;
            foreach(string k in new[]{"AnimationSpeedMultiplier","MinionAnimationSpeedMultiplier"})if(root[k] is JsonNode n&&MathF.Abs(n.GetValue<float>()-1)>1e-6f)return false;
            return true;
        }catch{return false;}
    }

    internal static bool Equivalent(string? a,string? b)
        =>TryBase(a,out var x)&&TryBase(b,out var y)&&JsonNode.DeepEquals(x,y);

    static float Quantize(float value,float steps)=>MathF.Round(value*steps)/steps;
    static bool TryEdits(HairBoneSyncFrame frame,out HairBoneBroadcastOffset[] edits)
    {
        edits=[];if(frame.Edits is null||frame.Edits.Length>24||(frame.Timeline==0&&frame.SecondaryTimeline==0))return false;
        var list=new List<HairBoneBroadcastOffset>();var names=new HashSet<(string,int)>();
        foreach(var e in frame.Edits){
            if(!HairName(e.Name)||!names.Add((e.Name,e.Partial))||!Finite(e.Position)||!float.IsFinite(e.RedDegrees))return false;
            if(e.Name=="j_kami_a"){
                if(e.Partial!=0||e.RedDegrees!=0||e.Position.LengthSquared()>.451f*.451f)return false;
                Vector3 p=new(Quantize(e.Position.X,400),Quantize(e.Position.Y,400),Quantize(e.Position.Z,400));
                if(p.Length()>.45f)p=Vector3.Normalize(p)*.45f;
                if(p.LengthSquared()>1e-8f)list.Add(e with{Position=p});
            }else{
                if(e.Partial is <1 or >15||e.Position!=Vector3.Zero||MathF.Abs(e.RedDegrees)>100.01f)return false;
                float angle=Math.Clamp(Quantize(e.RedDegrees,1),-100,100);
                if(angle!=0)list.Add(e with{RedDegrees=angle});
            }
        }
        edits=list.ToArray();return true;
    }

    internal static bool TryCompose(string baseJson,HairBoneSyncFrame frame,out string? result)
    {
        result=null;if(!TryBase(baseJson,out var root)||root is null||!TryEdits(frame,out var edits))return false;
        if(edits.Length==0){result=baseJson;return true;}
        try{
            JsonArray active;
            if(root["CursedPose"] is JsonArray cursed)active=cursed;
            else{
                var body=root["BodyPoses"] as JsonArray;
                if(body is null){body=new();root["BodyPoses"]=body;}
                var matches=new List<JsonObject>();
                foreach(var entry in body){
                    if(entry is not JsonObject obj||obj["TimelineId"] is not JsonNode timeline||obj["Pose"] is not JsonArray)return false;
                    if(timeline.GetValue<ushort>()==frame.Timeline&&(obj["SecondaryTimelineId"]?.GetValue<ushort>()??0)==frame.SecondaryTimeline)
                        matches.Add(obj);
                }
                if(matches.Count>1)return false;
                if(matches.Count==1)active=(JsonArray)matches[0]["Pose"]!;
                else{active=new();body.Add(new JsonObject{["TimelineId"]=frame.Timeline,["SecondaryTimelineId"]=frame.SecondaryTimeline,["Pose"]=active});}
            }
            if(active.Count>4096)return false;
            foreach(var edit in edits){
                JsonObject? entry=null;
                foreach(var item in active){
                    if(item is not JsonObject bone||bone["BonePoseInfoId"] is not JsonObject id||bone["Stacks"] is not JsonArray)return false;
                    if(id["BoneName"]?.GetValue<string>()==edit.Name&&id["Partial"]?.GetValue<int>()==edit.Partial&&id["Slot"]?.GetValue<int>()==0){
                        if(entry is not null)return false;entry=bone;
                    }
                }
                if(entry is null){
                    entry=new JsonObject{["BonePoseInfoId"]=new JsonObject{["BoneName"]=edit.Name,["Partial"]=edit.Partial,["Slot"]=0},["Stacks"]=new JsonArray()};
                    active.Add(entry);
                }
                var stacks=(JsonArray)entry["Stacks"]!;
                if(stacks.Count>=128)return false;
                var q=Quaternion.CreateFromAxisAngle(Vector3.UnitX,edit.RedDegrees*MathF.PI/180);
                // Append after any manual stack; never replace the earlier translation/rotation/IK values.
                stacks.Add(new JsonObject{["Transform"]=new JsonObject{
                    ["Position"]=new JsonObject{["X"]=edit.Position.X,["Y"]=edit.Position.Y,["Z"]=edit.Position.Z},
                    ["Rotation"]=new JsonObject{["X"]=q.X,["Y"]=q.Y,["Z"]=q.Z,["W"]=q.W},
                    ["Scale"]=new JsonObject{["X"]=0,["Y"]=0,["Z"]=0}},["Propogate"]=3});
            }
            string composed=root.ToJsonString(Compact);if(composed.Length>MaxJson)return false;
            result=composed;return true;
        }catch(Exception e)when(e is JsonException or InvalidOperationException or ArgumentException or FormatException or OverflowException){return false;}
    }

    // Marker is ignored by stock LivePose. A patched receiver can recover the exact
    // original pose by recomposing and comparing the entire unmarked snapshot.
    const string HybridMarker="XIVKitHairOverlay_v1";
    internal static bool TryMarkHybrid(string baseJson,string composed,HairBoneSyncFrame frame,out string? marked)
    {
        marked=null;if(!TryBase(baseJson,out var basis)||basis is null||!TryBase(composed,out var overlay)||overlay is null||
            !TryEdits(frame,out var edits))return false;
        if(edits.Length==0){marked=baseJson;return true;}
        var list=new JsonArray();
        // Use the original finite offsets so the receiver runs exactly the same quantization.
        foreach(var e in frame.Edits)list.Add(new JsonObject{["name"]=e.Name,["partial"]=e.Partial,["x"]=e.Position.X,["y"]=e.Position.Y,["z"]=e.Position.Z,["r"]=e.RedDegrees});
        overlay[HybridMarker]=new JsonObject{["base"]=basis,["timeline"]=frame.Timeline,["secondary"]=frame.SecondaryTimeline,["edits"]=list};
        string result=overlay.ToJsonString(Compact);if(result.Length>MaxJson)return false;marked=result;return true;
    }
    internal static bool TryFilterHybrid(string raw,out string? manual)
    {
        manual=null;if(raw.Length>MaxJson)return false;
        if(string.IsNullOrEmpty(raw)){manual=string.Empty;return true;}
        try{
            if(JsonNode.Parse(raw,documentOptions:new JsonDocumentOptions{MaxDepth=32}) is not JsonObject root)return false;
            if(!root.ContainsKey(HybridMarker)){if(!TryBase(raw,out _))return false;manual=raw;return true;}
            if(root[HybridMarker] is not JsonObject meta||meta.Count!=4||meta["base"] is not JsonObject basis||meta["edits"] is not JsonArray list||list.Count is <1 or >24)return false;
            var edits=new List<HairBoneBroadcastOffset>();
            foreach(var node in list){
                if(node is not JsonObject item||item.Count!=6)return false;
                string? name=item["name"]?.GetValue<string>();if(name is null)return false;
                edits.Add(new(name,item["partial"]!.GetValue<int>(),new(item["x"]!.GetValue<float>(),item["y"]!.GetValue<float>(),item["z"]!.GetValue<float>()),item["r"]!.GetValue<float>()));
            }
            var frame=new HairBoneSyncFrame(0,meta["timeline"]!.GetValue<ushort>(),meta["secondary"]!.GetValue<ushort>(),0,edits.ToArray());
            if(!TryEdits(frame,out var quantized)||quantized.Length==0)return false;
            root.Remove(HybridMarker);string candidate=basis.ToJsonString(Compact);
            if(!TryCompose(candidate,frame,out var expected)||!Equivalent(root.ToJsonString(Compact),expected))return false;
            manual=candidate;return true;
        }catch{return false;}
    }

    internal static bool TryCompress(string json,out string? tag)
    {
        tag=null;if(json.Length>MaxJson)return false;
        try{
            byte[] data=Utf8.GetBytes(json);if(data.Length>MaxJson)return false;
            using var stream=new MemoryStream();
            using(var zip=new GZipStream(stream,CompressionLevel.Fastest,true))zip.Write(data);
            string encoded=Convert.ToBase64String(stream.ToArray());if(encoded.Length>MaxTag)return false;
            tag=encoded;return true;
        }catch{return false;}
    }

    internal static bool TryDecompress(string? tag,out string? json)
    {
        json=null;if(string.IsNullOrEmpty(tag)||tag.Length>MaxTag)return false;
        try{
            using var input=new MemoryStream(Convert.FromBase64String(tag));
            using var gzip=new GZipStream(input,CompressionMode.Decompress);
            using var output=new MemoryStream();byte[] buffer=new byte[4096];int read;
            while((read=gzip.Read(buffer,0,buffer.Length))>0){if(output.Length+read>MaxJson)return false;output.Write(buffer,0,read);}
            json=Utf8.GetString(output.ToArray());return TryBase(json,out _);
        }catch{return false;}
    }
}
