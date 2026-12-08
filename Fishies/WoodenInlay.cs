using System.Buffers.Binary;
using Lumina.Data.Files;

namespace FishMemories;

internal enum PlaqueFrame { Wooden, Ornate }

internal static class WoodenInlay
{
    internal const string FrameModel = "bgcommon/hou/indoor/general/0212/bgparts/fun_b0_m0212.mdl";
    internal const float FrameWidth = 1.1455793f, FrameHeight = .7774416f;

    // Use the installed stock model as input, rather than bundling game assets with Fishies.
    // The test plaque used this portrait's material successfully; remove its decorative mesh.
    internal static byte[] CanvasOnly(MdlFile mesh)
    {
        if (mesh.Lods.Length == 0 || mesh.Meshes.Length < 2)
            throw new InvalidDataException("The installed portrait model has a different layout.");
        var lod = mesh.Lods[0];
        if (lod.MeshIndex != 0 || lod.MeshCount != 2 || mesh.Meshes[0].VertexCount != 4 ||
            mesh.Meshes[0].MaterialIndex != 0 || mesh.Meshes[1].MaterialIndex != 1)
            throw new InvalidDataException("The installed portrait model has a different layout.");

        var data = mesh.Data.ToArray();
        Span<byte> signature = stackalloc byte[20];
        BinaryPrimitives.WriteUInt16LittleEndian(signature, lod.MeshIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(signature[2..], lod.MeshCount);
        BinaryPrimitives.WriteSingleLittleEndian(signature[4..], lod.ModelLodRange);
        BinaryPrimitives.WriteSingleLittleEndian(signature[8..], lod.TextureLodRange);
        BinaryPrimitives.WriteUInt16LittleEndian(signature[12..], lod.WaterMeshIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(signature[14..], lod.WaterMeshCount);
        BinaryPrimitives.WriteUInt16LittleEndian(signature[16..], lod.ShadowMeshIndex);
        BinaryPrimitives.WriteUInt16LittleEndian(signature[18..], lod.ShadowMeshCount);
        var header = data.AsSpan(0, checked((int)mesh.FileHeader.VertexOffset[0]));
        var location = header.IndexOf(signature);
        if (location < 0 || header[(location + signature.Length)..].IndexOf(signature) >= 0)
            throw new InvalidDataException("Could not verify the portrait model's draw ranges.");
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(location + 2), 1);

        var decorative = mesh.Meshes[1];
        var indexAt = checked((int)(mesh.FileHeader.IndexOffset[0] + decorative.StartIndex * 2));
        var indexBytes = checked((int)decorative.IndexCount * 2);
        if (indexAt < 0 || indexBytes > data.Length - indexAt)
            throw new InvalidDataException("The installed portrait model's mesh index range is invalid.");
        data.AsSpan(indexAt, indexBytes).Clear();
        return data;
    }
}
