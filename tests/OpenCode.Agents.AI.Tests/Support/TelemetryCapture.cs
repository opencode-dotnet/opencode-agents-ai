using System.Diagnostics;

namespace OpenCode.Agents.AI.Tests.Support;

internal sealed class TelemetryCapture : IDisposable
{
    private readonly ActivityListener _listener;

    public TelemetryCapture()
    {
        Source = new ActivitySource(nameof(TelemetryCapture));
        _listener = new ActivityListener
        {
            ShouldListenTo = source => ReferenceEquals(source, Source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public ActivitySource Source { get; }

    public Activity Start(string name) =>
        Source.StartActivity(name) ?? throw new InvalidOperationException("The test listener did not create an activity.");

    public void Dispose()
    {
        _listener.Dispose();
        Source.Dispose();
    }
}
