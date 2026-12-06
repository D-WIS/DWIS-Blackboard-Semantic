using DWIS.Blackboard.Configuration.Security;

namespace DWIS.Semantic.Host.Security;

/// <summary>
/// The <c>Semantic</c> section: the security profile, the deployment certificate and the providers file (specification
/// section 7, decisions D-68, D-69, D-72, D-82). The types are the Configuration package's since M6.5 (note 79).
/// </summary>
public sealed class SecurityOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Semantic";

    /// <summary><c>production</c> (the default) or <c>lab</c>; the host takes the plain variable <c>DWIS_PROFILE</c> as this setting's default (D-69).</summary>
    public string Profile { get; set; } = SecurityProfiles.ProductionName;

    /// <summary>The deployment certificate (Appendix E.2); the production profile needs it.</summary>
    public CertificateOptions Certificate { get; set; } = new();

    /// <summary>The providers file of T-SEC-3 (D-82): which identities may change a provider's manifests; the production profile needs it, the lab profile allows everything.</summary>
    public ProviderOptions Providers { get; set; } = new();

    /// <summary>The parsed profile.</summary>
    /// <exception cref="ArgumentException">The name is neither <c>production</c> nor <c>lab</c>.</exception>
    public SecurityProfile SecurityProfile => SecurityProfiles.Parse(Profile);
}
