using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DWIS.Semantic.Store;

/// <summary>
/// How the processes of one deployment trust each other (Appendix E.2: one certificate for the whole deployment):
/// a certificate presented over TLS is accepted when it chains to a trusted authority, or when it is the deployment
/// certificate itself. Shared by the store client (the service towards Fuseki, D-72) and the server side of the
/// semantic service (a client's certificate, mutual TLS); the real-time process does the same towards the service.
/// </summary>
public static class DeploymentTrust
{
    /// <summary>True when the remote certificate passed the standard checks, or is the deployment certificate.</summary>
    public static bool Accepts(X509Certificate2? deployment, X509Certificate? remote, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }
        if (deployment is null || remote is null)
        {
            return false;
        }
        return string.Equals(remote.GetCertHashString(HashAlgorithmName.SHA256), deployment.GetCertHashString(HashAlgorithmName.SHA256), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The HTTP handler of the store client: the deployment certificate trusted as the server's, and presented as the
    /// client's (Fuseki does not ask for it, D-72, but a proxy in front of it may); null for the plain handler of the lab.
    /// </summary>
    public static SocketsHttpHandler StoreHandler(X509Certificate2? deployment)
    {
        var handler = new SocketsHttpHandler();
        if (deployment is not null)
        {
            handler.SslOptions.ClientCertificates = [deployment];
        }
        handler.SslOptions.RemoteCertificateValidationCallback = (_, remote, _, errors) => Accepts(deployment, remote, errors);
        return handler;
    }

    /// <summary>The <c>Authorization: Basic</c> header for a user name and a password read from a file (<c>Store:Username</c>, <c>Store:PasswordFile</c>).</summary>
    /// <exception cref="InvalidOperationException">The password file is missing or empty.</exception>
    public static AuthenticationHeaderValue BasicAuthorization(string username, string passwordFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (string.IsNullOrWhiteSpace(passwordFile))
        {
            throw new InvalidOperationException("No store password file is configured (Store:PasswordFile): the store user needs a password.");
        }
        if (!File.Exists(passwordFile))
        {
            throw new InvalidOperationException($"The store password file '{passwordFile}' does not exist (Store:PasswordFile).");
        }
        var password = File.ReadAllText(passwordFile).Trim();
        if (password.Length == 0)
        {
            throw new InvalidOperationException($"The store password file '{passwordFile}' is empty (Store:PasswordFile).");
        }
        return new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));
    }
}
