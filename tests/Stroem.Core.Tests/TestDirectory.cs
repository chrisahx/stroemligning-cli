namespace Stroem.Core.Tests;

internal sealed class TestDirectory : IDisposable
{
    private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"stroem-{Guid.NewGuid():N}");
    public string Path => System.IO.Path.Combine(_directory, "state.db");
    public TestDirectory() { Directory.CreateDirectory(_directory); }
    public void Dispose() { Directory.Delete(_directory, true); }
}
