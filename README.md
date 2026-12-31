# <img src="assets/psuctl.svg" width="64" height="64" align="middle" alt=""> PsuCtl

PsuCtl is a .NET library and command-line tool for programmable bench power supplies.
Both communicate with the Kiprim DC310S over USB serial.

[![CI on main](https://github.com/thoemmi/PsuCtl/actions/workflows/ci.yml/badge.svg?branch=main&event=push)](https://github.com/thoemmi/PsuCtl/actions/workflows/ci.yml?query=branch%3Amain+event%3Apush)
[![Latest stable CLI release](https://img.shields.io/github/v/release/thoemmi/PsuCtl?label=CLI)](https://github.com/thoemmi/PsuCtl/releases/latest)
[![NuGet package](https://img.shields.io/nuget/v/ThomasFreudenberg.PsuCtl.svg?label=NuGet)](https://www.nuget.org/packages/ThomasFreudenberg.PsuCtl/)
[![MIT license](https://img.shields.io/github/license/thoemmi/PsuCtl?label=License&color=yellow)](https://github.com/thoemmi/PsuCtl/blob/main/LICENSE)

## Command line

### WinGet (Windows)

Once the first stable release is available in the WinGet catalog, install
or update `psuctl` on x64 and ARM64 with these commands.

```powershell
winget install --id ThomasFreudenberg.PsuCtl --exact
psuctl --version
winget upgrade --id ThomasFreudenberg.PsuCtl --exact
```

### Homebrew (macOS and Linux)

The [Homebrew tap](https://github.com/thoemmi/homebrew-tap) provides
prebuilt packages (bottles) for Apple silicon, Intel Macs, Linux ARM64 and
Linux x64. Bottles run without the .NET SDK.

For stable releases, use `psuctl`.

```sh
brew install thoemmi/tap/psuctl
psuctl --version
brew upgrade psuctl
```

To try public previews, install `psuctl-preview`. It also receives every
stable release. Both commands can be installed side by side.

```sh
brew install thoemmi/tap/psuctl-preview
psuctl-preview --version
brew upgrade psuctl-preview
```

Each command becomes available with its first release. Use `psuctl-preview`
in place of `psuctl` in the examples below to run the preview channel.

### Prebuilt archives

Download the archive for your system from [GitHub Releases](https://github.com/thoemmi/PsuCtl/releases).
The native CLI runs without a separate .NET installation.

On macOS, we recommend [Homebrew](#homebrew-macos-and-linux). Gatekeeper
may block the downloaded `psuctl` executable because it lacks a Developer ID
signature and Apple notarization.

| Platform | x64 | ARM64 |
| --- | --- | --- |
| Windows | `win-x64.zip` | `win-arm64.zip` |
| macOS | `osx-x64.tar.gz` (Intel) | `osx-arm64.tar.gz` (Apple silicon) |
| Linux (glibc and ICU) | `linux-x64.tar.gz` | `linux-arm64.tar.gz` |

Each filename starts with the tool and release tag, for example
`psuctl-v0.1-linux-arm64.tar.gz`.

Extract the archive into its own directory and add that directory to your
`PATH`. Keep `libSystem.IO.Ports.Native.dylib` (macOS) or
`libSystem.IO.Ports.Native.so` (Linux) next to `psuctl`.
Run `psuctl --version` to check the installation.

### Usage

Connect the rear USB port. If exactly one DC310S responds, you can omit
the port from every command.

```sh
psuctl devices
psuctl status
psuctl measure
```

`psuctl devices` lists each responding DC310S with its port and serial number.
Discovery sends `*IDN?` to Windows COM ports or common USB serial ports on
macOS and Linux. `psuctl ports` lists ports without opening them.

Use `--port` or `-p` to skip discovery and select a specific supply. This
replaces the positional port argument from v0.2.

```sh
psuctl status --port COM3
psuctl set-voltage 3.30 -p /dev/ttyUSB0
```

`status` shows the device identity, output state, setpoints, measured values
and protection limits. `measure` reads voltage, current and power once.
Both commands leave the output and setpoints unchanged.

The CLI omits colors when you redirect output or set `NO_COLOR=1`.

| Command | Effect |
| --- | --- |
| `psuctl set-voltage 3.30` | Set the voltage to 3.30 V |
| `psuctl set-current 0.125` | Set the current limit to 125 mA |
| `psuctl output on` | Enable the output with the existing setpoints |
| `psuctl output off` | Disable the output |

Use your system's decimal separator, for example `3,30` on a German system.
Omit thousands separators. **Changes take effect immediately when the output
is on.** Each command verifies the write by reading the setting back.
If verification fails, check the device before retrying.

Run `psuctl --help` or `psuctl set-voltage --help` for details. The CLI
returns `0` on success, `1` for device or communication errors and `2` for
invalid arguments. Diagnostics go to standard error.

### Waveforms

Save the [example](https://github.com/thoemmi/PsuCtl/blob/main/examples/waveform.json)
as `waveform.json`. It steps from 1 V to 2 V and back with a 50 mA current limit.
**Playback turns the output on.** By default, it turns off after the last step.
Press Ctrl+C to stop early.

```sh
psuctl waveform waveform.json
```

### MCP server

Configure your MCP client to launch `psuctl mcp` over standard input and
output. By default, the server can only list and select devices, read
status and take measurements.

```json
{
  "mcpServers": {
    "psuctl": { "command": "psuctl", "args": ["mcp"] }
  }
}
```

One DC310S is selected automatically. For multiple supplies, use
`list_devices` and `select_device`, or pin the session with `--port COM3`.

Use `measure` for one reading or call `measure_series` with
`{"count": 20, "intervalMs": 500}` to record voltage, current, power and
setpoint changes. Clients can request progress updates and cancel the
recording. Use each sample's `elapsedMs` for the actual timing.

**Only add `--allow-control` for a trusted client.** This allows the client
to change setpoints, switch the output and start or stop waveforms.
`start_waveform` takes the [example array](examples/waveform.json) as
`steps`. Use `get_status` to check playback. On normal disconnect, the
server stops playback and switches off any output it turned on.

## .NET library

Install the library in a .NET 10 or later project. Add `--prerelease` to
include preview versions.

```sh
dotnet package add ThomasFreudenberg.PsuCtl
```

`Dc310s.Discover()` returns the port and identity of each responding DC310S.
If you already know the port, open it directly with `Dc310s.Open("COM3")`.

```csharp
using ThomasFreudenberg.PsuCtl;

var devices = Dc310s.Discover();
if (devices.Count != 1)
{
    Console.Error.WriteLine($"Expected one DC310S, found {devices.Count}.");
    return;
}

using var supply = Dc310s.Open(devices[0].Port);
var settings = supply.ReadSettings();
var measured = supply.ReadMeasurements();
Console.WriteLine($"{supply.Identity.Model} ({supply.Identity.Firmware})");
Console.WriteLine($"Output enabled: {supply.ReadOutputEnabled()}");
Console.WriteLine($"Set: {settings.VoltageSetpoint} V, {settings.CurrentSetpoint} A");
Console.WriteLine($"Measured: {measured.Volts} V, {measured.Amps} A, {measured.Watts} W");
```

`Open` checks the manufacturer and model with `*IDN?`. Measurements are read
sequentially. `ReadSettings()` also returns the overvoltage and overcurrent
protection thresholds.

### Control the output

- `SetVoltage(decimal volts)` accepts 0 to 30 V in steps of 0.01 V.
- `SetCurrent(decimal amps)` accepts 0 to 10 A in steps of 0.001 A.
- `SetOutputEnabled(bool enabled)` switches the output on or off.

Each write reads back the setting. Changes take effect immediately when the
output is on. Disposing an idle connection leaves the output unchanged.
If a write fails, the device may already have applied it. Check the output
at the device before proceeding. Reopen the connection after a communication
error or timeout.

See the library examples for [measurement series](https://github.com/thoemmi/PsuCtl/blob/main/src/ThomasFreudenberg.PsuCtl/README.md#measurement-series)
and [waveforms](https://github.com/thoemmi/PsuCtl/blob/main/src/ThomasFreudenberg.PsuCtl/README.md#waveforms).

## Build and run

Use the .NET 11 SDK and a full Git clone so GitVersion can read the tags
and commit history.

```sh
dotnet build
dotnet test
dotnet run --project src/ThomasFreudenberg.PsuCtl.Cli -- --help
dotnet run --project src/ThomasFreudenberg.PsuCtl.Cli -- ports
```

The library targets .NET 10 and the CLI targets .NET 11.
To build a native executable for your platform, install the
[Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/)
and run the following command.

```sh
dotnet publish src/ThomasFreudenberg.PsuCtl.Cli -c Release
```

On macOS, if the Homebrew .NET SDK cannot find OpenSSL during linking, run
`export LIBRARY_PATH="$(brew --prefix)/lib${LIBRARY_PATH:+:$LIBRARY_PATH}"` before publishing.

## Contributing

You can contribute without owning a power supply. The [contributing guide][contributing]
explains how to run tests, report bugs and suggest features.
Please follow the [code of conduct][conduct] and [report security concerns privately][security].

## License

PsuCtl is licensed under the [MIT License](https://github.com/thoemmi/PsuCtl/blob/main/LICENSE).
See the [third-party notices](THIRD-PARTY-NOTICES.txt) for software included in the native CLI.

[contributing]: https://github.com/thoemmi/PsuCtl/blob/main/CONTRIBUTING.md
[conduct]: https://github.com/thoemmi/PsuCtl/blob/main/CODE_OF_CONDUCT.md
[security]: https://github.com/thoemmi/PsuCtl/blob/main/SECURITY.md
