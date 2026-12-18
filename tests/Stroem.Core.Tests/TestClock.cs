namespace Stroem.Core.Tests;

internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<TestTimer> _timers = [];
    private DateTimeOffset _current = now;
    public override DateTimeOffset GetUtcNow() { lock (_gate) { return _current; } }
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            var timer = new TestTimer(this, callback, state, _current + dueTime);
            _timers.Add(timer);
            return timer;
        }
    }
    public void Advance(TimeSpan amount)
    {
        List<TestTimer> due;
        lock (_gate)
        {
            _current += amount;
            due = _timers.Where(t => !t.Disposed && t.Due <= _current).ToList();
        }
        foreach (TestTimer timer in due) { timer.Fire(); }
    }
    private sealed class TestTimer(TestClock owner, TimerCallback callback, object? state, DateTimeOffset due) : ITimer
    {
        public DateTimeOffset Due { get; private set; } = due;
        public bool Disposed { get; private set; }
        public bool Change(TimeSpan dueTime, TimeSpan period) { Due = owner.GetUtcNow() + dueTime; return true; }
        public void Fire() { if (!Disposed) { callback(state); } }
        public void Dispose() { Disposed = true; }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
