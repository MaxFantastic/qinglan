namespace Qinglan;

public readonly record struct AnimationPosition(int Frame, double CycleMs, long Cycle, bool Complete);

public sealed class AnimationTimeline
{
    private readonly long[] _starts;
    private readonly int _cycles;
    private double _position, _anchor;
    public long DurationMs { get; }
    public int Count => _starts.Length - 1;
    public bool IsPlaying { get; private set; }
    public double Speed { get; private set; } = 1;
    public AnimationTimeline(int[] durations, int totalCycles)
    {
        if (durations.Length < 2 || durations.Any(d => d <= 0) || totalCycles < 0) throw new ArgumentException("无效动画时间线");
        _starts = new long[durations.Length + 1]; _cycles = totalCycles;
        for (int i = 0; i < durations.Length; i++) _starts[i + 1] = checked(_starts[i] + durations[i]);
        DurationMs = _starts[^1];
    }
    private void Commit(double now)
    {
        if (IsPlaying) _position += Math.Max(0, now - _anchor) * Speed;
        _anchor = now;
        if (_cycles > 0 && _position >= DurationMs * (double)_cycles)
        { _position = DurationMs * (double)_cycles; IsPlaying = false; }
    }
    public AnimationPosition Position(double now)
    {
        Commit(now);
        bool complete = _cycles > 0 && _position >= DurationMs * (double)_cycles;
        if (complete) return new(Count - 1, DurationMs, _cycles - 1, true);
        long cycle = (long)(_position / DurationMs); double within = _position % DurationMs;
        int lo = 0, hi = Count;
        while (lo + 1 < hi) { int mid = (lo + hi) / 2; if (_starts[mid] <= within) lo = mid; else hi = mid; }
        return new(lo, within, cycle, false);
    }
    public void Play(double now)
    {
        Commit(now); if (_cycles > 0 && _position >= DurationMs * (double)_cycles) _position = 0;
        IsPlaying = true; _anchor = now;
    }
    public void Pause(double now) { Commit(now); IsPlaying = false; }
    public void Seek(int frame, double now)
    { _position = _starts[Math.Clamp(frame, 0, Count - 1)]; _anchor = now; IsPlaying = false; }
    public void SetSpeed(double speed, double now)
    {
        if (!double.IsFinite(speed) || speed < .1 || speed > 4) throw new ArgumentOutOfRangeException(nameof(speed));
        Commit(now); Speed = speed;
    }
}
