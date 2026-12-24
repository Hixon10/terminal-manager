using System.IO;

namespace TerminalManager;

internal sealed record TabLocation(string Folder, string? Branch)
{
    public string Prefix => $"({Folder}";

    public string Suffix => Branch is null ? ")" : $" - {Branch})";

    public string Label => Prefix + Suffix;

    internal static TabLocation Read(string folder) => new(folder, ReadBranch(folder));

    // Poll the small HEAD file, not a git process for every tab on every refresh.
    private static string? ReadBranch(string folder)
    {
        const string gitLink = "gitdir: ";
        const string branchRef = "ref: refs/heads/";
        try
        {
            if (folder.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            for (var root = new DirectoryInfo(folder); root is not null; root = root.Parent)
            {
                string git = Path.Combine(root.FullName, ".git");
                if (File.Exists(git))
                {
                    // Linked worktrees and submodules have a file instead of a .git directory.
                    string? link = ReadLine(git);
                    if (link is null || !link.StartsWith(gitLink, StringComparison.Ordinal))
                    {
                        return null;
                    }

                    git = Path.GetFullPath(link[gitLink.Length..], root.FullName);
                    if (git.StartsWith(@"\\", StringComparison.Ordinal))
                    {
                        return null;
                    }
                }
                else if (!Directory.Exists(git))
                {
                    continue;
                }

                string? head = ReadLine(Path.Combine(git, "HEAD"));
                return head is not null && head.Length > branchRef.Length && head.StartsWith(branchRef, StringComparison.Ordinal)
                    ? head[branchRef.Length..] : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The directory or HEAD can disappear while a command is running.
        }

        return null;
    }

    private static string? ReadLine(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return stream.Length <= 65536 ? reader.ReadLine() : null;
    }
}
