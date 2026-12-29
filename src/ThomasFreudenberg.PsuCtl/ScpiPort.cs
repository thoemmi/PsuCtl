using System.Diagnostics;
using System.IO.Ports;
using System.Text;

namespace ThomasFreudenberg.PsuCtl;

internal interface IScpiPort : IDisposable
{
    void Open();
    void Close();
    void WriteLine(ReadOnlySpan<char> command);

    // The returned span is valid until the next port operation.
    ReadOnlySpan<char> ReadLine();
}

internal sealed class ScpiPort(string portName, TimeSpan timeout) : IScpiPort
{
    private readonly ScpiLineBuffer _buffer = new();
    private readonly SerialPort _port = new(portName, 115200, Parity.None, 8, StopBits.One)
    {
        Handshake = Handshake.None,
        ReadTimeout = (int)timeout.TotalMilliseconds,
        WriteTimeout = (int)timeout.TotalMilliseconds
    };

    public void Open()
    {
        _port.Open();
        _port.DiscardInBuffer();
    }

    public void Close() => _port.Close();
    public void WriteLine(ReadOnlySpan<char> command) => _buffer.WriteLine(_port.BaseStream, command);
    public ReadOnlySpan<char> ReadLine() => _buffer.ReadLine(_port.BaseStream, timeout);
    public void Dispose() => _port.Dispose();
}

internal sealed class ScpiLineBuffer
{
    private const int _initialCapacity = 256;
    // Bound malformed lines including their terminator. At 115200 baud (8N1),
    // only 23,040 bytes can arrive on the wire during the two-second timeout.
    private const int _maxLineBytes = 32 * 1024;
    private byte[] _bytes = new byte[_initialCapacity];
    private char[] _reply = new char[_initialCapacity];

    public void WriteLine(Stream stream, ReadOnlySpan<char> command)
    {
        EnsureCapacity(command.Length + 1);
        var length = Encoding.ASCII.GetBytes(command, _bytes);
        _bytes[length] = (byte)'\n';
        stream.Write(_bytes, 0, length + 1);
    }

    public ReadOnlySpan<char> ReadLine(Stream stream, TimeSpan timeout)
    {
        // Keep one timeout for the entire reply, including fragmented lines.
        var start = Stopwatch.GetTimestamp();
        var length = 0;
        while (true)
        {
            EnsureCapacity(length + 1);
            var remaining = timeout - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero)
                throw new TimeoutException();
            var milliseconds = (int)Math.Ceiling(remaining.TotalMilliseconds);
            if (stream.ReadTimeout != milliseconds)
                stream.ReadTimeout = milliseconds;

            var count = stream.Read(_bytes, length, _bytes.Length - length);
            if (count == 0)
                throw new EndOfStreamException("The serial port closed during a SCPI response.");

            var newline = _bytes.AsSpan(length, count).IndexOf((byte)'\n');
            length += count;
            if (newline < 0)
                continue;

            // Only one query is outstanding. Do not reuse unsolicited data as a later reply.
            if (newline != count - 1)
                throw new InvalidDataException("Unexpected data after the SCPI response.");

            if (_reply.Length < length - 1)
                _reply = new char[_bytes.Length];
            var chars = Encoding.ASCII.GetChars(_bytes.AsSpan(0, length - 1), _reply);
            return _reply.AsSpan(0, chars);
        }
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _bytes.Length)
            return;
        if (required > _maxLineBytes)
            throw new InvalidDataException($"The SCPI line exceeds {_maxLineBytes} bytes including the line ending.");

        var capacity = _bytes.Length;
        while (capacity < required)
            capacity *= 2;
        Array.Resize(ref _bytes, capacity);
    }
}
