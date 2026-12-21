namespace FileCat.App.Services;

/// <summary>
/// Avoid repeated full state writes while a Linux volume is still outside the autosave allowlist. The cheap
/// type probe is only a retry hint; the normal writer performs every ownership, mount and lock check again.
/// </summary>
internal sealed class StateVolumeSaveRetryGate
{
    private const long RetryMilliseconds = 60_000;
    private readonly Func<long> _clock;
    private readonly bool _linuxVolumeRetry;
    private readonly object _gate = new();
    private bool _volumeRefused;
    private long _nextProbe;

    internal StateVolumeSaveRetryGate(Func<long>? clock = null, bool? linuxVolumeRetry = null)
    {
        _clock = clock ?? (() => Environment.TickCount64);
        _linuxVolumeRetry = linuxVolumeRetry ?? OperatingSystem.IsLinux();
    }

    internal bool ShouldAttempt(Func<bool> volumeTypeMayPermitRetry)
    {
        lock (_gate)
        {
            if (!_volumeRefused) return true;
            long now = _clock();
            if (now < _nextProbe) return false;
            _nextProbe = now + RetryMilliseconds;
        }
        return volumeTypeMayPermitRetry();
    }

    internal void Failed(Exception ex)
    {
        lock (_gate)
        {
            bool refused = _linuxVolumeRetry && ex is IOException &&
                ex.Message.Contains("needs a verified local state volume", StringComparison.Ordinal);
            if (refused && !_volumeRefused) _nextProbe = _clock() + RetryMilliseconds;
            _volumeRefused = refused;
        }
    }

    internal void Succeeded()
    {
        lock (_gate) _volumeRefused = false;
    }
}
