using System.IO.Ports;
using System.Text;

namespace ThomasFreudenberg.PsuCtl;

internal interface IScpiPort : IDisposable
{
    void Open();
    void Close();
    void WriteLine(string command);
    string ReadLine();
}

internal sealed class ScpiPort(string portName) : IScpiPort
{
    private readonly SerialPort _port = new(portName, 115200, Parity.None, 8, StopBits.One)
    {
        Handshake = Handshake.None,
        Encoding = Encoding.ASCII,
        NewLine = "\n",
        ReadTimeout = 2000,
        WriteTimeout = 2000
    };

    public void Open()
    {
        _port.Open();
        _port.DiscardInBuffer();
    }

    public void Close() => _port.Close();
    public void WriteLine(string command) => _port.WriteLine(command);
    public string ReadLine() => _port.ReadLine();
    public void Dispose() => _port.Dispose();
}
