using System.CommandLine;
using System.Globalization;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal static class PowerSupplyCli
{
    public static int Run(string[] args, TextWriter output, TextWriter error,
        Func<string[]> getPortNames, Func<string, Dc310s> open)
    {
        var ports = new Command("ports", "List serial ports without opening them.");
        ports.SetAction(_ =>
        {
            foreach (var name in ListPorts(getPortNames(), OperatingSystem.IsMacOS()))
                output.WriteLine(name);
        });

        var port = new Argument<string>("port") { Description = "Serial port listed by 'psuctl ports'." };
        port.Validators.Add(result =>
        {
            if (string.IsNullOrWhiteSpace(result.Tokens.Single().Value))
                result.AddError("Specify a serial port.");
        });

        var status = new Command("status", "Show device details, output, setpoints, readings and protection limits.") { port };
        status.SetAction(result =>
        {
            var name = result.GetRequiredValue(port);
            using var supply = open(name);
            WriteStatus(output, name, supply);
        });

        var measure = new Command("measure", "Read voltage, current and power once.") { port };
        measure.SetAction(result =>
        {
            using var supply = open(result.GetRequiredValue(port));
            output.WriteLine(FormatMeasurements(supply.ReadMeasurements()));
        });

        var volts = Setpoint("volts", 30, 0.01m);
        var voltage = new Command("set-voltage", "Set and verify the voltage in volts.") { port, volts };
        voltage.SetAction(result =>
        {
            var value = result.GetRequiredValue(volts);
            Change(result, supply => supply.SetVoltage(value), $"Voltage set to {value:F2} V.");
        });

        var amps = Setpoint("amps", 10, 0.001m);
        var current = new Command("set-current", "Set and verify the current limit in amperes.") { port, amps };
        current.SetAction(result =>
        {
            var value = result.GetRequiredValue(amps);
            Change(result, supply => supply.SetCurrent(value), $"Current limit set to {value:F3} A.");
        });

        var state = new Argument<string>("state") { Description = "Requested output state." };
        state.AcceptOnlyFromAmong(StringComparer.OrdinalIgnoreCase, "on", "off");
        var setOutput = new Command("output", "Switch the output on or off and verify its state.") { port, state };
        setOutput.SetAction(result =>
        {
            var enabled = result.GetRequiredValue(state).Equals("on", StringComparison.OrdinalIgnoreCase);
            Change(result, supply => supply.SetOutputEnabled(enabled), enabled ? "Output is on." : "Output is off.");
        });

        var root = new RootCommand("Read and control a Kiprim DC310S over USB serial.")
        {
            ports, status, measure, voltage, current, setOutput
        };
        var parsed = root.Parse(args.Length == 0 ? ["--help"] : args);
        if (parsed.Errors.Count > 0)
        {
            foreach (var problem in parsed.Errors)
                error.WriteLine($"psuctl: {problem.Message}");
            return 2;
        }

        var changePending = false;
        try
        {
            return parsed.Invoke(new InvocationConfiguration
            {
                Output = output,
                Error = error,
                EnableDefaultExceptionHandler = false
            });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException
            or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            error.WriteLine($"psuctl: {ex.Message}");
            if (changePending)
                error.WriteLine("Change unconfirmed. Check the settings and output on the device.");
            return 1;
        }

        void Change(ParseResult result, Action<Dc310s> apply, string confirmation)
        {
            using var supply = open(result.GetRequiredValue(port));
            changePending = true;
            apply(supply);
            changePending = false;
            output.WriteLine(confirmation);
        }
    }

    internal static IEnumerable<string> ListPorts(string[] names, bool macOS) =>
        names.Where(name => !macOS || name.StartsWith("/dev/cu.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);

    private static void WriteStatus(TextWriter output, string port, Dc310s supply)
    {
        var id = supply.Identity;
        var enabled = supply.ReadOutputEnabled();
        var settings = supply.ReadSettings();
        var readings = supply.ReadMeasurements();
        output.WriteLine($"{id.Manufacturer} {id.Model}   {port}");
        output.WriteLine($"Serial      {id.SerialNumber}");
        output.WriteLine($"Firmware    {id.Firmware}");
        output.WriteLine($"Output      {(enabled ? "on" : "off")}");
        output.WriteLine($"Setpoints   {settings.VoltageSetpoint:F2} V   {settings.CurrentSetpoint:F3} A");
        output.WriteLine($"Measured    {FormatMeasurements(readings)}");
        output.WriteLine($"Protection  {settings.OvervoltageProtection:F3} V (OVP)   {settings.OvercurrentProtection:F3} A (OCP)");
    }

    private static string FormatMeasurements(Measurements readings) =>
        $"{readings.Volts:F3} V   {readings.Amps:F3} A   {readings.Watts:F3} W";

    private static Argument<decimal> Setpoint(string name, decimal maximum, decimal step) => new(name)
    {
        Description = $"From 0 to {maximum} in steps of {step}.",
        CustomParser = result =>
        {
            var input = result.Tokens.Single().Value;
            // Check the original digits before decimal.TryParse can round long inputs.
            var separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
            var point = input.IndexOf(separator, StringComparison.Ordinal);
            var precision = point < 0 ? 0 : input.AsSpan(point + separator.Length).TrimEnd('0').Length;
            if (decimal.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.CurrentCulture, out var value) && value >= 0 && value <= maximum && precision <= step.Scale)
                return value;

            result.AddError($"Invalid value '{input}' for <{name}>. Use 0 to {maximum} in steps of {step}.");
            return 0m;
        }
    };
}
