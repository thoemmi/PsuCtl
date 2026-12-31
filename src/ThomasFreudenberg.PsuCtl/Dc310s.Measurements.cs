using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ThomasFreudenberg.PsuCtl;

/// <summary>The setting that changed during a measurement series.</summary>
public enum SetpointQuantity
{
    /// <summary>Voltage in volts.</summary>
    Voltage,
    /// <summary>Current limit in amperes.</summary>
    Current
}

/// <summary>How the host determined the time of a setpoint change.</summary>
public enum SetpointTiming
{
    /// <summary>Time of a command sent on this connection and verified by readback.</summary>
    Command,
    /// <summary>Time a new value was first read. The change may have happened earlier.</summary>
    Observed
}

/// <summary>A change on the same monotonic timeline as the samples.</summary>
public readonly record struct SetpointChange(TimeSpan Elapsed, SetpointQuantity Quantity,
    decimal From, decimal To, SetpointTiming Timing);

/// <summary>One voltage, current and power reading with the active setpoints.</summary>
/// <param name="Utc">Host time at the start of the voltage query, projected from the series clock.</param>
/// <param name="Elapsed">Monotonic time since the series began.</param>
/// <param name="Volts">Measured voltage in volts.</param>
/// <param name="Amps">Measured current in amperes.</param>
/// <param name="Watts">Measured power in watts.</param>
/// <param name="VoltageSetpoint">Configured voltage in volts.</param>
/// <param name="CurrentSetpoint">Configured current limit in amperes.</param>
/// <param name="SetpointChanges">Changes since the previous sample, in order. Empty on the first sample.</param>
public readonly record struct MeasurementSample(DateTimeOffset Utc, TimeSpan Elapsed,
    decimal Volts, decimal Amps, decimal Watts, decimal VoltageSetpoint, decimal CurrentSetpoint,
    IReadOnlyList<SetpointChange> SetpointChanges);

public sealed partial class Dc310s
{
    private MeasurementSeries? _series;

    /// <summary>Streams a finite series of readings without changing the output or setpoints.</summary>
    /// <param name="count">Number of samples to take, at least one.</param>
    /// <param name="interval">Requested spacing between sample starts, from 1 to 4,294,967,294 ms.</param>
    /// <param name="cancellationToken">Stops sampling independently of waveform playback.</param>
    /// <remarks>
    /// One series can run per connection. Each sample reads the two setpoints and three measurements
    /// in sequence. The first sample starts immediately. Serial I/O and the consumer can extend the
    /// interval. No lock is held while waiting or yielding a sample.
    /// </remarks>
    public async IAsyncEnumerable<MeasurementSample> MeasureSeriesAsync(int count, TimeSpan interval,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, TimeSpan.FromMilliseconds(1));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(interval, TimeSpan.FromMilliseconds(uint.MaxValue - 1));
        cancellationToken.ThrowIfCancellationRequested();

        var series = new MeasurementSeries();
        try
        {
            for (var i = 0; i < count; i++)
            {
                var sample = ReadSeriesSample(series, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                yield return sample;

                if (i == count - 1)
                    break;
                var remaining = interval - (series.Elapsed - series.SampleStarted);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)),
                        cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            EndSeries(series);
        }
    }

    private MeasurementSample ReadSeriesSample(MeasurementSeries series, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_series is not null && _series != series)
                throw new InvalidOperationException("A measurement series is already running.");
            _series = series;
            return Execute(series, static (device, state) => state.Read(device));
        }
    }

    private void EndSeries(MeasurementSeries series)
    {
        lock (_gate)
        {
            if (_series == series)
                _series = null;
        }
    }

    // Access to the setpoints and pending changes is serialized by the device lock.
    private sealed class MeasurementSeries
    {
        private readonly DateTimeOffset _utc = DateTimeOffset.UtcNow;
        private readonly long _start = Stopwatch.GetTimestamp();
        private decimal? _volts;
        private decimal? _amps;
        private List<SetpointChange>? _pending;

        public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_start);
        public TimeSpan SampleStarted { get; private set; }

        public MeasurementSample Read(Dc310s device)
        {
            SampleStarted = Elapsed;
            var volts = device.ReadNumber("VOLTage?");
            Record(SetpointQuantity.Voltage, volts, Elapsed, SetpointTiming.Observed);
            var amps = device.ReadNumber("CURRent?");
            Record(SetpointQuantity.Current, amps, Elapsed, SetpointTiming.Observed);
            var elapsed = Elapsed;
            var reading = device.QueryMeasurements();
            var sample = new MeasurementSample(_utc + elapsed, elapsed, reading.Volts, reading.Amps, reading.Watts,
                volts, amps, _pending is null ? [] : _pending);
            _pending = null;
            return sample;
        }

        public void Record(SetpointQuantity quantity, decimal value, TimeSpan elapsed, SetpointTiming timing)
        {
            ref var last = ref (quantity == SetpointQuantity.Voltage ? ref _volts : ref _amps);
            if (last is { } previous && previous != value)
                (_pending ??= []).Add(new SetpointChange(elapsed, quantity, previous, value, timing));
            last = value;
        }
    }
}
