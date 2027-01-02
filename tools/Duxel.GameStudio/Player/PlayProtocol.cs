using Duxel.Game;

namespace StudioPlayer;

// Embedded in the exported game and compiled into Studio. The player never references the MCP SDK.
internal sealed record PlayRequest(string Action, GameStep[]? Steps, bool Capture, GameButtons Held);
internal sealed record SceneItem(string Name, float X, float Y, bool Enabled);
internal sealed record PlayMetrics(long ManagedBytes, long AllocatedBytes, double UpdateMs, int PresentedFrames,
    double? FramesPerSecond, int? DrawCalls, double? GpuMs, ulong? QueuedFrames, ulong? DisplayedFrames);
internal sealed record PlayResponse(string Revision, bool DynamicCode, bool Running, GamePlayResult Result,
    SceneItem[] Objects, int ObjectCount, PlayMetrics Metrics, string? PixelHash, int Width, int Height,
    bool CaptureUnavailable = false);
