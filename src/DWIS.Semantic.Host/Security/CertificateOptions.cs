using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DWIS.Semantic.Host.Security;

/// <summary>
/// Where the deployment certificate of Appendix E.2 is (the <c>Semantic:Certificate</c> section; decision D-68): a PEM
/// certificate file and a PEM private key file, the key's password in a file of its own when the key is encrypted.
/// The production profile needs the pair; the lab profile ignores it. The same shape as the real-time process's
/// <c>RealTime:Certificate</c> section.
/// </summary>
public sealed class CertificateOptions
{
    /// <summary>The PEM file with the certificate (and its chain, if any); empty means none mounted.</summary>
    public string File { get; set; } = "";

    /// <summary>The PEM file with the private key (PKCS#8 or the RSA form); empty means none mounted.</summary>
    public string KeyFile { get; set; } = "";

    /// <summary>A file holding the password of an encrypted private key; empty for a key in the clear.</summary>
    public string KeyPasswordFile { get; set; } = "";

    /// <summary>True when both the certificate and the key file are named.</summary>
    public bool IsSet => !string.IsNullOrWhiteSpace(File) && !string.IsNullOrWhiteSpace(KeyFile);

    /// <summary>Loads the certificate with its private key; the reason of every failure is in the message.</summary>
    /// <exception cref="InvalidOperationException">No file is named, a file is missing or unreadable, or the key does not match the certificate.</exception>
    public X509Certificate2 Load()
    {
        if (!IsSet)
        {
            throw new InvalidOperationException("No deployment certificate is configured: set Semantic:Certificate:File and Semantic:Certificate:KeyFile to the PEM files of the certificate and its private key (Appendix E.2, decision D-68).");
        }
        if (!System.IO.File.Exists(File))
        {
            throw new InvalidOperationException($"The deployment certificate file '{File}' does not exist (Semantic:Certificate:File).");
        }
        if (!System.IO.File.Exists(KeyFile))
        {
            throw new InvalidOperationException($"The private key file '{KeyFile}' does not exist (Semantic:Certificate:KeyFile).");
        }
        try
        {
            X509Certificate2 loaded;
            if (string.IsNullOrWhiteSpace(KeyPasswordFile))
            {
                loaded = X509Certificate2.CreateFromPemFile(File, KeyFile);
            }
            else
            {
                if (!System.IO.File.Exists(KeyPasswordFile))
                {
                    throw new InvalidOperationException($"The key password file '{KeyPasswordFile}' does not exist (Semantic:Certificate:KeyPasswordFile).");
                }
                var password = System.IO.File.ReadAllText(KeyPasswordFile).Trim();
                loaded = X509Certificate2.CreateFromEncryptedPemFile(File, password, KeyFile);
            }
            // A certificate made from PEM holds an ephemeral key on Windows; TLS wants an exportable, persisted one.
            using (loaded)
            {
                return X509CertificateLoader.LoadPkcs12(loaded.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
            }
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception e) when (e is CryptographicException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidOperationException($"The deployment certificate could not be read from '{File}' and '{KeyFile}': {e.Message}", e);
        }
    }
}
