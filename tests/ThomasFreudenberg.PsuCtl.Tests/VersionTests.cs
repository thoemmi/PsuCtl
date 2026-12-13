using System.Reflection;

namespace ThomasFreudenberg.PsuCtl.Tests;

public sealed class VersionTests
{
    [Test]
    public async Task LibraryUsesGitVersionWithoutAppendingTheCommitTwice()
    {
        var library = System.Reflection.Assembly.Load("ThomasFreudenberg.PsuCtl");
        var version = library.GetCustomAttribute<AssemblyInformationalVersionAttribute>();

        await Assert.That(version?.InformationalVersion).IsEqualTo(GitVersionInformation.InformationalVersion);
    }
}
