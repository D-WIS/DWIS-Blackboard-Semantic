using System.Security.Cryptography.X509Certificates;
using DWIS.Blackboard.Configuration.Security;
using DWIS.Semantic.Store;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace DWIS.Semantic.Host.Security;

/// <summary>
/// The security profile applied to the host at start-up (specification section 7, Appendix E, decision D-72).
/// Production: the deployment certificate loaded, TLS on every configured Kestrel endpoint with the client
/// certificate required (accepted when it chains or is the deployment certificate itself), the store reached over
/// <c>https://</c> with a user name and a password, the providers file of T-SEC-3 read (D-82) and reloaded when it
/// changes (D-88, <see cref="ProvidersFileWatch"/>). Lab: everything plain,
/// announced in the log. A production start without the certificate, with a plain store address, without the store
/// credentials or without the providers file is refused with the reason.
/// </summary>
public sealed class SecuritySetup
{
    private SecuritySetup(SecurityProfile profile, X509Certificate2? certificate, ProviderBindings bindings, string providersFile)
    {
        Profile = profile;
        Certificate = certificate;
        Bindings = bindings;
        ProvidersFile = providersFile;
    }

    /// <summary>The profile in force.</summary>
    public SecurityProfile Profile { get; }

    /// <summary>The deployment certificate with its private key (production), or null (lab).</summary>
    public X509Certificate2? Certificate { get; }

    /// <summary>The providers file in force (T-SEC-3, D-82): read in production, empty in the lab (where everything is allowed).</summary>
    public ProviderBindings Bindings { get; }

    /// <summary>The path of the providers file read, empty in the lab.</summary>
    public string ProvidersFile { get; }

    /// <summary>Reads the profile and, in production, loads the certificate, checks the store settings and reads the providers file.</summary>
    /// <exception cref="InvalidOperationException">The production profile cannot start; the message says why.</exception>
    /// <exception cref="ArgumentException">The profile name is unknown.</exception>
    public static SecuritySetup Prepare(SecurityOptions security, FusekiOptions store)
    {
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(store);
        var profile = security.SecurityProfile;
        if (profile == SecurityProfile.Lab)
        {
            return new SecuritySetup(profile, null, ProviderBindings.Empty, "");
        }
        var certificate = security.Certificate.Load(SecurityOptions.Section + ":Certificate");
        if (!string.Equals(store.BaseUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"The production profile reaches the store over TLS only (Appendix E.3, decision D-72): Store:BaseUrl is '{store.BaseUrl}', set it to https:// or run the lab profile (DWIS_PROFILE=lab).");
        }
        if (!store.HasCredentials)
        {
            throw new InvalidOperationException("The production profile logs in to the store with a user name and a password (decision D-72): set Store:Username and Store:PasswordFile, or run the lab profile (DWIS_PROFILE=lab).");
        }
        // Read now, so that a missing password file is a refusal at start-up, not a 401 later.
        DeploymentTrust.BasicAuthorization(store.Username, store.PasswordFile);
        var bindings = ProviderBindings.Load(security.Providers.File, SecurityOptions.Section + ":Providers");
        return new SecuritySetup(profile, certificate, bindings, security.Providers.File);
    }

    /// <summary>
    /// Production: every endpoint of the <c>Kestrel:Endpoints</c> section is served over TLS (its <c>http://</c> URL read as
    /// <c>https://</c>, so the ports of <c>appsettings.json</c> stay), with the deployment certificate and the client
    /// certificate required. Lab: nothing changes.
    /// </summary>
    public void ApplyToKestrel(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (Certificate is null)
        {
            return;
        }
        var endpoints = builder.Configuration.GetSection("Kestrel:Endpoints");
        foreach (var endpoint in endpoints.GetChildren())
        {
            var url = endpoint["Url"];
            if (url is not null && url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                builder.Configuration[$"Kestrel:Endpoints:{endpoint.Key}:Url"] = "https://" + url["http://".Length..];
            }
        }
        var certificate = Certificate;
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureHttpsDefaults(https =>
        {
            https.ServerCertificate = certificate;
            https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            https.ClientCertificateValidation = (client, _, errors) => DeploymentTrust.Accepts(certificate, client, errors);
        }));
    }

    /// <summary>The HTTP client of the store: the deployment trust and the basic-auth header in production, plain in the lab.</summary>
    public void ApplyToStoreClient(IHttpClientBuilder client, FusekiOptions store)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(store);
        var certificate = Certificate;
        client.ConfigurePrimaryHttpMessageHandler(() => DeploymentTrust.StoreHandler(certificate));
        if (store.HasCredentials)
        {
            client.ConfigureHttpClient(http => http.DefaultRequestHeaders.Authorization = DeploymentTrust.BasicAuthorization(store.Username, store.PasswordFile));
        }
    }

    /// <summary>The announcement of the profile, the first lines after the effective configuration (T-SEC-5 for the lab).</summary>
    public void Announce(ILogger logger, FusekiOptions store, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(configuration);
        var urls = string.Join(", ", configuration.GetSection("Kestrel:Endpoints").GetChildren().Select(e => e["Url"]).Where(u => u is not null));
        if (Certificate is null)
        {
            Log.LabProfile(logger, LabAnnouncement, urls, store.BaseUrl);
        }
        else
        {
            Log.ProductionProfile(logger, urls, Certificate.Subject, Certificate.Thumbprint, store.BaseUrl, store.Username);
            Log.ProvidersFile(logger, ProvidersFile, Bindings.Providers.Count);
        }
    }

    /// <summary>What the lab profile prints first (R-SEC-3, T-SEC-5), the same words as the real-time process.</summary>
    public const string LabAnnouncement = "LAB PROFILE: no security";
}
