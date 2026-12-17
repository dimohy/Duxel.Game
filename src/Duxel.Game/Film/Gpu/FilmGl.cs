namespace Duxel.Game;

// Entry points are resolved after context creation, including WGL's driver-specific extension addresses.
internal sealed unsafe class FilmGl(FilmGlContext context)
{
    internal readonly delegate* unmanaged<uint> GetError =
        (delegate* unmanaged<uint>)context.Entry("glGetError");
    internal readonly delegate* unmanaged<uint, byte*> GetString =
        (delegate* unmanaged<uint, byte*>)context.Entry("glGetString");
    internal readonly delegate* unmanaged<uint, int*, void> GetIntegerv =
        (delegate* unmanaged<uint, int*, void>)context.Entry("glGetIntegerv");
    internal readonly delegate* unmanaged<uint, void> Enable =
        (delegate* unmanaged<uint, void>)context.Entry("glEnable");
    internal readonly delegate* unmanaged<uint, void> Disable =
        (delegate* unmanaged<uint, void>)context.Entry("glDisable");
    internal readonly delegate* unmanaged<uint, uint, void> BlendFunc =
        (delegate* unmanaged<uint, uint, void>)context.Entry("glBlendFunc");
    internal readonly delegate* unmanaged<int, int, int, int, void> Viewport =
        (delegate* unmanaged<int, int, int, int, void>)context.Entry("glViewport");
    internal readonly delegate* unmanaged<float, float, float, float, void> ClearColor =
        (delegate* unmanaged<float, float, float, float, void>)context.Entry("glClearColor");
    internal readonly delegate* unmanaged<uint, void> Clear =
        (delegate* unmanaged<uint, void>)context.Entry("glClear");
    internal readonly delegate* unmanaged<uint, int, void> PixelStorei =
        (delegate* unmanaged<uint, int, void>)context.Entry("glPixelStorei");
    internal readonly delegate* unmanaged<int, int, int, int, uint, uint, void*, void> ReadPixels =
        (delegate* unmanaged<int, int, int, int, uint, uint, void*, void>)context.Entry("glReadPixels");
    internal readonly delegate* unmanaged<int, uint*, void> GenTextures =
        (delegate* unmanaged<int, uint*, void>)context.Entry("glGenTextures");
    internal readonly delegate* unmanaged<uint, uint, void> BindTexture =
        (delegate* unmanaged<uint, uint, void>)context.Entry("glBindTexture");
    internal readonly delegate* unmanaged<uint, void> ActiveTexture =
        (delegate* unmanaged<uint, void>)context.Entry("glActiveTexture");
    internal readonly delegate* unmanaged<uint, uint, int, void> TexParameteri =
        (delegate* unmanaged<uint, uint, int, void>)context.Entry("glTexParameteri");
    internal readonly delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void> TexImage2D =
        (delegate* unmanaged<uint, int, int, int, int, int, uint, uint, void*, void>)context.Entry("glTexImage2D");
    internal readonly delegate* unmanaged<uint, void> GenerateMipmap =
        (delegate* unmanaged<uint, void>)context.Entry("glGenerateMipmap");
    internal readonly delegate* unmanaged<int, uint*, void> GenFramebuffers =
        (delegate* unmanaged<int, uint*, void>)context.Entry("glGenFramebuffers");
    internal readonly delegate* unmanaged<uint, uint, void> BindFramebuffer =
        (delegate* unmanaged<uint, uint, void>)context.Entry("glBindFramebuffer");
    internal readonly delegate* unmanaged<uint, uint, uint, uint, int, void> FramebufferTexture2D =
        (delegate* unmanaged<uint, uint, uint, uint, int, void>)context.Entry("glFramebufferTexture2D");
    internal readonly delegate* unmanaged<uint, uint> CheckFramebufferStatus =
        (delegate* unmanaged<uint, uint>)context.Entry("glCheckFramebufferStatus");
    internal readonly delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void> BlitFramebuffer =
        (delegate* unmanaged<int, int, int, int, int, int, int, int, uint, uint, void>)context.Entry("glBlitFramebuffer");
    internal readonly delegate* unmanaged<int, uint*, void> GenRenderbuffers =
        (delegate* unmanaged<int, uint*, void>)context.Entry("glGenRenderbuffers");
    internal readonly delegate* unmanaged<uint, uint, void> BindRenderbuffer =
        (delegate* unmanaged<uint, uint, void>)context.Entry("glBindRenderbuffer");
    internal readonly delegate* unmanaged<uint, int, uint, int, int, void> RenderbufferStorageMultisample =
        (delegate* unmanaged<uint, int, uint, int, int, void>)context.Entry("glRenderbufferStorageMultisample");
    internal readonly delegate* unmanaged<uint, uint, uint, uint, void> FramebufferRenderbuffer =
        (delegate* unmanaged<uint, uint, uint, uint, void>)context.Entry("glFramebufferRenderbuffer");
    internal readonly delegate* unmanaged<uint, uint> CreateShader =
        (delegate* unmanaged<uint, uint>)context.Entry("glCreateShader");
    internal readonly delegate* unmanaged<uint, int, byte**, int*, void> ShaderSource =
        (delegate* unmanaged<uint, int, byte**, int*, void>)context.Entry("glShaderSource");
    internal readonly delegate* unmanaged<uint, void> CompileShader =
        (delegate* unmanaged<uint, void>)context.Entry("glCompileShader");
    internal readonly delegate* unmanaged<uint, uint, int*, void> GetShaderiv =
        (delegate* unmanaged<uint, uint, int*, void>)context.Entry("glGetShaderiv");
    internal readonly delegate* unmanaged<uint, int, int*, byte*, void> GetShaderInfoLog =
        (delegate* unmanaged<uint, int, int*, byte*, void>)context.Entry("glGetShaderInfoLog");
    internal readonly delegate* unmanaged<uint, void> DeleteShader =
        (delegate* unmanaged<uint, void>)context.Entry("glDeleteShader");
    internal readonly delegate* unmanaged<uint> CreateProgram =
        (delegate* unmanaged<uint>)context.Entry("glCreateProgram");
    internal readonly delegate* unmanaged<uint, uint, void> AttachShader =
        (delegate* unmanaged<uint, uint, void>)context.Entry("glAttachShader");
    internal readonly delegate* unmanaged<uint, void> LinkProgram =
        (delegate* unmanaged<uint, void>)context.Entry("glLinkProgram");
    internal readonly delegate* unmanaged<uint, uint, int*, void> GetProgramiv =
        (delegate* unmanaged<uint, uint, int*, void>)context.Entry("glGetProgramiv");
    internal readonly delegate* unmanaged<uint, int, int*, byte*, void> GetProgramInfoLog =
        (delegate* unmanaged<uint, int, int*, byte*, void>)context.Entry("glGetProgramInfoLog");
    internal readonly delegate* unmanaged<uint, void> DeleteProgram =
        (delegate* unmanaged<uint, void>)context.Entry("glDeleteProgram");
    internal readonly delegate* unmanaged<uint, void> UseProgram =
        (delegate* unmanaged<uint, void>)context.Entry("glUseProgram");
    internal readonly delegate* unmanaged<uint, byte*, int> GetUniformLocation =
        (delegate* unmanaged<uint, byte*, int>)context.Entry("glGetUniformLocation");
    internal readonly delegate* unmanaged<int, int, void> Uniform1i =
        (delegate* unmanaged<int, int, void>)context.Entry("glUniform1i");
    internal readonly delegate* unmanaged<int, float, void> Uniform1f =
        (delegate* unmanaged<int, float, void>)context.Entry("glUniform1f");
    internal readonly delegate* unmanaged<int, float, float, void> Uniform2f =
        (delegate* unmanaged<int, float, float, void>)context.Entry("glUniform2f");
    internal readonly delegate* unmanaged<int, float, float, float, void> Uniform3f =
        (delegate* unmanaged<int, float, float, float, void>)context.Entry("glUniform3f");
    internal readonly delegate* unmanaged<int, float, float, float, float, void> Uniform4f =
        (delegate* unmanaged<int, float, float, float, float, void>)context.Entry("glUniform4f");
    internal readonly delegate* unmanaged<int, int, byte, float*, void> UniformMatrix4fv =
        (delegate* unmanaged<int, int, byte, float*, void>)context.Entry("glUniformMatrix4fv");
    internal readonly delegate* unmanaged<int, uint*, void> GenVertexArrays =
        (delegate* unmanaged<int, uint*, void>)context.Entry("glGenVertexArrays");
    internal readonly delegate* unmanaged<uint, void> BindVertexArray =
        (delegate* unmanaged<uint, void>)context.Entry("glBindVertexArray");
    internal readonly delegate* unmanaged<int, uint*, void> GenBuffers =
        (delegate* unmanaged<int, uint*, void>)context.Entry("glGenBuffers");
    internal readonly delegate* unmanaged<uint, uint, void> BindBuffer =
        (delegate* unmanaged<uint, uint, void>)context.Entry("glBindBuffer");
    internal readonly delegate* unmanaged<uint, nint, void*, uint, void> BufferData =
        (delegate* unmanaged<uint, nint, void*, uint, void>)context.Entry("glBufferData");
    internal readonly delegate* unmanaged<uint, byte*, int> GetAttribLocation =
        (delegate* unmanaged<uint, byte*, int>)context.Entry("glGetAttribLocation");
    internal readonly delegate* unmanaged<uint, void> EnableVertexAttribArray =
        (delegate* unmanaged<uint, void>)context.Entry("glEnableVertexAttribArray");
    internal readonly delegate* unmanaged<uint, int, uint, byte, int, void*, void> VertexAttribPointer =
        (delegate* unmanaged<uint, int, uint, byte, int, void*, void>)context.Entry("glVertexAttribPointer");
    internal readonly delegate* unmanaged<uint, int, int, void> DrawArrays =
        (delegate* unmanaged<uint, int, int, void>)context.Entry("glDrawArrays");
    internal readonly delegate* unmanaged<uint, int, uint, void*, void> DrawElements =
        (delegate* unmanaged<uint, int, uint, void*, void>)context.Entry("glDrawElements");
}
