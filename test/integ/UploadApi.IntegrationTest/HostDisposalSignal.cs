using System.Diagnostics;

namespace UploadApi.IntegrationTest;

internal sealed class HostDisposalSignal
{
    private readonly object _sync = new();
    private bool _isSignaled;

    public void Signal()
    {
        lock (_sync)
        {
            _isSignaled = true;
            Monitor.PulseAll(_sync);
        }
    }

    public bool Wait(TimeSpan timeout)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            while (!_isSignaled)
            {
                var remaining = timeout - Stopwatch.GetElapsedTime(startTimestamp);
                if (remaining <= TimeSpan.Zero || !Monitor.Wait(_sync, remaining))
                {
                    return _isSignaled;
                }
            }

            return true;
        }
    }
}
