using AppForeach.TokenHandler.Tokens;

namespace Poc.TimeMachine;

public sealed class TimeMachineDateTimeProvider : IDateTimeProvider
{
    private readonly object _gate = new();
    private readonly List<PendingDelay> _pendingDelays = [];
    private DateTimeOffset? _overrideUtc;
    private TaskCompletionSource _clockChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DateTimeOffset GetUtcNow()
    {
        lock (_gate)
            return _overrideUtc ?? DateTimeOffset.UtcNow;
    }

    public TimeMachineState GetState()
    {
        lock (_gate)
        {
            return new TimeMachineState(
                _overrideUtc ?? DateTimeOffset.UtcNow,
                _overrideUtc.HasValue,
                _pendingDelays.Min(delay => (DateTimeOffset?)delay.DueUtc));
        }
    }

    public TimeMachineState SetUtcNow(DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            _overrideUtc = utcNow.ToUniversalTime();
            _pendingDelays.RemoveAll(delay => delay.DueUtc <= _overrideUtc.Value);
            SignalClockChanged();
            return GetState();
        }
    }

    public TimeMachineState Reset()
    {
        lock (_gate)
        {
            _overrideUtc = null;
            var now = DateTimeOffset.UtcNow;
            foreach (var delay in _pendingDelays)
                delay.DueUtc = now.Add(delay.Interval);

            SignalClockChanged();
            return GetState();
        }
    }

    public async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        if (delay == TimeSpan.Zero)
            return;

        PendingDelay pending;
        lock (_gate)
        {
            pending = new PendingDelay(delay, (_overrideUtc ?? DateTimeOffset.UtcNow).Add(delay));
            _pendingDelays.Add(pending);
        }

        try
        {
            while (true)
            {
                Task clockChanged;
                TimeSpan? remaining;
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // SetUtcNow removes due waits under the lock, so a subsequent backward jump cannot undo completion.
                    if (!_pendingDelays.Contains(pending))
                        return;

                    var now = _overrideUtc ?? DateTimeOffset.UtcNow;
                    if (pending.DueUtc <= now)
                        return;

                    clockChanged = _clockChanged.Task;
                    remaining = _overrideUtc.HasValue ? null : pending.DueUtc - now;
                }

                if (remaining is null)
                {
                    await clockChanged.WaitAsync(cancellationToken);
                }
                else
                {
                    try
                    {
                        await clockChanged.WaitAsync(remaining.Value, cancellationToken);
                    }
                    catch (TimeoutException)
                    {
                        // Recheck the deadline under the lock in case the clock changed as the timer expired.
                    }
                }
            }
        }
        finally
        {
            lock (_gate)
                _pendingDelays.Remove(pending);
        }
    }

    private void SignalClockChanged()
    {
        var previous = _clockChanged;
        _clockChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        previous.SetResult();
    }

    private sealed class PendingDelay(TimeSpan interval, DateTimeOffset dueUtc)
    {
        public TimeSpan Interval { get; } = interval;
        public DateTimeOffset DueUtc { get; set; } = dueUtc;
    }
}

public sealed record TimeMachineState(DateTimeOffset UtcNow, bool IsOverridden, DateTimeOffset? NextDelayDueUtc);
