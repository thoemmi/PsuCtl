using TUnit.Assertions.Enums;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class DiscoveryTests
{
    private static string Port(int number) => OperatingSystem.IsWindows() ? $"COM{number}"
        : OperatingSystem.IsMacOS() ? $"/dev/cu.usbserial-{number}" : $"/dev/ttyUSB{number}";

    [Test]
    public async Task DiscoveryIdentifiesEachCandidateOnceAndClosesItBeforeMovingOn()
    {
        var first = new ScriptedPort("KIPRIM,DC310S,ONE,FV:V5.1.0");
        var second = new ScriptedPort("KIPRIM,DC310S,TWO,FV:V5.1.1");
        var ports = new Dictionary<string, ScriptedPort> { [Port(1)] = first, [Port(2)] = second };
        var devices = Dc310s.Discover([Port(2), Port(1), Port(2)], name =>
        {
            if (name == Port(2) && !first.Commands.Contains("dispose"))
                throw new Exception("The first port was still open.");
            return ports[name];
        });

        await Assert.That(devices).IsEquivalentTo([
            new DiscoveredDevice(Port(1), new("KIPRIM", "DC310S", "ONE", "V5.1.0")),
            new DiscoveredDevice(Port(2), new("KIPRIM", "DC310S", "TWO", "V5.1.1"))
        ], CollectionOrdering.Matching);
        foreach (var port in ports.Values)
            await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DiscoverySkipsBusyDisconnectedSilentAndUnrelatedDevices()
    {
        var silent = new ScriptedPort((string?)null);
        var other = new ScriptedPort("OTHER,DC310S,ONE,FV:1");
        var supply = new ScriptedPort("KIPRIM,DC310S,TWO,FV:2");
        var devices = Dc310s.Discover(Enumerable.Range(1, 5).Select(Port), name =>
        {
            if (name == Port(1))
                throw new UnauthorizedAccessException();
            if (name == Port(2))
                throw new IOException();
            return name == Port(3) ? silent : name == Port(4) ? other : supply;
        });

        await Assert.That(devices.Select(d => d.Port)).IsEquivalentTo([Port(5)]);
        foreach (var port in new[] { silent, other, supply })
            await Assert.That(port.Commands).IsEquivalentTo(["open", "*IDN?", "dispose"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task DiscoverySkipsDialInAliasesAndUnrelatedPortNames()
    {
        string[] names = ["COM", "COMX", "LPT1", "/dev/tty.usbserial-1", "/dev/cu.Bluetooth-Incoming-Port",
            "/dev/cu.debug-console", "/dev/ttyS0", "/dev/pts/1"];
        var devices = Dc310s.Discover(names, name => throw new Exception($"Unexpected probe: {name}"));
        await Assert.That(devices).IsEmpty();
    }
}
