namespace Stroem.Core.Tests;

internal sealed class TestDirectory : IDisposable
{
    private readonly string _directory;
    public string Path => System.IO.Path.Combine(_directory, "state.db");

    public TestDirectory()
        : this(System.IO.Path.GetTempPath()) { }

    public TestDirectory(string root)
    {
        _directory = System.IO.Path.Combine(Canonicalize(root), $"stroem-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    private static string Canonicalize(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        string root = System.IO.Path.GetPathRoot(full)!;
        string current = root;
        foreach (
            string part in full[root.Length..]
                .Split(System.IO.Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
        )
        {
            current = System.IO.Path.Combine(current, part);
            FileSystemInfo? target = new DirectoryInfo(current).ResolveLinkTarget(true);
            if (target is not null)
            {
                current = Canonicalize(target.FullName);
            }
        }
        return current;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }
}
