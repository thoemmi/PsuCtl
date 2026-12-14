using System.Globalization;
using TUnit.Assertions.Enums;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class Dc310sTests
{
    private const string _identity = "KIPRIM,DC310S,TEST123,FV:V5.1.0";

    [Test]
    public async Task ReadsIdentitySettingsMeasurementsAndOutputWithoutChangingTheDevice()
    {
        var port = new ScriptedPort(" KIPRIM, DC310S, TEST123, FV:V5.1.0\r",
            "5.000", "1.000", "32.000", "10.200", "4.990", "0.100", "0.499", "OFF\r");

        using (var supply = new Dc310s(port))
        {
            await Assert.That(supply.Identity).IsEqualTo(new DeviceIdentity("KIPRIM", "DC310S", "TEST123", "V5.1.0"));
            await Assert.That(supply.ReadSettings()).IsEqualTo(new DeviceSettings(5m, 1m, 32m, 10.2m));
            await Assert.That(supply.ReadMeasurements()).IsEqualTo(new Measurements(4.99m, 0.1m, 0.499m));
            await Assert.That(supply.ReadOutputEnabled()).IsFalse();
        }

        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage?", "CURRent?", "VOLTage:LIMit?", "CURRent:LIMit?",
            "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("OTHER,DC310S,TEST123,FV:V5.1.0")]
    [Arguments("KIPRIM,DC605S,TEST123,FV:V5.1.0")]
    [Arguments("KIPRIM,DC310S")]
    [Arguments("KIPRIM,DC310S,,FV:V5.1.0")]
    [Arguments("KIPRIM,DC310S,TEST123,FV:")]
    [Arguments("KIPRIM,DC310S,TEST123,FV:V5.1.0,extra")]
    [Arguments("ERR")]
    public async Task RejectsUnknownOrIncompleteIdentityAndClosesPort(string reply)
    {
        var port = new ScriptedPort(reply);
        await Assert.That(() => new Dc310s(port)).Throws<InvalidDataException>();
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task WritesAndVerifiesSetpointsWithInvariantDecimalSeparator()
    {
        var port = new ScriptedPort(_identity, "3.300", "0.125", "30", "10", "0", "0");
        using var supply = new Dc310s(port);
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            supply.SetVoltage(3.30m);
            supply.SetCurrent(0.125m);
            supply.SetVoltage(30m);
            supply.SetCurrent(10m);
            supply.SetVoltage(0m);
            supply.SetCurrent(0m);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage 3.300", "VOLTage?", "CURRent 0.125", "CURRent?",
            "VOLTage 30.000", "VOLTage?", "CURRent 10.000", "CURRent?",
            "VOLTage 0.000", "VOLTage?", "CURRent 0.000", "CURRent?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RejectsOutOfRangeAndOffGridValuesBeforeWriting()
    {
        var port = new ScriptedPort(_identity);
        using var supply = new Dc310s(port);
        foreach (var volts in new[] { -0.01m, 30.01m, 1.001m })
            await Assert.That(() => supply.SetVoltage(volts)).Throws<ArgumentOutOfRangeException>();

        foreach (var amps in new[] { -0.001m, 10.001m, 0.0001m })
            await Assert.That(() => supply.SetCurrent(amps)).Throws<ArgumentOutOfRangeException>();

        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReportsUnconfirmedChangesAndLeavesTheConnectionAvailableForSwitchingOff()
    {
        var port = new ScriptedPort(_identity, "4.9", "0.09", "0", "ON", "OFF");
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.SetVoltage(5m)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => supply.SetCurrent(0.1m)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => supply.SetOutputEnabled(true)).ThrowsExactly<InvalidOperationException>();
        await Assert.That(() => supply.SetOutputEnabled(false)).ThrowsExactly<InvalidOperationException>();
        supply.SetOutputEnabled(false);
    }

    [Test]
    [Arguments("ON", "OFF")]
    [Arguments(" on\r", "Off\r")]
    [Arguments("1", "0")]
    public async Task ChecksTheOutputAfterEachChange(string on, string off)
    {
        var port = new ScriptedPort(_identity, on, off);
        using var supply = new Dc310s(port);
        supply.SetOutputEnabled(true);
        supply.SetOutputEnabled(false);
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut 1", "OUTPut?", "OUTPut 0", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReconnectsAndVerifiesIdentityBeforeRetryingOffQueryOnce()
    {
        var port = new ScriptedPort(_identity, null, _identity, "OFF");
        using var supply = new Dc310s(port);
        supply.SetOutputEnabled(false);
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut 0", "OUTPut?", "close", "open", "*IDN?", "OUTPut?"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task GivesUpIfTheSecondOffQueryAlsoTimesOut()
    {
        var port = new ScriptedPort(_identity, null, _identity, null);
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.SetOutputEnabled(false)).Throws<TimeoutException>();
        await Assert.That(() => supply.ReadOutputEnabled()).Throws<ObjectDisposedException>();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut 0", "OUTPut?", "close", "open", "*IDN?", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task NeverAcceptsConfirmationFromAnotherDevice()
    {
        var port = new ScriptedPort(_identity, null, "KIPRIM,DC310S,OTHER,FV:V5.1.0", "OFF");
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.SetOutputEnabled(false)).Throws<IOException>();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut 0", "OUTPut?", "close", "open", "*IDN?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DoesNotReuseLateRepliesAfterTimeout()
    {
        var port = new ScriptedPort(_identity, null, "ON");
        using var supply = new Dc310s(port);
        await Assert.That(() => supply.SetOutputEnabled(true)).Throws<TimeoutException>();
        await Assert.That(() => supply.ReadOutputEnabled()).Throws<ObjectDisposedException>();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut 1", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("ERR")]
    [Arguments("1,234")]
    [Arguments("")]
    [Arguments("1.234 V")]
    public async Task RejectsMalformedMeasurements(string reply)
    {
        using var supply = new Dc310s(new ScriptedPort(_identity, reply));
        await Assert.That(() => supply.ReadMeasurements()).Throws<InvalidDataException>();
    }

    [Test]
    public async Task UnknownOutputIsNotReportedAsOff()
    {
        using var supply = new Dc310s(new ScriptedPort(_identity, "UNKNOWN"));
        await Assert.That(() => supply.ReadOutputEnabled()).Throws<InvalidDataException>();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConcurrentWriteOrDisposeWaitsForAllThreeMeasurements(bool dispose)
    {
        var timeout = TimeSpan.FromSeconds(5);
        var firstQuery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var competingCallStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var port = new ScriptedPort(_identity, "4.990", "0.100", "0.499", "5.000")
        {
            CommandWritten = command =>
            {
                if (command != "MEASure:VOLTage?")
                    return;

                firstQuery.SetResult();
                if (!resume.Wait(timeout))
                    throw new TimeoutException("The test did not release the first measurement.");
            }
        };
        using var supply = new Dc310s(port);
        var measurement = Task.Run(supply.ReadMeasurements);
        Task competingCall;
        try
        {
            await firstQuery.Task.WaitAsync(timeout);
            competingCall = Task.Run(() =>
            {
                competingCallStarted.SetResult();
                if (dispose)
                    supply.Dispose();
                else
                    supply.SetVoltage(5m);
            });
            await competingCallStarted.Task.WaitAsync(timeout);
            await Assert.That(() => competingCall.WaitAsync(TimeSpan.FromMilliseconds(100))).Throws<TimeoutException>();
        }
        finally
        {
            resume.Set();
        }

        await Task.WhenAll(measurement, competingCall).WaitAsync(timeout);
        await Assert.That(await measurement).IsEqualTo(new Measurements(4.99m, 0.1m, 0.499m));
        string[] expected = dispose ? ["dispose"] : ["VOLTage 5.000", "VOLTage?"];
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?", .. expected
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisposingTwiceClosesOnlyOnceAndPreventsFurtherWrites()
    {
        var port = new ScriptedPort(_identity);
        var supply = new Dc310s(port);
        supply.Dispose();
        supply.Dispose();
        await Assert.That(() => supply.SetOutputEnabled(true)).Throws<ObjectDisposedException>();
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    private sealed class ScriptedPort(params string?[] replies) : IScpiPort
    {
        private readonly Queue<string?> _replies = new(replies);
        public List<string> Commands { get; } = [];
        public Action<string>? CommandWritten { get; init; }

        public void Open() => Commands.Add("open");
        public void Close() => Commands.Add("close");
        public void WriteLine(ReadOnlySpan<char> command)
        {
            var text = command.ToString();
            Commands.Add(text);
            CommandWritten?.Invoke(text);
        }

        public ReadOnlySpan<char> ReadLine() => _replies.Dequeue() ?? throw new TimeoutException();
        public void Dispose() => Commands.Add("dispose");
    }
}
