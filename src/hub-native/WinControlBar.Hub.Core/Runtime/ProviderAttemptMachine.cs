namespace WinControlBar.Hub.Core.Runtime;

/// <summary>
/// Pure, clock-injected attempt/retry state machine for one managed Provider.
/// Process I/O, executable hashing and lease observation live in
/// <see cref="ProviderSupervisor"/>; every state transition here is explicit and
/// unit-testable without spawning processes.
///
/// Attempt budget semantics: <see cref="AttemptsUsed"/> counts started attempts
/// in the current budget. A healthy online period of at least
/// <see cref="ProviderRuntimeTiming.HealthyReset"/> resets it to zero. Once the
/// budget is exhausted the state becomes <see cref="ProviderRuntimeState.Failed"/>
/// and remains sticky until manual retry, a runtime PUT, or a Hub restart.
/// </summary>
public sealed class ProviderAttemptMachine
{
    private readonly ProviderRuntimeTiming _timing;

    public ProviderAttemptMachine(ProviderRuntimeTiming? timing = null)
    {
        _timing = timing ?? ProviderRuntimeTiming.Default;
        if (_timing.MaxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(timing), "MaxAttempts must be at least 1.");
        if (_timing.StartupTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timing), "StartupTimeout must be positive.");
        if (_timing.HealthyReset <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timing), "HealthyReset must be positive.");
        if (_timing.FirstBackoff < TimeSpan.Zero || _timing.SecondBackoff < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timing), "Backoff must not be negative.");
    }

    public ProviderRuntimeTiming Timing => _timing;
    public ProviderRuntimeState State { get; private set; } = ProviderRuntimeState.Stopped;
    public int AttemptsUsed { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset? RetryAt { get; private set; }
    public DateTimeOffset? OnlineSince { get; private set; }
    public DateTimeOffset? AttemptStartedAt { get; private set; }
    public int MaxAttempts => _timing.MaxAttempts;
    public bool IsHidden => State is ProviderRuntimeState.Failed or ProviderRuntimeState.NeedsApproval;

    /// <summary>Resets all attempt/failure state to a clean stopped state.</summary>
    public void Stop() => ResetCore();

    /// <summary>Resets all attempt/failure state (runtime PUT or manual retry).</summary>
    public void Reset(DateTimeOffset now)
    {
        _ = now;
        ResetCore();
    }

    /// <summary>
    /// Starts the next attempt when the machine is stopped or a backoff wait is
    /// due. Returns false while the state is not startable.
    /// </summary>
    public bool TryBeginAttempt(DateTimeOffset now)
    {
        bool allowed = State == ProviderRuntimeState.Stopped ||
                       (State == ProviderRuntimeState.Restarting &&
                        (!RetryAt.HasValue || now >= RetryAt.Value));
        if (!allowed || AttemptsUsed >= MaxAttempts) return false;

        AttemptsUsed++;
        State = ProviderRuntimeState.Starting;
        LastError = null;
        RetryAt = null;
        OnlineSince = null;
        AttemptStartedAt = now;
        return true;
    }

    /// <summary>Marks the current Hub-owned attempt online after a fresh lease affirmation.</summary>
    public bool MarkOnline(DateTimeOffset now)
    {
        if (State is not (ProviderRuntimeState.Starting or ProviderRuntimeState.Restarting))
            return false;
        State = ProviderRuntimeState.Online;
        LastError = null;
        RetryAt = null;
        AttemptStartedAt = null;
        OnlineSince = now;
        return true;
    }

    /// <summary>
    /// Adopts an externally started Provider lease without spawning anything.
    /// Only allowed before the managed attempt is in flight (stopped/backoff).
    /// </summary>
    public bool TryAdoptExternalOnline(DateTimeOffset now)
    {
        if (State is not (ProviderRuntimeState.Stopped or ProviderRuntimeState.Restarting))
            return false;
        State = ProviderRuntimeState.Online;
        AttemptsUsed = 0;
        LastError = null;
        RetryAt = null;
        AttemptStartedAt = null;
        OnlineSince = now;
        return true;
    }

    /// <summary>Resets the attempt budget once the Provider has been online long enough.</summary>
    public bool UpdateHealthy(DateTimeOffset now)
    {
        if (State != ProviderRuntimeState.Online || !OnlineSince.HasValue) return false;
        if (now - OnlineSince.Value < _timing.HealthyReset) return false;
        if (AttemptsUsed == 0) return false;
        AttemptsUsed = 0;
        return true;
    }

    /// <summary>
    /// Records one failed attempt (timeout, early process exit, spawn failure or
    /// lost lease). Schedules the next backoff or enters sticky failed state.
    /// </summary>
    public bool FailAttempt(DateTimeOffset now, string errorCode)
    {
        if (State is not (ProviderRuntimeState.Starting or ProviderRuntimeState.Online))
            return false;
        if (State == ProviderRuntimeState.Online && OnlineSince.HasValue &&
            now - OnlineSince.Value >= _timing.HealthyReset)
        {
            AttemptsUsed = 0;
        }

        LastError = errorCode;
        OnlineSince = null;
        AttemptStartedAt = null;

        if (AttemptsUsed >= MaxAttempts)
        {
            State = ProviderRuntimeState.Failed;
            RetryAt = null;
        }
        else
        {
            State = ProviderRuntimeState.Restarting;
            TimeSpan backoff = AttemptsUsed <= 1 ? _timing.FirstBackoff : _timing.SecondBackoff;
            RetryAt = now + backoff;
        }
        return true;
    }

    /// <summary>
    /// Executable validation failed before an attempt was consumed. Sticky
    /// until manual retry, runtime PUT, or Hub restart.
    /// </summary>
    public bool MarkNeedsApproval(string errorCode)
    {
        if (State is ProviderRuntimeState.Online) return false;
        State = ProviderRuntimeState.NeedsApproval;
        LastError = errorCode;
        RetryAt = null;
        OnlineSince = null;
        AttemptStartedAt = null;
        return true;
    }

    /// <summary>
    /// Manual retry resets failed/needs_approval/stopped to stopped (attempts
    /// zeroed) so the supervisor can immediately reconcile. Online/in-flight
    /// states are left untouched.
    /// </summary>
    public bool Retry(DateTimeOffset now)
    {
        _ = now;
        if (State is not (ProviderRuntimeState.Failed or ProviderRuntimeState.NeedsApproval or ProviderRuntimeState.Stopped))
            return false;
        ResetCore();
        return true;
    }

    public bool IsStartupTimedOut(DateTimeOffset now) =>
        State == ProviderRuntimeState.Starting &&
        AttemptStartedAt.HasValue &&
        now - AttemptStartedAt.Value >= _timing.StartupTimeout;

    public bool IsRestartDue(DateTimeOffset now) =>
        State == ProviderRuntimeState.Restarting &&
        (!RetryAt.HasValue || now >= RetryAt.Value);

    private void ResetCore()
    {
        State = ProviderRuntimeState.Stopped;
        AttemptsUsed = 0;
        LastError = null;
        RetryAt = null;
        OnlineSince = null;
        AttemptStartedAt = null;
    }
}
