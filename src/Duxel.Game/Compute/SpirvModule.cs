using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>Instruction numbers from the published SPIR-V 1.6 grammar.</summary>
internal enum Op : ushort
{
    Extension = 10, ExtInstImport = 11, ExtInst = 12, MemoryModel = 14, EntryPoint = 15, ExecutionMode = 16, Capability = 17,
    TypeVoid = 19, TypeBool = 20, TypeInt = 21, TypeFloat = 22, TypeVector = 23, TypeArray = 28, TypeRuntimeArray = 29,
    TypeStruct = 30, TypePointer = 32, TypeFunction = 33, ConstantTrue = 41, ConstantFalse = 42, Constant = 43,
    ConstantComposite = 44, ConstantNull = 46, Function = 54, FunctionEnd = 56, FunctionCall = 57, Variable = 59,
    Load = 61, Store = 62, AccessChain = 65, Decorate = 71, MemberDecorate = 72, VectorExtractDynamic = 77,
    VectorShuffle = 79, CompositeConstruct = 80, CompositeExtract = 81, CompositeInsert = 82, ConvertFToU = 109,
    ConvertFToS = 110, ConvertSToF = 111, ConvertUToF = 112, UConvert = 113, SConvert = 114, FConvert = 115,
    ConvertUToPtr = 120, Bitcast = 124, SNegate = 126, FNegate = 127, IAdd = 128, FAdd = 129, ISub = 130, FSub = 131,
    IMul = 132, FMul = 133, UDiv = 134, SDiv = 135, FDiv = 136, UMod = 137, SRem = 138, FRem = 140,
    VectorTimesScalar = 142, Dot = 148, UMulExtended = 151, Any = 154, All = 155, IsNan = 156, LogicalEqual = 164,
    LogicalNotEqual = 165, LogicalOr = 166, LogicalAnd = 167, LogicalNot = 168, Select = 169, IEqual = 170, INotEqual = 171,
    UGreaterThan = 172, SGreaterThan = 173, UGreaterThanEqual = 174, SGreaterThanEqual = 175, ULessThan = 176,
    SLessThan = 177, ULessThanEqual = 178, SLessThanEqual = 179, FOrdEqual = 180, FUnordNotEqual = 183,
    FOrdLessThan = 184, FUnordLessThan = 185, FOrdGreaterThan = 186, FUnordGreaterThan = 187, FOrdLessThanEqual = 188,
    FUnordLessThanEqual = 189, FOrdGreaterThanEqual = 190, FUnordGreaterThanEqual = 191, ShiftRightLogical = 194,
    ShiftRightArithmetic = 195, ShiftLeftLogical = 196, BitwiseOr = 197, BitwiseXor = 198, BitwiseAnd = 199, Not = 200,
    BitCount = 205, AtomicExchange = 229, AtomicCompareExchange = 230, AtomicIAdd = 234, AtomicSMin = 236, AtomicUMin = 237, AtomicSMax = 238, AtomicUMax = 239, AtomicAnd = 240, AtomicOr = 241,
    LoopMerge = 246, SelectionMerge = 247, Label = 248, Branch = 249, BranchConditional = 250, Switch = 251, Return = 253,
    ReturnValue = 254, Unreachable = 255,
    ConvertUToAccelerationStructure = 4447, TypeRayQuery = 4472, RayQueryInitialize = 4473, RayQueryConfirmIntersection = 4476,
    RayQueryProceed = 4477, RayQueryGetIntersectionType = 4479, TypeAccelerationStructure = 5341, RayQueryGetIntersectionT = 6018,
    RayQueryGetIntersectionPrimitiveIndex = 6023, RayQueryGetIntersectionBarycentrics = 6024
}

/// <summary>Function numbers of the GLSL.std.450 extended instruction set.</summary>
internal enum Glsl : uint
{
    RoundEven = 2, Trunc = 3, FAbs = 4, SAbs = 5, FSign = 6, SSign = 7, Floor = 8, Ceil = 9, Fract = 10, Exp = 27, Log = 28,
    Exp2 = 29, Log2 = 30, Sqrt = 31, FMin = 37, UMin = 38, SMin = 39, FMax = 40, UMax = 41, SMax = 42, FClamp = 43,
    UClamp = 44, SClamp = 45, FMix = 46, Fma = 50, PackHalf2x16 = 58, UnpackHalf2x16 = 62, FindILsb = 73, FindUMsb = 75
}

/// <summary>Builds one compute shader. Types and constants are shared, so asking twice gives the same id.</summary>
internal sealed class SpirvModule
{
    internal const uint StorageFunction = 7, StoragePrivate = 6, StorageUniform = 2, StoragePush = 9, StorageInput = 1,
        StorageAddress = 5349;
    private const uint DecorateBlock = 2, DecorateStride = 6, DecorateBuiltIn = 11, DecorateBinding = 33, DecorateSet = 34,
        DecorateOffset = 35, RayQueries = 4472;

    private readonly List<uint> _annotations = [], _types = [];
    private readonly Dictionary<(Op, uint, uint, uint, uint, uint), uint> _known = [];
    /// <summary>The same for types, by id.</summary>
    private readonly Dictionary<uint, (Op Op, uint A, uint B)> _shapes = [];
    private readonly HashSet<uint> _constants = [], _numbers = [], _zeros = [];
    private readonly Dictionary<uint, uint> _whole = [];
    private readonly Dictionary<uint, float> _reals = [];
    /// <summary>All variables outside functions. The entry point lists them.</summary>
    private readonly List<uint> _globals = [];
    private readonly HashSet<uint> _capabilities = [1, 11, 4433, 4448, 4466, 5347];
    private uint _next = 1;

    internal readonly uint Void, Bool, UInt, ULong, Float, Double, Extended, UByte, UShort;

    internal SpirvModule(bool doubles)
    {
        Extended = Id();
        Void = Type(Op.TypeVoid);
        Bool = Type(Op.TypeBool);
        UInt = Type(Op.TypeInt, 32, 0);
        ULong = Type(Op.TypeInt, 64, 0);
        Float = Type(Op.TypeFloat, 32);
        UByte = Type(Op.TypeInt, 8, 0);
        UShort = Type(Op.TypeInt, 16, 0);
        Double = Float;
        if (!doubles) return;
        _capabilities.Add(10);
        Double = Type(Op.TypeFloat, 64);
    }

    internal uint Id() => _next++;
    internal uint Vector(uint component, int count) => Type(Op.TypeVector, component, (uint)count);
    internal uint Pointer(uint storage, uint type) => Type(Op.TypePointer, storage, type);

    internal uint Type(Op op, uint a = 0, uint b = 0)
    {
        if (_known.TryGetValue((op, a, b, 0, 0, 0), out uint id)) return id;
        id = Id();
        int count = op switch
        {
            Op.TypeVoid or Op.TypeBool or Op.TypeRayQuery or Op.TypeAccelerationStructure => 0,
            Op.TypeFloat or Op.TypeRuntimeArray => 1,
            _ => 2
        };
        Word(_types, op, count + 2);
        _types.Add(id);
        if (count > 0) _types.Add(a);
        if (count > 1) _types.Add(b);
        _shapes[id] = (op, a, b);
        return _known[(op, a, b, 0, 0, 0)] = id;
    }

    /// <summary>The type that a pointer leads to.</summary>
    internal uint Target(uint pointer) => _shapes[pointer].B;

    /// <summary>A number, a truth value or a vector.</summary>
    internal bool IsPlain(uint type) => _shapes[type].Op is Op.TypeBool or Op.TypeInt or Op.TypeFloat or Op.TypeVector;

    /// <summary>The type has this many parts. A vector may be made of fewer smaller ones.</summary>
    internal bool HasParts(uint type, int count) => _shapes[type] is { Op: Op.TypeStruct or Op.TypeVector } shape && shape.B == count;

    /// <summary>Structures may repeat, so each .NET structure owns one.</summary>
    internal uint Struct(ReadOnlySpan<uint> members)
    {
        uint id = Id();
        Word(_types, Op.TypeStruct, members.Length + 2);
        _types.Add(id);
        _types.AddRange(members);
        _shapes[id] = (Op.TypeStruct, 0, (uint)members.Length);
        return id;
    }

    internal uint Function(uint result)
    {
        if (_known.TryGetValue((Op.TypeFunction, result, 0, 0, 0, 0), out uint id)) return id;
        id = Id();
        Word(_types, Op.TypeFunction, 3);
        _types.Add(id);
        _types.Add(result);
        return _known[(Op.TypeFunction, result, 0, 0, 0, 0)] = id;
    }

    internal uint True => Truth(Op.ConstantTrue);
    internal uint False => Truth(Op.ConstantFalse);

    private uint Truth(Op op)
    {
        if (_known.TryGetValue((op, 0, 0, 0, 0, 0), out uint id)) return id;
        id = Id();
        Word(_types, op, 3);
        _types.Add(Bool);
        _types.Add(id);
        _constants.Add(id);
        return _known[(op, 0, 0, 0, 0, 0)] = id;
    }

    internal bool IsConstant(uint id) => _constants.Contains(id);
    internal bool IsZero(uint id) => _zeros.Contains(id);

    /// <summary>The value of a 32-bit whole number.</summary>
    internal uint? Whole(uint id) => _whole.TryGetValue(id, out uint value) ? value : null;

    /// <summary>A constant that is not NaN and has no such part.</summary>
    internal bool IsNumber(uint id) => _numbers.Contains(id);

    internal uint Constant(uint value) => Constant(UInt, value);
    internal uint Constant(int value) => Constant(UInt, (uint)value);

    internal uint Constant(float value)
    {
        uint id = Constant(Float, BitConverter.SingleToUInt32Bits(value));
        _reals[id] = value;
        if (float.IsNaN(value)) _numbers.Remove(id);
        return id;
    }

    /// <summary>The value of a constant.</summary>
    internal float? Real(uint id) => _reals.TryGetValue(id, out float value) ? value : null;

    internal uint Constant(double value)
    {
        if (Double == Float) return Constant((float)value);
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        uint id = Constant(Double, (uint)bits, (uint)(bits >> 32));
        if (double.IsNaN(value)) _numbers.Remove(id);
        return id;
    }

    internal uint Constant(ulong value) => Constant(ULong, (uint)value, (uint)(value >> 32));

    private uint Constant(uint type, uint low, uint? high = null)
    {
        var key = (Op.Constant, type, low, high ?? 0, 0u, 0u);
        if (_known.TryGetValue(key, out uint id)) return id;
        id = Id();
        Word(_types, Op.Constant, high is null ? 4 : 5);
        _types.Add(type);
        _types.Add(id);
        _types.Add(low);
        if (high is { } word) _types.Add(word);
        if (type == UInt) _whole[id] = low;
        _constants.Add(id);
        _numbers.Add(id);
        return _known[key] = id;
    }

    internal uint Zero(uint type)
    {
        if (_known.TryGetValue((Op.ConstantNull, type, 0, 0, 0, 0), out uint id)) return id;
        id = Id();
        Word(_types, Op.ConstantNull, 3);
        _types.Add(type);
        _types.Add(id);
        _constants.Add(id);
        _zeros.Add(id);
        _numbers.Add(id);
        return _known[(Op.ConstantNull, type, 0, 0, 0, 0)] = id;
    }

    internal uint Composite(uint type, ReadOnlySpan<uint> parts)
    {
        (Op, uint, uint, uint, uint, uint)? key = parts.Length <= 4
            ? (Op.ConstantComposite, type, parts[0], parts.Length > 1 ? parts[1] : 0, parts.Length > 2 ? parts[2] : 0, parts.Length > 3 ? parts[3] : 0)
            : null;
        if (key is { } known && _known.TryGetValue(known, out uint id)) return id;
        id = Id();
        Word(_types, Op.ConstantComposite, parts.Length + 3);
        _types.Add(type);
        _types.Add(id);
        _types.AddRange(parts);
        _constants.Add(id);
        if (key is { } fresh) _known[fresh] = id;
        bool numbers = true;
        foreach (uint part in parts) numbers &= _numbers.Contains(part);
        if (numbers) _numbers.Add(id);
        return id;
    }

    /// <summary>A number that becomes known when the shader is complete.</summary>
    internal uint Later(out int at)
    {
        uint id = Id();
        Word(_types, Op.Constant, 4);
        _types.Add(UInt);
        _types.Add(id);
        at = _types.Count;
        _types.Add(0);
        _constants.Add(id);
        return id;
    }

    internal void Set(int at, uint value) => _types[at] = value;

    /// <summary>Keep a multiplication and a following addition as two rounded steps, as C# does.</summary>
    internal uint Exact(uint id)
    {
        Decorate(id, 42);
        return id;
    }

    /// <summary>The state of a ray on its way through a tree.</summary>
    internal uint RayQuery()
    {
        _capabilities.Add(RayQueries);
        return Type(Op.TypeRayQuery);
    }

    /// <summary>A word that belongs to one invocation.</summary>
    internal uint PrivateWord() => Global(StoragePrivate, UInt);

    private uint Global(uint storage, uint type)
    {
        uint pointer = Pointer(storage, type), id = Id();
        Word(_types, Op.Variable, 4);
        _types.Add(pointer);
        _types.Add(id);
        _types.Add(storage);
        _globals.Add(id);
        return id;
    }

    /// <summary>A read-only block of 32-bit words at set 0, binding 0.</summary>
    internal uint UniformWords(int count)
    {
        uint array = Id();
        uint length = Constant(count);
        Word(_types, Op.TypeArray, 4);
        _types.Add(array);
        _types.Add(UInt);
        _types.Add(length);
        Decorate(array, DecorateStride, 4);
        uint id = Global(StorageUniform, Block([array], [0]));
        Decorate(id, DecorateSet, 0);
        Decorate(id, DecorateBinding, 0);
        return id;
    }

    internal uint PushBlock(ReadOnlySpan<uint> members, ReadOnlySpan<uint> offsets) => Global(StoragePush, Block(members, offsets));

    private uint Block(ReadOnlySpan<uint> members, ReadOnlySpan<uint> offsets)
    {
        uint block = Struct(members);
        Decorate(block, DecorateBlock);
        for (int i = 0; i < offsets.Length; i++)
        {
            Word(_annotations, Op.MemberDecorate, 5);
            _annotations.Add(block);
            _annotations.Add((uint)i);
            _annotations.Add(DecorateOffset);
            _annotations.Add(offsets[i]);
        }
        return block;
    }

    internal uint GlobalInvocation()
    {
        uint id = Global(StorageInput, Vector(UInt, 3));
        Decorate(id, DecorateBuiltIn, 28);
        return id;
    }

    private void Decorate(uint id, uint decoration, uint? value = null)
    {
        Word(_annotations, Op.Decorate, value is null ? 3 : 4);
        _annotations.Add(id);
        _annotations.Add(decoration);
        if (value is { } number) _annotations.Add(number);
    }

    /// <summary>Drop what was noted about results that are gone.</summary>
    internal void Forget(HashSet<uint> gone)
    {
        var left = new List<uint>(_annotations.Count);
        foreach (var one in new Instructions(_annotations)) if (!gone.Contains(one[1])) left.AddRange(one);
        _annotations.Clear();
        _annotations.AddRange(left);
    }

    internal static void Word(List<uint> to, Op op, int words)
    {
        if (words > ushort.MaxValue) throw new KernelException("one instruction is too long");
        to.Add((uint)words << 16 | (uint)op);
    }

    /// <summary>Finish the module. The code holds every function, the entry point's id is main.</summary>
    internal byte[] Build(uint main, List<uint> code, uint x, uint y)
    {
        var words = new List<uint>(_types.Count + code.Count + 200) { 0x07230203, 0x00010500, 0, 0, 0 };
        foreach (uint capability in _capabilities.Order())
        {
            Word(words, Op.Capability, 2);
            words.Add(capability);
        }
        if (_capabilities.Contains(RayQueries)) Text(Op.Extension, [], "SPV_KHR_ray_query", []);
        Text(Op.ExtInstImport, [Extended], "GLSL.std.450", []);
        Word(words, Op.MemoryModel, 3);
        words.Add(5348);
        words.Add(1);
        Text(Op.EntryPoint, [5, main], "main", CollectionsMarshal.AsSpan(_globals));
        Word(words, Op.ExecutionMode, 6);
        words.AddRange([main, 17, x, y, 1]);
        // Keep zeros with a sign, infinities and NaN.
        Word(words, Op.ExecutionMode, 4);
        words.AddRange([main, 4461, 32]);
        words.AddRange(_annotations);
        words.AddRange(_types);
        words.AddRange(code);
        words[3] = _next;
        return MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(words)).ToArray();

        void Text(Op op, ReadOnlySpan<uint> before, string text, ReadOnlySpan<uint> after)
        {
            var bytes = new byte[(text.Length / 4 + 1) * 4];
            System.Text.Encoding.ASCII.GetBytes(text, bytes);
            var packed = MemoryMarshal.Cast<byte, uint>(bytes);
            Word(words, op, 1 + before.Length + packed.Length + after.Length);
            words.AddRange(before);
            words.AddRange(packed);
            words.AddRange(after);
        }
    }
}

/// <summary>Why a loop cannot run on the graphics adapter.</summary>
internal sealed class KernelException(string message, Exception? inner = null) : Exception(message, inner);
