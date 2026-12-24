using System.Globalization;
using Spectre.Console;
using ThomasFreudenberg.PsuCtl.Cli;
using TUnit.Assertions.Enums;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class PowerSupplyCliTests
{
    private const string _identity = "KIPRIM,DC310S,TEST123,FV:V5.1.0";
    private const string _portName = "/dev/cu.test";

    [Test]
    public async Task OnlyMacOSFiltersOutDialInPorts()
    {
        string[] names = ["/dev/tty.test", "/dev/cu.test"];
        await Assert.That(PowerSupplyCli.ListPorts(names, true)).IsEquivalentTo(["/dev/cu.test"]);
        await Assert.That(PowerSupplyCli.ListPorts(names, false)).IsEquivalentTo(names);
    }

    [Test]
    public async Task StatusReportsIdentityOutputSettingsMeasurementsAndProtection()
    {
        var port = new ScriptedPort(_identity, "ON", "5.000", "1.000", "32.000", "10.200", "4.990", "0.100", "0.499");
        var result = Run(cli => cli.Status(_portName), port);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Error).IsEmpty();
        foreach (var value in new[] { "KIPRIM DC310S", _portName, "TEST123", "V5.1.0", "Output      on", "5.00 V", "1.000 A",
            "4.990 V", "0.100 A", "0.499 W", "32.000 V", "10.200 A" })
            await Assert.That(result.Output).Contains(value);

        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut?", "VOLTage?", "CURRent?", "VOLTage:LIMit?", "CURRent:LIMit?",
            "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task MeasureReadsOnlyTheThreeMeasurementsAndUsesTheCurrentCulture()
    {
        var port = new ScriptedPort(_identity, "3.300", "0.100", "0.330");
        var result = Run(cli => cli.Measure(_portName), port, "de-DE");
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output.Trim()).IsEqualTo("3,300 V   0,100 A   0,330 W");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task VoltageUsesLocalNumbersAndVerifiesTheWrite()
    {
        var port = new ScriptedPort(_identity, "3.300");
        var result = Run(cli => cli.SetVoltage(_portName, "3,300"), port, "de-DE");
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output).Contains("3,30 V");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage 3.300", "VOLTage?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CurrentUsesLocalNumbersAndVerifiesTheWrite()
    {
        var port = new ScriptedPort(_identity, "0.125");
        var result = Run(cli => cli.SetCurrent(_portName, "0.125"), port);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output).Contains("0.125 A");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "CURRent 0.125", "CURRent?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("on", "1")]
    [Arguments("OFF", "0")]
    public async Task OutputReportsTheConfirmedState(string state, string bit)
    {
        var port = new ScriptedPort(_identity, bit);
        var result = Run(cli => cli.Output(_portName, state), port);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output.Trim()).IsEqualTo($"Output is {state.ToLowerInvariant()}.");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", $"OUTPut {bit}", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("30.01")]
    [Arguments("1.001")]
    public async Task InvalidVoltageFailsBeforeOpeningThePort(string value)
    {
        var result = Run(cli => cli.SetVoltage(_portName, value));
        await Assert.That(result.Code).IsEqualTo(2);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).IsNotEmpty();
    }

    [Test]
    [Arguments("en-US", "-0.1")]
    [Arguments("en-US", "10.001")]
    [Arguments("en-US", "0.0001")]
    [Arguments("en-US", "0,001")]
    [Arguments("de-DE", "0.001")]
    [Arguments("de-DE", "0,10000000000000000000000000000000001")]
    public async Task InvalidCurrentFailsBeforeOpeningThePort(string culture, string value)
    {
        var result = Run(cli => cli.SetCurrent(_portName, value), culture: culture);
        await Assert.That(result.Code).IsEqualTo(2);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).IsNotEmpty();
    }

    [Test]
    public async Task RefusesToEnableAnUnrecognizedSupply()
    {
        var port = new ScriptedPort("KIPRIM,DC605S,TEST123,FV:V5.1.0");
        var result = Run(cli => cli.Output(_portName, "on"), port);
        await Assert.That(result.Code).IsEqualTo(1);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).Contains("DC310S");
        await Assert.That(result.Error).DoesNotContain("Change unconfirmed");
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("ON")]
    [Arguments(null)]
    public async Task NeverReportsSuccessWhenOutputOffIsUnconfirmed(string? reply)
    {
        var port = new ScriptedPort(_identity, reply, _identity, null);
        var result = Run(cli => cli.Output(_portName, "off"), port);
        await Assert.That(result.Code).IsEqualTo(1);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).Contains("Change unconfirmed");
    }

    [Test]
    [Arguments("ON", "● OUTPUT ON")]
    [Arguments("OFF", "○ OUTPUT OFF")]
    public async Task TerminalStatusShowsTheOutputAndKeepsDeviceTextLiteral(string state, string expected)
    {
        var port = new ScriptedPort("KIPRIM,DC310S,[red]TEST[/],FV:V5.1.0", state,
            "5.000", "1.000", "32.000", "10.200", "4.990", "0.100", "0.499");
        var result = Run(cli => cli.Status(_portName), port, width: 60);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Error).IsEmpty();
        foreach (var value in new[] { "\u001b[", "⚡ KIPRIM DC310S", _portName, expected, "Measured", "Setpoint",
            "Protection", "Voltage", "4.990 V", "5.00 V", "32.000 V OVP", "Current", "0.100 A", "1.000 A",
            "10.200 A OCP", "Power", "0.499 W", "[red]TEST[/]", "V5.1.0" })
            await Assert.That(result.Output).Contains(value);
    }

    [Test]
    public async Task TerminalMeasurementsKeepTheLocalDecimalSeparator()
    {
        var port = new ScriptedPort(_identity, "3.300", "0.100", "0.330");
        var result = Run(cli => cli.Measure(_portName), port, "de-DE", width: 80);
        await Assert.That(result.Code).IsEqualTo(0);
        foreach (var value in new[] { "\u001b[", "3,300 V", "0,100 A", "0,330 W", "│" })
            await Assert.That(result.Output).Contains(value);
    }

    [Test]
    public async Task NarrowTerminalKeepsThePlainStatusFormat()
    {
        static ScriptedPort Supply() => new(_identity, "OFF", "5", "1", "32", "10", "0", "0", "0");
        var redirected = Run(cli => cli.Status(_portName), Supply());
        var narrow = Run(cli => cli.Status(_portName), Supply(), width: 59);
        await Assert.That(narrow.Code).IsEqualTo(0);
        await Assert.That(narrow.Output).IsEqualTo(redirected.Output);
        await Assert.That(narrow.Output).DoesNotContain("\u001b");
    }

    [Test]
    public async Task TerminalConfirmsOnlyVerifiedChangesAndSendsErrorsToStandardError()
    {
        var confirmed = Run(cli => cli.Output(_portName, "off"), new ScriptedPort(_identity, "OFF"), width: 80);
        await Assert.That(confirmed.Code).IsEqualTo(0);
        await Assert.That(confirmed.Output).Contains("✓");
        await Assert.That(confirmed.Output).Contains("Output is off.");
        await Assert.That(confirmed.Error).IsEmpty();

        var failed = Run(cli => cli.Output(_portName, "off"), new ScriptedPort(_identity, "ON"), width: 80);
        await Assert.That(failed.Code).IsEqualTo(1);
        await Assert.That(failed.Output).IsEmpty();
        await Assert.That(failed.Error).Contains("✗");
        await Assert.That(failed.Error).Contains("Change unconfirmed");

        var invalid = Run(cli => cli.SetCurrent(_portName, "[red]"), width: 80);
        await Assert.That(invalid.Code).IsEqualTo(2);
        await Assert.That(invalid.Output).IsEmpty();
        await Assert.That(invalid.Error).Contains("[red]");
    }

    private const string _waveform = """
        [
          { "volts": 1.0, "amps": 0.1, "duration": "00:00:00.005" },
          { "volts": 2.0, "duration": "00:00:00.005" }
        ]
        """;

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task WaveformReportsEachStepAndActualReadingsInLocalFormat(bool keepOutputOn)
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0",
            "0.1", "1", "1", "0.979", "0.032", "0.031",
            "2", "1.992", "0.060", "0.120", keepOutputOn ? "1" : "0");
        var result = await RunWaveform(_waveform, port, keepOutputOn, width: keepOutputOn ? 80 : null);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Error).IsEmpty();
        foreach (var value in new[] { "Step 1/2", "1,00 V", "0,100 A", "0,979 V", "0,032 A", "0,031 W",
            "Step 2/2", "Set 2,00 V   0,100 A", "1,992 V", "0,060 A", "0,120 W" })
            await Assert.That(result.Output).Contains(value);

        await Assert.That(port.Commands.Count(command => command == "CURRent 0.100")).IsEqualTo(1);
        if (keepOutputOn)
        {
            await Assert.That(result.Output).Contains("✓");
            await Assert.That(result.Output).Contains("Waveform complete. Output is on.");
            await Assert.That(port.Commands).DoesNotContain("OUTPut 0");
        }
        else
        {
            await Assert.That(result.Output).DoesNotContain("\u001b");
            await Assert.That(result.Output).Contains("Waveform complete. Output is off.");
            await Assert.That(port.Commands.TakeLast(3)).IsEquivalentTo([
                "OUTPut 0", "OUTPut?", "dispose"
            ], CollectionOrdering.Matching);
        }
    }

    [Test]
    public async Task OmittedSetpointsAreKeptAndRepeatedSetpointsAreSentAndMeasured()
    {
        const string json = """
            [
              { "volts": 1, "amps": 0.1, "duration": "00:00:00.005" },
              { "amps": 0.2, "duration": "00:00:00.005" },
              { "volts": 1, "amps": 0.2, "duration": "00:00:00.005" },
              { "volts": 0, "duration": "00:00:00.005" }
            ]
            """;
        var port = new ScriptedPort(_identity, "32", "10.2", "0",
            "0.1", "1", "1", "0.97", "0.01", "0.01",
            "0.2", "0.98", "0.02", "0.02",
            "0.2", "1", "0.99", "0.03", "0.03",
            "0", "0", "0", "0", "OFF");
        var result = await RunWaveform(json, port);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Error).IsEmpty();
        await Assert.That(result.Output).Contains("Step 2/4   Set 1,00 V   0,200 A");
        await Assert.That(result.Output).Contains("Step 3/4   Set 1,00 V   0,200 A");
        await Assert.That(result.Output).Contains("Step 4/4   Set 0,00 V   0,200 A");
        await Assert.That(port.Commands.Count(command => command == "MEASure:VOLTage?")).IsEqualTo(4);
        await Assert.That(port.Commands.Where(command => command.Contains(' '))).IsEquivalentTo([
            "CURRent 0.100", "VOLTage 1.000", "OUTPut 1", "CURRent 0.200",
            "CURRent 0.200", "VOLTage 1.000", "VOLTage 0.000", "OUTPut 0"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task InvalidWaveformsAreRejectedBeforeOpeningTheDevice()
    {
        string[] invalid =
        [
            "not JSON", "null", "[]", "{}", "[null]",
            """[{"amps":0.1,"duration":"00:00:01"}]""",
            """[{"volts":1,"duration":"00:00:01"}]""",
            """[{"volts":1,"volts":2,"amps":0.1,"duration":"00:00:01"}]""",
            """[{"volts":1,"amps":0.1,"duration":"00:00:01","extra":0}]""",
            """[{"volts":"1,0","amps":0.1,"duration":"00:00:01"}]""",
            """[{"volts":1,"amps":0.1,"duration":"bad"}]""",
            """[{"volts":1,"amps":0.1,"duration":"2"}]""",
            """[{"volts":1,"amps":0.1,"duration":"00:01"}]""",
            """[{"volts":1,"amps":0.1,"duration":"00:00:00"}]""",
            _waveform.Replace("\"volts\": 2.0,", "", StringComparison.Ordinal),
            _waveform.Replace("2.0", "null", StringComparison.Ordinal),
            _waveform.Replace("2.0", "2.0, \"amp\": 0.1", StringComparison.Ordinal),
            _waveform.Replace("2.0", "30.01", StringComparison.Ordinal)
        ];
        foreach (var json in invalid)
        {
            var result = await RunWaveform(json);
            await Assert.That(result.Code).IsEqualTo(2).Because(json);
            await Assert.That(result.Output).IsEmpty();
            await Assert.That(result.Error).Contains("Cannot read waveform");
        }
    }

    [Test]
    public async Task WaveformReportsProtectionLimitWithoutChangingOutput()
    {
        var port = new ScriptedPort(_identity, "1.5", "10.2");
        var result = await RunWaveform(_waveform, port);
        await Assert.That(result.Code).IsEqualTo(2);
        await Assert.That(result.Error).Contains("Step 2");
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("0", 130)]
    [Arguments("1", 1)]
    public async Task CancellationOnlyReportsExit130AfterVerifiedShutdown(string offReply, int expected)
    {
        using var stop = new CancellationTokenSource();
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1",
            "0.99", "0.03", "0.03", offReply)
        {
            CommandWritten = command =>
            {
                if (command == "MEASure:POWer?")
                    stop.Cancel();
            }
        };
        var result = await RunWaveform(_waveform, port, keepOutputOn: true, cancellationToken: stop.Token);
        await Assert.That(result.Code).IsEqualTo(expected);
        await Assert.That(port.Commands).Contains("OUTPut 0");
        await Assert.That(result.Output).DoesNotContain("Step 2/2");
        if (expected == 130)
        {
            await Assert.That(result.Output).Contains("Waveform stopped. Output is off.");
            await Assert.That(result.Error).IsEmpty();
        }
        else
        {
            await Assert.That(result.Output).DoesNotContain("Output is off");
            await Assert.That(result.Error).Contains("Could not confirm shutdown");
        }
    }

    [Test]
    public async Task EarlyCancellationDoesNotClaimAnAlreadyEnabledOutputIsOff()
    {
        var port = new ScriptedPort(_identity, "ON");
        var result = await RunWaveform(_waveform, port, cancellationToken: new CancellationToken(true));
        await Assert.That(result.Code).IsEqualTo(1);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).Contains("still on");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task MeasurementErrorStopsPlaybackEvenWithKeepOutputOn()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "0", "0.1", "1", "1", "ERR", _identity, "0");
        var result = await RunWaveform(_waveform, port, keepOutputOn: true);
        await Assert.That(result.Code).IsEqualTo(1);
        await Assert.That(result.Output).DoesNotContain("Waveform complete");
        await Assert.That(result.Error).Contains("MEASure:VOLTage?");
        await Assert.That(port.Commands).Contains("OUTPut 0");
    }

    private static async Task<(int Code, string Output, string Error)> RunWaveform(
        string json, ScriptedPort? port = null, bool keepOutputOn = false,
        CancellationToken cancellationToken = default, int? width = null)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            using var output = new StringWriter();
            using var error = new StringWriter();
            var cli = new PowerSupplyCli(CreateOutput(output, width), CreateOutput(error, width),
                name => name == _portName && port != null ? new Dc310s(port) : throw new Exception($"Unexpected port access: {name}"));
            var code = await cli.Waveform(_portName, path, keepOutputOn, cancellationToken);
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static CliOutput CreateOutput(TextWriter writer, int? width)
    {
        if (width is null)
            return CliOutput.Create(writer);

        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(writer),
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.TrueColor
        });
        console.Profile.Width = width.Value;
        return new CliOutput(console);
    }

    private static (int Code, string Output, string Error) Run(Func<PowerSupplyCli, int> command,
        ScriptedPort? port = null,
        string culture = "en-US", int? width = null)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var cli = new PowerSupplyCli(CreateOutput(output, width), CreateOutput(error, width),
                name => name == _portName && port != null ? new Dc310s(port) : throw new Exception($"Unexpected port access: {name}"));
            return (command(cli), output.ToString(), error.ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
