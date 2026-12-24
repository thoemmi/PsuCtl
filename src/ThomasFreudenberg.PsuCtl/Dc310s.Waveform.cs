using System.Runtime.ExceptionServices;

namespace ThomasFreudenberg.PsuCtl;

/// <summary>A voltage setpoint, current limit and hold time for one waveform step.</summary>
/// <param name="Volts">Voltage in volts, from 0 to 30 in steps of 0.01.</param>
/// <param name="Amps">Current limit in amperes, from 0 to 10 in steps of 0.001.</param>
/// <param name="Duration">Hold time, from 1 to 4,294,967,294 milliseconds.</param>
public readonly record struct WaveformStep(decimal Volts, decimal Amps, TimeSpan Duration);

public sealed partial class Dc310s
{
    private sealed class Playback(CancellationTokenSource stop)
    {
        public CancellationTokenSource Stop { get; } = stop;
        public Exception? Error { get; set; }
    }

    private Playback? _waveform;

    /// <summary>Plays a sequence of steps once, timed by the host.</summary>
    /// <param name="steps">A nonempty sequence. Each step must stay below the protection limits.</param>
    /// <param name="keepOutputOn">Keep the output on after successful playback. Defaults to switching it off.</param>
    /// <param name="cancellationToken">Cancel playback and switch the output off.</param>
    /// <remarks>
    /// All steps are copied and validated before the first change. The first step is configured
    /// with the output off. Each hold starts after the writes have been verified. Serial I/O
    /// is synchronous and adds to the total time. The final setpoints are not reset.
    /// Once playback starts, cancellation or failure always triggers a shutdown attempt.
    /// Await completion to check whether shutdown was confirmed.
    /// </remarks>
    /// <exception cref="ArgumentException">The sequence is empty or contains an invalid step.</exception>
    /// <exception cref="InvalidOperationException">Another waveform is running or a write was not verified.</exception>
    /// <exception cref="OperationCanceledException">Playback was canceled.</exception>
    /// <exception cref="IOException">Shutdown could not be confirmed. Check the output on the device.</exception>
    public async Task PlayWaveformAsync(IEnumerable<WaveformStep> steps, bool keepOutputOn = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steps);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = steps.ToArray();
        if (plan.Length == 0)
            throw new ArgumentException("A waveform must contain at least one step.", nameof(steps));

        foreach (var step in plan)
        {
            ValidateVoltage(step.Volts);
            ValidateCurrent(step.Amps);
            if (step.Duration < TimeSpan.FromMilliseconds(1) ||
                step.Duration > TimeSpan.FromMilliseconds(uint.MaxValue - 1))
                throw new ArgumentOutOfRangeException(nameof(steps), step.Duration,
                    "Use a step duration from 1 to 4,294,967,294 milliseconds.");
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var run = new Playback(stop);
        BeginWaveform(plan, run);
        Exception? failure = null;
        try
        {
            for (var i = 0; i < plan.Length; i++)
            {
                ApplyStep(plan, i, stop.Token);
                await Task.Delay(plan[i].Duration, stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error)
        {
            failure = error;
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

    private void ApplyStep(WaveformStep[] steps, int index, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            var step = steps[index];
            // Lower the voltage setpoint before raising the current limit.
            if (index > 0 && step.Volts < steps[index - 1].Volts && step.Amps > steps[index - 1].Amps)
            {
                WriteVoltage(step.Volts);
                token.ThrowIfCancellationRequested();
                WriteCurrent(step.Amps);
            }
            else
            {
                WriteCurrent(step.Amps);
                token.ThrowIfCancellationRequested();
                WriteVoltage(step.Volts);
            }

            if (index == 0)
            {
                token.ThrowIfCancellationRequested();
                SetOutputAndVerify(true);
            }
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
            throw new IOException("Could not confirm shutdown. Check the output on the power supply.",
                failure is null ? shutdownError : new AggregateException(failure, shutdownError));
        }
    }
}
