namespace NextWin.Core.Backup;

/// <summary>
/// Time left of a copy. Small files cost time per file, large ones per byte, so one average over both would jump around:
/// each kind is measured on its own. Before the first large file a usual hard disk speed stands in.
/// </summary>
public sealed class BackupEta
{
    private const double AssumedBytesPerSecond = 80_000_000;
    private const long EnoughLargeBytes = 200_000_000;
    private readonly int _smallCount;
    private readonly long _largeBytes;
    private int _smallDone;
    private long _largeDone;
    private TimeSpan? _largeStart;

    public BackupEta(int smallCount, long largeBytes) { _smallCount = smallCount; _largeBytes = largeBytes; }

    public void SmallDone() => _smallDone++;
    public void LargeBytes(long n) => _largeDone += n;
    public void LargePhase(TimeSpan now) => _largeStart = now;

    public TimeSpan? Remaining(TimeSpan now)
    {
        if (now < TimeSpan.FromSeconds(3)) return null;
        double seconds = 0;
        if (_smallDone < _smallCount && _largeStart == null)
        {
            if (_smallDone == 0) return null;
            seconds += now.TotalSeconds / _smallDone * (_smallCount - _smallDone);
        }
        double speed = AssumedBytesPerSecond;
        if (_largeStart is { } s && _largeDone >= EnoughLargeBytes && now > s) speed = _largeDone / (now - s).TotalSeconds;
        seconds += Math.Max(0, _largeBytes - _largeDone) / speed;
        return TimeSpan.FromSeconds(seconds);
    }
}
