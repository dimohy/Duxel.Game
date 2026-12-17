using Duxel.Game.Content;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

internal static partial class Program
{
    private static void GltfShapeTests()
    {
        const string json = """
        {
          "asset":{"version":"2.0"},
          "scene":0,"scenes":[{"nodes":[0,1]}],
          "nodes":[{"mesh":0},{"mesh":0,"weights":[0.75]}],
          "meshes":[{"weights":[0.25],"primitives":[{"attributes":{"POSITION":0},"targets":[{"POSITION":1,"NORMAL":2}]}]}],
          "animations":[{"channels":[{"sampler":0,"target":{"node":0,"path":"weights"}}],
                         "samplers":[{"input":3,"output":4,"interpolation":"LINEAR"}]}],
          "buffers":[{"uri":"part.bin","byteLength":124}],
          "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":36},
                         {"buffer":0,"byteOffset":72,"byteLength":36},{"buffer":0,"byteOffset":108,"byteLength":8},
                         {"buffer":0,"byteOffset":116,"byteLength":8}],
          "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
                       {"bufferView":1,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[0,0,1]},
                       {"bufferView":2,"componentType":5126,"count":3,"type":"VEC3"},
                       {"bufferView":3,"componentType":5126,"count":2,"type":"SCALAR","min":[0],"max":[1]},
                       {"bufferView":4,"componentType":5126,"count":2,"type":"SCALAR"}]
        }
        """;
        float[] data = [0,0,0, 1,0,0, 0,1,0, 0,0,1, 0,0,0, 0,0,0, 1,0,-1, 0,0,0, 0,0,0, 0,1, 0,1];
        GltfModel Read(string scene)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(scene));
            return GltfModel.Read(stream, _ => MemoryMarshal.AsBytes(data.AsSpan()).ToArray());
        }
        var model = Read(json);
        var a = model.CreatePose();
        var b = model.CreatePose();
        Check(model.Parts[0].MorphTargetCount == 1 && a.Geometry(0).Vertices[0].Position.Z == .25f &&
            a.Geometry(1).Vertices[0].Position.Z == .75f, "Mesh and node rest weights differ.");
        a.Sample(.5f);
        var mid = a.Geometry(0);
        Check(mid.Vertices[0].Position.Z == .5f && mid.Maximum.Z == .5f &&
            Vector3.Distance(mid.Vertices[0].Normal, Vector3.Normalize(new Vector3(1, 0, 1))) < 1e-6f,
            "Sample position deltas and renormalize normals.");
        a.Sample(.5f);
        Check(ReferenceEquals(a.Geometry(0), mid) && b.Geometry(0).Vertices[0].Position.Z == .25f,
            "Unchanged shape geometry stays resident and independent.");
        a.Sample(1, loop: false);
        Check(a.Geometry(0).Vertices[0].Position.Z == 1 && a.Geometry(1).Vertices[0].Position.Z == .75f &&
            mid.Vertices[0].Position.Z == .5f, "Animated weights override one node without mutating earlier frames.");
        a.Sample(0);
        Check(ReferenceEquals(a.Geometry(0), model.Parts[0].Geometry), "Zero weight restores rest triangles.");
        var step = Read(json.Replace("LINEAR", "STEP")).CreatePose();
        step.Sample(.85f);
        Check(step.Geometry(0).Vertices[0].Position.Z == 0, "Stepped shape keys must not interpolate.");
    }
}