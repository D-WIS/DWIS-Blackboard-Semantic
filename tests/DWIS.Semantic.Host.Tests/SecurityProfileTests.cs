using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Net.Sockets;
using System.Text.Json;
using DWIS.Blackboard.Contracts.Grpc;
using DWIS.Semantic.Host.Security;
using DWIS.Semantic.Store;
using DWIS.Semantic.Store.Tests;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Mvc.Testing;
using GrpcSemantic = DWIS.Blackboard.Contracts.Grpc.Semantic;

namespace DWIS.Semantic.Host.Tests;

/// <summary>
/// The security profiles of the service (specification section 7, Appendix E, M5.8, decision D-72). The production
/// profile refuses to start without the certificate, with a plain store address or without the store credentials;
/// started with all three over a real Kestrel against a Fuseki that serves HTTPS and asks a password, it refuses a
/// client without a certificate on both ports (T-SEC-2) and serves the one that presents the deployment certificate,
/// the store reached over TLS with the password on the way. In the shared collection so that the environment
/// variables of the host are touched by one test at a time.
/// </summary>
[Collection(SharedHost.Name)]
public sealed class SecurityProfileTests
{
    private readonly ITestOutputHelper _output;

    public SecurityProfileTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void The_lab_profile_needs_nothing()
    {
        var setup = SecuritySetup.Prepare(new SecurityOptions { Profile = "lab" }, new FusekiOptions());

        setup.Profile.Should().Be(SecurityProfile.Lab);
        setup.Certificate.Should().BeNull();
    }

    [Fact]
    public void The_production_profile_refuses_to_start_without_the_certificate_a_plain_store_or_no_credentials()
    {
        var folder = Path.Combine(Path.GetTempPath(), "dwis-semantic-tests", "setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var noCertificate = () => SecuritySetup.Prepare(new SecurityOptions(), new FusekiOptions());
            noCertificate.Should().Throw<InvalidOperationException>().WithMessage("*Semantic:Certificate:File*KeyFile*");

            using var certificate = FusekiFixture.MakeDeploymentCertificate();
            var certificateFile = Path.Combine(folder, "d.crt");
            var keyFile = Path.Combine(folder, "d.key");
            File.WriteAllText(certificateFile, certificate.ExportCertificatePem());
            File.WriteAllText(keyFile, certificate.GetRSAPrivateKey()!.ExportPkcs8PrivateKeyPem());
            var withCertificate = new SecurityOptions { Certificate = new CertificateOptions { File = certificateFile, KeyFile = keyFile } };

            var plainStore = () => SecuritySetup.Prepare(withCertificate, new FusekiOptions { BaseUrl = new Uri("http://fuseki:3030/"), Username = "u", PasswordFile = keyFile });
            plainStore.Should().Throw<InvalidOperationException>().WithMessage("*Store:BaseUrl*https://*");

            var noUser = () => SecuritySetup.Prepare(withCertificate, new FusekiOptions { BaseUrl = new Uri("https://fuseki:3043/") });
            noUser.Should().Throw<InvalidOperationException>().WithMessage("*Store:Username*Store:PasswordFile*");

            var noPasswordFile = () => SecuritySetup.Prepare(withCertificate, new FusekiOptions { BaseUrl = new Uri("https://fuseki:3043/"), Username = "u", PasswordFile = Path.Combine(folder, "missing") });
            noPasswordFile.Should().Throw<InvalidOperationException>().WithMessage("*missing*does not exist*");

            var unknownProfile = () => SecuritySetup.Prepare(new SecurityOptions { Profile = "staging" }, new FusekiOptions());
            unknownProfile.Should().Throw<ArgumentException>().WithMessage("*staging*");

            var passwordFile = Path.Combine(folder, "pw");
            File.WriteAllText(passwordFile, "secret\n");
            var good = SecuritySetup.Prepare(withCertificate, new FusekiOptions { BaseUrl = new Uri("https://fuseki:3043/"), Username = "u", PasswordFile = passwordFile });
            good.Profile.Should().Be(SecurityProfile.Production);
            good.Certificate!.Thumbprint.Should().Be(certificate.Thumbprint);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task T_SEC_2_production_refuses_a_client_without_a_certificate_and_serves_the_deployment_one_on_both_ports()
    {
        await using var fuseki = new SecuredFusekiFixture();
        await fuseki.InitializeAsync();
        fuseki.SkipUnlessAvailable();
        _output.WriteLine($"Secured Fuseki from {fuseki.Source} at {fuseki.BaseUrl}");
        var httpPort = FreePort();
        var grpcPort = FreePort();
        var deployment = fuseki.Certificate!;

        using var scope = new EnvironmentScope(new Dictionary<string, string?>
        {
            ["DWIS__Semantic__Profile"] = "production",
            ["DWIS__Semantic__Certificate__File"] = fuseki.CertificateFile,
            ["DWIS__Semantic__Certificate__KeyFile"] = fuseki.KeyFile,
            ["DWIS__Store__BaseUrl"] = fuseki.BaseUrl.ToString(),
            ["DWIS__Store__Username"] = FusekiFixture.Username,
            ["DWIS__Store__PasswordFile"] = fuseki.PasswordFile,
            ["DWIS__Vocabulary__Version"] = "none-" + Guid.NewGuid().ToString("N")[..8],
            ["DWIS__Vocabulary__RetrySeconds"] = "1",
            // Through the DWIS__ layer: the host adds its layers (appsettings.json included) after the default sources,
            // so a plain Kestrel__ variable would lose to the file.
            ["DWIS__Kestrel__Endpoints__Http__Url"] = $"http://127.0.0.1:{httpPort}",
            ["DWIS__Kestrel__Endpoints__Grpc__Url"] = $"http://127.0.0.1:{grpcPort}",
        });
        await using var factory = new WebApplicationFactory<Program>();
        factory.UseKestrel();
        factory.StartServer();
        var apiAddress = new Uri($"https://127.0.0.1:{httpPort}/");
        var grpcAddress = new Uri($"https://127.0.0.1:{grpcPort}/");

        // No client certificate: the handshake is refused on both ports, whatever the certificate trust.
        using (var stranger = new HttpClient(Trusting(deployment, present: null)))
        {
            var api = () => stranger.GetAsync(new Uri(apiAddress, "api/v1/health"));
            await api.Should().ThrowAsync<HttpRequestException>("the HTTP API requires a client certificate (T-SEC-2)");
        }
        using (var channel = GrpcChannel.ForAddress(grpcAddress, new GrpcChannelOptions { HttpHandler = Trusting(deployment, present: null) }))
        {
            var client = new GrpcSemantic.SemanticClient(channel);
            var call = async () => await client.ListManifestsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(20));
            (await call.Should().ThrowAsync<RpcException>("the gRPC service requires a client certificate (T-SEC-2)")).Which.StatusCode.Should().BeOneOf(StatusCode.Unavailable, StatusCode.Internal);
        }

        // The deployment certificate as the client's: the API answers, its health says the store (over TLS, with the
        // password) is fine and only the vocabulary, which this Fuseki does not hold, is missing; gRPC answers too.
        using (var trusted = new HttpClient(Trusting(deployment, present: deployment)))
        {
            using var health = await trusted.GetAsync(new Uri(apiAddress, "api/v1/health"));
            var body = await health.Content.ReadAsStringAsync();
            health.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, body);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("checks").GetProperty("store").GetProperty("status").GetString().Should().Be("Healthy", "the store is reached over TLS with the password");
            json.RootElement.GetProperty("checks").GetProperty("vocabulary").GetProperty("status").GetString().Should().Be("Unhealthy");
        }
        using (var channel = GrpcChannel.ForAddress(grpcAddress, new GrpcChannelOptions { HttpHandler = Trusting(deployment, present: deployment) }))
        {
            var client = new GrpcSemantic.SemanticClient(channel);
            var manifests = await client.ListManifestsAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(20));
            manifests.Manifests.Should().BeEmpty("a fresh store holds no manifest; the call went through TLS with the client certificate");
        }
    }

    /// <summary>An HTTP handler that trusts the deployment certificate as the server's and presents <paramref name="present"/> as the client's (or none).</summary>
    private static SocketsHttpHandler Trusting(System.Security.Cryptography.X509Certificates.X509Certificate2 deployment, System.Security.Cryptography.X509Certificates.X509Certificate2? present)
    {
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, remote, _, errors) => DeploymentTrust.Accepts(deployment, remote, errors);
        if (present is not null)
        {
            handler.SslOptions.ClientCertificates = [present];
        }
        return handler;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Sets environment variables for the scope and puts the previous values back.</summary>
    private sealed class EnvironmentScope : IDisposable
    {
        private readonly Dictionary<string, string?> _previous = [];

        public EnvironmentScope(Dictionary<string, string?> values)
        {
            foreach (var (name, value) in values)
            {
                _previous[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, value);
            }
        }

        public void Dispose()
        {
            foreach (var (name, value) in _previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }
}
