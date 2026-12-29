using System.Text;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class ScpiLineBufferTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(2);

    [Test]
    [Arguments(256)]
    [Arguments(257)]
    [Arguments(1025)]
    [Arguments(32 * 1024)]
    public async Task ReadsFragmentedRepliesAcrossBufferBoundaries(int lineBytes)
    {
        var buffer = new ScpiLineBuffer();
        var reply = new string('A', lineBytes - 2) + "\r";
        using var stream = new ReplyStream(reply + "\n", 37);
        var actual = buffer.ReadLine(stream, _timeout).ToString();
        await Assert.That(actual).IsEqualTo(reply);

        using var next = new ReplyStream("ON\n");
        await Assert.That(buffer.ReadLine(next, _timeout).ToString()).IsEqualTo("ON");
    }

    [Test]
    public async Task ExpiredTimeoutStopsBeforeReading()
    {
        var buffer = new ScpiLineBuffer();
        using var stream = new ReplyStream("ON\n");
        await Assert.That(() => { buffer.ReadLine(stream, TimeSpan.Zero); }).Throws<TimeoutException>();
        await Assert.That(stream.Position).IsEqualTo(0L);
    }

    [Test]
    public async Task RejectsAnOversizedReplyInsteadOfReturningAPartialLine()
    {
        var buffer = new ScpiLineBuffer();
        using var stream = new ReplyStream(new string('A', 32 * 1024) + "\n");
        await Assert.That(() => { buffer.ReadLine(stream, _timeout); }).Throws<InvalidDataException>();
    }

    [Test]
    public async Task RejectsExtraDataInTheSameRead()
    {
        var buffer = new ScpiLineBuffer();
        using var stream = new ReplyStream("ON\r\nOFF\r\n");
        await Assert.That(() => { buffer.ReadLine(stream, _timeout); }).Throws<InvalidDataException>();
    }

    [Test]
    public async Task RejectsAnUnterminatedReplyOnDisconnect()
    {
        var buffer = new ScpiLineBuffer();
        using var stream = new ReplyStream("OFF");
        await Assert.That(() => { buffer.ReadLine(stream, _timeout); }).Throws<EndOfStreamException>();
    }

    [Test]
    public async Task WritesExactlyOneTerminatorEvenWhenTheCommandFillsTheBuffer()
    {
        var buffer = new ScpiLineBuffer();
        using var stream = new MemoryStream();
        var command = new string('A', 256);
        buffer.WriteLine(stream, command);
        buffer.WriteLine(stream, "OUTPut?");
        await Assert.That(Encoding.ASCII.GetString(stream.ToArray())).IsEqualTo(command + "\nOUTPut?\n");
    }

    [Test]
    public async Task RejectsAnOversizedCommandBeforeWriting()
    {
        var buffer = new ScpiLineBuffer();
        using var stream = new MemoryStream();
        var command = new string('A', 32 * 1024);
        await Assert.That(() => buffer.WriteLine(stream, command)).Throws<InvalidDataException>();
        await Assert.That(stream.Length).IsEqualTo(0L);
    }

    private sealed class ReplyStream(string reply, int chunkSize = int.MaxValue)
        : MemoryStream(Encoding.ASCII.GetBytes(reply))
    {
        public override int ReadTimeout { get; set; }

        public override int Read(byte[] buffer, int offset, int count) =>
            base.Read(buffer, offset, Math.Min(count, chunkSize));
    }
}
