namespace ThomasFreudenberg.PsuCtl.Tests;

internal sealed class ScriptedPort(params string?[] replies) : IScpiPort
{
    private readonly Queue<string?> _replies = new(replies);
    public List<string> Commands { get; } = [];
    public Action<string>? CommandWritten { get; init; }

    public void Open() => Commands.Add("open");
    public void Close() => Commands.Add("close");
    public void WriteLine(ReadOnlySpan<char> command)
    {
        var text = command.ToString();
        Commands.Add(text);
        CommandWritten?.Invoke(text);
    }

    public ReadOnlySpan<char> ReadLine() => _replies.Dequeue() ?? throw new TimeoutException();
    public void Dispose() => Commands.Add("dispose");
}
