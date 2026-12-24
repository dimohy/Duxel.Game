using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Duxel.Game;

/// <summary>One decoded instruction. The operand is a number, a token's member, or the index of a target instruction.</summary>
internal readonly record struct Il(int Offset, OpCode Code, object? Operand)
{
    public int Number => (int)Operand!;
}

/// <summary>The instructions and basic blocks of one method.</summary>
internal sealed class KernelBody
{
    private static readonly OpCode[] Short = new OpCode[256], Long = new OpCode[256];

    static KernelBody()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (OpCode)field.GetValue(null)!;
            int value = (ushort)code.Value;
            if (value < 256) Short[value] = code;
            else if (value >> 8 == 0xFE) Long[value & 255] = code;
        }
    }

    public readonly MethodBase Method;
    public readonly Il[] Code;
    public readonly Type[] Locals;
    public readonly IlBlock[] Blocks;
    public readonly FlowGraph Graph;
    /// <summary>Locals whose address is taken, and those that carry a value from one block to another.</summary>
    public readonly bool[] Addressed, Crossing;
    /// <summary>Arguments that the method changes, and those that a ref leads to.</summary>
    public readonly bool[] ArgumentWritten, ArgumentAddressed;

    public KernelBody(MethodBase method)
    {
        Method = method;
        string name = $"{method.DeclaringType?.Name}.{method.Name}";
        var body = method.GetMethodBody() ?? throw new KernelException($"{name} has no C# body");
        if (body.ExceptionHandlingClauses.Count > 0) throw new KernelException($"{name} uses try, using or foreach over a list");
        var bytes = body.GetILAsByteArray() ?? throw new KernelException($"{name} was built without its instructions");
        Locals = [.. body.LocalVariables.OrderBy(l => l.LocalIndex).Select(l => l.LocalType)];
        Code = Decode(bytes, method);
        Blocks = Split(Code);
        Graph = new([.. Blocks.Select(b => b.Next.Select(n => n.Index).ToArray())]);
        Addressed = new bool[Locals.Length];
        Crossing = new bool[Locals.Length];
        ArgumentWritten = new bool[method.GetParameters().Length + 1];
        ArgumentAddressed = new bool[ArgumentWritten.Length];
        foreach (var block in Blocks)
        {
            var stored = new HashSet<int>();
            for (int i = block.Start; i < block.End; i++)
            {
                var il = Code[i];
                int code = (ushort)il.Code.Value;
                if (Stored(il) is >= 0 and var set) stored.Add(set);
                else if (Loaded(il) is >= 0 and var used) Crossing[used] |= !stored.Contains(used);
                else if (code is 0x12 or 0xFE0D) Addressed[il.Number] = true;
                else if (code is 0x10 or 0xFE0B) ArgumentWritten[il.Number] = true;
                else if (code is 0x0F or 0xFE0A) ArgumentWritten[il.Number] = ArgumentAddressed[il.Number] = true;
            }
        }
    }

    /// <summary>The compiler of .NET makes such a function itself. What is written in it only throws.</summary>
    public bool IsMissing => Blocks is [{ Fails: true }] && Code.Any(il => il.Operand is ConstructorInfo { DeclaringType: { } kind } && kind == typeof(PlatformNotSupportedException));

    private static int Loaded(Il il) => Variable(il, 0x06, 0x11, 0xFE0C);
    private static int Stored(Il il) => Variable(il, 0x0A, 0x13, 0xFE0E);
    private static int Passed(Il il) => Variable(il, 0x02, 0x0E, 0xFE09);

    /// <summary>The number of the local or argument, or -1 for another instruction. The first four have instructions of their own.</summary>
    private static int Variable(Il il, int first, int near, int far)
    {
        int code = (ushort)il.Code.Value;
        return code >= first && code < first + 4 ? code - first : code == near || code == far ? il.Number : -1;
    }

    public bool IsHead(int block) => Graph.Loops[block].Contains(block);

    /// <summary>The blocks where a loop can end.</summary>
    public int[] Exits(int head) =>
        [.. Blocks.Where(b => Graph.Loops[b.Index].Contains(head) && b.Next.Any(n => !Graph.Loops[n.Index].Contains(head))).Select(b => b.Index)];

    /// <summary>The local that decides how often a loop runs, if nothing that happens inside has an influence on that: Every turn moves it by the
    /// same step, and the comparison at the head uses it once, together with what stays the same. Null for any other loop.</summary>
    /// <param name="stays">Whether an argument leads to nothing that a loop can change.</param>
    public (int Local, bool Grows)? Counter(int head, Func<int, bool> stays)
    {
        var block = Blocks[head];
        if (block.Next.Length != 2 || Graph.Loops[block.Next[0].Index].Contains(head) == Graph.Loops[block.Next[1].Index].Contains(head)) return null;
        var inside = Blocks.Where(b => Graph.Loops[b.Index].Contains(head)).ToArray();
        (int, bool)? counter = null;
        for (int i = block.Start; i < block.End - 1; i++)
        {
            var il = Code[i];
            string name = il.Code.Name!;
            if (Loaded(il) is >= 0 and var local)
            {
                if (Addressed[local] || !Locals[local].IsValueType && !Locals[local].IsArray) return null;
                var places = inside.SelectMany(b => Enumerable.Range(b.Start, b.End - b.Start), (b, at) => (b.Index, At: at)).Where(p => Stored(Code[p.At]) == local).ToArray();
                if (places.Length == 0) continue;
                if (counter != null || places.Length > 1 || Step(local, places[0].Index, places[0].At) is not { } grows) return null;
                counter = (local, grows);
            }
            else if (Passed(il) is >= 0 and var argument)
            {
                if (ArgumentWritten[argument] || !stays(argument)) return null;
            }
            else if (il.Operand is MethodBase { DeclaringType: { } owner })
            {
                if (owner != typeof(Math) && owner != typeof(MathF) && owner != typeof(Array) && !(owner.IsGenericType && owner.GetGenericTypeDefinition() == typeof(GpuArray<>))) return null;
            }
            else if (name is "ldfld" or "ldflda")
            {
                if (!((FieldInfo)il.Operand!).DeclaringType!.IsValueType && !IsCaptured(i - 1)) return null;
            }
            // Only a constant is never zero.
            else if (name is "div" or "div.un" ? !IsConstant(Code[i - 1]) :
                name is not ("ldsfld" or "ldlen" or "add" or "sub" or "mul" or "neg" or "and" or "shl" or "shr" or "shr.un") && !IsConstant(il) &&
                !name.StartsWith("conv.", StringComparison.Ordinal)) return null;
        }
        return counter;

        // The loop may change an object that it has made itself, even if the object is part of a structure.
        bool IsCaptured(int at)
        {
            while (at >= block.Start && Code[at].Code.Name is "ldfld" or "ldflda") at--;
            if (at < block.Start) return false;
            if (Code[at].Code.Name == "ldsfld") return true;
            int argument = Passed(Code[at]), first = Method.IsStatic ? 0 : 1;
            return argument >= 0 && !(argument < first ? Method.DeclaringType! : Method.GetParameters()[argument - first].ParameterType).IsValueType;
        }

        // Every turn passes the place once and adds a constant there. The answer tells whether the constant is above zero.
        bool? Step(int local, int owner, int at)
        {
            if (Graph.Loops[owner].Count != Graph.Loops[head].Count) return null;
            if (inside.Any(b => b.Next.Any(n => n.Index == head) && !Graph.Dominates(owner, b.Index))) return null;
            string Before() => --at >= Blocks[owner].Start ? Code[at].Code.Name! : "";
            string name = Before();
            if (name.StartsWith("conv.", StringComparison.Ordinal)) name = Before();
            if (name is not ("add" or "sub")) return null;
            bool adds = name == "add";
            name = Before();
            if (name.StartsWith("conv.", StringComparison.Ordinal)) name = Before();
            if (name == "" || !IsConstant(Code[at])) return null;
            double step = Code[at].Operand is { } number ? Convert.ToDouble(number) : name == "ldc.i4.m1" ? -1 : name[^1] - '0';
            return step != 0 && Before() != "" && Loaded(Code[at]) == local ? adds == step > 0 : null;
        }
    }

    private static bool IsConstant(Il il) => il.Code.Name!.StartsWith("ldc.", StringComparison.Ordinal);

    /// <summary>What a path that ends in an exception says.</summary>
    public string Message(IlBlock block)
    {
        string? text = null;
        for (int i = block.Start; i < block.End; i++) if (Code[i].Operand is string sentence && sentence.Contains(' ')) text = sentence;
        return text == null ? "threw an exception" : $"threw an exception: {text.TrimEnd('.')}";
    }

    private static Il[] Decode(byte[] bytes, MethodBase method)
    {
        var module = method.Module;
        var typeArguments = method.DeclaringType is { IsGenericType: true } owner ? owner.GetGenericArguments() : null;
        var methodArguments = method is { IsGenericMethod: true } ? method.GetGenericArguments() : null;
        var list = new List<Il>();
        var index = new Dictionary<int, int>();
        int at = 0;
        while (at < bytes.Length)
        {
            int start = at;
            var code = bytes[at] == 0xFE ? Long[bytes[at + 1]] : Short[bytes[at]];
            at += code.Size;
            object? operand = null;
            switch (code.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineI:
                    operand = code == OpCodes.Ldc_I4_S ? (sbyte)bytes[at] : (object)(int)bytes[at];
                    if (operand is sbyte small) operand = (int)small;
                    at++;
                    break;
                case OperandType.ShortInlineVar:
                    operand = (int)bytes[at++];
                    break;
                case OperandType.InlineVar:
                    operand = (int)BitConverter.ToUInt16(bytes, at);
                    at += 2;
                    break;
                case OperandType.InlineI:
                    operand = BitConverter.ToInt32(bytes, at);
                    at += 4;
                    break;
                case OperandType.InlineI8:
                    operand = BitConverter.ToInt64(bytes, at);
                    at += 8;
                    break;
                case OperandType.ShortInlineR:
                    operand = BitConverter.ToSingle(bytes, at);
                    at += 4;
                    break;
                case OperandType.InlineR:
                    operand = BitConverter.ToDouble(bytes, at);
                    at += 8;
                    break;
                case OperandType.ShortInlineBrTarget:
                    operand = at + 1 + (sbyte)bytes[at];
                    at++;
                    break;
                case OperandType.InlineBrTarget:
                    operand = at + 4 + BitConverter.ToInt32(bytes, at);
                    at += 4;
                    break;
                case OperandType.InlineSwitch:
                    int count = BitConverter.ToInt32(bytes, at), end = at + 4 + count * 4;
                    var targets = new int[count];
                    for (int i = 0; i < count; i++) targets[i] = end + BitConverter.ToInt32(bytes, at + 4 + i * 4);
                    operand = targets;
                    at = end;
                    break;
                default:
                    int token = BitConverter.ToInt32(bytes, at);
                    at += 4;
                    operand = code.OperandType switch
                    {
                        OperandType.InlineField => module.ResolveField(token, typeArguments, methodArguments),
                        OperandType.InlineMethod => module.ResolveMethod(token, typeArguments, methodArguments),
                        OperandType.InlineType => module.ResolveType(token, typeArguments, methodArguments),
                        OperandType.InlineTok => module.ResolveMember(token, typeArguments, methodArguments),
                        OperandType.InlineString => module.ResolveString(token),
                        _ => null
                    };
                    break;
            }
            index[start] = list.Count;
            list.Add(new(start, code, operand));
        }
        // Branches refer to instructions by position from here on.
        for (int i = 0; i < list.Count; i++)
        {
            var il = list[i];
            if (il.Code.OperandType is OperandType.ShortInlineBrTarget or OperandType.InlineBrTarget)
                list[i] = il with { Operand = index[il.Number] };
            else if (il.Operand is int[] targets) list[i] = il with { Operand = targets.Select(t => index[t]).ToArray() };
        }
        return [.. list];
    }

    private static IlBlock[] Split(Il[] code)
    {
        var starts = new SortedSet<int> { 0 };
        for (int i = 0; i < code.Length; i++)
        {
            var flow = code[i].Code.FlowControl;
            if (flow is not (FlowControl.Branch or FlowControl.Cond_Branch or FlowControl.Return or FlowControl.Throw)) continue;
            if (i + 1 < code.Length) starts.Add(i + 1);
            if (code[i].Operand is int target) starts.Add(target);
            if (code[i].Operand is int[] targets) starts.UnionWith(targets);
        }
        int[] list = [.. starts];
        var blocks = new IlBlock[list.Length];
        for (int i = 0; i < list.Length; i++) blocks[i] = new(i, list[i], i + 1 < list.Length ? list[i + 1] : code.Length);
        foreach (var block in blocks)
        {
            var last = code[block.End - 1];
            var next = new List<IlBlock>();
            if (last.Operand is int[] targets)
            {
                foreach (int t in targets) next.Add(At(t));
                next.Add(At(block.End));
            }
            else if (last.Code.FlowControl == FlowControl.Branch) next.Add(At(last.Number));
            else if (last.Code.FlowControl == FlowControl.Cond_Branch)
            {
                next.Add(At(last.Number));
                next.Add(At(block.End));
            }
            else if (last.Code.FlowControl is not (FlowControl.Return or FlowControl.Throw)) next.Add(At(block.End));
            block.Next = [.. next];
        }
        // A path that can only end in an exception is reported after the loop instead of being translated.
        var finishes = new bool[blocks.Length];
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (var block in blocks)
            {
                bool ends = code[block.End - 1].Code.FlowControl == FlowControl.Return || block.Next.Any(n => finishes[n.Index]);
                if (!ends || finishes[block.Index]) continue;
                finishes[block.Index] = changed = true;
            }
        }
        foreach (var block in blocks) block.Fails = !finishes[block.Index] && Throws(block, []);
        return blocks;

        IlBlock At(int position) => blocks[Array.BinarySearch(list, position)];

        bool Throws(IlBlock block, HashSet<IlBlock> seen) => seen.Add(block) &&
            (code[block.End - 1].Code.FlowControl == FlowControl.Throw || block.Next.Any(n => Throws(n, seen)));
    }
}

internal sealed class IlBlock(int index, int start, int end)
{
    public readonly int Index = index, Start = start, End = end;
    public IlBlock[] Next = [];
    public bool Fails;
}

/// <summary>Real field positions, which differ from the declaration order in tuples.</summary>
internal sealed class ManagedLayout
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, ManagedLayout> Known = [];
    private static readonly MethodInfo Holds =
        typeof(System.Runtime.CompilerServices.RuntimeHelpers).GetMethod(nameof(System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences))!;

    public readonly int Size = 8;
    public readonly int[] Offsets = [];
    public readonly bool HoldsReferences = true;

    /// <summary>The size of a value type and the positions of its fields, in the order of Fields.</summary>
    public static ManagedLayout Of(Type type) => Known.GetValue(type, t => new(t));

    private ManagedLayout(Type type)
    {
        if (!type.IsValueType) return;
        HoldsReferences = (bool)Holds.MakeGenericMethod(type).Invoke(null, null)!;
        var fields = Fields(type);
        var method = new DynamicMethod("Layout", typeof(int), [typeof(int[])], typeof(ManagedLayout).Module, true);
        var il = method.GetILGenerator();
        var local = il.DeclareLocal(type);
        for (int i = 0; i < fields.Length; i++)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldc_I4, i);
            il.Emit(OpCodes.Ldloca, local);
            il.Emit(OpCodes.Ldflda, fields[i]);
            il.Emit(OpCodes.Conv_U);
            il.Emit(OpCodes.Ldloca, local);
            il.Emit(OpCodes.Conv_U);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Conv_I4);
            il.Emit(OpCodes.Stelem_I4);
        }
        il.Emit(OpCodes.Sizeof, type);
        il.Emit(OpCodes.Conv_I4);
        il.Emit(OpCodes.Ret);
        Offsets = new int[fields.Length];
        Size = method.CreateDelegate<Func<int[], int>>()(Offsets);
    }

    public static FieldInfo[] Fields(Type type) =>
        [.. type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderBy(f => f.MetadataToken)];
}
