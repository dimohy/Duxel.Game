#if DUXEL_BROWSER && DUXEL_VOICE
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;

namespace Duxel.Game;

internal sealed partial class BrowserVoiceDevice : IGameVoiceDevice
{
    private readonly byte[] _output = new byte[GameVoiceChat.FrameSamples * 2];
    public MicrophoneState Microphone => (MicrophoneState)Status();
    public void SetMicrophone(bool enabled) => Enable(enabled,"");
    public void StartMicrophone(string deviceId) => Enable(true,deviceId);
    public async Task<GameMicrophoneList> GetMicrophonesAsync()
    {
        using var doc = JsonDocument.Parse(await Inputs());
        if (doc.RootElement.TryGetProperty("error",out var error)) return new([], (MicrophoneState)error.GetInt32());
        var items = doc.RootElement.GetProperty("devices");
        List<GameMicrophone> result = [];
        foreach (var item in items.EnumerateArray())
            result.Add(new(item.GetProperty("id").GetString()!,item.GetProperty("label").GetString()!));
        return new(result.ToArray());
    }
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
    private static partial void Enable(bool enabled,string deviceId);
    [JSImport("globalThis.duxelPlayer.voice.inputs")]
    [return: JSMarshalAs<JSType.Promise<JSType.String>>]
    private static partial Task<string> Inputs();
    [JSImport("globalThis.duxelPlayer.voice.capture")]
    private static partial byte[] Capture();
    [JSImport("globalThis.duxelPlayer.voice.output")]
    private static partial void Output(int speaker, byte[] samples);
    [JSImport("globalThis.duxelPlayer.voice.close")]
    private static partial void Close();
}
#endif
