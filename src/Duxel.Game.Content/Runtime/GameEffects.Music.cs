#if DUXEL_BROWSER
using System.Runtime.InteropServices.JavaScript;
#elif DUXEL_MUSIC
using Concentus.Structs;
#endif

namespace Duxel.Game;

public sealed partial class GameEffects
{
    /// <summary>True in Studio players built with Assets/music.json.</summary>
    public bool SupportsMusic =>
#if DUXEL_MUSIC
        true;
#else
        false;
#endif

#if DUXEL_MUSIC
    /// <summary>Decode one bounded Ogg Opus track. Await before calling Play or reusing the key.</summary>
    public async Task RegisterMusicAsync(int id, byte[] ogg, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!Available) return;
#if DUXEL_BROWSER
        _ = OpusTrack.Read(ogg);
        await DecodeMusic(_device, id, ogg);
#else
        var clip = await Task.Run(() => Decode(ogg, cancellationToken), cancellationToken).ConfigureAwait(false);
        lock (_clips)
        {
            if (!_closed) _clips[id] = clip;
        }
#endif
    }

#else
    public Task RegisterMusicAsync(int id, byte[] ogg, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Enable Opus music in Studio with " + OpusTrack.Asset);
#endif

    /// <summary>Free the registered buffer. Existing voices keep playing until stopped.</summary>
    public void Unregister(int id)
    {
        if (_closed) return;
#if DUXEL_BROWSER
        if (_device != 0) Remove(_device, id);
#else
        lock (_clips) _clips.Remove(id);
#endif
    }

#if DUXEL_BROWSER
    [JSImport("globalThis.duxelPlayer.effects.decode")]
    private static partial Task DecodeMusic(int device, int key, byte[] ogg);
    [JSImport("globalThis.duxelPlayer.effects.remove")]
    private static partial void Remove(int device, int key);
#elif DUXEL_MUSIC
    private static SoundClip Decode(byte[] ogg, CancellationToken ct)
    {
        var track = OpusTrack.Read(ogg);
        int channels = track.Channels;
        // Bind the managed decoder directly. This also works in NativeAOT without codec DLLs.
#pragma warning disable CS0618
        using var decoder = new OpusDecoder(OpusTrack.Rate, channels);
#pragma warning restore CS0618
        var pcm = new float[track.Frames * channels];
        Span<short> buffer = stackalloc short[OpusTrack.PacketFrames * channels];
        int skip = track.PreSkip * channels, cursor = 0;
        foreach (var packet in track.Packets)
        {
            ct.ThrowIfCancellationRequested();
            if (decoder.Decode(packet.Span, buffer, OpusTrack.PacketFrames, false) != OpusTrack.PacketFrames)
                throw new InvalidDataException("Opus music packet has an unexpected duration.");
            int start = Math.Min(skip, buffer.Length);
            skip -= start;
            for (int i = start; i < buffer.Length && cursor < pcm.Length; ++i)
                pcm[cursor++] = buffer[i] / 32768f;
        }
        if (cursor != pcm.Length) throw new InvalidDataException("Incomplete Opus music.");
        return new SoundClip(OpusTrack.Rate, channels, pcm);
    }
#endif
}
