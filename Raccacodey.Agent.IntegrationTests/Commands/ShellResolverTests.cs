using Raccacodey.Agent.Commands;
using Raccacodey.Agent.IntegrationTests.Storage;

namespace Raccacodey.Agent.IntegrationTests.Commands;

public class ShellResolverTests
{
    private static readonly string Extension = OperatingSystem.IsWindows() ? ".exe" : "";

    [Test]
    public void OffersTheShellsOfThisSystemInOrder()
    {
        ShellKind[] order = OperatingSystem.IsWindows()
            ? [ShellKind.Pwsh, ShellKind.WindowsPowerShell, ShellKind.GitBash]
            : [ShellKind.Bash, ShellKind.Sh, ShellKind.Pwsh];

        var installed = new ShellResolver().Installed;

        Assert.That(installed, Is.Not.Empty);
        Assert.That(installed.Select(shell => shell.Path), Is.All.Matches<string>(File.Exists));
        Assert.That(
            installed.Select(shell => shell.Kind),
            Is.EqualTo(order.Where(kind => installed.Any(shell => shell.Kind == kind))));
    }

    [Test]
    public void AutomaticIsTheFirst()
    {
        var resolver = new ShellResolver();

        Assert.That(resolver.Resolve(null), Is.SameAs(resolver.Installed[0]));
    }

    [Test]
    public void InstalledShellCanBeChosen()
    {
        var resolver = new ShellResolver();

        foreach (var shell in resolver.Installed)
            Assert.That(resolver.Resolve(shell.Kind), Is.SameAs(shell));
    }

    [Test]
    public void ThereIsAlwaysOne_AndAChosenShellThatIsGoneFallsBack()
    {
        var resolver = new ShellResolver(new InterpreterResolver(path: ""));

        var expected = OperatingSystem.IsWindows() ? ShellKind.WindowsPowerShell : ShellKind.Sh;
        Assert.Multiple(() =>
        {
            Assert.That(resolver.Installed[0].Kind, Is.EqualTo(expected));
            Assert.That(resolver.Resolve(ShellKind.Pwsh).Kind, Is.EqualTo(expected));
        });
    }

    [Test]
    public void FindsPowerShell7OnThePath()
    {
        using var folder = new TemporaryFolder();
        var pwsh = folder.WriteFile("pwsh" + Extension, "");

        var resolver = new ShellResolver(new InterpreterResolver(folder.Path));

        Assert.That(resolver.Resolve(ShellKind.Pwsh), Is.EqualTo(new Shell(ShellKind.Pwsh, "PowerShell 7", pwsh)));
    }

    [Test]
    [Platform("Win")]
    public void BashOnTheWindowsPathIsNotOffered()
    {
        using var folder = new TemporaryFolder();
        folder.WriteFile("bash.exe", "");
        folder.WriteFile("sh.exe", "");

        var resolver = new ShellResolver(new InterpreterResolver(folder.Path));

        Assert.That(resolver.Installed.Select(shell => shell.Path), Has.None.StartsWith(folder.Path));
    }

    [Test]
    public void InterpretersAreLookedForInTheOrderOfThePath()
    {
        using var folder = new TemporaryFolder();
        var first = folder.WriteFile(Path.Combine("a b", "tool" + Extension), "");
        folder.WriteFile(Path.Combine("c", "tool" + Extension), "");
        string[] path = ["relative", Path.Combine(folder.Path, "missing"), $"\"{Path.GetDirectoryName(first)}\"", Path.Combine(folder.Path, "c")];

        var resolver = new InterpreterResolver(string.Join(Path.PathSeparator, path));

        Assert.Multiple(() =>
        {
            Assert.That(resolver.Resolve("tool"), Is.EqualTo(first));
            Assert.That(resolver.Resolve("other"), Is.Null);
        });
    }
}
