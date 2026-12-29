using System.Diagnostics;
using ThomasFreudenberg.PsuCtl.Cli;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class CliProcessTests
{
    [Test]
    public async Task NoArgumentsPrintsHelp()
    {
        var result = await Run();
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).Contains("devices");
        await Assert.That(result.StandardOutput).Contains("status");
        await Assert.That(result.StandardOutput).Contains("set-voltage");
        await Assert.That(result.StandardOutput).Contains("waveform");
        await Assert.That(result.StandardOutput).Contains("mcp");
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    [Arguments("--help")]
    [Arguments("-h")]
    public async Task HelpPreventsExecutionEvenAfterACompleteWriteCommand(string option)
    {
        var result = await Run("output", "on", "--port", "missing-port", option);
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).Contains("Switch the output on or off");
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    public async Task WaveformHelpDescribesPlaybackAndDoesNotAccessTheFile()
    {
        var result = await Run("waveform", "missing.json", "-p", "missing-port", "--keep-output-on", "--help");
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).Contains("-p, --port");
        await Assert.That(result.StandardOutput).Contains("--keep-output-on");
        await Assert.That(result.StandardOutput).Contains("Ctrl+C");
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    [Arguments(null)]
    [Arguments("--port")]
    [Arguments("-p")]
    public async Task MissingWaveformReportsTheFileEvenWithKeepOutputOn(string? option)
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var result = option is null ? await Run("waveform", file, "--keep-output-on")
            : await Run("waveform", file, option, "missing-port", "--keep-output-on");
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(2);
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError).Contains(file);
    }

    [Test]
    public async Task VersionPrintsTheVersionWithoutTheSourceRevision()
    {
        var expected = Cli.GitVersionInformation.InformationalVersion.Split('+')[0];
        string[][] invocations = [["--version"], ["ports", "--version"], ["status", "--version"], ["output", "--version"]];
        foreach (var args in invocations)
        {
            var result = await Run(args);
            await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
            await Assert.That(result.StandardOutput.Trim()).IsEqualTo(expected);
            await Assert.That(result.StandardError).IsEmpty();
        }
    }

    [Test]
    public async Task PortsSucceedsWithoutRequiringADevice()
    {
        var result = await Run("ports");
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    public async Task InvalidArgumentsReportUsageErrorsOnStandardError()
    {
        string[][] invalid =
        [
            ["statuz"], ["statuz", "--version"], ["ports", "extra"], ["ports", "--version", "extra"],
            ["devices", "extra"], ["status", "--unknown"], ["set-voltage"], ["set-current", "1", "--port", ""],
            ["mcp", "COM3"], ["mcp", "--port", "--allow-control"], ["mcp", "--allow-control", "false"],
            ["status", "--port"], ["measure", "-p"], ["output", "on", "-p", "--unknown"],
            ["output", "on", "--port", "missing-port", "-p", "other-port"],
            ["status", "missing-port"], ["measure", "missing-port"], ["set-voltage", "missing-port", "1"],
            ["set-current", "missing-port", "1"], ["output", "missing-port", "on"], ["waveform", "missing-port", "file.json"],
            ["set-voltage", "31"], ["set-current", "bad"], ["output", "yes"], ["waveform", "--keep-output-on"],
            ["output", "-p", "missing-port"], ["output", "-p", "missing-port", "yes"], ["output", "on", "off"],
            ["output", "on", "-p", "missing-port", "--version"], ["output", "--", "off", "-p", "missing-port"],
            ["output", "on", "-p", "missing-port", "--", "extra"], ["output", "on", "-p", "missing-port", "--"],
            ["waveform"], ["waveform", "--port", "missing-port"], ["waveform", "file.json", "--keep-on"]
        ];
        foreach (var args in invalid)
        {
            var result = await Run(args);
            await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(2).Because(string.Join(' ', args));
            await Assert.That(result.StandardOutput).IsEmpty();
            await Assert.That(result.StandardError).Contains("psuctl:");
        }
    }

    [Test]
    [Arguments("--port")]
    [Arguments("-p")]
    public async Task MissingDeviceReturnsExitCodeOne(string option)
    {
        var result = await Run("measure", option, Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(1);
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError).Contains("psuctl:");
    }

    private static Task<ProcessTextOutput> Run(params string[] args) =>
        Process.RunAndCaptureTextAsync("dotnet",
            [typeof(PowerSupplyCli).Assembly.Location, .. args]);
}
