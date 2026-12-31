using TUnit.Assertions.Enums;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class MeasurementSeriesTests
{
    private const string _identity = "KIPRIM,DC310S,TEST123,FV:V5.1.0";
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(1);

    [Test]
    [Arguments(0, 1)]
    [Arguments(-1, 1)]
    [Arguments(1, 0)]
    [Arguments(1, -1)]
    [Arguments(1, 4294967295L)]
    public async Task InvalidSeriesDoesNotReadTheDevice(int count, long intervalMs)
    {
        var port = new ScriptedPort(_identity);
        using var supply = new Dc310s(port);
        var series = supply.MeasureSeriesAsync(count, TimeSpan.FromMilliseconds(intervalMs));
        await Assert.That(() => series.ToArrayAsync().AsTask()).Throws<ArgumentOutOfRangeException>();
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task StreamsOnlyOnDemandAndTimestampsObservedChanges()
    {
        var port = new ScriptedPort(_identity, "2", "0.1", "2.01", "0.05", "0.10",
            "1", "0.05", "1.25", "0.04", "0.05");
        using var supply = new Dc310s(port);
        await using var series = supply.MeasureSeriesAsync(2, _interval).GetAsyncEnumerator();
        await Assert.That(port.Commands.Count).IsEqualTo(2);
        await Assert.That(await series.MoveNextAsync()).IsTrue();
        var first = series.Current;
        await Assert.That(first.SetpointChanges).IsEmpty();
        await Assert.That((first.VoltageSetpoint, first.CurrentSetpoint)).IsEqualTo((2m, 0.1m));
        await Assert.That((first.Volts, first.Amps, first.Watts)).IsEqualTo((2.01m, 0.05m, 0.10m));
        await Assert.That(port.Commands.Skip(2)).IsEquivalentTo([
            "VOLTage?", "CURRent?", "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?"
        ], CollectionOrdering.Matching);

        await Assert.That(await series.MoveNextAsync()).IsTrue();
        var second = series.Current;
        await Assert.That(second.Elapsed).IsGreaterThan(first.Elapsed);
        await Assert.That(second.Utc - first.Utc).IsEqualTo(second.Elapsed - first.Elapsed);
        var changes = second.SetpointChanges;
        await Assert.That(changes.Count).IsEqualTo(2);
        await Assert.That((changes[0].Quantity, changes[0].From, changes[0].To)).IsEqualTo((SetpointQuantity.Voltage, 2m, 1m));
        await Assert.That((changes[1].Quantity, changes[1].From, changes[1].To)).IsEqualTo((SetpointQuantity.Current, 0.1m, 0.05m));
        await Assert.That(changes.All(c => c.Timing == SetpointTiming.Observed &&
            c.Elapsed >= first.Elapsed && c.Elapsed <= second.Elapsed)).IsTrue();
        await Assert.That(await series.MoveNextAsync()).IsFalse();
    }

    [Test]
    public async Task KeepsIntermediateVerifiedWritesAndIgnoresRepeatsAndRejectedValues()
    {
        var port = new ScriptedPort(_identity, "1", "0.1", "1", "0", "0",
            "2", "2", "1", "0.2", "1", "0.2", "1", "0", "0", "1", "0.2", "1", "0", "0");
        using var supply = new Dc310s(port);
        await using var series = supply.MeasureSeriesAsync(3, _interval).GetAsyncEnumerator();
        await series.MoveNextAsync();
        supply.SetVoltage(2);
        supply.SetVoltage(2);
        supply.SetVoltage(1);
        await Assert.That(() => supply.SetCurrent(0.3m)).Throws<InvalidOperationException>();
        await series.MoveNextAsync();
        var changes = series.Current.SetpointChanges;
        await Assert.That(changes.Select(c => (c.Quantity, c.Timing, c.From, c.To))).IsEquivalentTo([
            (SetpointQuantity.Voltage, SetpointTiming.Command, 1m, 2m),
            (SetpointQuantity.Voltage, SetpointTiming.Command, 2m, 1m),
            (SetpointQuantity.Current, SetpointTiming.Observed, 0.1m, 0.2m)
        ], CollectionOrdering.Matching);
        await series.MoveNextAsync();
        await Assert.That(series.Current.SetpointChanges).IsEmpty();
        await Assert.That(changes.Count).IsEqualTo(3);
    }

    [Test]
    public async Task CancelingDuringTheIntervalReleasesTheSeriesWithoutStoppingPlayback()
    {
        var port = new ScriptedPort(_identity, "1", "0.1", "0", "0", "0",
            "32", "10.2", "OFF", "0.05", "2", "ON", "2", "0.05", "2", "0", "0", "OFF");
        using var supply = new Dc310s(port);
        using var stop = new CancellationTokenSource();
        var hold = TimeSpan.FromMinutes(1);
        await using var series = supply.MeasureSeriesAsync(2, hold).GetAsyncEnumerator(stop.Token);
        await series.MoveNextAsync();
        var next = series.MoveNextAsync().AsTask();
        var playback = supply.PlayWaveformAsync([new(2m, 0.05m, hold)]);
        stop.Cancel();
        await Assert.That(() => next.WaitAsync(TimeSpan.FromSeconds(5))).Throws<OperationCanceledException>();
        await Assert.That(playback.IsCompleted).IsFalse();
        var sample = await supply.MeasureSeriesAsync(1, hold).SingleAsync();
        await Assert.That(sample.SetpointChanges).IsEmpty();
        supply.SetOutputEnabled(false);
        await Assert.That(() => playback).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task RejectsOverlapAndAllowsANewSeriesAfterEarlyExit()
    {
        var port = new ScriptedPort(_identity, "1", "0.1", "0", "0", "0", "2", "0.2", "2", "0", "0");
        using var supply = new Dc310s(port);
        await foreach (var sample in supply.MeasureSeriesAsync(2, _interval))
        {
            await Assert.That(sample.VoltageSetpoint).IsEqualTo(1m);
            await Assert.That(() => supply.MeasureSeriesAsync(1, _interval).SingleAsync().AsTask())
                .Throws<InvalidOperationException>();
            break;
        }
        var next = await supply.MeasureSeriesAsync(1, _interval).SingleAsync();
        await Assert.That(next.VoltageSetpoint).IsEqualTo(2m);
        await Assert.That(next.SetpointChanges).IsEmpty();
    }
}
