using System.Reflection;

namespace Duxel.Game;

/// <summary>Everything from Object on is a reference. A Scene holds triangles that rays can hit.</summary>
internal enum Shape { Int, Long, Float, Double, Vector, Struct, Object, Array, Table, Scene }

/// <summary>How a .NET type is held in a shader. A reference is a position in the block of captured values.</summary>
internal sealed class KernelType(Type net, Shape shape, uint id, int words, int size)
{
    /// <summary>An array is described by its address, length, a mark that it exists, and where sums are collected. A scene is
    /// described like an array of triangles, with the tree that finds them in the place of the sums.</summary>
    internal const int ArrayWords = 4, TableWords = 6, LengthWord = 2, PresentWord = 3, SumWord = 4, TreeWord = 4;

    public readonly Type Net = net;
    public readonly Shape Shape = shape;
    public readonly uint Id = id;
    /// <summary>Words used in the block of captured values, and bytes used in an array.</summary>
    public readonly int Words = words, Size = size;
    public KernelField[] Fields = [];
    public bool HoldsReferences;

    public bool IsReference => Shape >= Shape.Object;
    /// <summary>A reference to something that is described by several words.</summary>
    public bool IsArray => Shape > Shape.Object;
    public bool IsReal => Shape is Shape.Float or Shape.Double;

    /// <summary>Addresses of elements are a multiple of this, unless a structure is packed.</summary>
    public int Align => Shape == Shape.Vector ? 4 : Shape != Shape.Struct ? Math.Max(1, Size) : Fields.Length == 0 ? 1 : Fields.Max(f => f.Type.Align);
}

internal readonly record struct KernelField(FieldInfo Info, KernelType Type, int Word, int Offset);

/// <summary>The captured fields that a kernel uses. A record with a fixed place belongs to one object that is always reached
/// the same way. The others describe every object of a class.</summary>
internal sealed class KernelRecord(Type? type, object? sample, KernelRecord? parent, FieldInfo[] path)
{
    public readonly Type? Type = type;
    public readonly KernelRecord? Parent = parent;
    /// <summary>The fields that lead from the parent to this object. Empty for the target of a delegate.</summary>
    public readonly FieldInfo[] Path = path;
    public readonly List<Entry> Entries = [];
    public readonly List<KernelRecord> Children = [];
    /// <summary>The object seen while translating. Later runs need an object of the same class.</summary>
    public object? Sample = sample;
    public MethodInfo? Method = (sample as Delegate)?.Method;
    public bool Fixed = true, Statics;
    public int Position, Words;
    public KernelRecordWriter? Writer;
    public object[] Constants = [];

    internal sealed class Entry(KernelRecord record, FieldInfo[] path, KernelType type, int word)
    {
        public readonly KernelRecord Record = record;
        public readonly FieldInfo[] Path = path;
        public readonly KernelType Type = type;
        public readonly int Word = word;
        /// <summary>The program needs the old values, changes elements, or adds to them in no fixed order.</summary>
        public bool Read, Written, Summed;
    }

    public Entry Use(FieldInfo[] path, KernelType type)
    {
        foreach (var entry in Entries) if (entry.Path.AsSpan().SequenceEqual(path)) return entry;
        var added = new Entry(this, path, type, Words);
        Entries.Add(added);
        Words += type.Words;
        return added;
    }

    public object? Read(FieldInfo[] path)
    {
        object? value = Sample;
        foreach (var field in path) value = field.GetValue(value);
        return value;
    }
}

internal enum Place
{
    /// <summary>A plain value or a reference.</summary>
    Value,
    /// <summary>A pointer to a local variable or a part of it.</summary>
    Local,
    /// <summary>A pointer into an array: a 64-bit address and a constant offset in bytes.</summary>
    Memory,
    /// <summary>A pointer into the captured values: fields of a record, or a position and a constant offset in words.</summary>
    Captured,
    Null,
    /// <summary>The method of a delegate that is about to be created.</summary>
    Method
}

/// <summary>A local variable of the shader.</summary>
internal sealed class KernelSlot(KernelType type, uint id, string key)
{
    public readonly KernelType Type = type;
    public readonly uint Id = id;
    public readonly string Key = key;
    /// <summary>References whose object is known while translating. They are never stored in the variable itself.</summary>
    public readonly Dictionary<string, KernelValue> Known = [];
    /// <summary>References that were set to null in a run of instructions and not read since.</summary>
    public readonly Dictionary<string, int> Unread = [];
}

/// <summary>An object created inside the loop, usually the captures of a nested lambda.</summary>
internal sealed class KernelObject
{
    public readonly Dictionary<FieldInfo, KernelSlot> Fields = [];
}

/// <summary>One entry of the evaluation stack. It never changes after it was made.</summary>
internal sealed class KernelValue
{
    public Place Place;
    /// <summary>The type of the value, or of what a pointer leads to.</summary>
    public KernelType Type = null!;
    /// <summary>The value, a 64-bit address, or a position. Zero for places that are known while translating.</summary>
    public uint Id;
    /// <summary>A truth value. The number is made on request.</summary>
    public uint Truth;
    public int? Number;

    public KernelSlot? Slot;
    public int[] Path = [];
    public int Offset;
    public bool ReadOnly;

    /// <summary>The object itself, or the record that a captured pointer leads into.</summary>
    public KernelRecord? Record;
    public FieldInfo[] Fields = [];
    /// <summary>The captured field that an array was read from.</summary>
    public KernelRecord.Entry? Origin;
    public MethodBase? Method;
    public KernelValue? Target;
    public KernelObject? Made;
    /// <summary>Known references inside a structure, by position.</summary>
    public Dictionary<string, KernelValue>? Parts;

    public string PathKey => string.Join('.', Path);

    /// <summary>The object is decided while translating, so the shader does not hold a position.</summary>
    public bool IsKnown => Place == Place.Null || Place == Place.Value && Type.IsReference && Id == 0;

    public bool SameObject(KernelValue other)
    {
        if (Place == Place.Null || other.Place == Place.Null) return Place == other.Place;
        return IsKnown && other.IsKnown && Record == other.Record && Origin == other.Origin && Method == other.Method && Made == other.Made &&
            (Target == null ? other.Target == null : other.Target != null && Target.SameObject(other.Target));
    }
}

/// <summary>Translate again after learning that a reference changes while the loop runs.</summary>
internal sealed class KernelRetry : Exception;

/// <summary>The loop reads static fields of a class. Its static constructor has to run first.</summary>
internal sealed class KernelStatics(Type owner) : Exception
{
    public Type Owner => owner;
}
