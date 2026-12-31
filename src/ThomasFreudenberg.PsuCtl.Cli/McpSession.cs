using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ThomasFreudenberg.PsuCtl.Cli;

internal sealed class McpSession : IAsyncDisposable
{
    private readonly Func<string, Dc310s> _open;
    private readonly Func<IReadOnlyList<DiscoveredDevice>> _discover;
    private readonly string? _port;
    private readonly bool _allowControl;
    private readonly McpTools _tools;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disconnect = new();
    private IReadOnlyList<DiscoveredDevice> _devices = [];
    private DiscoveredDevice? _selected;
    private Dc310s? _supply;
    private Task? _playback;
    private CancellationTokenSource? _stopPlayback;
    private CancellationTokenSource? _stopSeries;
    private string? _playbackError;
    private bool _ownsOutput;

    public McpSession(Func<string, Dc310s> open, Func<IReadOnlyList<DiscoveredDevice>> discover,
        string? port, bool allowControl)
    {
        _open = open;
        _discover = discover;
        _port = port;
        _allowControl = allowControl;
        _tools = new McpTools(allowControl);

        var json = CliJson.Default;
        _tools.Add("list_devices", "List detected Kiprim DC310S supplies, their identities and the selected port.",
            json.NoArguments, json.DeviceListResult, _ => ListDevices());
        _tools.Add("select_device", "Select a listed supply for this session without changing its output.",
            json.SelectDeviceArguments, json.SelectionResult, args => SelectDevice(args.Port));
        _tools.Add("get_status", "Read identity, output state, setpoints, protection limits, measurements and waveform state.",
            json.NoArguments, json.StatusResult, _ => ReadStatus());
        _tools.Add("measure", "Read voltage (V), current (A) and power (W) once.",
            json.NoArguments, json.MeasurementResult, _ => Measure());
        _tools.AddAsync("measure_series", "Record voltage (V), current (A), power (W) and setpoint changes. " +
            "intervalMs is the requested spacing. Use elapsedMs for actual timing. " +
            "command marks a verified write, observed marks the first read of a change.",
            json.MeasureSeriesArguments, json.SeriesResult, MeasureSeriesAsync);
        _tools.Add("set_voltage", "Set and verify the voltage in volts. Takes effect immediately if output is on.",
            json.VoltageSetpoint, json.VoltageSetpoint, SetVoltage, control: true);
        _tools.Add("set_current", "Set and verify the current limit in amperes. Takes effect immediately if output is on.",
            json.CurrentLimit, json.CurrentLimit, SetCurrent, control: true);
        _tools.AddAsync("set_output", "Switch the electrical output on or off. Switching off also stops playback.",
            json.SetOutputArguments, json.OutputResult, (args, _) => SetOutputAsync(args.Enabled), control: true);
        _tools.AddAsync("start_waveform", "Start playback and enable the output. The first step needs both setpoints. " +
            "Later steps can omit one. Check get_status for progress. Output turns off at the end.",
            json.StartWaveformArguments, json.StartWaveformResult, (args, _) => StartWaveformAsync(args.Steps), control: true);
        _tools.AddAsync("stop_waveform", "Stop the active waveform and wait for confirmation that the output is off.",
            json.NoArguments, json.OutputResult, (_, _) => StopWaveformAsync(), control: true);
    }

    public async Task RunAsync(CancellationToken cancellationToken, ITransport? transport = null)
    {
        var options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = "psuctl", Version = GitVersionInformation.InformationalVersion.Split('+')[0] },
            ServerInstructions = "A single DC310S is selected automatically. If several are listed, ask which to select. " +
                (_allowControl ? "Control tools can energize the output." : "This session is read-only."),
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = _tools.Definitions }),
                // Bind the entire arguments object once, without reassembling the SDK's dictionary of JsonElements.
                CallToolHandler = (context, token) => CallAsync(context.Params?.Name ??
                    throw new McpProtocolException("Missing tool parameters.", McpErrorCode.InvalidParams),
                    context.JsonRpcRequest.Params?["arguments"], token,
                    context.Params.ProgressToken is { } progressToken
                        ? (done, total, ct) => context.Server.NotifyProgressAsync(progressToken,
                            new ProgressNotificationValue { Progress = done, Total = total }, cancellationToken: ct)
                        : null)
            }
        };

        await using var connection = transport ?? new StdioServerTransport(options);
        await using var server = McpServer.Create(connection, options);
        try
        {
            // The SDK waits for in-flight calls on EOF. Cancel long sampling delays before it drains them.
            var running = server.RunAsync(cancellationToken);
            await Task.WhenAny(running, connection.MessageReader.Completion);
            _disconnect.Cancel();
            await running;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller disposes the session on both Ctrl+C and end of input.
        }
    }

    internal async ValueTask<CallToolResult> CallAsync(string name, JsonNode? arguments, CancellationToken token = default,
        Func<int, int, CancellationToken, Task>? reportProgress = null)
    {
        // Serialize selection and device operations, but never hold the gate during a waveform hold.
        await _gate.WaitAsync(token);
        try
        {
            _disconnect.Token.ThrowIfCancellationRequested();
            ObservePlaybackFailure();
            token.ThrowIfCancellationRequested();
            var json = await _tools.InvokeAsync(name, arguments, new ToolCall(token, reportProgress));
            return new CallToolResult
            {
                Content = [new TextContentBlock { Text = json.GetRawText() }],
                StructuredContent = json
            };
        }
        catch (Exception ex) when (PowerSupplyCli.IsDeviceError(ex) || ex is JsonException)
        {
            if (name is not ("list_devices" or "select_device" or "measure_series") && IsConnectionError(ex))
            {
                _stopSeries?.Cancel();
                _supply?.Dispose();
                _supply = null;
            }

            var message = ex.Message;
            if (name is "set_voltage" or "set_current" or "set_output" && ex is not (ArgumentException or JsonException))
                message += " Check the settings and output on the device before retrying.";
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = message }] };
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsConnectionError(Exception ex) =>
        ex is IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException;

    private DeviceListResult ListDevices()
    {
        Refresh();
        return new DeviceListResult(_devices, _selected is not null && _devices.Contains(_selected) ? _selected.Port : null);
    }

    private SelectionResult SelectDevice(string requested)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requested);
        if (_devices.Count == 0)
            Refresh();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var candidate = _devices.FirstOrDefault(d => d.Port.Equals(requested, comparison))
            ?? throw new ArgumentException("Unknown port. Choose a device returned by list_devices.");
        if (candidate == _selected)
        {
            GetDevice();
            return new SelectionResult(candidate.Port);
        }
        if (_stopSeries is not null)
            throw new InvalidOperationException("Finish or cancel the measurement series before changing devices.");
        if (_ownsOutput || _playback is { IsCompletedSuccessfully: false, IsCanceled: false })
            throw new InvalidOperationException("Switch off the output or stop the waveform before changing devices.");

        var next = OpenVerified(candidate.Port, candidate.Identity);
        _supply?.Dispose();
        _supply = next;
        _selected = candidate;
        _playback = null;
        _playbackError = null;
        return new SelectionResult(candidate.Port);
    }

    private StatusResult ReadStatus()
    {
        var supply = GetDevice();
        return new StatusResult(_selected!.Port, supply.Identity, supply.ReadSettings(), supply.ReadMeasurements(),
            GetWaveformStatus(), supply.ReadOutputEnabled());
    }

    private MeasurementResult Measure()
    {
        var readings = GetDevice().ReadMeasurements();
        return new MeasurementResult(_selected!.Port, readings.Volts, readings.Amps, readings.Watts);
    }

    private async ValueTask<SeriesResult> MeasureSeriesAsync(MeasureSeriesArguments args, ToolCall call)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(args.Count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(args.Count, MeasureSeriesArguments._maxCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(args.IntervalMs, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(args.IntervalMs, MeasureSeriesArguments._maxIntervalMs);
        if (_stopSeries is not null)
            throw new InvalidOperationException("A measurement series is already running.");

        var supply = GetDevice();
        var port = _selected!.Port;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(call.Token, _disconnect.Token);
        _stopSeries = stop;
        // Pin this connection, but let other tools stop playback or switch off between samples.
        _gate.Release();
        var failed = false;
        try
        {
            var samples = new SeriesSample[args.Count];
            var changes = new List<SeriesChange>();
            SeriesSetpoints initial = default;
            var completed = 0;
            var lastProgress = TimeSpan.Zero;
            var interval = TimeSpan.FromMilliseconds(args.IntervalMs);
            await foreach (var sample in supply.MeasureSeriesAsync(args.Count, interval, stop.Token))
            {
                if (completed == 0)
                    initial = new SeriesSetpoints(sample.VoltageSetpoint, sample.CurrentSetpoint);
                samples[completed++] = new SeriesSample(sample.Utc, sample.Elapsed.TotalMilliseconds,
                    sample.Volts, sample.Amps, sample.Watts);
                foreach (var change in sample.SetpointChanges)
                    changes.Add(new SeriesChange(sample.Utc - sample.Elapsed + change.Elapsed,
                        change.Elapsed.TotalMilliseconds, change.Quantity, change.From, change.To, change.Timing));

                if (call.ReportProgress is not null && (completed == 1 || completed == args.Count ||
                    sample.Elapsed - lastProgress >= TimeSpan.FromMilliseconds(250)))
                {
                    try
                    {
                        await call.ReportProgress(completed, args.Count, stop.Token);
                    }
                    catch (Exception ex) when (IsConnectionError(ex))
                    {
                        // A broken MCP transport does not invalidate the serial connection.
                        throw new InvalidOperationException("Could not report measurement progress.", ex);
                    }
                    lastProgress = sample.Elapsed;
                }
            }
            return new SeriesResult(port, initial, samples, changes);
        }
        catch (Exception ex) when (IsConnectionError(ex))
        {
            failed = true;
            throw;
        }
        finally
        {
            await _gate.WaitAsync();
            _stopSeries = null;
            if (failed && _supply == supply)
            {
                supply.Dispose();
                _supply = null;
            }
        }
    }

    private VoltageSetpoint SetVoltage(VoltageSetpoint voltage)
    {
        GetDevice().SetVoltage(voltage.Volts);
        return voltage;
    }

    private CurrentLimit SetCurrent(CurrentLimit current)
    {
        GetDevice().SetCurrent(current.Amps);
        return current;
    }

    private async ValueTask<OutputResult> SetOutputAsync(bool enabled)
    {
        if (_playback is { IsCompleted: false } running)
        {
            if (enabled)
                throw new InvalidOperationException("A waveform is already running.");
            return await StopWaveformAsync(running);
        }
        SetOutput(enabled);
        return new OutputResult(enabled);
    }

    private void SetOutput(bool enabled)
    {
        var device = GetDevice();
        // An ON write can succeed even if the verification times out.
        if (enabled && !device.ReadOutputEnabled())
            _ownsOutput = true;
        device.SetOutputEnabled(enabled);
        if (!enabled)
            _ownsOutput = false;
    }

    private async ValueTask<StartWaveformResult> StartWaveformAsync(WaveformStepInput[] input)
    {
        if (_playback is { IsCompleted: false })
            throw new InvalidOperationException("A waveform is already running.");
        var steps = WaveformFile.Parse(input);
        var supply = GetDevice();
        _stopPlayback?.Dispose();
        _stopPlayback = new CancellationTokenSource();
        var playback = supply.PlayWaveformAsync(steps, cancellationToken: _stopPlayback.Token);
        _playback = playback;
        _playbackError = null;
        // The first step can enable the output and fail before the first delay.
        if (playback.IsCompleted)
        {
            ObservePlaybackFailure();
            await playback;
        }
        _ownsOutput = false;
        return new StartWaveformResult(steps.Length, GetWaveformStatus());
    }

    private void ObservePlaybackFailure()
    {
        if (_playback is not { IsFaulted: true } failed)
            return;

        var error = failed.Exception!.InnerException!;
        _playbackError = error.Message;
        _playback = null;
        // A rejected start must not claim an output that was already on.
        if (error is WaveformShutdownException)
            _ownsOutput = true;

        // A failed exchange can close the connection. Recheck the identity on the next open.
        _stopSeries?.Cancel();
        _supply?.Dispose();
        _supply = null;
    }

    private WaveformStatus GetWaveformStatus() => new(_playback switch
    {
        null => _playbackError is null ? "idle" : "failed",
        { IsFaulted: true } => "failed",
        { IsCanceled: true } => "stopped",
        { IsCompletedSuccessfully: true } => "complete",
        _ => "running"
    }, _playback?.Exception?.InnerException?.Message ?? _playbackError);

    private ValueTask<OutputResult> StopWaveformAsync() =>
        _playback is { IsCompleted: false } active
            ? StopWaveformAsync(active)
            : throw new InvalidOperationException(_playbackError ?? "No waveform is running.");

    private async ValueTask<OutputResult> StopWaveformAsync(Task playback)
    {
        // The task completes only after the library has attempted and verified shutdown.
        _stopPlayback!.Cancel();
        try
        {
            await playback;
        }
        catch (OperationCanceledException) when (playback.IsCanceled) { }
        return new OutputResult(false, GetWaveformStatus());
    }

    private void Refresh()
    {
        if (_port is not null)
        {
            GetDevice();
            _devices = [_selected!];
            return;
        }

        _devices = _discover();
        // Discovery skips busy ports, including our own open connection.
        if (_supply is not null && _selected is not null && !_devices.Any(d => d.Port == _selected.Port))
            _devices = [_selected, .. _devices];
        if (_selected is null && _devices is [var only])
            _selected = only;
    }

    private Dc310s GetDevice()
    {
        if (_supply is not null)
            return _supply;

        if (_selected is null && _port is null)
        {
            // Once several devices have been listed, a temporary disconnect must not choose one for the user.
            if (_devices.Count == 0)
                Refresh();
            if (_selected is null)
                throw new InvalidOperationException(_devices.Count == 0 ? "No DC310S found." :
                    "Multiple DC310S devices found. Use list_devices and select_device first.");
        }

        var name = _selected?.Port ?? _port!;
        _supply = OpenVerified(name, _selected?.Identity);
        _selected ??= new DiscoveredDevice(name, _supply.Identity);
        return _supply;
    }

    private Dc310s OpenVerified(string name, DeviceIdentity? expected)
    {
        var supply = _open(name);
        if (expected is not null && supply.Identity != expected)
        {
            supply.Dispose();
            throw new IOException($"The device on '{name}' changed. Check the selection before continuing.");
        }
        return supply;
    }

    private void ShutDownOwnedOutput()
    {
        ObservePlaybackFailure();
        if (_ownsOutput)
            SetOutput(false);
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _disconnect.Cancel();
            if (_playback is { IsCompleted: false } active)
                await StopWaveformAsync(active);
            ShutDownOwnedOutput();
        }
        catch (WaveformShutdownException stopError)
        {
            // On disconnect there is no subsequent tool call to observe the failed stop.
            try
            {
                ShutDownOwnedOutput();
            }
            catch (Exception retryError) when (PowerSupplyCli.IsDeviceError(retryError))
            {
                throw new IOException($"Could not confirm shutdown after retry. {retryError.Message}",
                    new AggregateException(stopError, retryError));
            }
            throw new IOException("Could not confirm shutdown on the first attempt. Output is off after retry.", stopError);
        }
        finally
        {
            _stopPlayback?.Dispose();
            _disconnect.Dispose();
            _supply?.Dispose();
            // A canceled series must still be able to finish its cleanup.
            _gate.Release();
        }
    }
}
