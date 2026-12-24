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
        await Assert.That(result.StandardOutput).Contains("status");
        await Assert.That(result.StandardOutput).Contains("set-voltage");
        await Assert.That(result.StandardOutput).Contains("waveform");
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    [Arguments("--help")]
    [Arguments("-h")]
    public async Task HelpPreventsExecutionEvenAfterACompleteWriteCommand(string option)
    {
        var result = await Run("output", "missing-port", "on", option);
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).Contains("Switch the output on or off");
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    public async Task WaveformHelpDescribesPlaybackAndDoesNotAccessTheFile()
    {
        var result = await Run("waveform", "missing-port", "missing.json", "--keep-output-on", "--help");
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(0);
        await Assert.That(result.StandardOutput).Contains("--keep-output-on");
        await Assert.That(result.StandardOutput).Contains("Ctrl+C");
        await Assert.That(result.StandardError).IsEmpty();
    }

    [Test]
    public async Task MissingWaveformReportsTheFileEvenWithKeepOutputOn()
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var result = await Run("waveform", "missing-port", file, "--keep-output-on");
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
            ["status"], ["status", "--unknown"], ["set-voltage"], ["set-current", "", "1"],
            ["output", "missing-port"], ["output", "missing-port", "yes"], ["output", "missing-port", "on", "off"],
            ["output", "missing-port", "on", "--version"], ["output", "--", "missing-port", "off"],
            ["output", "missing-port", "on", "--", "extra"], ["output", "missing-port", "on", "--"],
            ["waveform"], ["waveform", "missing-port"], ["waveform", "missing-port", "file.json", "--keep-on"]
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
    public async Task MissingDeviceReturnsExitCodeOne()
    {
        var result = await Run("measure", Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));
        await Assert.That(result.ExitStatus.ExitCode).IsEqualTo(1);
        await Assert.That(result.StandardOutput).IsEmpty();
        await Assert.That(result.StandardError).Contains("psuctl:");
    }

    private static Task<ProcessTextOutput> Run(params string[] args) =>
        Process.RunAndCaptureTextAsync("dotnet",
            [typeof(PowerSupplyCli).Assembly.Location, .. args]);
}
