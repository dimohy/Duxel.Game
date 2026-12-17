using System.Numerics;
using Duxel.Game;
using Duxel.Core;

internal static partial class Program
{
    private static void FilmGpuTests()
    {
        using var gpu = new FilmGpu();
        Console.WriteLine($"{gpu.Renderer} {gpu.Version}");
        var screen = new UiOffscreenSurface(32, 16);
        var scene = gpu.CreateTarget(32, 16, hdr: true, depth: true, samples: 4);
        var resolved = gpu.CreateTarget(32, 16, hdr: true);
        var output = gpu.CreateTarget(32, 16);
        const string vertex = """
            #version 330
            in vec2 xy;
            uniform float z;
            void main() { gl_Position = vec4(xy, z, 1); }
            """;
        const string fragment = """
            #version 330
            out vec4 color;
            uniform vec3 tint;
            void main() { color = vec4(tint, 1); }
            """;
        const string finish = """
            #version 330
            uniform sampler2D picture, mask;
            out vec4 rgba;
            void main() {
              vec2 uv = gl_FragCoord.xy / vec2(32,16);
              rgba = vec4(texture(picture, uv).rgb * .25 * texture(mask, uv).r, 1);
            }
            """;
        Throws<InvalidDataException>(() => gpu.Fullscreen("#version 330\nthis is not glsl"), "Reject malformed GLSL");
        var mesh = gpu.Program(vertex, fragment, ("xy", 2));
        var effect = gpu.Fullscreen(finish);
        Check(mesh.Has("tint") && !mesh.Has("missing"), "Report active uniforms");
        Throws<ArgumentException>(() => mesh.Set("missing", 1f), "Reject unknown uniforms");
        Throws<ArgumentException>(() => mesh.Upload([1, 2, 3]), "Reject incomplete vertex buffer");
        Throws<ArgumentOutOfRangeException>(() => mesh.Upload([0, 0], [1]), "Reject out of range indices");
        Throws<ArgumentException>(() => gpu.Upload(5, 2, [0, 0, 0]), "Reject truncated texture");
        Throws<InvalidOperationException>(() => _ = scene.Image, "Multisample targets need resolution");
        Throws<ArgumentException>(() => gpu.Resolve(scene, output), "Resolve must preserve the floating-point range");
        mesh.Upload([-1,-1, 1,-1, 1,0, -1,0], [0,1,2, 0,2,3]);
        gpu.Begin(scene, new Vector4(0, 0, 4, 1));
        mesh.Set("z", -.5f);
        mesh.Set("tint", new Vector3(2,0,0));
        mesh.Draw(depth: true);
        mesh.Set("z", .5f);
        mesh.Set("tint", new Vector3(0,4,0));
        mesh.Draw(depth: true);
        gpu.Resolve(scene, resolved);
        var mask = gpu.Upload(1, 1, [255], singleChannel: true);
        gpu.Begin(output);
        effect.Sample("mask", mask);
        effect.Sample("picture", output.Image);
        Throws<InvalidOperationException>(() => effect.Draw(), "Reject read-write feedback");
        effect.Sample("picture", resolved.Image);
        effect.Draw();
        gpu.Read(output, screen, FilmRowOrder.TopFirst);
        bool Half(UiColor c) => c == new UiColor(127, 0, 0) || c == new UiColor(128, 0, 0);
        Check(Half(screen.Colors[17]) && screen.Colors[^22] == new UiColor(0, 0, 255), "Indexed depth, HDR and 4x resolve");
        Check(screen.Depth.IndexOfAnyExcept(1f) < 0, "Readback resets the CPU depth buffer");
        gpu.Read(output, screen, FilmRowOrder.BottomFirst);
        Check(Half(screen.Colors[^1]) && screen.Colors[0] == new UiColor(0, 0, 255), "Explicit output orientation");
        Throws<ArgumentException>(() => gpu.Read(output, new UiOffscreenSurface(1, 1), FilmRowOrder.TopFirst), "Reject short readback");
        Throws<InvalidOperationException>(() => Task.Run(() => gpu.Begin(output)).GetAwaiter().GetResult(), "GPU thread affinity");
        var point = gpu.Program("""
            #version 330
            in vec3 dotSize;
            void main() {
                gl_Position = vec4(dotSize.xy,0,1);
                gl_PointSize = dotSize.z;
            }
            ""","""
            #version 330
            out vec4 color;
            void main() {
                if (length(gl_PointCoord - .5) > .48) discard;
                color = vec4(gl_PointCoord,1,1);
            }
            """, ("dotSize", 3));
        point.Upload([0,0,12]);
        gpu.Begin(output,Vector4.Zero);
        point.Draw(FilmPrimitive.Points,FilmBlend.Add);
        gpu.Read(output,screen,FilmRowOrder.TopFirst);
        int center = 8*32 + 16;
        var px = screen.RgbaPixels;
        Check(px[4*center+2] == 255 && px[4*(center-4)] < px[4*(center+3)] &&
            px[4*(center-32*4)+1] > px[4*(center+32*3)+1] && px[4*(center-5*32-5)+2] == 0,
            "Point sprites preserve size, circular coverage and varying gl_PointCoord");
        gpu.Dispose();
        Throws<ObjectDisposedException>(() => mesh.Draw(), "A disposed GPU releases all owned resources");
        using var next = new FilmGpu();
        Throws<ArgumentException>(() => next.Begin(output), "Reject objects from a different context");
    }
}
