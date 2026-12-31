using TUnit.Assertions.Enums;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class WaveformTests
{
    private const string _identity = "KIPRIM,DC310S,TEST123,FV:V5.1.0";
    private static readonly WaveformStep _step = new(1m, 0.1m, TimeSpan.FromMilliseconds(5));
    private static readonly WaveformStep _hold = _step with { Duration = TimeSpan.FromMinutes(1) };
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

    [Test]
    public async Task ConfiguresFirstStepWithOutputOffAndLeavesLastSetpointsAfterShutdown()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "ON", "OFF",
            "0.1", "1", "ON", "0.05", "2", "1", "0.2", "OFF");
        using var supply = new Dc310s(port);
        await supply.PlayWaveformAsync([
            _step,
            _step with { Volts = 2m, Amps = 0.05m },
            _step with { Amps = 0.2m }
        ]);

        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "OUTPut?", "OUTPut 0", "OUTPut?",
            "CURRent 0.100", "CURRent?", "VOLTage 1.000", "VOLTage?", "OUTPut 1", "OUTPut?",
            "CURRent 0.050", "CURRent?", "VOLTage 2.000", "VOLTage?",
            "VOLTage 1.000", "VOLTage?", "CURRent 0.200", "CURRent?",
            "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task KeepOutputOnLeavesLastStepEnabledEvenAfterDispose()
    {
        WaveformStep[] steps = [_step, new(_step.Duration, volts: 2m)];
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "2")
        {
            CommandWritten = command =>
            {
                if (command == "OUTPut 1")
                    steps[1] = _step with { Volts = 31m };
            }
        };
        using (var supply = new Dc310s(port))
            await supply.PlayWaveformAsync(steps, keepOutputOn: true);

        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "OUTPut?",
            "CURRent 0.100", "CURRent?", "VOLTage 1.000", "VOLTage?", "OUTPut 1", "OUTPut?",
            "VOLTage 2.000", "VOLTage?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task WritesEverySpecifiedSetpointIncludingRepeatsAndZero()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1",
            "2", "0.2", "0.2", "2", "0", "0", "OFF");
        using var supply = new Dc310s(port);
        var hold = _step.Duration;
        WaveformStep[] steps =
        [
            _step,
            new(hold, volts: 2m),
            new(hold, amps: 0.2m),
            new(2m, 0.2m, hold),
            new(hold, volts: 0m),
            new(hold, amps: 0m)
        ];
        await supply.PlayWaveformAsync(steps);

        await Assert.That(steps[1].Amps).IsNull();
        await Assert.That(steps[2].Volts).IsNull();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "OUTPut?",
            "CURRent 0.100", "CURRent?", "VOLTage 1.000", "VOLTage?", "OUTPut 1", "OUTPut?",
            "VOLTage 2.000", "VOLTage?", "CURRent 0.200", "CURRent?",
            "CURRent 0.200", "CURRent?", "VOLTage 2.000", "VOLTage?",
            "VOLTage 0.000", "VOLTage?", "CURRent 0.000", "CURRent?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task UsesActiveSetpointsForCallbacksAndWriteOrderAfterPartialSteps()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1",
            "2", "0.05", "1", "0.1", "OFF");
        using var supply = new Dc310s(port);
        var reported = new List<WaveformStep>();
        await supply.PlayWaveformAsync([
            _step,
            new(_step.Duration, volts: 2m),
            new(_step.Duration, amps: 0.05m),
            _step
        ], stepStarted: (_, step) => reported.Add(step));

        await Assert.That(reported).IsEquivalentTo([
            _step, _step with { Volts = 2m }, _step with { Volts = 2m, Amps = 0.05m }, _step
        ], CollectionOrdering.Matching);
        await Assert.That(port.Commands.TakeLast(6)).IsEquivalentTo([
            "VOLTage 1.000", "VOLTage?", "CURRent 0.100", "CURRent?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CallbackFailureStopsPlaybackAndConfirmsShutdownEvenWithKeepOutputOn()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "OFF");
        using var supply = new Dc310s(port);
        var playback = supply.PlayWaveformAsync([_hold, _step], keepOutputOn: true,
            stepStarted: (_, _) => throw new FormatException("Cannot display step."));

        await Assert.That(() => playback.WaitAsync(_timeout)).ThrowsExactly<FormatException>();
        await Assert.That(port.Commands.TakeLast(4)).IsEquivalentTo([
            "OUTPut 1", "OUTPut?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task WritesBothInitialSetpointsEvenWhenTheyAreZero()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0", "0", "1", "0");
        using var supply = new Dc310s(port);
        await supply.PlayWaveformAsync([new(0m, 0m, _step.Duration)]);
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "OUTPut?",
            "CURRent 0.000", "CURRent?", "VOLTage 0.000", "VOLTage?", "OUTPut 1", "OUTPut?",
            "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task MissingSetpointsAreRejectedBeforeAccessingDevice()
    {
        var port = new ScriptedPort(_identity);
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.PlayWaveformAsync([new(_step.Duration, volts: 1m)]))
            .Throws<ArgumentException>();
        await Assert.That(() => supply.PlayWaveformAsync([new(_step.Duration, amps: 0.1m)]))
            .Throws<ArgumentException>();
        await Assert.That(() => supply.PlayWaveformAsync([_step, new(_step.Duration)]))
            .Throws<ArgumentException>();
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RejectsInvalidInputBeforeAccessingDevice()
    {
        var port = new ScriptedPort(_identity);
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.PlayWaveformAsync(null!)).Throws<ArgumentNullException>();
        await Assert.That(() => supply.PlayWaveformAsync([])).Throws<ArgumentException>();
        WaveformStep[] invalid =
        [
            _step with { Volts = 31m },
            _step with { Volts = 0.001m },
            _step with { Amps = -1m },
            _step with { Amps = 0.0001m },
            _step with { Duration = TimeSpan.Zero },
            _step with { Duration = TimeSpan.FromTicks(1) },
            _step with { Duration = Timeout.InfiniteTimeSpan },
            _step with { Duration = TimeSpan.MaxValue }
        ];
        foreach (var step in invalid)
            await Assert.That(() => supply.PlayWaveformAsync([_step, step])).Throws<ArgumentOutOfRangeException>();

        await Assert.That(() => supply.PlayWaveformAsync([_step], cancellationToken: new CancellationToken(true)))
            .Throws<OperationCanceledException>();
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(5, null)]
    [Arguments(null, 3)]
    public async Task ChecksProtectionLimitsForAllStepsBeforeChangingOutput(int? volts, int? amps)
    {
        var port = new ScriptedPort(_identity, "5", "2");
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.PlayWaveformAsync([_step, _step with { Volts = volts, Amps = amps }]))
            .Throws<ArgumentException>();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task CancellationInterruptsTheHoldAndConfirmsShutdownBeforeReturning(bool keepOutputOn)
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "0", "3");
        using var supply = new Dc310s(port);
        using var stop = new CancellationTokenSource();
        var playback = supply.PlayWaveformAsync([_hold], keepOutputOn, stop.Token);
        await Assert.That(playback.IsCompleted).IsFalse();
        stop.Cancel();
        await Assert.That(() => playback.WaitAsync(_timeout)).Throws<OperationCanceledException>();
        await Assert.That(playback.IsCanceled).IsTrue();
        supply.SetVoltage(3m);
        await Assert.That(port.Commands.TakeLast(4)).IsEquivalentTo([
            "OUTPut 0", "OUTPut?", "VOLTage 3.000", "VOLTage?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CancellationDuringSetupDoesNotEnableOutput()
    {
        using var stop = new CancellationTokenSource();
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "0")
        {
            CommandWritten = command =>
            {
                if (command == "CURRent?")
                    stop.Cancel();
            }
        };
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.PlayWaveformAsync([_step], keepOutputOn: true, cancellationToken: stop.Token))
            .Throws<OperationCanceledException>();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "OUTPut?",
            "CURRent 0.100", "CURRent?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AllowsMeasurementsButRejectsCompetingControlUntilStopped()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "1", "0.02", "0.02", "0");
        using var supply = new Dc310s(port);
        var playback = supply.PlayWaveformAsync([_hold], keepOutputOn: true);

        await Assert.That(supply.ReadMeasurements()).IsEqualTo(new Measurements(1m, 0.02m, 0.02m));
        await Assert.That(() => supply.SetVoltage(2m)).Throws<InvalidOperationException>();
        await Assert.That(() => supply.SetCurrent(2m)).Throws<InvalidOperationException>();
        await Assert.That(() => supply.SetOutputEnabled(true)).Throws<InvalidOperationException>();
        await Assert.That(() => supply.PlayWaveformAsync([_step])).Throws<InvalidOperationException>();
        supply.SetOutputEnabled(false);
        await Assert.That(() => playback.WaitAsync(_timeout)).Throws<OperationCanceledException>();
        await Assert.That(port.Commands.TakeLast(5)).IsEquivalentTo([
            "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposingDuringPlaybackConfirmsShutdownBeforeClosingPort()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "0");
        var supply = new Dc310s(port);
        var playback = supply.PlayWaveformAsync([_hold], keepOutputOn: true);
        supply.Dispose();
        await Assert.That(() => playback.WaitAsync(_timeout)).Throws<OperationCanceledException>();
        await Assert.That(port.Commands.TakeLast(3)).IsEquivalentTo([
            "OUTPut 0", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReadbackMismatchStopsPlaybackAndOverridesKeepOutputOn()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "1.99", "0");
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.PlayWaveformAsync([_step, new(_step.Duration, volts: 2m)], keepOutputOn: true))
            .ThrowsExactly<InvalidOperationException>();
        await Assert.That(port.Commands.TakeLast(4)).IsEquivalentTo([
            "VOLTage 2.000", "VOLTage?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FailedExchangeSendsOffAndVerifiesOnFreshConnectionBeforeDisposal()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", null, _identity, "0");
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.PlayWaveformAsync([_step], keepOutputOn: true)).Throws<TimeoutException>();
        await Assert.That(port.Commands.TakeLast(8)).IsEquivalentTo([
            "OUTPut 1", "OUTPut?", "OUTPut 0", "close", "open", "*IDN?", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ConcurrentMeasurementTimeoutAlsoFaultsPlaybackAndSwitchesOff()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", null, _identity, "OFF");
        using var supply = new Dc310s(port);
        var playback = supply.PlayWaveformAsync([_hold], keepOutputOn: true);
        await Assert.That(() => Task.Run(supply.ReadMeasurements)).Throws<TimeoutException>();
        await Assert.That(() => playback.WaitAsync(_timeout)).Throws<TimeoutException>();
        await Assert.That(playback.IsFaulted).IsTrue();
        await Assert.That(port.Commands.TakeLast(7)).IsEquivalentTo([
            "MEASure:VOLTage?", "OUTPut 0", "close", "open", "*IDN?", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ShutdownTimeoutRetriesOnlyTheQueryAfterSuccessfulPlayback()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", null, _identity, "OFF");
        using var supply = new Dc310s(port);
        await supply.PlayWaveformAsync([_step]);
        await Assert.That(port.Commands.TakeLast(6)).IsEquivalentTo([
            "OUTPut 0", "OUTPut?", "close", "open", "*IDN?", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReportsBothPlaybackAndShutdownFailures()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", null,
            "KIPRIM,DC310S,OTHER,FV:V5.1.0");
        using var supply = new Dc310s(port);
        var playback = supply.PlayWaveformAsync([_step], keepOutputOn: true);
        await Assert.That(() => playback).Throws<WaveformShutdownException>();
        var error = playback.Exception!.InnerException!;
        await Assert.That(error.InnerException).IsTypeOf<AggregateException>();
        var failures = ((AggregateException)error.InnerException!).InnerExceptions;
        await Assert.That(failures[0]).IsTypeOf<TimeoutException>();
        await Assert.That(failures[1]).IsTypeOf<IOException>();
        await Assert.That(port.Commands.TakeLast(5)).IsEquivalentTo([
            "OUTPut 0", "close", "open", "*IDN?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task UnconfirmedShutdownFailsEvenWhenCancellationWasRequested()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "ON");
        using var supply = new Dc310s(port);
        using var stop = new CancellationTokenSource();
        var playback = supply.PlayWaveformAsync([_hold], keepOutputOn: true, cancellationToken: stop.Token);
        stop.Cancel();
        await Assert.That(() => playback.WaitAsync(_timeout)).Throws<IOException>();
        await Assert.That(playback.IsFaulted).IsTrue();
    }

    [Test]
    public async Task FailedManualShutdownAlsoFaultsPlayback()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "ON");
        using var supply = new Dc310s(port);
        var playback = supply.PlayWaveformAsync([_hold], keepOutputOn: true);
        await Assert.That(() => supply.SetOutputEnabled(false)).Throws<IOException>();
        await Assert.That(() => playback.WaitAsync(_timeout)).Throws<IOException>();
    }
}
