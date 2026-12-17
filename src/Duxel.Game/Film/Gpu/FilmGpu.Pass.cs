using System.Numerics;
using System.Text;

namespace Duxel.Game;

public sealed unsafe partial class FilmGpu
{
    private const string ScreenTriangle = """
        #version 330 core
        void main() {
            gl_Position = vec4(gl_VertexID == 1 ? 3. : -1., gl_VertexID == 2 ? 3. : -1., 0., 1.);
        }
        """;

    /// <summary>A screen-filling triangle. Sample at gl_FragCoord.xy or provide a vertex shader.</summary>
    public Pass Fullscreen(string fragment) => Program(ScreenTriangle, fragment);

    /// <summary>Names and component counts describe one tightly packed, interleaved vertex buffer.</summary>
    public Pass Program(string vertex, string fragment, params (string Name, int Width)[] attributes)
    {
        _context.Check();
        if (attributes.Any(a => a.Width is < 1 or > 4 || string.IsNullOrEmpty(a.Name)) ||
            attributes.Select(a => a.Name).Distinct().Count() != attributes.Length)
            throw new ArgumentException("Use distinct attributes, each with 1 to 4 floating-point components.");
        uint vs = 0, fs = 0, pr = 0;
        try
        {
            vs = Compile(vertex, 0x8B31);
            fs = Compile(fragment, 0x8B30);
            pr = _gl.CreateProgram();
            _gl.AttachShader(pr, vs);
            _gl.AttachShader(pr, fs);
            _gl.LinkProgram(pr);
            int linked;
            _gl.GetProgramiv(pr, 0x8B82, &linked);
            if (linked == 0) throw new InvalidDataException("Program link: " + Log(pr, true));
            var result = new Pass(this, pr, attributes);
            Check("program creation");
            return result;
        }
        catch
        {
            if (pr != 0) _gl.DeleteProgram(pr);
            throw;
        }
        finally
        {
            if (vs != 0) _gl.DeleteShader(vs);
            if (fs != 0) _gl.DeleteShader(fs);
        }
    }

    private uint Compile(string code, uint type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var bytes = Encoding.UTF8.GetBytes(code);
        uint id = _gl.CreateShader(type);
        fixed (byte* data = bytes)
        {
            int length = bytes.Length;
            byte* source = data;
            _gl.ShaderSource(id, 1, &source, &length);
        }
        _gl.CompileShader(id);
        int ok;
        _gl.GetShaderiv(id, 0x8B81, &ok);
        if (ok != 0) return id;
        string log = Log(id, false);
        _gl.DeleteShader(id);
        throw new InvalidDataException((type == 0x8B31 ? "Vertex" : "Fragment") + " shader: " + log);
    }

    private string Log(uint id, bool program)
    {
        int length;
        if (program) _gl.GetProgramiv(id, 0x8B84, &length);
        else _gl.GetShaderiv(id, 0x8B84, &length);
        var log = new byte[Math.Max(length, 1)];
        fixed (byte* p = log)
        {
            if (program) _gl.GetProgramInfoLog(id, log.Length, &length, p);
            else _gl.GetShaderInfoLog(id, log.Length, &length, p);
        }
        return Encoding.UTF8.GetString(log, 0, length).TrimEnd();
    }

    public sealed class Pass
    {
        private const uint Vertices = 0x8892, Indices = 0x8893;
        private readonly FilmGpu _gpu;
        private readonly FilmGl _gl;
        private readonly uint _program, _array, _buffer, _indices;
        private readonly int _stride;
        private readonly Dictionary<string, int> _uniforms = new(StringComparer.Ordinal);
        private readonly Dictionary<int, (int Unit, Texture Texture)> _samplers = [];
        private int _count;
        private bool _indexed;

        internal Pass(FilmGpu gpu, uint program, (string Name, int Width)[] attributes)
        {
            _gpu = gpu;
            _gl = gpu._gl;
            _program = program;
            uint array;
            _gl.GenVertexArrays(1, &array);
            _gl.BindVertexArray(_array = array);
            if (attributes.Length == 0)
            {
                _count = 3;
                return;
            }
            uint* buffers = stackalloc uint[2];
            _gl.GenBuffers(2, buffers);
            _gl.BindBuffer(Vertices, _buffer = buffers[0]);
            _gl.BindBuffer(Indices, _indices = buffers[1]);
            _stride = attributes.Sum(item => item.Width);
            int offset = 0;
            foreach (var (name, width) in attributes)
            {
                int index;
                fixed (byte* s = NullTerminated(name))
                    index = _gl.GetAttribLocation(program, s);
                if (index < 0) throw new InvalidDataException($"Unknown vertex attribute '{name}'.");
                _gl.EnableVertexAttribArray((uint)index);
                _gl.VertexAttribPointer((uint)index, width, 0x1406, 0, sizeof(float) * _stride, (void*)offset);
                offset += sizeof(float) * width;
            }
        }

        private static byte[] NullTerminated(string name) => string.IsNullOrEmpty(name) || name.Contains('\0')
            ? throw new ArgumentException("Use a nonempty shader variable name.")
            : Encoding.UTF8.GetBytes(name + '\0');

        public void Upload(ReadOnlySpan<float> vertices, ReadOnlySpan<uint> indices = default)
        {
            _gpu._context.Check();
            if (_stride == 0 || vertices.IsEmpty || vertices.Length % _stride != 0)
                throw new ArgumentException("The vertex data must match the attribute layout.", nameof(vertices));
            int count = vertices.Length / _stride;
            foreach (var index in indices)
                if (index >= count) throw new ArgumentOutOfRangeException(nameof(indices));
            _gl.BindVertexArray(_array);
            _gl.BindBuffer(Vertices, _buffer);
            fixed (float* data = vertices)
                _gl.BufferData(Vertices, checked(vertices.Length * sizeof(float)), data, 0x88E0);
            if (!indices.IsEmpty)
            {
                _gl.BindBuffer(Indices, _indices);
                fixed (uint* data = indices)
                    _gl.BufferData(Indices, checked(indices.Length * sizeof(uint)), data, 0x88E4);
            }
            _gpu.Check("vertex upload");
            _indexed = !indices.IsEmpty;
            _count = _indexed ? indices.Length : count;
        }

        private int Location(string name, bool required = true)
        {
            _gpu._context.Check();
            if (!_uniforms.TryGetValue(name, out int location))
            {
                fixed (byte* s = NullTerminated(name))
                    location = _gl.GetUniformLocation(_program, s);
                _uniforms.Add(name, location);
            }
            if (required && location < 0) throw new ArgumentException($"Unknown or inactive uniform '{name}'.");
            _gl.UseProgram(_program);
            return location;
        }

        public bool Has(string name) => Location(name, false) >= 0;
        public void Set(string name, float v) => _gl.Uniform1f(Location(name), v);
        public void Set(string name, Vector2 v) => _gl.Uniform2f(Location(name), v.X, v.Y);
        public void Set(string name, Vector3 v) => _gl.Uniform3f(Location(name), v.X, v.Y, v.Z);
        public void Set(string name, Vector4 v) => _gl.Uniform4f(Location(name), v.X, v.Y, v.Z, v.W);
        public void Set(string name, Matrix4x4 v) => _gl.UniformMatrix4fv(Location(name), 1, 0, (float*)&v);
        public void SetInteger(string name, int v) => _gl.Uniform1i(Location(name), v);

        /// <summary>The pass retains the binding across draws. Textures are rebound before drawing.</summary>
        public void Sample(string name, Texture image)
        {
            if (image.Owner != _gpu) throw new ArgumentException("Texture belongs to another GPU.", nameof(image));
            int location = Location(name);
            int slot = _samplers.TryGetValue(location, out var binding) ? binding.Unit : _samplers.Count;
            if (slot >= _gpu._units) throw new InvalidOperationException("The driver has no more texture units.");
            _samplers[location] = (slot, image);
            _gl.Uniform1i(location, slot);
        }

        public void Draw(FilmPrimitive primitive = FilmPrimitive.Triangles, FilmBlend blend = FilmBlend.Replace,
            bool depth = false)
        {
            _gpu._context.Check();
            var target = _gpu._destination ?? throw new InvalidOperationException("Call Begin before drawing.");
            if (depth && !target.HasDepth) throw new InvalidOperationException("Create a target with a depth attachment.");
            if (_count == 0) throw new InvalidOperationException("Upload vertices before drawing.");
            uint mode = primitive switch
            {
                FilmPrimitive.Points => 0u, FilmPrimitive.Lines => 1u,
                FilmPrimitive.Triangles => 4u, FilmPrimitive.TriangleStrip => 5u,
                _ => throw new ArgumentOutOfRangeException(nameof(primitive))
            };
            if (!Enum.IsDefined(blend)) throw new ArgumentOutOfRangeException(nameof(blend));
            foreach (var (slot, image) in _samplers.Values)
            {
                if (image == target.Attachment) throw new InvalidOperationException("Do not sample the active render target.");
                _gl.ActiveTexture(0x84C0 + (uint)slot);
                _gl.BindTexture(Texture2D, image.Id);
            }
            if (depth) _gl.Enable(0x0B71);
            else _gl.Disable(0x0B71);
            if (blend == FilmBlend.Replace) _gl.Disable(0x0BE2);
            else
            {
                _gl.Enable(0x0BE2);
                _gl.BlendFunc(0x0302, blend == FilmBlend.Add ? 1u : 0x0303u);
            }
            _gl.UseProgram(_program);
            _gl.BindVertexArray(_array);
            _gpu.Check("draw setup and uniforms");
            if (_indexed) _gl.DrawElements(mode, _count, 0x1405, null);
            else _gl.DrawArrays(mode, 0, _count);
            _gpu.Check("draw");
        }
    }
}
