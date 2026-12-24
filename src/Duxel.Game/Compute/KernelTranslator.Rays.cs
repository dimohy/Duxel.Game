using System.Numerics;
using System.Reflection;

namespace Duxel.Game;

internal sealed partial class KernelTranslator
{
    private readonly bool _rays;
    private static readonly MethodInfo Search = typeof(MeshRays).GetMethod(nameof(MeshRays.Trace), BindingFlags.Static | BindingFlags.NonPublic)!;
    /// <summary>The ray that is under way. Intel's driver loses hits when two kinds of rays share a variable, so each call has its own.</summary>
    private uint _ray;

    /// <summary>The members of a scene whose triangles are on the adapter.</summary>
    private KernelValue? SceneCall(Frame frame, MethodBase method, KernelValue[] a) => method.Name switch
    {
        "get_" + nameof(MeshRayScene.Triangles) => Value(TypeOf(typeof(int)), Handle(a[0], KernelType.LengthWord)),
        nameof(MeshRays.Trace) => Inline(frame, Search, a),
        nameof(MeshRayScene.Occluded) or nameof(MeshRayScene.Intersect) or nameof(MeshRayScene.IsSegment) => Inline(frame, method, a),
        _ => throw new KernelException($"MeshRayScene.{method.Name} is not available inside the loop")
    };

    /// <summary>The single steps of a ray query.</summary>
    private KernelValue? Step(string name, KernelValue[] a)
    {
        var m = _module;
        switch (name)
        {
            case nameof(RayStep.Start):
                _ray = m.Id();
                _variables.Add((m.Pointer(SpirvModule.StorageFunction, m.RayQuery()), _ray, 0));
                // Drivers build a shorter search when the flags are constants: 1 takes every triangle, 4 stops at the first hit.
                if (a[1].Number is not { } any || a[2].Number is not { } solid) throw new KernelException("a ray is cast in a way that is chosen while the loop runs");
                uint tree = Emit(Op.ConvertUToAccelerationStructure, m.Type(Op.TypeAccelerationStructure), HandleAddress(a[0], KernelType.TreeWord));
                Do(Op.RayQueryInitialize, _ray, tree, m.Constant(4 * any | solid), m.Constant(255u), Id(a[3]), Id(a[4]), Id(a[5]), Id(a[6]));
                return null;
            case nameof(RayStep.Proceed):
                return Bool(Emit(Op.RayQueryProceed, m.Bool, _ray));
            case nameof(RayStep.Confirm):
                Do(Op.RayQueryConfirmIntersection, _ray);
                return null;
            case nameof(RayStep.Found):
                return Bool(Emit(Op.INotEqual, m.Bool, Emit(Op.RayQueryGetIntersectionType, m.UInt, _ray, m.Constant(1u)), m.Constant(0u)));
            case nameof(RayStep.Distance):
                return Value(TypeOf(typeof(float)), Emit(Op.RayQueryGetIntersectionT, m.Float, _ray, Id(a[0])));
            case nameof(RayStep.Weights):
                var pair = TypeOf(typeof(Vector2));
                return Value(pair, Emit(Op.RayQueryGetIntersectionBarycentrics, pair.Id, _ray, Id(a[0])));
            default:
                var triangle = TypeOf(typeof(MeshRayScene.Triangle));
                uint index = Emit(Op.RayQueryGetIntersectionPrimitiveIndex, m.UInt, _ray, Id(a[1]));
                return Value(triangle, LoadMemory(Offset(HandleAddress(a[0], 0), index, triangle.Size), 0, triangle));
        }
    }
}

/// <summary>The search of MeshRayScene for adapters that find triangles in hardware.</summary>
internal static class MeshRays
{
    internal static bool Trace(MeshRayScene scene, in Ray3D ray, float near, float far, bool any, Func<MeshRayHit, bool>? accept, out MeshRayHit hit)
    {
        hit = default;
        if (scene == null) throw new ArgumentNullException(nameof(scene));
        if (!MeshRayScene.IsSegment(ray, near, far)) throw new ArgumentException("Expected a finite ray and a valid forward segment.");
        if (scene.Triangles == 0) return false;
        RayStep.Start(scene, any, accept == null, ray.Origin, near, ray.Direction, far);
        if (accept == null)
        {
            RayStep.Proceed();
            if (!RayStep.Found()) return false;
            if (!any) hit = Describe(scene, ray, true);
            return true;
        }
        while (RayStep.Proceed())
        {
            var candidate = Describe(scene, ray, false);
            if (!accept(candidate)) continue;
            hit = candidate;
            RayStep.Confirm();
        }
        return RayStep.Found();
    }

    /// <summary>The numbers of the CPU version. Those of the adapter remain when a ray meets an edge that the CPU version misses.</summary>
    private static MeshRayHit Describe(MeshRayScene scene, in Ray3D ray, bool final)
    {
        var triangle = RayStep.Triangle(scene, final);
        if (!triangle.Hit(ray, float.NegativeInfinity, float.PositiveInfinity, out float distance, out var weights))
        {
            distance = RayStep.Distance(final);
            weights = RayStep.Weights(final);
        }
        return new(triangle.Part, triangle.First, distance, weights, triangle.Normal);
    }
}

/// <summary>Single steps of a ray query in a shader.</summary>
internal static class RayStep
{
    /// <summary>Send a ray that stops at any hit, or finds the closest one. Solid triangles need no Confirm.</summary>
    internal static void Start(MeshRayScene scene, bool any, bool solid, Vector3 origin, float near, Vector3 direction, float far) => throw new NotSupportedException();
    /// <summary>Continue until a triangle needs a decision. False when the search is over.</summary>
    internal static bool Proceed() => throw new NotSupportedException();
    internal static void Confirm() => throw new NotSupportedException();
    internal static bool Found() => throw new NotSupportedException();
    /// <summary>The triangle that waits for a decision, or the one that was finally found.</summary>
    internal static MeshRayScene.Triangle Triangle(MeshRayScene scene, bool final) => throw new NotSupportedException();
    internal static float Distance(bool final) => throw new NotSupportedException();
    internal static Vector2 Weights(bool final) => throw new NotSupportedException();
}
