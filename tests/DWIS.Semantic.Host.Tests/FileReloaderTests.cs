using DWIS.Blackboard.Configuration.Security;
using DWIS.Semantic.Host.Security;

namespace DWIS.Semantic.Host.Tests;

/// <summary>Decision D-88: the providers file reloaded into the running check when it changes; a bad or missing new file keeps the bindings in force.</summary>
public sealed class FileReloaderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dwis-semantic-tests", "reload-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public FileReloaderTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "providers.json");
        Rewrite("""{ "providers": [ { "name": "Acme", "identities": [ "alice" ] } ] }""");
    }

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void A_binding_added_to_the_providers_file_takes_effect_without_a_restart_and_a_bad_file_keeps_the_old_one()
    {
        var check = new ManifestAuthorization(SecurityProfile.Production, ProviderBindings.Load(_path));
        using var reloader = new FileReloader(_path, p => check.Bindings = ProviderBindings.Load(p), period: TimeSpan.Zero);
        check.Refusal("Acme", "bob", "local", "prepare").Should().NotBeNull("bob is not bound yet");

        Rewrite("""{ "providers": [ { "name": "Acme", "identities": [ "alice", "bob" ] } ] }""");
        reloader.Check();
        reloader.Reloads.Should().Be(1);
        check.Refusal("Acme", "bob", "local", "prepare").Should().BeNull("the new binding is in force");

        Rewrite("{ not a providers file");
        reloader.Check();
        reloader.Reloads.Should().Be(1);
        check.Refusal("Acme", "bob", "local", "prepare").Should().BeNull("the old file stays in force");

        File.Delete(_path);
        reloader.Check();
        check.Refusal("Acme", "bob", "local", "prepare").Should().BeNull("a missing file keeps the old one too");
    }

    [Fact]
    public async Task The_loop_looks_at_the_file_every_period()
    {
        var applied = 0;
        using var reloader = new FileReloader(_path, _ => Interlocked.Increment(ref applied), period: TimeSpan.FromMilliseconds(50));

        Rewrite("""{ "providers": [] }""");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref applied) == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        applied.Should().Be(1);
    }

    /// <summary>A write the stamp (last write time and size) sees as a change even on a coarse clock.</summary>
    private void Rewrite(string text)
    {
        File.WriteAllText(_path, text);
        File.SetLastWriteTimeUtc(_path, File.GetLastWriteTimeUtc(_path).AddSeconds(1));
    }
}
