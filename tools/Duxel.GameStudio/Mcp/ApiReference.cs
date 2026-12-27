using System.Reflection;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.Content;
using Duxel.Game.PathTracing;

namespace Duxel.GameStudio.Mcp;

internal static class ApiReference
{
    private static readonly Type[] Types = [.. typeof(GameScene).Assembly.GetExportedTypes(), .. typeof(PathTracer).Assembly.GetExportedTypes(),
        typeof(GameScript), typeof(GameEffects), typeof(GameStep), typeof(GameObservation), typeof(GameMismatch), typeof(GamePlayResult),
        typeof(GamePlayTest), typeof(SceneDocument), typeof(SceneNode), typeof(CompiledScene), typeof(Pose), typeof(PoseKey),
        typeof(UiImmediateContext), typeof(UiDrawListBuilder), typeof(UiColor), typeof(UiVector2),
        typeof(UiRect), typeof(UiMeshGeometry), typeof(UiMeshVertex), typeof(UiKey),
        typeof(UiOffscreenSurface), typeof(UiSurfaceView), typeof(UiSurfacePass), typeof(UiImageData),
        typeof(UiMeshFragment), typeof(UiMeshView), typeof(UiMeshInstance),
        typeof(UiLightGrid), typeof(UiLightGridLevel), typeof(UiLightGridView), typeof(UiLightCell), typeof(UiCell3D), typeof(UiCellBox3D),
        typeof(FilmProject), typeof(FilmDocument), typeof(FilmScene), typeof(FilmCamera), typeof(FilmSound),
        typeof(IFilmScript), typeof(FilmAction), typeof(FilmRequest), typeof(FilmResult), typeof(FilmExport),
        typeof(GltfModel), typeof(GltfPose), typeof(GltfMotion), typeof(GltfModel.Part), typeof(GltfModel.Clip),
        typeof(GltfModel.Camera), typeof(GltfModel.SkeletonJoint)];

    public static object Describe(string? type, string? member)
    {
        if (string.IsNullOrEmpty(type))
            return new { types = Types.Select(t => t.FullName).Order(StringComparer.Ordinal) };
        var target = Types.FirstOrDefault(t => t.Name.Split('`')[0] == type || t.FullName == type)
            ?? throw new ArgumentException($"Unknown game type '{type}'. Omit type to list available types.");
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        string[] members = target.GetMembers(flags)
            .Where(m => member == null || m.Name.Contains(member, StringComparison.OrdinalIgnoreCase))
            .Select(m => m switch
            {
                ConstructorInfo c => $"{type}({Parameters(c)})",
                FieldInfo f when f.IsLiteral => $"{f.Name} = {f.GetRawConstantValue()}",
                FieldInfo f when !f.IsSpecialName => $"{TypeName(f.FieldType)} {f.Name}",
                PropertyInfo p => $"{TypeName(p.PropertyType)} {p.Name} " + (p.CanWrite && p.SetMethod!.IsPublic ? "get/set" : "get"),
                MethodInfo method when !method.IsSpecialName && method.Name is not ("Equals" or "GetHashCode" or "ToString" or "Deconstruct") =>
                    (method.IsStatic ? "static " : method.IsAbstract ? "abstract " : method.IsVirtual ? "virtual " : "") +
                    $"{TypeName(method.ReturnType)} {method.Name}({Parameters(method)})",
                _ => null
            }).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        return new { type = target.FullName, count = members.Length, members = members.Take(72), truncated = members.Length > 72 };
    }

    private static string Parameters(MethodBase method) =>
        string.Join(", ", method.GetParameters().Select(p =>
        {
            string modifier = !p.ParameterType.IsByRef ? "" : p.IsOut ? "out " : p.IsIn ? "in " : "ref ";
            string initial = p.HasDefaultValue ? " = " + Literal(p.DefaultValue) : "";
            return $"{modifier}{TypeName(p.ParameterType)} {p.Name}{initial}";
        }));

    private static string Literal(object? value) => value switch
    {
        null => "default",
        string text => System.Text.Json.JsonSerializer.Serialize(text),
        bool b => b ? "true" : "false",
        Enum e => e.GetType().Name + "." + e,
        float number => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "default"
    };

    private static string TypeName(Type t)
    {
        if (t.IsByRef) return TypeName(t.GetElementType()!);
        if (t.IsArray) return TypeName(t.GetElementType()!) + "[]";
        if (Nullable.GetUnderlyingType(t) is { } inner) return TypeName(inner) + "?";
        if (t.IsGenericType) return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GenericTypeArguments.Select(TypeName)) + ">";
        return t.Name switch
        {
            "Void" => "void", "Boolean" => "bool", "String" => "string", "Single" => "float", "Double" => "double",
            "Int32" => "int", "Int64" => "long", "Byte" => "byte", _ => t.Name
        };
    }
}
