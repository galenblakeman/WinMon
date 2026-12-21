using MonCore.Monitoring;

namespace MonCore.Headless;

/// <summary>Collects a bounded series from one source, preserving the initial baseline capture.</summary>
public static class HeadlessCapture
{
    /// <summary>Compatibility overload for callers of the shared package; collection does not group identities.</summary>
    public static async Task<CapturedFrame[]> CollectAsync(Func<IFrameSource> createSource,
        ProcessIdentityPolicy identityPolicy, int durationSeconds, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createSource);
        ArgumentNullException.ThrowIfNull(identityPolicy);
        return await CollectAsync(createSource, durationSeconds, clock, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<CapturedFrame[]> CollectAsync(Func<IFrameSource> createSource,
        int durationSeconds, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createSource);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegative(durationSeconds);

        using var source = createSource();
        var frames = new CapturedFrame[durationSeconds + 1];
        frames[0] = source.Capture(new SamplingOptions());
        for (var i = 1; i < frames.Length; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1), clock, cancellationToken).ConfigureAwait(false);
            frames[i] = source.Capture(new SamplingOptions());
        }

        cancellationToken.ThrowIfCancellationRequested();
        return frames;
    }
}
