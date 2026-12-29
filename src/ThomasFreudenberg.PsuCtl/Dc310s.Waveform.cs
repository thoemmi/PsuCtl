using System.Runtime.ExceptionServices;

namespace ThomasFreudenberg.PsuCtl;

/// <summary>Waveform playback ended without confirmation that the output is off.</summary>
public sealed class WaveformShutdownException : IOException
{
    internal WaveformShutdownException(Exception innerException)
        : base("Could not confirm shutdown. Check the output on the power supply.", innerException) { }
}

/// <summary>A timed change to the voltage setpoint, current limit or both.</summary>
/// <param name="Volts">Voltage in volts within <see cref="Dc310s.VoltageRange"/>. Null keeps the previous setpoint.</param>
/// <param name="Amps">Current limit in amperes within <see cref="Dc310s.CurrentRange"/>. Null keeps the previous limit.</param>
/// <param name="Duration">Hold time, from 1 to 4,294,967,294 milliseconds.</param>
public readonly record struct WaveformStep(decimal? Volts, decimal? Amps, TimeSpan Duration)
{
    /// <summary>Specify a hold time and supply only the setpoints that change.</summary>
    public WaveformStep(TimeSpan duration, decimal? volts = null, decimal? amps = null)
        : this(volts, amps, duration) { }
}

public sealed partial class Dc310s
{
    private sealed class Playback(CancellationTokenSource stop)
    {
        public CancellationTokenSource Stop { get; } = stop;
        public Exception? Error { get; set; }
    }

    private Playback? _waveform;

    /// <summary>Checks step durations and setpoints without connecting to a device.</summary>
    /// <remarks>Playback also checks the protection limits configured on the connected device.</remarks>
    /// <exception cref="ArgumentException">The sequence is empty or contains an invalid step.</exception>
    public static void ValidateWaveform(ReadOnlySpan<WaveformStep> steps)
    {
        if (steps.IsEmpty)
            throw new ArgumentException("A waveform must contain at least one step.", nameof(steps));
        if (steps[0].Volts is null || steps[0].Amps is null)
            throw new ArgumentException("The first step must specify both volts and amps.", nameof(steps));

        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (step.Volts is null && step.Amps is null)
                throw new ArgumentException($"Step {i + 1} must specify volts, amps or both.", nameof(steps));
            if (step.Volts is { } volts)
                ValidateVoltage(volts);
            if (step.Amps is { } amps)
                ValidateCurrent(amps);
            if (step.Duration < TimeSpan.FromMilliseconds(1) ||
                step.Duration > TimeSpan.FromMilliseconds(uint.MaxValue - 1))
                throw new ArgumentOutOfRangeException(nameof(steps), step.Duration,
                    "Use a step duration from 1 to 4,294,967,294 milliseconds.");
        }
    }

    /// <summary>Plays a sequence of steps once, timed by the host.</summary>
    /// <param name="steps">The first step must specify both setpoints. Subsequent steps must specify at least one.</param>
    /// <param name="keepOutputOn">Keep the output on after successful playback. Defaults to switching it off.</param>
    /// <param name="cancellationToken">Cancel playback and switch the output off.</param>
    /// <param name="stepStarted">Called synchronously at the start of each hold with the zero-based index
    /// and a step containing both active setpoints and the duration.
    /// Time spent in the callback counts toward the hold. Throwing stops playback.</param>
    /// <remarks>
    /// The entire sequence is checked against the protection limits before the first change.
    /// The first step is configured with the output off. Each specified value is written
    /// and verified, even if repeated. Omitted values keep their previous setting.
    /// Each hold starts after verification. The final setpoints are not reset.
    /// Once playback starts, cancellation or failure always triggers a shutdown attempt.
    /// Await completion to check whether shutdown was confirmed.
    /// </remarks>
    /// <exception cref="ArgumentException">The sequence is empty or contains an invalid step.</exception>
    /// <exception cref="InvalidOperationException">Another waveform is running or a write was not verified.</exception>
    /// <exception cref="OperationCanceledException">Playback was canceled.</exception>
    /// <exception cref="WaveformShutdownException">Shutdown could not be confirmed. Check the output on the device.</exception>
    public async Task PlayWaveformAsync(IEnumerable<WaveformStep> steps, bool keepOutputOn = false,
        CancellationToken cancellationToken = default, Action<int, WaveformStep>? stepStarted = null)
    {
        ArgumentNullException.ThrowIfNull(steps);
        cancellationToken.ThrowIfCancellationRequested();
        // Play the same steps we validated even if the caller changes the collection.
        var plan = steps.ToArray();
        ValidateWaveform(plan);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = new Playback(stop);
        BeginWaveform(plan, run);
        Exception? failure = null;
        try
        {
            WaveformStep? active = null;
            for (var index = 0; index < plan.Length; index++)
            {
                active = ApplyStep(plan[index], active, stop.Token);
                var hold = Task.Delay(plan[index].Duration, stop.Token);
                stepStarted?.Invoke(index, active.Value);
                await hold.ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            failure = error;
            stop.Cancel(); // A failed callback may leave a delay pending.
            throw;
        }
        finally
        {
            FinishWaveform(run, keepOutputOn, failure);
        }
    }

    private void EnsureManualControl()
    {
        if (_waveform is not null)
            throw new InvalidOperationException("A waveform is already running.");
    }

    private void BeginWaveform(WaveformStep[] steps, Playback run)
    {
        lock (_gate)
        {
            EnsureManualControl();
            run.Stop.Token.ThrowIfCancellationRequested();
            var limits = Execute(static device =>
                (Volts: device.ReadNumber("VOLTage:LIMit?"), Amps: device.ReadNumber("CURRent:LIMit?")));
            for (var i = 0; i < steps.Length; i++)
            {
                if (steps[i].Volts >= limits.Volts || steps[i].Amps >= limits.Amps)
                    throw new ArgumentException($"Step {i + 1} must stay below {limits.Volts} V and {limits.Amps} A.", nameof(steps));
            }

            var enabled = ReadOutputEnabled();
            run.Stop.Token.ThrowIfCancellationRequested();
            if (enabled)
                SetOutputAndVerify(false);
            _waveform = run;
        }
    }

    private WaveformStep ApplyStep(WaveformStep step, WaveformStep? previous, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            // Lower the voltage setpoint before raising the current limit.
            if (step.Volts < previous?.Volts && step.Amps > previous?.Amps)
            {
                WriteVoltage(step.Volts.Value);
                token.ThrowIfCancellationRequested();
                WriteCurrent(step.Amps.Value);
            }
            else
            {
                if (step.Amps is { } amps)
                    WriteCurrent(amps);
                token.ThrowIfCancellationRequested();
                if (step.Volts is { } volts)
                    WriteVoltage(volts);
            }

            if (previous is null)
            {
                token.ThrowIfCancellationRequested();
                SetOutputAndVerify(true);
            }
            token.ThrowIfCancellationRequested();
            return new WaveformStep(step.Volts ?? previous?.Volts, step.Amps ?? previous?.Amps, step.Duration);
        }
    }

    private void FinishWaveform(Playback run, bool keepOutputOn, Exception? failure)
    {
        lock (_gate)
        {
            if (_waveform == run)
            {
                _waveform = null;
                if (failure is null && keepOutputOn && !run.Stop.IsCancellationRequested)
                    return;

                SwitchOffAfterPlayback(failure);
            }

            // A failed manual stop or concurrent read must not look like a clean cancellation.
            if (run.Error is not null && run.Error != failure)
                ExceptionDispatchInfo.Throw(run.Error);

            if (failure is null)
                run.Stop.Token.ThrowIfCancellationRequested();
        }
    }

    // Called with the gate held when a manual stop, disposal or failed exchange interrupts playback.
    private void StopWaveform(Playback run, Exception? exchangeError = null)
    {
        _waveform = null;
        run.Error = exchangeError;
        try
        {
            SwitchOffAfterPlayback(exchangeError, reconnect: exchangeError is not null);
        }
        catch (IOException error)
        {
            run.Error = error;
            throw;
        }
        finally
        {
            run.Stop.Cancel();
        }
    }

    private void SwitchOffAfterPlayback(Exception? failure, bool reconnect = false)
    {
        try
        {
            SetOutputAndVerify(false, reconnect);
        }
        catch (Exception shutdownError)
        {
            throw new WaveformShutdownException(
                failure is null ? shutdownError : new AggregateException(failure, shutdownError));
        }
    }
}
