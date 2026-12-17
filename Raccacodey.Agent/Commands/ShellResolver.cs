namespace Raccacodey.Agent.Commands;

/// <summary>Finds the shells that can run commands. It looks for them once.</summary>
public sealed class ShellResolver
{
    public ShellResolver() : this(new InterpreterResolver())
    {
    }

    internal ShellResolver(InterpreterResolver interpreters)
    {
        Installed = [.. Find(interpreters)];
    }

    /// <summary>With these shells, without looking for any. For tests.</summary>
    internal ShellResolver(IReadOnlyList<Shell> installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        if (installed.Count == 0) throw new ArgumentException("There must be a shell.", nameof(installed));
        Installed = [.. installed];
    }

    /// <summary>The installed shells that are offered. There is always one, and the first is the
    /// automatic choice.</summary>
    public IReadOnlyList<Shell> Installed { get; }

    /// <summary>The chosen shell, or the automatic one for null or if the chosen one isn't
    /// installed.</summary>
    public Shell Resolve(ShellKind? kind) => Installed.FirstOrDefault(shell => shell.Kind == kind) ?? Installed[0];

    private static IEnumerable<Shell> Find(InterpreterResolver interpreters)
    {
        var pwsh = interpreters.Resolve("pwsh") is { } path ? new Shell(ShellKind.Pwsh, "PowerShell 7", path) : null;

        if (OperatingSystem.IsWindows())
        {
            if (pwsh is not null) yield return pwsh;
            // Every Windows has it, so it doesn't need to be looked for.
            yield return new Shell(
                ShellKind.WindowsPowerShell,
                "Windows PowerShell 5.1",
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
            if (GitBashPaths(interpreters).FirstOrDefault(File.Exists) is { } gitBash)
                yield return new Shell(ShellKind.GitBash, "Git Bash", gitBash);
        }
        else
        {
            if (interpreters.Resolve("bash") is { } bash) yield return new Shell(ShellKind.Bash, "Bash", bash);
            yield return new Shell(ShellKind.Sh, "sh", interpreters.Resolve("sh") ?? "/bin/sh");
            if (pwsh is not null) yield return pwsh;
        }
    }

    /// <summary>Where Git for Windows can have its Bash, which isn't on the PATH: the usual folders, and
    /// beside the <c>git</c> that is on the PATH.</summary>
    private static IEnumerable<string> GitBashPaths(InterpreterResolver interpreters)
    {
        string?[] roots =
        [
            InFolder("ProgramFiles", "Git"),
            InFolder("ProgramFiles(x86)", "Git"),
            InFolder("LocalAppData", "Programs", "Git"),
            // From Git\cmd\git.exe or Git\bin\git.exe.
            Path.GetDirectoryName(Path.GetDirectoryName(interpreters.Resolve("git"))),
        ];
        return roots.OfType<string>().Select(root => Path.Combine(root, "bin", "bash.exe"));

        static string? InFolder(string variable, params string[] parts) =>
            Environment.GetEnvironmentVariable(variable) is { Length: > 0 } folder
                ? Path.Combine([folder, .. parts])
                : null;
    }
}
