using System.Numerics;
using System.Reflection;

namespace Duxel.Game;

internal sealed partial class KernelTranslator
{
    /// <summary>Bodies that only exist to stop the program, and checks that are not part of the result.</summary>
    private static bool IsIgnored(MethodBase method) => method.DeclaringType == typeof(object) && method.Name == ".ctor" ||
        method.DeclaringType == typeof(System.Diagnostics.Debug) || method.DeclaringType == typeof(GC);

    /// <param name="searches">The class of the object decides which method runs. Calls of a base method go straight to it.</param>
    private KernelValue? Invoke(Frame frame, MethodBase method, KernelValue[] arguments, Type? constrained, bool searches)
    {
        if (constrained != null) (method, arguments) = Constrain(method, arguments, constrained);
        if (IsIgnored(method)) return ReturnType(method) == typeof(void) ? null : Default(TypeOf(ReturnType(method)));
        var owner = method.DeclaringType!;
        if (Equality(frame, method, arguments) is { } equal) return equal;
        if (typeof(Delegate).IsAssignableFrom(owner) && method.Name == "Invoke")
        {
            var called = arguments[0];
            if (called.Method == null) throw new KernelException($"{Name(frame.Body.Method)} calls a delegate that is chosen while the loop runs");
            return Inline(frame, called.Method, called.Method.IsStatic && called.Target == null ? arguments[1..] : [called.Target!, .. arguments[1..]]);
        }
        if (owner.IsGenericType && owner.GetGenericTypeDefinition() == typeof(GpuArray<>))
            return method.Name switch
            {
                "get_Item" => Element(frame, arguments[0], arguments[1]),
                "get_Length" => Length(frame, arguments[0]),
                _ => throw new KernelException($"GpuArray.{method.Name.Replace("get_", "")} is not available inside the loop")
            };
        if (owner.IsArray)
            return method.Name switch
            {
                "Get" => Load(Element(frame, arguments[0], arguments[1..])),
                "Address" => Element(frame, arguments[0], arguments[1..]),
                _ => throw new KernelException("the loop writes to an ordinary array. Results need a GpuArray")
            };
        if (owner == typeof(Array) && arguments[0].Type.Shape == Shape.Array)
        {
            if (method.Name == "get_Length") return Length(frame, arguments[0]);
            if (method.Name == "GetLength" && arguments[1].Number is { } dimension && dimension >= 0 && dimension < arguments[0].Type.Net.GetArrayRank())
                return Length(frame, arguments[0], arguments[0].Type.Words == KernelType.ArrayWords ? KernelType.LengthWord : KernelType.ArrayWords + dimension);
        }
        if (owner == typeof(Gpu))
        {
            switch (method.Name)
            {
                case nameof(Gpu.Add):
                    Sum(frame, arguments[0], arguments[1], arguments[2]);
                    return null;
                case nameof(Gpu.Min) or nameof(Gpu.Max):
                    Limit(frame, method.Name == nameof(Gpu.Max), arguments[0], arguments[1], arguments[2]);
                    return null;
                case "get_" + nameof(Gpu.IsRunning):
                    return Number(1);
                default:
                    throw new KernelException($"Gpu.{method.Name} is not available inside the loop");
            }
        }
        if (owner == typeof(MeshRayScene) && _rays) return SceneCall(frame, method, arguments);
        if (owner == typeof(RayStep)) return Step(method.Name, arguments);
        if (Builtin(frame, method, arguments) is { } value) return value;
        if (searches && method.IsVirtual && !method.IsFinal && arguments[0].Type.IsReference) method = Override((MethodInfo)method, arguments[0]);
        if (method.IsAbstract) throw new KernelException($"{Name(method)} is chosen while the loop runs");
        if (searches && arguments[0] is { Place: Place.Value, Id: not 0, Type.Shape: Shape.Object } self && _checked.Add(self.Id))
            Fail($"{Name(method)} was called on an object that is null", Emit(Op.IEqual, _module.Bool, self.Id, _module.Constant(0u)));
        return Inline(frame, method, arguments);
    }

    // ---------- Records ----------

    private readonly List<Type> _contracts = [];

    /// <summary>Records compare their class and then every field with the comparer of .NET.</summary>
    private KernelValue? Equality(Frame frame, MethodBase method, KernelValue[] a)
    {
        var owner = method.DeclaringType!;
        if (owner.IsGenericType && owner.GetGenericTypeDefinition() == typeof(EqualityComparer<>))
            return method.Name switch
            {
                "get_Default" => Default(TypeOf(owner)),
                "Equals" when a.Length == 3 && (a[0].Place == Place.Null || a[0].Record?.Type == owner.GetProperty("Default")!.GetValue(null)!.GetType()) =>
                    Equal(frame, owner.GetGenericArguments()[0], a[1], a[2]),
                _ => null
            };
        if (owner == typeof(Type) && method.Name is "op_Equality" or "op_Inequality" && a[0].Number != null && a[1].Number != null)
            return Compare(method.Name == "op_Equality" ? "eq" : "ne.un", a[0], a[1]);
        if (owner == typeof(string) && method.Name is "op_Equality" or "op_Inequality") return CompareReferences(method.Name == "op_Equality", a[0], a[1]);
        if (method.Name != "get_EqualityContract") return null;
        var type = a[0].IsKnown ? a[0].Record?.Type : a[0].Type.Net.IsSealed ? a[0].Type.Net : null;
        if (type == null) throw new KernelException($"{a[0].Type.Net.Name} is not sealed, so the class of a compared record is not known");
        if (!_contracts.Contains(type)) _contracts.Add(type);
        return Number(_contracts.IndexOf(type));
    }

    /// <summary>What EqualityComparer.Default finds for two values: IEquatable decides, then Equals(object).</summary>
    /// <param name="plain">Only Equals(object) decides, as for the fields of a structure that has no Equals of its own.</param>
    private KernelValue Equal(Frame frame, Type net, KernelValue a, KernelValue b, bool plain = false)
    {
        var m = _module;
        var type = TypeOf(net);
        if (net == typeof(Half)) return Equal(frame, typeof(float), Halve(typeof(float), a)!, Halve(typeof(float), b)!);
        if (type.Shape is Shape.Int or Shape.Long) return Compare("eq", a, b);
        if (type.IsReal) return Bool(Alike(m.Bool, Fit(a, type), Fit(b, type)));
        if (type.Shape == Shape.Vector) return Invoke(frame, net.GetMethod("Equals", [net])!, [a, b], null, true)!;
        if (Nullable.GetUnderlyingType(net) is { } inner)
        {
            FieldInfo has = net.GetField("hasValue", BindingFlags.Instance | BindingFlags.NonPublic)!, content = net.GetField("value", BindingFlags.Instance | BindingFlags.NonPublic)!;
            return EqualIfBoth(Truth(Field(a, has)), Truth(Field(b, has)), () => Equal(frame, inner, Field(a, content), Field(b, content), plain));
        }
        if (net == typeof(string) || type.IsArray || a.Place == Place.Null || b.Place == Place.Null) return CompareReferences(true, a, b);
        // The class of the object decides, not the one of the variable.
        var actual = !type.IsReference ? net : a.Record?.Type ?? (a.Made != null || a.Type.Net.IsSealed ? a.Type.Net : throw new KernelException($"{a.Type.Net.Name} is not sealed, so its Equals is not known"));
        var general = actual.GetMethod("Equals", [typeof(object)])!;
        var contract = typeof(IEquatable<>).MakeGenericType(net);
        bool typed = contract.IsAssignableFrom(net);
        // Both methods of a record do the same.
        if (plain && typed && !general.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)) typed = IsLibrary(general);
        if (!typed && general.DeclaringType != typeof(object) && general.DeclaringType != typeof(ValueType)) throw new KernelException($"{net.Name}.Equals is not available inside the loop");
        if (type.IsReference)
        {
            if (!typed) return CompareReferences(true, a, b);
            var equals = contract.GetMethod("Equals")!;
            if (a.IsKnown && b.IsKnown) return Invoke(frame, equals, [a, b], null, true)!;
            return EqualIfBoth(Truth(Present(a)), Truth(Present(b)), () => Invoke(frame, equals, [a, b], null, true)!);
        }
        if (typed)
        {
            var slot = NewSlot(type, $"{frame.Key}q{frame.At}");
            Store(Local(slot), a);
            var (method, arguments) = Constrain(contract.GetMethod("Equals")!, [Local(slot), b], net);
            return Invoke(frame, method, arguments, null, false)!;
        }
        uint all = m.True;
        for (int i = 0; i < type.Fields.Length; i++)
        {
            uint field = Truth(Equal(frame, type.Fields[i].Info.FieldType, Field(a, type.Fields[i].Info), Field(b, type.Fields[i].Info), true));
            all = i == 0 ? field : Emit(Op.LogicalAnd, m.Bool, all, field);
        }
        return Bool(all);

        // Two missing values are equal.
        KernelValue EqualIfBoth(uint first, uint second, Func<KernelValue> compare)
        {
            uint equal = When(Emit(Op.LogicalAnd, m.Bool, first, second), $"{frame.Key}e{frame.At}", () => Truth(compare()));
            return Bool(Emit(Op.LogicalOr, m.Bool, equal, Emit(Op.LogicalNot, m.Bool, Emit(Op.LogicalOr, m.Bool, first, second))));
        }
    }

    /// <summary>Equal numbers. Unlike ==, this also finds two values alike that are not a number.</summary>
    private uint Alike(uint truth, uint x, uint y) => Emit(Op.LogicalOr, truth, Emit(Op.FOrdEqual, truth, x, y),
        Emit(Op.LogicalAnd, truth, Emit(Op.IsNan, truth, x), Emit(Op.IsNan, truth, y)));

    /// <summary>Find what a generic method calls for its actual type.</summary>
    private (MethodBase, KernelValue[]) Constrain(MethodBase method, KernelValue[] arguments, Type type)
    {
        if (!type.IsValueType && !method.IsStatic) return (method, [Load(arguments[0]), .. arguments[1..]]);
        if (method.DeclaringType!.IsInterface) return (Implementation((MethodInfo)method, type), arguments);
        var own = type.GetMethod(method.Name, [.. method.GetParameters().Select(p => p.ParameterType)]);
        return own != null && own.DeclaringType == type ? (own, arguments) : throw new KernelException($"{Name(method)} for {type.Name}");
    }

    private static MethodInfo Override(MethodInfo method, KernelValue owner)
    {
        // Objects that are chosen while the loop runs may belong to a derived class.
        var type = owner.Record?.Type ?? (owner.Made != null || owner.Type.Net.IsSealed ? owner.Type.Net : throw new KernelException($"{Name(method)} is chosen while the loop runs"));
        if (method.DeclaringType!.IsInterface) return Implementation(method, type);
        var root = Root(Open(method));
        for (var at = type; at != null; at = at.BaseType)
            foreach (var candidate in Declared(at, method.Name))
                if (IsSame(Root(candidate), root)) return Close(candidate, method);
        throw new KernelException($"{Name(method)} is chosen while the loop runs");
    }

    private static MethodInfo Implementation(MethodInfo method, Type type)
    {
        var map = type.GetInterfaceMap(method.DeclaringType!);
        return Close(map.TargetMethods[Array.FindIndex(map.InterfaceMethods, entry => IsSame(entry, Open(method)))], method);
    }

    private static MethodInfo Open(MethodInfo method) => method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;
    private static MethodInfo Close(MethodInfo found, MethodInfo wanted) => wanted.IsGenericMethod ? found.MakeGenericMethod(wanted.GetGenericArguments()) : found;
    private static bool IsSame(MethodInfo a, MethodInfo b) => a.MetadataToken == b.MetadataToken && a.Module == b.Module && a.DeclaringType == b.DeclaringType;

    private static IEnumerable<MethodInfo> Declared(Type type, string name) =>
        type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(method => method.IsVirtual && method.Name == name);

    /// <summary>The first declaration of a virtual method. An override with a more specific result looks like a new method and only its
    /// attribute shows what it is, so its parameters lead to the method that it overrides.</summary>
    private static MethodInfo Root(MethodInfo method)
    {
        method = method.GetBaseDefinition();
        if (!method.IsDefined(typeof(System.Runtime.CompilerServices.PreserveBaseOverridesAttribute), false)) return method;
        var parameters = method.GetParameters();
        for (var at = method.DeclaringType!.BaseType; at != null; at = at.BaseType)
            foreach (var candidate in Declared(at, method.Name))
            {
                var others = candidate.GetParameters();
                bool same = others.Length == parameters.Length;
                for (int i = 0; same && i < others.Length; i++) same = others[i].ParameterType == parameters[i].ParameterType;
                if (same) return Root(candidate);
            }
        throw new KernelException($"{Name(method)} is chosen while the loop runs");
    }

    private KernelValue Create(Frame frame, ConstructorInfo constructor, KernelValue[] arguments)
    {
        var owner = constructor.DeclaringType!;
        if (typeof(Delegate).IsAssignableFrom(owner))
            return new() { Place = Place.Value, Type = TypeOf(owner), Method = arguments[1].Method, Target = arguments[0].Place == Place.Null ? null : arguments[0] };
        var type = TypeOf(owner);
        if (type.Shape == Shape.Vector) return Vector(type, arguments);
        if (type.Shape == Shape.Struct)
        {
            string name = owner.Name;
            if (arguments.Length == type.Fields.Length && name.StartsWith("ValueTuple", StringComparison.Ordinal)) return Build(type, (_, i) => arguments[i]);
            if (Nullable.GetUnderlyingType(owner) != null) return Build(type, (_, i) => i == 0 ? Number(1) : arguments[0]);
            var slot = NewSlot(type, $"{frame.Key}n{frame.At}");
            Store(Local(slot), Default(type));
            Inline(frame, constructor, [Local(slot), .. arguments]);
            return Load(Local(slot));
        }
        if (type.Shape != Shape.Object) throw new KernelException($"{Name(frame.Body.Method)} creates an array inside the loop");
        var made = new KernelObject();
        for (var at = owner; at != null && at != typeof(object); at = at.BaseType)
            foreach (var info in ManagedLayout.Fields(at).Where(f => f.DeclaringType == at))
            {
                var field = NewSlot(TypeOf(info.FieldType), $"{frame.Key}m{frame.At}.{info.Name}");
                Store(Local(field), Default(field.Type));
                made.Fields[info] = field;
            }
        var self = new KernelValue { Place = Place.Value, Type = type, Made = made };
        Inline(frame, constructor, [self, .. arguments]);
        return self;
    }

    // ---------- Functions with a shader equivalent ----------

    private KernelValue? Builtin(Frame frame, MethodBase method, KernelValue[] a)
    {
        var owner = method.DeclaringType!;
        string name = method.Name;
        if (name is ("get_IsSupported" or "get_IsHardwareAccelerated") && IsLibrary(method)) return Number(0);
        if (method.IsStatic && (owner == typeof(MathF) || owner == typeof(Math) || owner == typeof(float) || owner == typeof(double))) return Scalar(frame, method, a);
        if (owner == typeof(KernelMath) && name == nameof(KernelMath.Exp2)) return Value(a[0].Type, Call(Glsl.Exp2, _module.Float, a[0].Id));
        if (owner == typeof(Vector2) || owner == typeof(Vector3) || owner == typeof(Vector4)) return VectorCall(frame, method as MethodInfo, owner, name, a);
        if (owner == typeof(System.Numerics.Vector) && name is ("AsVector2" or "AsVector3" or "AsVector4") && a[0].Type.Shape == Shape.Vector) return Resize(a[0], name[^1] - '0');
        if (owner == typeof(BitConverter)) return Bits(name, a);
        if (owner == typeof(BitOperations)) return Count(name, a);
        if (owner == typeof(Half) && name is ("op_Explicit" or "op_Implicit")) return Halve(((MethodInfo)method).ReturnType, a[0]);
        if (name == "IsReferenceOrContainsReferences") return Number(TypeOf(((MethodInfo)method).GetGenericArguments()[0]).HoldsReferences ? 1 : 0);
        return Replace(frame, owner, name, a);
    }

    /// <summary>Functions that need another body than the one in .NET, written in C# in KernelMath.</summary>
    private KernelValue? Replace(Frame frame, Type owner, string name, KernelValue[] a)
    {
        var types = a.Select(v => v.Type.Net).ToArray();
        var method = typeof(KernelMath).GetMethod($"{owner.Name}_{name}", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, types);
        if (method == null) return null;
        return Inline(frame, method, [.. a.Select(v => v.Place is Place.Local or Place.Memory or Place.Captured ? Load(v) : v)]);
    }

    private KernelValue? Scalar(Frame frame, MethodBase method, KernelValue[] a)
    {
        var m = _module;
        string name = method.Name;
        var parameters = method.GetParameters();
        if (parameters.Length == 0 || parameters.Any(p => p.ParameterType != parameters[0].ParameterType) || ReturnType(method) == typeof(void)) return null;
        var kind = TypeOf(parameters[0].ParameterType);
        if (kind.Net == typeof(int) || kind.Net == typeof(uint))
        {
            // Numbers lose their sign on the evaluation stack, so the method decides how they are compared.
            bool plain = kind.Net == typeof(uint);
            // .NET throws in these cases, shaders give any number.
            if (name == "Abs") Fail($"{Name(frame.Body.Method)} took the size of the smallest number", Emit(Op.IEqual, m.Bool, Id(a[0]), m.Constant(int.MinValue)));
            if (name == "Clamp" && !(a[1].Number is { } least && a[2].Number is { } most && (plain ? (uint)least <= (uint)most : least <= most)))
                Fail($"{Name(frame.Body.Method)} clamps to a minimum above the maximum", Emit(plain ? Op.UGreaterThan : Op.SGreaterThan, m.Bool, Id(a[1]), Id(a[2])));
            return name switch
            {
                "Min" => Value(kind, Call(plain ? Glsl.UMin : Glsl.SMin, m.UInt, Id(a[0]), Id(a[1]))),
                "Max" => Value(kind, Call(plain ? Glsl.UMax : Glsl.SMax, m.UInt, Id(a[0]), Id(a[1]))),
                "Clamp" => Value(kind, Call(plain ? Glsl.UClamp : Glsl.SClamp, m.UInt, Id(a[0]), Id(a[1]), Id(a[2]))),
                "Abs" => Value(kind, Call(Glsl.SAbs, m.UInt, Id(a[0]))),
                "Sign" => Value(kind, Call(Glsl.SSign, m.UInt, Id(a[0]))),
                _ => null
            };
        }
        if (!kind.IsReal) return null;
        uint type = kind.Id;
        // NVIDIA compares only the upper half of a double with a constant here. The body in .NET compares and chooses.
        if (type != m.Float && name is ("Min" or "Max" or "Clamp")) return null;
        var x = a.Select(v => Fit(v, kind)).ToArray();
        switch (name)
        {
            case "Abs": return One(Glsl.FAbs);
            case "Sqrt": return Value(kind, Root(type, x[0]));
            case "Floor": return One(Glsl.Floor);
            case "Ceiling": return One(Glsl.Ceil);
            case "Truncate": return One(Glsl.Trunc);
            case "Round" when a.Length == 1: return One(Glsl.RoundEven);
            case "Min": return Value(kind, Keep(type, m.Bool, Call(Glsl.FMin, type, x[0], x[1]), x[0], x[1]));
            case "Max": return Value(kind, Keep(type, m.Bool, Call(Glsl.FMax, type, x[0], x[1]), x[0], x[1]));
            case "Clamp":
                if (!(m.Real(x[1]) <= m.Real(x[2])))
                    Fail($"{Name(frame.Body.Method)} clamps to a minimum above the maximum", Emit(Op.FOrdGreaterThan, m.Bool, x[1], x[2]));
                return Value(kind, Keep(type, m.Bool, Call(Glsl.FClamp, type, x[0], x[1], x[2]), x[0]));
            case "FusedMultiplyAdd" or "MultiplyAddEstimate": return Value(kind, m.Exact(Call(Glsl.Fma, type, x[0], x[1], x[2])));
            case "Sign":
                uint strange = Emit(Op.IsNan, m.Bool, x[0]);
                Fail($"{Name(frame.Body.Method)} took the sign of NaN", strange);
                return Value(TypeOf(typeof(int)), Emit(Op.ConvertFToS, m.UInt, Emit(Op.Select, type, strange, m.Zero(type), Call(Glsl.FSign, type, x[0]))));
        }
        // These have a body that shaders understand.
        if (method.DeclaringType!.IsPrimitive && name is not ("Pow" or "Exp" or "Log" or "Log2" or "Log10" or "Sin" or "Cos" or "Tan" or "SinCos" or
            "Asin" or "Acos" or "Atan" or "Atan2" or "CopySign" or "Sinh" or "Cosh" or "Tanh" or "Cbrt" or "Exp2")) return null;
        // Without 64-bit numbers a double is held as a float, and the float functions apply.
        if (type != m.Float) return Replace(frame, typeof(Math), name, a) ?? throw new KernelException($"Math.{name} calculates with double. MathF.{name} is available");
        switch (name)
        {
            case "Exp": return One(Glsl.Exp);
            case "Log" when a.Length == 1: return One(Glsl.Log);
            case "Log2": return One(Glsl.Log2);
            case "ReciprocalEstimate": return Value(kind, Divide(type, m.Constant(1f), x[0]));
            case "ReciprocalSqrtEstimate": return Value(kind, Divide(type, m.Constant(1f), Root(type, x[0])));
        }
        var real = TypeOf(typeof(float));
        var result = Replace(frame, typeof(MathF), name, [.. x.Select(v => Value(real, v))]);
        return result == null || result.Type.Shape != Shape.Float ? result : Value(kind, result.Id);

        KernelValue One(Glsl function) => Value(kind, Call(function, type, x[0]));
    }

    /// <summary>.NET hands on NaN from any of the operands, shaders return another one of them.</summary>
    private uint Keep(uint type, uint truth, uint result, params ReadOnlySpan<uint> operands)
    {
        foreach (uint id in operands) if (!_module.IsNumber(id)) result = Emit(Op.Select, type, Emit(Op.IsNan, truth, id), id, result);
        return result;
    }

    private KernelValue Turn(Frame frame, string name, uint x) => Replace(frame, typeof(MathF), name, [Value(TypeOf(typeof(float)), x)])!;

    private uint Splat(uint value, KernelType type)
    {
        var parts = new uint[type.Words];
        Array.Fill(parts, value);
        return Emit(Op.CompositeConstruct, type.Id, parts);
    }

    /// <summary>A vector from numbers and shorter vectors, or one number for every part.</summary>
    private KernelValue Vector(KernelType type, KernelValue[] a)
    {
        if (a.Length == 1 && a[0].Type.Shape == Shape.Float) return Value(type, Splat(a[0].Id, type));
        if (a.Any(v => v.Type.Shape is not (Shape.Float or Shape.Vector)) || a.Sum(v => v.Type.Words) != type.Words)
            throw new KernelException($"this way to create {type.Net.Name} is not available inside the loop");
        return a.Length == 1 ? a[0] : Value(type, Emit(Op.CompositeConstruct, type.Id, [.. a.Select(v => v.Id)]));
    }

    private KernelValue Resize(KernelValue value, int count)
    {
        var m = _module;
        if (value.Place != Place.Value) value = Load(value);
        if (value.Type.Words == count) return value;
        var type = TypeOf(count == 2 ? typeof(Vector2) : count == 3 ? typeof(Vector3) : typeof(Vector4));
        var parts = new uint[count];
        for (int i = 0; i < count; i++) parts[i] = i < value.Type.Words ? Part(value.Id, m.Float, i) : m.Constant(0f);
        return Value(type, Emit(Op.CompositeConstruct, type.Id, parts));
    }

    private KernelValue? VectorCall(Frame frame, MethodInfo? method, Type owner, string name, KernelValue[] a)
    {
        var m = _module;
        var type = TypeOf(owner);
        var real = TypeOf(typeof(float));
        if (method == null)
        {
            // A constructor that is called on an existing variable.
            Store(a[0], Vector(type, a[1..]));
            return Number(0);
        }
        a = [.. a.Select(v => v.Place is Place.Local or Place.Memory or Place.Captured ? Load(v) : v)];
        int count = type.Words;
        uint x = a.Length > 0 ? a[0].Id : 0, y = a.Length > 1 ? a[1].Id : 0, z = a.Length > 2 ? a[2].Id : 0;
        switch (name)
        {
            case "get_Zero": return Value(type, m.Zero(type.Id));
            case "get_One": return Constants(_ => 1);
            case "get_UnitX": return Constants(i => i == 0 ? 1 : 0);
            case "get_UnitY": return Constants(i => i == 1 ? 1 : 0);
            case "get_UnitZ": return Constants(i => i == 2 ? 1 : 0);
            case "get_UnitW": return Constants(i => i == 3 ? 1 : 0);
            case "get_Item" or "GetElement":
                if (a[1].Number is { } index && index >= 0 && index < count) return Value(real, Part(x, m.Float, index));
                Fail($"{Name(frame.Body.Method)} used an index outside a vector", Emit(Op.UGreaterThanEqual, m.Bool, Id(a[1]), m.Constant(count)));
                uint limited = Call(Glsl.UMin, m.UInt, Id(a[1]), m.Constant(count - 1));
                return Value(real, Emit(Op.VectorExtractDynamic, m.Float, x, limited));
            case "Create": return Vector(type, a);
            case "op_Addition" or "Add": return Two(Op.FAdd);
            case "op_Subtraction" or "Subtract": return Two(Op.FSub);
            case "op_Multiply" or "Multiply":
                if (a[0].Type == a[1].Type) return Two(Op.FMul);
                var (vector, factor) = a[0].Type.Shape == Shape.Vector ? (x, y) : (y, x);
                return Value(type, m.Exact(Emit(Op.VectorTimesScalar, type.Id, vector, factor)));
            case "op_Division" or "Divide":
                if (a[1].Type.Shape == Shape.Float && Inverse(y) is { } inverse) return Value(type, m.Exact(Emit(Op.VectorTimesScalar, type.Id, x, inverse)));
                return Value(type, Divide(type.Id, x, a[1].Type.Shape == Shape.Vector ? y : Splat(y, type), count));
            case "op_UnaryNegation" or "Negate": return Value(type, Emit(Op.FNegate, type.Id, x));
            case "op_Equality": return Bool(Emit(Op.All, m.Bool, Emit(Op.FOrdEqual, m.Vector(m.Bool, count), x, y)));
            case "Equals" when a.Length == 2 && a[1].Type == type: return Bool(Emit(Op.All, m.Bool, Alike(m.Vector(m.Bool, count), x, y)));
            case "op_Inequality": return Bool(Emit(Op.Any, m.Bool, Emit(Op.FUnordNotEqual, m.Vector(m.Bool, count), x, y)));
            case "Dot": return Value(real, Dot(x, y, count));
            case "Length": return Value(real, Root(m.Float, Dot(x, x, count)));
            case "LengthSquared": return Value(real, Dot(x, x, count));
            case "Distance":
                uint gap = m.Exact(Emit(Op.FSub, type.Id, x, y));
                return Value(real, Root(m.Float, Dot(gap, gap, count)));
            case "DistanceSquared":
                uint far = m.Exact(Emit(Op.FSub, type.Id, x, y));
                return Value(real, Dot(far, far, count));
            case "Normalize":
                return Value(type, Divide(type.Id, x, Splat(Root(m.Float, Dot(x, x, count)), type), count));
            case "Min": return Value(type, Keep(type.Id, m.Vector(m.Bool, count), Call(Glsl.FMin, type.Id, x, y), x, y));
            case "Max": return Value(type, Keep(type.Id, m.Vector(m.Bool, count), Call(Glsl.FMax, type.Id, x, y), x, y));
            case "Clamp": return Value(type, Keep(type.Id, m.Vector(m.Bool, count), Call(Glsl.FMin, type.Id, Call(Glsl.FMax, type.Id, x, y), z), x, y, z));
            case "Lerp":
                // The same steps as .NET, so that both round alike.
                uint share = a[2].Type.Shape == Shape.Vector ? z : Splat(z, type);
                uint rest = m.Exact(Emit(Op.FSub, type.Id, m.Composite(type.Id, [.. Enumerable.Repeat(m.Constant(1f), count)]), share));
                return Value(type, m.Exact(Call(Glsl.Fma, type.Id, x, rest, m.Exact(Emit(Op.FMul, type.Id, y, share)))));
            case "Abs": return Value(type, Call(Glsl.FAbs, type.Id, x));
            case "SquareRoot": return Value(type, Root(type.Id, x, count));
            case "Truncate": return Value(type, Call(Glsl.Trunc, type.Id, x));
            case "Round" when a.Length == 1: return Value(type, Call(Glsl.RoundEven, type.Id, x));
            case "FusedMultiplyAdd" or "MultiplyAddEstimate": return Value(type, m.Exact(Call(Glsl.Fma, type.Id, x, y, z)));
            case "Exp": return Value(type, Call(Glsl.Exp, type.Id, x));
            case "Log": return Value(type, Call(Glsl.Log, type.Id, x));
            case "Log2": return Value(type, Call(Glsl.Log2, type.Id, x));
            case "Reflect":
                uint twice = Emit(Op.FMul, m.Float, m.Constant(-2f), Dot(x, y, count));
                return Value(type, m.Exact(Call(Glsl.Fma, type.Id, Splat(twice, type), y, x)));
            case "Sin" or "Cos":
                return Value(type, Emit(Op.CompositeConstruct, type.Id, [.. Enumerable.Range(0, count).Select(i => Turn(frame, name, Part(x, m.Float, i)).Id)]));
        }
        return Replace(frame, owner, name, a);

        KernelValue Two(Op op) => Value(type, m.Exact(Emit(op, type.Id, x, y)));
        KernelValue Constants(Func<int, float> value) => Value(type, m.Composite(type.Id, [.. Enumerable.Range(0, count).Select(i => m.Constant(value(i)))]));
    }

    /// <summary>One divided by a constant that is a power of two. Multiplying by it is exact.</summary>
    private uint? Inverse(uint id)
    {
        if (_module.Real(id) is not { } value) return null;
        uint bits = BitConverter.SingleToUInt32Bits(value);
        return (bits & 0x7FFFFF) == 0 && (bits >> 23 & 255) is > 10 and < 240 ? _module.Constant(1 / value) : null;
    }

    /// <summary>A division that rounds like the CPU. Shaders may be off by a few units in the last place, which decides now and then
    /// between two pixels, so the rest of the division corrects the estimate.</summary>
    private uint Divide(uint type, uint x, uint y, int count = 1)
    {
        var m = _module;
        if (type == m.Double && type != m.Float) return Emit(Op.FDiv, type, x, y);
        if (count == 1 && Inverse(y) is { } inverse) return m.Exact(Emit(Op.FMul, type, x, inverse));
        uint estimate = m.Exact(Emit(Op.FDiv, type, x, y));
        uint rest = m.Exact(Call(Glsl.Fma, type, m.Exact(Emit(Op.FNegate, type, estimate)), y, x));
        return Correct(type, estimate, m.Exact(Emit(Op.FDiv, type, rest, y)), count);
    }

    private uint Root(uint type, uint x, int count = 1)
    {
        var m = _module;
        uint estimate = m.Exact(Call(Glsl.Sqrt, type, x));
        if (type == m.Double && type != m.Float) return estimate;
        uint rest = m.Exact(Call(Glsl.Fma, type, m.Exact(Emit(Op.FNegate, type, estimate)), estimate, x));
        return Correct(type, estimate, m.Exact(Emit(Op.FDiv, type, rest, m.Exact(Emit(Op.FAdd, type, estimate, estimate)))), count);
    }

    /// <summary>Add a small correction. Zeros, infinities and NaN stay as they are.</summary>
    private uint Correct(uint type, uint estimate, uint change, int count)
    {
        var m = _module;
        uint limit = m.Exact(Emit(Op.FMul, type, Call(Glsl.FAbs, type, estimate), count == 1 ? m.Constant(1 / 1048576f) : m.Composite(type, [.. Enumerable.Repeat(m.Constant(1 / 1048576f), count)])));
        uint small = Emit(Op.FOrdLessThan, count == 1 ? m.Bool : m.Vector(m.Bool, count), Call(Glsl.FAbs, type, change), limit);
        return Emit(Op.Select, type, small, m.Exact(Emit(Op.FAdd, type, estimate, change)), estimate);
    }

    /// <summary>Multiply and add up in the order of .NET. The shader instruction leaves the order open.</summary>
    private uint Dot(uint x, uint y, int count)
    {
        var m = _module;
        uint product = m.Exact(Emit(Op.FMul, m.Vector(m.Float, count), x, y));
        uint sum = Sum(0);
        return count == 2 ? sum : m.Exact(Emit(Op.FAdd, m.Float, sum, count == 3 ? Part(product, m.Float, 2) : Sum(2)));

        uint Sum(int first) => m.Exact(Emit(Op.FAdd, m.Float, Part(product, m.Float, first), Part(product, m.Float, first + 1)));
    }

    private KernelValue? Bits(string name, KernelValue[] a)
    {
        var m = _module;
        switch (name)
        {
            case "SingleToInt32Bits" or "SingleToUInt32Bits": return Value(TypeOf(typeof(int)), Emit(Op.Bitcast, m.UInt, a[0].Id));
            case "Int32BitsToSingle" or "UInt32BitsToSingle": return Value(TypeOf(typeof(float)), Emit(Op.Bitcast, m.Float, Id(a[0])));
            case "HalfToInt16Bits": return Convert("i2", a[0]);
            case "HalfToUInt16Bits" or "Int16BitsToHalf" or "UInt16BitsToHalf": return Convert("u2", a[0]);
            case ("DoubleToInt64Bits" or "DoubleToUInt64Bits") when _doubles: return Value(TypeOf(typeof(long)), Emit(Op.Bitcast, m.ULong, a[0].Id));
            case ("Int64BitsToDouble" or "UInt64BitsToDouble") when _doubles: return Value(TypeOf(typeof(double)), Emit(Op.Bitcast, m.Double, Id(a[0])));
            default: throw new KernelException($"BitConverter.{name}");
        }
    }

    private KernelValue? Count(string name, KernelValue[] a)
    {
        var m = _module;
        if (a[0].Type.Shape != Shape.Int) return name is "RotateLeft" or "RotateRight" ? null : throw new KernelException($"BitOperations.{name} for 64 bits");
        uint value = Id(a[0]);
        var number = TypeOf(typeof(int));
        return name switch
        {
            "PopCount" => Value(number, Emit(Op.BitCount, m.UInt, value)),
            "LeadingZeroCount" => Value(number, Emit(Op.ISub, m.UInt, m.Constant(31), Call(Glsl.FindUMsb, m.UInt, value))),
            "TrailingZeroCount" => Value(number, Emit(Op.Select, m.UInt, Emit(Op.IEqual, m.Bool, value, m.Constant(0u)), m.Constant(32u), Call(Glsl.FindILsb, m.UInt, value))),
            "Log2" => Value(number, Call(Glsl.FindUMsb, m.UInt, Emit(Op.BitwiseOr, m.UInt, value, m.Constant(1u)))),
            _ => null
        };
    }

    private KernelValue? Halve(Type to, KernelValue value)
    {
        var m = _module;
        uint pair = m.Vector(m.Float, 2);
        if (to == typeof(float)) return Value(TypeOf(to), Part(Call(Glsl.UnpackHalf2x16, pair, Id(value)), m.Float, 0));
        // In .NET whole numbers are converted to float first.
        if (to != typeof(Half) || value.Type.Shape != Shape.Float) return null;
        uint packed = Call(Glsl.PackHalf2x16, m.UInt, Emit(Op.CompositeConstruct, pair, value.Id, m.Constant(0f)));
        return Value(TypeOf(to), packed);
    }
}
