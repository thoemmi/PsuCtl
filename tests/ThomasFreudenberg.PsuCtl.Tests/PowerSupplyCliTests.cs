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
    public async Task HelpAndPortListingDoNotOpenADevice()
    {
        var help = Run([]);
        await Assert.That(help.Code).IsEqualTo(0);
        await Assert.That(help.Output).Contains("status");
        await Assert.That(help.Output).Contains("set-voltage");

        var ports = Run(["ports"]);
        await Assert.That(ports.Code).IsEqualTo(0);
        await Assert.That(ports.Output.Trim()).IsEqualTo(_portName);
    }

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
        var result = Run(["status", _portName], port);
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
        var result = Run(["measure", _portName], port, "de-DE");
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output.Trim()).IsEqualTo("3,300 V   0,100 A   0,330 W");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "MEASure:VOLTage?", "MEASure:CURRent?", "MEASure:POWer?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("de-DE", "set-voltage", "3,300", "VOLTage", "3.300", "3,30 V")]
    [Arguments("en-US", "set-current", "0.125", "CURRent", "0.125", "0.125 A")]
    public async Task SetpointsUseLocalNumbersAndVerifyTheWrite(string culture, string command, string input,
        string scpi, string reply, string expected)
    {
        var port = new ScriptedPort(_identity, reply);
        var result = Run([command, _portName, input], port, culture);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output).Contains(expected);
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", $"{scpi} {reply}", $"{scpi}?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("on", "1")]
    [Arguments("OFF", "0")]
    public async Task OutputReportsTheConfirmedState(string state, string bit)
    {
        var port = new ScriptedPort(_identity, bit);
        var result = Run(["output", _portName, state], port);
        await Assert.That(result.Code).IsEqualTo(0);
        await Assert.That(result.Output.Trim()).IsEqualTo($"Output is {state.ToLowerInvariant()}.");
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", $"OUTPut {bit}", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("en-US", "output", "yes")]
    [Arguments("en-US", "set-voltage", "30.01")]
    [Arguments("en-US", "set-voltage", "1.001")]
    [Arguments("en-US", "set-current", "-0.1")]
    [Arguments("en-US", "set-current", "10.001")]
    [Arguments("en-US", "set-current", "0.0001")]
    [Arguments("en-US", "set-current", "0,001")]
    [Arguments("de-DE", "set-current", "0.001")]
    [Arguments("de-DE", "set-current", "0,10000000000000000000000000000000001")]
    public async Task InvalidInputFailsBeforeOpeningThePort(string culture, string command, string value)
    {
        var result = Run([command, _portName, value], culture: culture);
        await Assert.That(result.Code).IsEqualTo(2);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).IsNotEmpty();
    }

    [Test]
    public async Task MissingOrExtraArgumentsDoNotOpenThePort()
    {
        await Assert.That(Run(["status"]).Code).IsEqualTo(2);
        await Assert.That(Run(["output", _portName]).Code).IsEqualTo(2);
        await Assert.That(Run(["output", _portName, "on", "off"]).Code).IsEqualTo(2);
        await Assert.That(Run(["set-current", "", "1"]).Code).IsEqualTo(2);
    }

    [Test]
    public async Task RefusesToEnableAnUnrecognizedSupply()
    {
        var port = new ScriptedPort("KIPRIM,DC605S,TEST123,FV:V5.1.0");
        var result = Run(["output", _portName, "on"], port);
        await Assert.That(result.Code).IsEqualTo(1);
        await Assert.That(result.Output).IsEmpty();
        await Assert.That(result.Error).Contains("DC310S");
        await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("ON")]
    [Arguments(null)]
    public async Task NeverReportsSuccessWhenOutputOffIsUnconfirmed(string? reply)
    {
        var port = new ScriptedPort(_identity, reply, _identity, null);
        var result = Run(["output", _portName, "off"], port);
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
        var result = Run(["status", _portName], port, width: 60);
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
        var result = Run(["measure", _portName], port, "de-DE", width: 80);
        await Assert.That(result.Code).IsEqualTo(0);
        foreach (var value in new[] { "\u001b[", "3,300 V", "0,100 A", "0,330 W", "│" })
            await Assert.That(result.Output).Contains(value);
    }

    [Test]
    public async Task NarrowTerminalKeepsThePlainStatusFormat()
    {
        static ScriptedPort Supply() => new(_identity, "OFF", "5", "1", "32", "10", "0", "0", "0");
        var redirected = Run(["status", _portName], Supply());
        var narrow = Run(["status", _portName], Supply(), width: 59);
        await Assert.That(narrow.Code).IsEqualTo(0);
        await Assert.That(narrow.Output).IsEqualTo(redirected.Output);
        await Assert.That(narrow.Output).DoesNotContain("\u001b");
    }

    [Test]
    public async Task TerminalConfirmsOnlyVerifiedChangesAndSendsErrorsToStandardError()
    {
        var confirmed = Run(["output", _portName, "off"], new ScriptedPort(_identity, "OFF"), width: 80);
        await Assert.That(confirmed.Code).IsEqualTo(0);
        await Assert.That(confirmed.Output).Contains("✓");
        await Assert.That(confirmed.Output).Contains("Output is off.");
        await Assert.That(confirmed.Error).IsEmpty();

        var failed = Run(["output", _portName, "off"], new ScriptedPort(_identity, "ON"), width: 80);
        await Assert.That(failed.Code).IsEqualTo(1);
        await Assert.That(failed.Output).IsEmpty();
        await Assert.That(failed.Error).Contains("✗");
        await Assert.That(failed.Error).Contains("Change unconfirmed");

        var invalid = Run(["set-current", _portName, "[red]"], width: 80);
        await Assert.That(invalid.Code).IsEqualTo(2);
        await Assert.That(invalid.Output).IsEmpty();
        await Assert.That(invalid.Error).Contains("[red]");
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

    private static (int Code, string Output, string Error) Run(string[] args, ScriptedPort? port = null,
        string culture = "en-US", int? width = null)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = PowerSupplyCli.Run(args, CreateOutput(output, width), CreateOutput(error, width), () => [_portName],
                name => name == _portName && port != null ? new Dc310s(port) : throw new Exception($"Unexpected port access: {name}"));
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
