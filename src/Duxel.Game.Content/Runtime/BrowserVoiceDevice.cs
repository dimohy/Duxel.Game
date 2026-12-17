#if DUXEL_BROWSER && DUXEL_VOICE
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Duxel.Game;

internal sealed partial class BrowserVoiceDevice : IGameVoiceDevice
{
    private readonly byte[] _output = new byte[GameVoiceChat.FrameSamples * 2];
    public MicrophoneState Microphone => (MicrophoneState)Status();
    public void SetMicrophone(bool enabled) => Enable(enabled);
    public bool Read(short[] samples)
    {
        var bytes = Capture();
        if (bytes.Length != samples.Length * 2) return false;
        bytes.AsSpan().CopyTo(MemoryMarshal.AsBytes(samples.AsSpan()));
        return true;
    }
    public void Play(int speaker, short[] samples)
    {
        MemoryMarshal.AsBytes(samples.AsSpan()).CopyTo(_output);
        Output(speaker, _output);
    }
    public void Dispose() => Close();

    [JSImport("globalThis.duxelPlayer.voice.status")]
    private static partial int Status();
    [JSImport("globalThis.duxelPlayer.voice.enable")]
    private static partial void Enable(bool enabled);
    [JSImport("globalThis.duxelPlayer.voice.capture")]
    private static partial byte[] Capture();
    [JSImport("globalThis.duxelPlayer.voice.output")]
    private static partial void Output(int speaker, byte[] samples);
    [JSImport("globalThis.duxelPlayer.voice.close")]
    private static partial void Close();
}
#endif
