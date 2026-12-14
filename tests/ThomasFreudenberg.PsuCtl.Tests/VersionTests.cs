using System.Reflection;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class VersionTests
{
    [Test]
    public async Task LibraryUsesGitVersionWithoutAppendingTheCommitTwice()
    {
        var library = typeof(Dc310s).Assembly;
        var version = library.GetCustomAttribute<AssemblyInformationalVersionAttribute>();

        await Assert.That(version?.InformationalVersion).IsEqualTo(GitVersionInformation.InformationalVersion);
    }
}
