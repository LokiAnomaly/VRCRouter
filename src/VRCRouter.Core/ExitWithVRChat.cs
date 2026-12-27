namespace VRCRouter;

/// <summary>
/// For a router that the watcher started: says when to quit because VRChat is gone. A short absence
/// is ignored, so that restarting VRChat does not restart every app.
/// </summary>
public sealed class ExitWithVRChat
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);
    private DateTimeOffset _lastSeen;

    /// <param name="now">The start time: VRChat is running then, or the watcher would not have started us.</param>
    public ExitWithVRChat(DateTimeOffset now) => _lastSeen = now;

    public bool ShouldExit(bool running, DateTimeOffset now)
    {
        if (running) _lastSeen = now;
        return now - _lastSeen >= Grace;
    }
}
