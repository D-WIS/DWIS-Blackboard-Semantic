using DWIS.Blackboard.Configuration.Security;

namespace DWIS.Semantic.Host.Security;

/// <summary>
/// Production: the providers file reloaded into the running check when it changes (decision D-88), so that a binding
/// the operator adds takes effect without a restart; a file that is not a providers file is logged and the bindings
/// in force kept. Nothing in the lab, where there is no file.
/// </summary>
public sealed class ProvidersFileWatch(SecuritySetup security, ManifestAuthorization authorization, ILogger<FileReloader> logger) : IHostedService, IDisposable
{
    private FileReloader? _reloader;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (security.Profile == SecurityProfile.Production && !string.IsNullOrWhiteSpace(security.ProvidersFile))
        {
            _reloader = new FileReloader(security.ProvidersFile, path => authorization.Bindings = ProviderBindings.Load(path, SecurityOptions.Section + ":Providers"), logger: logger);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _reloader?.Dispose();
        _reloader = null;
    }
}
