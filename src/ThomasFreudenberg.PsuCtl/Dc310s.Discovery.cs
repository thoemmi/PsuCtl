using System.IO.Ports;

namespace ThomasFreudenberg.PsuCtl;

/// <summary>A DC310S identified on a serial port during discovery.</summary>
public sealed record DiscoveredDevice(string Port, DeviceIdentity Identity);

public sealed partial class Dc310s
{
    /// <summary>Finds reachable Kiprim DC310S power supplies without changing their settings or output.</summary>
    /// <remarks>
    /// Sends <c>*IDN?</c> to Windows COM ports or common USB serial ports on macOS and Linux.
    /// Skips busy, unresponsive and unrecognized devices. Each port is closed before returning.
    /// Use <see cref="Open"/> with a known port to avoid probing other devices.
    /// </remarks>
    public static IReadOnlyList<DiscoveredDevice> Discover() =>
        Discover(SerialPort.GetPortNames(), static name => new ScpiPort(name, TimeSpan.FromMilliseconds(500)));

    internal static IReadOnlyList<DiscoveredDevice> Discover(IEnumerable<string> names, Func<string, IScpiPort> createPort)
    {
        var devices = new List<DiscoveredDevice>();
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var name in names.Where(IsCandidate).Distinct(comparer).Order(comparer))
        {
            try
            {
                using var supply = new Dc310s(createPort(name));
                devices.Add(new DiscoveredDevice(name, supply.Identity));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException
                or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                // A port can disappear, be in use or belong to an unrelated device.
            }
        }

        return devices;
    }

    private static bool IsCandidate(string name)
    {
        if (OperatingSystem.IsWindows())
            return name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) && name.Length > 3 &&
                !name.AsSpan(3).ContainsAnyExceptInRange('0', '9');

        // macOS exposes both tty and cu aliases for each adapter. Only probe the call-out port.
        if (OperatingSystem.IsMacOS())
            return name.StartsWith("/dev/cu.usb", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("/dev/cu.wch", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("/dev/cu.SLAB_USB", StringComparison.OrdinalIgnoreCase);

        return name.StartsWith("/dev/ttyUSB", StringComparison.Ordinal)
            || name.StartsWith("/dev/ttyACM", StringComparison.Ordinal)
            || name.StartsWith("/dev/ttyXRUSB", StringComparison.Ordinal);
    }
}
