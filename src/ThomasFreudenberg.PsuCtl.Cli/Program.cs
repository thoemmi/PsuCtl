using System.Globalization;
using ConsoleAppFramework;
using ThomasFreudenberg.PsuCtl;
using ThomasFreudenberg.PsuCtl.Cli;

// Keep help and diagnostics in English while respecting the user's number format.
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
var cli = new PowerSupplyCli(CliOutput.Create(Console.Out), CliOutput.Create(Console.Error), Dc310s.Open);

// ConsoleAppFramework would silently ignore everything after "--".
if (args.Contains("--"))
    return cli.UsageError("Unexpected argument '--'.");

ConsoleApp.LogError = message => Environment.ExitCode = cli.UsageError(message);
// Let the serial timeouts and the output-off verification finish after Ctrl+C.
ConsoleApp.Timeout = Timeout.InfiniteTimeSpan;

// A command missing all of its arguments would otherwise print help and return success.
if (args is [var command] && !command.StartsWith('-'))
    ConsoleApp.Log = _ => ConsoleApp.LogError($"Missing arguments for '{command}'. Use --help for usage.");

var app = ConsoleApp.Create();
app.Add("", int () => cli.UsageError($"Unknown command '{args[0]}'. Use --help for usage."));
app.Add("ports", cli.Ports);
app.Add("status", cli.Status);
app.Add("measure", cli.Measure);
app.Add("set-voltage", cli.SetVoltage);
app.Add("set-current", cli.SetCurrent);
app.Add("output", cli.Output);
app.Add("waveform", cli.Waveform);
await app.RunAsync(args.Length == 0 ? ["--help"] : args);
return Environment.ExitCode;
