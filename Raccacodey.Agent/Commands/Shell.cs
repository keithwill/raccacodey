namespace Raccacodey.Agent.Commands;

public enum ShellKind
{
    /// <summary>PowerShell 7.</summary>
    Pwsh,

    /// <summary>The PowerShell 5.1 that comes with Windows.</summary>
    WindowsPowerShell,

    /// <summary>The Bash that comes with Git for Windows.</summary>
    GitBash,

    /// <summary>Not offered on Windows, where it is usually the one of WSL.</summary>
    Bash,

    Sh,
}

/// <summary>A shell that is installed.</summary>
/// <param name="Name">For the user and the model, such as "PowerShell 7".</param>
/// <param name="Path">The full path of its program.</param>
public sealed record Shell(ShellKind Kind, string Name, string Path)
{
    internal bool IsPowerShell => Kind is ShellKind.Pwsh or ShellKind.WindowsPowerShell;
}
