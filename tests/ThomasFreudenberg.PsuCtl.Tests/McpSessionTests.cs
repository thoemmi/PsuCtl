using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ThomasFreudenberg.PsuCtl.Cli;
using TUnit.Assertions.Enums;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class McpSessionTests
{
    private const string _identity = "KIPRIM,DC310S,TEST123,FV:V5.1.0";
    private const string _steps = """{"steps":[{"volts":1,"amps":0.1,"duration":"00:01:00"},{"volts":2,"duration":"00:00:01"}]}""";
    private static readonly DiscoveredDevice _first = new("COM3", new("KIPRIM", "DC310S", "TEST123", "V5.1.0"));
    private static readonly DiscoveredDevice _second = new("COM4", _first.Identity with { SerialNumber = "TEST456" });

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task StdioAdvertisesOnlyEnabledToolsWithoutOpeningThePort(bool control)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var args = new List<string> { typeof(PowerSupplyCli).Assembly.Location, "mcp" };
        if (control)
            args.Add("--allow-control");
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Command = "dotnet",
            Arguments = args
        }), cancellationToken: timeout.Token);
        var tools = await client.ListToolsAsync(cancellationToken: timeout.Token);
        List<string> expected = ["list_devices", "select_device", "get_status", "measure"];
        if (control)
            expected.AddRange(["set_voltage", "set_current", "set_output", "start_waveform", "stop_waveform"]);
        await Assert.That(tools.Select(tool => tool.Name)).IsEquivalentTo(expected);

        foreach (var tool in tools.Select(t => t.ProtocolTool))
        {
            await Assert.That(tool.InputSchema.GetProperty("additionalProperties").GetBoolean()).IsFalse();
            await Assert.That(tool.OutputSchema?.GetProperty("type").GetString()).IsEqualTo("object");
        }

        if (!control)
            return;

        var steps = tools.Single(t => t.Name == "start_waveform").ProtocolTool.InputSchema
            .GetProperty("properties").GetProperty("steps");
        await Assert.That(steps.GetProperty("minItems").GetInt32()).IsEqualTo(1);
        var first = steps.GetProperty("prefixItems")[0];
        await Assert.That(first.GetProperty("required").EnumerateArray().Select(p => p.GetString()!))
            .IsEquivalentTo(["volts", "amps", "duration"]);
        var step = steps.GetProperty("items");
        await Assert.That(step.GetProperty("anyOf").GetArrayLength()).IsEqualTo(2);
        foreach (var (name, field, range) in new[]
            { ("set_voltage", "volts", Dc310s.VoltageRange), ("set_current", "amps", Dc310s.CurrentRange) })
        {
            var tool = tools.Single(t => t.Name == name).ProtocolTool;
            var setpoint = tool.InputSchema.GetProperty("properties").GetProperty(field);
            await Assert.That(setpoint.GetProperty("type").GetString()).IsEqualTo("number");
            await Assert.That(setpoint.GetProperty("minimum").GetDecimal()).IsEqualTo(range.Minimum);
            await Assert.That(setpoint.GetProperty("maximum").GetDecimal()).IsEqualTo(range.Maximum);
            await Assert.That(setpoint.GetProperty("multipleOf").GetDecimal()).IsEqualTo(range.Step);
            foreach (var schema in new[] { tool.OutputSchema!.Value, first, step })
                await Assert.That(JsonElement.DeepEquals(setpoint, schema.GetProperty("properties").GetProperty(field))).IsTrue();
        }
    }

    [Test]
    [Arguments("set_voltage", """{"volts":2}""")]
    [Arguments("set_current", """{"amps":0.1}""")]
    [Arguments("set_output", """{"enabled":true}""")]
    [Arguments("start_waveform", _steps)]
    [Arguments("stop_waveform", "{}")]
    public async Task DirectControlCallsAreRejectedBeforeDiscovery(string name, string arguments)
    {
        await using var session = new McpSession(_ => throw new Exception(), () => throw new Exception(), null, false);
        await Assert.That(() => Call(session, name, arguments)).ThrowsExactly<ModelContextProtocol.McpProtocolException>();
    }

    [Test]
    public async Task ReadOnlyStatusKeepsAnExistingOutputOn()
    {
        var port = new ScriptedPort(_identity, "2", "0.1", "32", "10.2", "2.01", "0.05", "0.10", "ON");
        await using (var session = new McpSession(_ => new Dc310s(port), () => [_first], null, false))
        {
            var status = await Result(session, "get_status");
            await Assert.That(status.GetProperty("port").GetString()).IsEqualTo("COM3");
            await Assert.That(status.GetProperty("outputEnabled").GetBoolean()).IsTrue();
            await Assert.That(status.GetProperty("settings").GetProperty("currentSetpoint").GetDecimal()).IsEqualTo(0.1m);
            await Assert.That(status.GetProperty("measurements").GetProperty("volts").GetDecimal()).IsEqualTo(2.01m);
        }
        await Assert.That(port.Commands.Any(c => c.StartsWith("OUTPut ", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task DiscoveryCanBeRefreshedButNeverResolvesAmbiguityDuringAWrite()
    {
        IReadOnlyList<DiscoveredDevice> devices = [];
        await using var session = new McpSession(_ => throw new Exception(), () => devices, null, true);
        await Assert.That((await Call(session, "measure")).IsError).IsTrue();
        devices = [_first, _second];
        var list = await Result(session, "list_devices");
        await Assert.That(list.GetProperty("selectedPort").ValueKind).IsEqualTo(JsonValueKind.Null);
        devices = [_second];
        await Assert.That((await Call(session, "set_voltage", """{"volts":2}""")).IsError).IsTrue();
    }

    [Test]
    public async Task MultipleDevicesRequireSelectionAndFailedSwitchKeepsTheOriginalTarget()
    {
        var port = new ScriptedPort(_identity, "2");
        var replacement = new ScriptedPort("KIPRIM,DC310S,CHANGED,FV:V5.1.0");
        await using var session = new McpSession(name => new Dc310s(name == "COM3" ? port : replacement),
            () => [_first, _second], null, true);
        var list = await Result(session, "list_devices");
        await Assert.That(list.GetProperty("devices").GetArrayLength()).IsEqualTo(2);
        await Assert.That((await Call(session, "set_output", """{"enabled":true}""")).IsError).IsTrue();
        await Assert.That((await Call(session, "select_device", """{"port":"COM5"}""")).IsError).IsTrue();
        await Assert.That(port.Commands).IsEmpty();
        await Result(session, "select_device", """{"port":"COM3"}""");
        await Assert.That((await Call(session, "select_device", """{"port":"COM4"}""")).IsError).IsTrue();
        await Result(session, "set_voltage", """{"volts":2}""");
        await Assert.That(port.Commands).Contains("VOLTage 2.000");
        await Assert.That(replacement.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task PinnedPortCannotBeOverriddenOrTriggerDiscovery()
    {
        var port = new ScriptedPort(_identity, "1", "0.05", "0.05");
        await using var session = new McpSession(name => name == "COM3" ? new Dc310s(port) : throw new Exception(),
            () => throw new Exception(), "COM3", false);
        await Assert.That((await Call(session, "select_device", """{"port":"COM4"}""")).IsError).IsTrue();
        var result = await Result(session, "measure");
        await Assert.That(result.GetProperty("watts").GetDecimal()).IsEqualTo(0.05m);
    }

    [Test]
    [Arguments("get_status", """{"extra":true}""")]
    [Arguments("select_device", """{"port":null}""")]
    [Arguments("set_output", "{}")]
    [Arguments("set_output", """{"enabled":null}""")]
    [Arguments("set_output", """{"Enabled":true}""")]
    [Arguments("set_output", """{"enabled":true,"enabled":false}""")]
    [Arguments("set_output", """{"enabled":"false"}""")]
    [Arguments("set_output", """{"enabled":true,"port":"COM4"}""")]
    [Arguments("set_voltage", """{"volts":"3.3"}""")]
    [Arguments("set_current", """{"volts":1}""")]
    [Arguments("start_waveform", """{"steps":null}""")]
    [Arguments("start_waveform", """{"steps":[null]}""")]
    [Arguments("start_waveform", """{"steps":[{"volts":1,"amps":0.1,"duration":"2"}]}""")]
    [Arguments("start_waveform", """{"steps":[{"volts":1,"amps":0.1,"extra":2,"duration":"00:00:01"}]}""")]
    [Arguments("start_waveform", """{"steps":[{"volts":1,"amps":0.1,"duration":"00:00:01"},{"volts":2,"amps":null,"duration":"00:00:01"}]}""")]
    [Arguments("start_waveform", """{"steps":[{"volts":1,"duration":"00:00:01"}]}""")]
    [Arguments("start_waveform", """{"steps":[{"volts":1,"amps":0.1,"duration":"00:00:01"},{"volts":32,"duration":"00:00:01"}]}""")]
    public async Task InvalidArgumentsNeverStartAnExchange(string name, string arguments)
    {
        await using var session = new McpSession(_ => throw new Exception(), () => throw new Exception(), null, true);
        await Assert.That((await Call(session, name, arguments)).IsError).IsTrue();
    }

    [Test]
    public async Task ControlVerifiesSetpointsAndSwitchesOffOwnedOutputAtExit()
    {
        var port = new ScriptedPort(_identity, "0.125", "1.5", "OFF", "ON", "OFF");
        await using (var session = new McpSession(_ => new Dc310s(port), () => [_first], null, true))
        {
            await Result(session, "set_current", """{"amps":0.125}""");
            await Result(session, "set_voltage", """{"volts":1.5}""");
            await Result(session, "set_output", """{"enabled":true}""");
        }
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "CURRent 0.125", "CURRent?", "VOLTage 1.500", "VOLTage?",
            "OUTPut?", "OUTPut 1", "OUTPut?", "OUTPut 0", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CannotSwitchDevicesWhileTheServerOwnsTheOutput()
    {
        var port = new ScriptedPort(_identity, "OFF", "ON", "OFF");
        await using var session = new McpSession(name => name == "COM3" ? new Dc310s(port) : throw new Exception(),
            () => [_first, _second], null, true);
        await Result(session, "select_device", """{"port":"COM3"}""");
        await Result(session, "set_output", """{"enabled":true}""");
        await Assert.That((await Call(session, "select_device", """{"port":"COM4"}""")).IsError).IsTrue();
    }

    [Test]
    public async Task UnconfirmedEnableOnlyAttemptsShutdownOnTheSameDevice()
    {
        var port = new ScriptedPort(_identity, "OFF", null);
        var replacement = new ScriptedPort("KIPRIM,DC310S,CHANGED,FV:V5.1.0");
        var ports = new Queue<ScriptedPort>([port, replacement]);
        var session = new McpSession(_ => new Dc310s(ports.Dequeue()), () => [_first], null, true);
        await Assert.That((await Call(session, "set_output", """{"enabled":true}""")).IsError).IsTrue();
        await Assert.That(() => session.DisposeAsync().AsTask()).ThrowsExactly<IOException>();
        await Assert.That(replacement.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task WaveformStartupReportsAProtectionErrorBeforeReturningSuccess()
    {
        var port = new ScriptedPort(_identity, "1", "10");
        await using (var session = new McpSession(_ => new Dc310s(port), () => [_first], null, true))
            await Assert.That((await Call(session, "start_waveform", _steps)).IsError).IsTrue();
        await Assert.That(port.Commands).IsEquivalentTo([
            "open", "*IDN?", "VOLTage:LIMit?", "CURRent:LIMit?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FailedWaveformStartupRetriesUnconfirmedShutdownOnDisconnect(bool checkStatus)
    {
        // The ON readback says OFF, then the first shutdown readback says ON.
        var port = new ScriptedPort(_identity, "32", "10.2", "OFF", "0.1", "1", "OFF", "ON");
        var retry = checkStatus
            ? new ScriptedPort(_identity, "1", "0.1", "32", "10.2", "1", "0.05", "0.05", "ON", "OFF")
            : new ScriptedPort(_identity, "OFF");
        var ports = new Queue<ScriptedPort>([port, retry]);
        await using (var session = new McpSession(name => name == "COM3" ? new Dc310s(ports.Dequeue()) : throw new Exception(),
            () => [_first, _second], null, true))
        {
            await Result(session, "select_device", """{"port":"COM3"}""");
            var failure = await Call(session, "start_waveform", _steps);
            await Assert.That(failure.IsError).IsTrue();
            await Assert.That(((TextContentBlock)failure.Content.Single()).Text).Contains("Could not confirm shutdown");
            if (checkStatus)
            {
                var status = await Result(session, "get_status");
                var waveform = status.GetProperty("waveform");
                await Assert.That(waveform.GetProperty("state").GetString()).IsEqualTo("failed");
                await Assert.That(waveform.GetProperty("error").GetString()).Contains("Could not confirm shutdown");
                await Assert.That(status.GetProperty("outputEnabled").GetBoolean()).IsTrue();
                await Assert.That((await Call(session, "select_device", """{"port":"COM4"}""")).IsError).IsTrue();
            }
        }
        await Assert.That(retry.Commands.TakeLast(3)).IsEquivalentTo(["OUTPut 0", "OUTPut?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisconnectRetriesFailedWaveformShutdownBeforeReportingTheStopError()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "OFF", "0.1", "1", "ON", "ON");
        var retry = new ScriptedPort(_identity, "OFF");
        var ports = new Queue<ScriptedPort>([port, retry]);
        var session = new McpSession(_ => new Dc310s(ports.Dequeue()), () => [_first], null, true);
        await Result(session, "start_waveform", _steps);

        var error = await Assert.That(() => session.DisposeAsync().AsTask()).ThrowsExactly<IOException>();
        await Assert.That(error!.InnerException).IsTypeOf<WaveformShutdownException>();
        await Assert.That(error.Message).Contains("Output is off after retry");
        await Assert.That(port.Commands.TakeLast(3)).IsEquivalentTo([
            "OUTPut 0", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
        await Assert.That(retry.Commands).IsEquivalentTo([
            "open", "*IDN?", "OUTPut 0", "OUTPut?", "dispose"
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DisconnectPreservesBothErrorsWithoutWritingToAReplacementSupply()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "OFF", "0.1", "1", "ON", "ON");
        var replacement = new ScriptedPort("KIPRIM,DC310S,CHANGED,FV:V5.1.0");
        var ports = new Queue<ScriptedPort>([port, replacement]);
        var session = new McpSession(_ => new Dc310s(ports.Dequeue()), () => [_first], null, true);
        await Result(session, "start_waveform", _steps);

        var error = await Assert.That(() => session.DisposeAsync().AsTask()).ThrowsExactly<IOException>();
        var errors = (AggregateException)error!.InnerException!;
        await Assert.That(errors.InnerExceptions[0]).IsTypeOf<WaveformShutdownException>();
        await Assert.That(errors.InnerExceptions[1].Message).Contains("changed");
        await Assert.That(replacement.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task FailedStopDoesNotReportSuccessAndTheOutputCanBeSwitchedOffAgain()
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "OFF", "0.1", "1", "ON", "ON");
        var retry = new ScriptedPort(_identity, "OFF");
        var ports = new Queue<ScriptedPort>([port, retry]);
        await using var session = new McpSession(_ => new Dc310s(ports.Dequeue()), () => [_first], null, true);
        await Result(session, "start_waveform", _steps);
        var failure = await Call(session, "stop_waveform");
        await Assert.That(failure.IsError).IsTrue();
        await Assert.That(((TextContentBlock)failure.Content.Single()).Text).Contains("Could not confirm shutdown");
        await Result(session, "set_output", """{"enabled":false}""");
        await Assert.That(retry.Commands).IsEquivalentTo(["open", "*IDN?", "OUTPut 0", "OUTPut?"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("stop_waveform")]
    [Arguments("set_output")]
    [Arguments(null)]
    public async Task PlaybackAllowsReadingsAndVerifiesShutdownOnStopOrDisconnect(string? stop)
    {
        var port = new ScriptedPort(_identity, "32", "10.2", "OFF", "0.1", "1", "ON", "1", "0.05", "0.05", "OFF");
        await using (var session = new McpSession(_ => new Dc310s(port), () => [_first], null, true))
        {
            var result = await Result(session, "start_waveform", _steps);
            await Assert.That(result.GetProperty("waveform").GetProperty("state").GetString()).IsEqualTo("running");
            await Assert.That((await Call(session, "start_waveform", _steps)).IsError).IsTrue();
            await Assert.That((await Call(session, "set_voltage", """{"volts":3}""")).IsError).IsTrue();
            await Result(session, "measure");
            if (stop is not null)
            {
                var stopped = await Result(session, stop, stop == "set_output" ? """{"enabled":false}""" : "{}");
                await Assert.That(stopped.GetProperty("outputEnabled").GetBoolean()).IsFalse();
            }
        }
        await Assert.That(port.Commands.TakeLast(3)).IsEquivalentTo(["OUTPut 0", "OUTPut?", "dispose"], CollectionOrdering.Matching);
    }

    private static Task<CallToolResult> Call(McpSession session, string name, string json = "{}") =>
        session.CallAsync(name, JsonNode.Parse(json)).AsTask();

    private static async Task<JsonElement> Result(McpSession session, string name, string json = "{}")
    {
        var result = await Call(session, name, json);
        var text = ((TextContentBlock)result.Content.Single()).Text;
        await Assert.That(result.IsError == true).IsFalse().Because(text);
        await Assert.That(text).IsEqualTo(result.StructuredContent!.Value.GetRawText());
        return result.StructuredContent!.Value;
    }
}
