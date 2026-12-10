using System.Security.Cryptography.X509Certificates;
using DWIS.Blackboard.Configuration.Security;

namespace DWIS.Semantic.Host.Security;

/// <summary>
/// T-SEC-3 on the service's side (decision D-82, M6.5): whether a caller may change a provider's manifests. In production
/// the providers file binds each provider to the identities allowed; a provider not in the file may be changed by
/// nobody; an empty caller is nobody, except on a manifest a hub peer sent (its origin starts with <c>hub:</c>): the
/// real-time process that relays it carries no session identity for it, and the hub's own credentials are the trust
/// (decision D-80; open row D-86). In the lab everything is allowed. The caller of a gRPC request is its <c>caller</c>
/// field, what the real-time process logs for the session; the caller of an HTTP request in production is the subject
/// common name of the client certificate the connection presented, <c>anonymous</c> in the lab.
/// </summary>
public sealed class ManifestAuthorization
{
    /// <summary>The identity of an HTTP request in the lab, where no certificate is asked.</summary>
    public const string Anonymous = "anonymous";

    /// <summary>What the origin of a manifest a hub peer sent starts with (R-HUB-3).</summary>
    public const string HubOriginPrefix = "hub:";

    /// <summary>Creates the check over a profile and the bindings in force.</summary>
    public ManifestAuthorization(SecurityProfile profile, ProviderBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        Profile = profile;
        _bindings = bindings;
    }

    /// <summary>The check of the host's security set-up.</summary>
    public static ManifestAuthorization From(SecuritySetup security)
    {
        ArgumentNullException.ThrowIfNull(security);
        return new ManifestAuthorization(security.Profile, security.Bindings);
    }

    /// <summary>The profile in force.</summary>
    public SecurityProfile Profile { get; }

    /// <summary>The bindings in force: replaced whole when the providers file changes (D-88).</summary>
    public ProviderBindings Bindings { get => _bindings; set => _bindings = value ?? throw new ArgumentNullException(nameof(value)); }

    private ProviderBindings _bindings;

    /// <summary>
    /// Why <paramref name="caller"/> may not <paramref name="action"/> the manifests of <paramref name="provider"/> (the
    /// IRI-safe provider name of the manifest id), or null when it may. <paramref name="origin"/> is the prepare's origin,
    /// null for a removal.
    /// </summary>
    public string? Refusal(string provider, string? caller, string? origin, string action)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (Profile == SecurityProfile.Lab)
        {
            return null;
        }
        if (string.IsNullOrWhiteSpace(caller) && origin is not null && origin.StartsWith(HubOriginPrefix, StringComparison.Ordinal))
        {
            return null;
        }
        if (Bindings.Allows(provider, caller, Profile))
        {
            return null;
        }
        var who = string.IsNullOrWhiteSpace(caller) ? "An anonymous caller" : $"The caller '{caller.Trim()}'";
        return $"{who} may not {action} the manifests of provider '{provider}': not bound to it in the providers file (T-SEC-3, decision D-82).";
    }

    /// <summary>The caller of an HTTP request: the client certificate's subject common name in production, <see cref="Anonymous"/> in the lab.</summary>
    public string CallerOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Profile == SecurityProfile.Lab)
        {
            return Anonymous;
        }
        return context.Connection.ClientCertificate?.GetNameInfo(X509NameType.SimpleName, false) ?? "";
    }
}
