using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Xunit;

namespace DWIS.Semantic.Store.Tests;

/// <summary>The one Fuseki shared by the contract tests of this assembly.</summary>
[CollectionDefinition(Name)]
public sealed class SharedFuseki : ICollectionFixture<FusekiFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "fuseki";
}

/// <summary>The one secured Fuseki (HTTPS, a password; decision D-72) shared by the tests of the production profile.</summary>
[CollectionDefinition(Name)]
public sealed class SharedSecuredFuseki : ICollectionFixture<SecuredFusekiFixture>
{
    /// <summary>The collection name.</summary>
    public const string Name = "secured-fuseki";
}

/// <summary>
/// A Fuseki to test against (Appendix G.1, contract layer), found in this order:
/// <list type="number">
/// <item><c>DWIS_FUSEKI_URL</c>: a running Fuseki with the Rig Edition datasets (the compose stack of DWIS-Blackboard-Tests, for example).</item>
/// <item><c>DWIS_FUSEKI_IMAGE</c>: the Rig Edition image (<c>digiwells/dwis.blackboard.fuseki</c>), started with Testcontainers; CI builds it from DWIS-Blackboard-Tests and sets this.</item>
/// <item>Otherwise a throwaway image built here from the Fuseki jar of Maven Central and a copy of the dataset configuration (<c>Fixtures/fuseki</c>), started with Testcontainers.</item>
/// </list>
/// Without Docker or network the tests are skipped with the reason, unless <c>DWIS_FUSEKI_REQUIRED=true</c>, in which case they fail.
/// </summary>
public class FusekiFixture : IAsyncLifetime
{
    /// <summary>Environment variable: a running Fuseki.</summary>
    public const string UrlVariable = "DWIS_FUSEKI_URL";

    /// <summary>Environment variable: an image to start.</summary>
    public const string ImageVariable = "DWIS_FUSEKI_IMAGE";

    /// <summary>Environment variable: fail instead of skipping when no Fuseki can be had.</summary>
    public const string RequiredVariable = "DWIS_FUSEKI_REQUIRED";

    private const int Port = 3030;
    private IContainer? _container;

    /// <summary>The plain fixture.</summary>
    public FusekiFixture()
        : this(secured: false)
    {
    }

    /// <summary>The plain fixture, or the secured one (see <see cref="SecuredFusekiFixture"/>).</summary>
    protected FusekiFixture(bool secured)
    {
        Secured = secured;
        Http = new HttpClient(secured ? DeploymentTrust.StoreHandler(null) : new SocketsHttpHandler()) { Timeout = TimeSpan.FromMinutes(2) };
    }

    /// <summary>True for a Fuseki that serves HTTPS and asks a password (D-72).</summary>
    public bool Secured { get; }

    /// <summary>Why the tests cannot run, or null when they can.</summary>
    public string? SkipReason { get; private set; }

    /// <summary>Where the tests found Fuseki.</summary>
    public string Source { get; private set; } = "";

    /// <summary>The Fuseki address.</summary>
    public Uri BaseUrl { get; private set; } = new("http://localhost:3030/");

    /// <summary>The HTTP client the store uses.</summary>
    public HttpClient Http { get; private set; }

    /// <summary>The client under test.</summary>
    public FusekiStore Store { get; private set; } = null!;

    /// <summary>Skips the calling test when no Fuseki is available.</summary>
    public void SkipUnlessAvailable() => Assert.SkipWhen(SkipReason is not null, SkipReason ?? "");

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        var required = string.Equals(Environment.GetEnvironmentVariable(RequiredVariable), "true", StringComparison.OrdinalIgnoreCase);
        try
        {
            var url = Environment.GetEnvironmentVariable(UrlVariable);
            if (!string.IsNullOrWhiteSpace(url) && !Secured)
            {
                BaseUrl = new Uri(url.EndsWith('/') ? url : url + "/");
                Source = $"{UrlVariable}={url}";
            }
            else
            {
                await StartContainerAsync().ConfigureAwait(false);
            }

            Store = new FusekiStore(Http, Options());
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (!await Store.PingAsync().ConfigureAwait(false))
            {
                if (DateTime.UtcNow > deadline)
                {
                    throw new InvalidOperationException($"Fuseki at {BaseUrl} does not answer /$/ping.");
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (!required)
        {
            SkipReason = $"No Fuseki to test against ({e.GetType().Name}: {e.Message}). Set {UrlVariable} to a running Fuseki or {ImageVariable} to an image, or make Docker and the network available; set {RequiredVariable}=true to fail instead of skipping.";
        }
    }

    /// <summary>The options of the store client for this Fuseki (the address; the user and the password file when secured).</summary>
    public FusekiOptions Options() => new() { BaseUrl = BaseUrl, Username = Secured ? Username : "", PasswordFile = Secured ? PasswordFile : "" };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        if (_container is not null)
        {
            await _container.DisposeAsync().ConfigureAwait(false);
        }
        Certificate?.Dispose();
        if (SecretsFolder is not null)
        {
            try { Directory.Delete(SecretsFolder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        GC.SuppressFinalize(this);
    }

    // ---- The secured Fuseki (D-72): the same image with --https, --passwd and --auth=basic, the files made here. ----

    private const int HttpsPort = 3043;

    /// <summary>The user Fuseki accepts when secured.</summary>
    public const string Username = "dwis-semantic";

    /// <summary>The deployment certificate of the test (secured only): Fuseki serves it, the clients trust it, the host presents it.</summary>
    public X509Certificate2? Certificate { get; private set; }

    /// <summary>The folder with the PEM pair, the keystore, the password files (secured only).</summary>
    public string? SecretsFolder { get; private set; }

    /// <summary>The PEM certificate file (secured only).</summary>
    public string CertificateFile => Path.Combine(SecretsFolder ?? "", "deployment.crt");

    /// <summary>The PEM private key file (secured only).</summary>
    public string KeyFile => Path.Combine(SecretsFolder ?? "", "deployment.key");

    /// <summary>The file holding the store user's password (secured only).</summary>
    public string PasswordFile => Path.Combine(SecretsFolder ?? "", "store-password");

    private async Task StartContainerAsync()
    {
        IImage image;
        var rigEditionImage = true;
        var imageName = Environment.GetEnvironmentVariable(ImageVariable);
        if (!string.IsNullOrWhiteSpace(imageName))
        {
            image = new DockerImage(imageName);
            Source = $"{ImageVariable}={imageName}";
        }
        else
        {
            var throwaway = new ImageFromDockerfileBuilder()
                .WithDockerfileDirectory(Path.Combine(AppContext.BaseDirectory, "Fixtures", "fuseki"))
                .WithDockerfile("Dockerfile")
                .WithName("dwis-blackboard-fuseki-test:6.2.0")
                .WithCleanUp(false)
                .Build();

            // Several test assemblies (the store's and the host's) may build this image at the same time
            // when the whole solution runs; one build at a time keeps Docker from tripping over itself.
            // A lock file, because a mutex is bound to a thread and the build is awaited.
            using (await LockFileAsync(Path.Combine(Path.GetTempPath(), "dwis-blackboard-fuseki-test-image.lock")).ConfigureAwait(false))
            {
                await throwaway.CreateAsync().ConfigureAwait(false);
            }

            image = throwaway;
            rigEditionImage = false;
            Source = "throwaway image built from Fixtures/fuseki";
        }

        var builder = new ContainerBuilder(image).WithEnvironment("JAVA_OPTIONS", "-Xmx1g");
        if (!Secured)
        {
            _container = builder
                .WithPortBinding(Port, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(Port).ForPath("/$/ping")))
                .Build();
            await _container.StartAsync().ConfigureAwait(false);
            BaseUrl = new UriBuilder("http", _container.Hostname, _container.GetMappedPublicPort(Port)).Uri;
            return;
        }

        // The secured one: a PKCS12 keystore of the test's deployment certificate for Fuseki's --https (its JSON names
        // the keystore and the password), a --passwd file (user: password), basic auth; the PEM pair and the password
        // file next to them for the service under test. The same options the production stack of M5.9 passes.
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        SecretsFolder = Path.Combine(Path.GetTempPath(), "dwis-semantic-tests", "secured-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(SecretsFolder);
        Certificate = MakeDeploymentCertificate();
        await File.WriteAllTextAsync(CertificateFile, Certificate.ExportCertificatePem()).ConfigureAwait(false);
        await File.WriteAllTextAsync(KeyFile, Certificate.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem()).ConfigureAwait(false);
        await File.WriteAllTextAsync(PasswordFile, password + Environment.NewLine).ConfigureAwait(false);
        var keystorePassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var keystore = Certificate.Export(X509ContentType.Pkcs12, keystorePassword);
        var httpsJson = Encoding.UTF8.GetBytes($$"""{ "keystore": "/secrets/keystore.p12", "passwd": "{{keystorePassword}}" }""");
        var passwd = Encoding.UTF8.GetBytes($"{Username}: {password}\n");
        var fusekiArguments = new[] { $"--https=/secrets/https.json", $"--httpsPort={HttpsPort}", "--passwd=/secrets/passwd", "--auth=basic" };
        string[] command = rigEditionImage
            ? ["--config", "/fuseki/config/dwis.ttl", .. fusekiArguments]
            : ["sh", "-c", "exec java $JAVA_OPTIONS -jar fuseki-server.jar --config config/dwis.ttl " + string.Join(' ', fusekiArguments)];
        _container = builder
            .WithResourceMapping(keystore, "/secrets/keystore.p12", 1000, 1000, UnixFileModes.UserRead)
            .WithResourceMapping(httpsJson, "/secrets/https.json", 1000, 1000, UnixFileModes.UserRead)
            .WithResourceMapping(passwd, "/secrets/passwd", 1000, 1000, UnixFileModes.UserRead)
            .WithCommand(new OverwriteEnumerable<string>(command))
            .WithPortBinding(HttpsPort, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Start Fuseki"))
            .Build();
        await _container.StartAsync().ConfigureAwait(false);
        BaseUrl = new UriBuilder("https", _container.Hostname, _container.GetMappedPublicPort(HttpsPort)).Uri;
        Http.Dispose();
        Http = new HttpClient(DeploymentTrust.StoreHandler(Certificate)) { Timeout = TimeSpan.FromMinutes(2) };
        Http.DefaultRequestHeaders.Authorization = DeploymentTrust.BasicAuthorization(Username, PasswordFile);
    }

    /// <summary>A self-signed RSA certificate as the install step would make the deployment's (Appendix E.2, D-68): the host names and the application URIs as subject alternative names.</summary>
    public static X509Certificate2 MakeDeploymentCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=DWIS Blackboard test deployment, O=D-WIS", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName("fuseki");
        names.AddDnsName("semantic");
        // Jetty (Fuseki's server) answers "400 Invalid SNI" to a request whose host is not a name of the certificate,
        // an address included; the tests reach the container by its loopback address.
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        names.AddUri(new Uri("urn:d-wis:blackboard:semantic"));
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], critical: true));
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        using var made = request.CreateSelfSigned(start, start.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    private static async Task<FileStream> LockFileAsync(string path)
    {
        var deadline = DateTime.UtcNow.AddMinutes(10);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }
}

/// <summary>
/// A Fuseki as the production stack runs it (decision D-72): HTTPS from the deployment certificate and a password,
/// always a container of its own (a running Fuseki named by <c>DWIS_FUSEKI_URL</c> cannot be secured from here).
/// </summary>
public sealed class SecuredFusekiFixture : FusekiFixture
{
    /// <summary>The secured fixture.</summary>
    public SecuredFusekiFixture()
        : base(secured: true)
    {
    }
}
