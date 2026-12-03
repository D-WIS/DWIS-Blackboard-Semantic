using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using VDS.RDF;
using Xunit;

namespace DWIS.Semantic.Store.Tests;

/// <summary>
/// The store half of T-SEC-2 (Appendix E.3, decision D-72): a Fuseki that serves HTTPS from the deployment certificate
/// and asks a password refuses a client without the password and a client that does not trust the certificate, and
/// serves the store client that has both.
/// </summary>
[Collection(SharedSecuredFuseki.Name)]
public sealed class SecuredFusekiTests
{
    private readonly SecuredFusekiFixture _f;
    private readonly ITestOutputHelper _output;

    public SecuredFusekiTests(SecuredFusekiFixture fixture, ITestOutputHelper output)
    {
        _f = fixture;
        _output = output;
    }

    [Fact]
    public async Task The_store_client_with_the_certificate_and_the_password_reads_and_writes()
    {
        _f.SkipUnlessAvailable();
        _output.WriteLine($"Secured Fuseki from {_f.Source} at {_f.BaseUrl}");
        _f.BaseUrl.Scheme.Should().Be("https");
        var graph = new Graph();
        graph.Assert(graph.CreateUriNode(new Uri("http://d-wis.org/test/secured")), graph.CreateUriNode(new Uri("http://d-wis.org/test/says")), graph.CreateLiteralNode("hello"));
        const string name = "http://d-wis.org/test/secured-graph";

        (await _f.Store.PingAsync()).Should().BeTrue();
        await _f.Store.PutGraphAsync(Dataset.Live, name, graph);
        var back = await _f.Store.GetGraphAsync(Dataset.Live, name);
        await _f.Store.DeleteGraphAsync(Dataset.Live, name);

        back.Should().NotBeNull();
        back!.Triples.Count.Should().Be(1);
    }

    [Fact]
    public async Task A_client_without_the_password_is_refused()
    {
        _f.SkipUnlessAvailable();
        using var http = new HttpClient(DeploymentTrust.StoreHandler(_f.Certificate));

        using var response = await http.GetAsync(new Uri(_f.BaseUrl, "dwis/sparql?query=ASK%7B%7D"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "Fuseki asks a password for every request (D-72)");
    }

    [Fact]
    public async Task A_client_that_does_not_trust_the_deployment_certificate_cannot_connect()
    {
        _f.SkipUnlessAvailable();
        using var http = new HttpClient(DeploymentTrust.StoreHandler(null)); // trusts only what chains: a self-signed deployment certificate does not
        http.DefaultRequestHeaders.Authorization = DeploymentTrust.BasicAuthorization(FusekiFixture.Username, _f.PasswordFile);

        var call = () => http.GetAsync(new Uri(_f.BaseUrl, "$/ping"));

        await call.Should().ThrowAsync<HttpRequestException>("the TLS handshake fails before any request");
    }

    [Fact]
    public void The_deployment_trust_accepts_the_deployment_certificate_and_nothing_else_that_fails_the_checks()
    {
        _f.SkipUnlessAvailable();
        using var other = X509CertificateLoader.LoadCertificate(_f.Certificate!.Export(X509ContentType.Cert));
        using var stranger = MakeStranger();

        DeploymentTrust.Accepts(_f.Certificate, other, SslPolicyErrors.RemoteCertificateChainErrors).Should().BeTrue("the same certificate, whatever the chain says");
        DeploymentTrust.Accepts(_f.Certificate, stranger, SslPolicyErrors.RemoteCertificateChainErrors).Should().BeFalse();
        DeploymentTrust.Accepts(_f.Certificate, stranger, SslPolicyErrors.None).Should().BeTrue("a certificate that chains to a trusted authority is fine");
        DeploymentTrust.Accepts(null, other, SslPolicyErrors.RemoteCertificateChainErrors).Should().BeFalse("without a deployment certificate only the chain counts");
    }

    private static X509Certificate2 MakeStranger()
    {
        using var key = System.Security.Cryptography.RSA.Create(2048);
        var request = new CertificateRequest("CN=stranger", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }
}
