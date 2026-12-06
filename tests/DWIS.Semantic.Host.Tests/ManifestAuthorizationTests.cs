using DWIS.Blackboard.Configuration.Security;
using DWIS.Semantic.Host.Security;

namespace DWIS.Semantic.Host.Tests;

/// <summary>T-SEC-3 on the service's side without a host (D-82, M6.5): the check over a providers file in both profiles.</summary>
public sealed class ManifestAuthorizationTests
{
    private static readonly ProviderBindings Bindings = ProviderBindings.Parse("""{ "providers": [ { "name": "Acme", "identities": [ "alice", "DWIS Blackboard deployment" ] }, { "name": "Nobody", "identities": [] } ] }""");

    [Fact]
    public void In_production_only_a_bound_caller_may_change_a_providers_manifests()
    {
        var check = new ManifestAuthorization(SecurityProfile.Production, Bindings);

        check.Refusal("Acme", "alice", "local", "prepare").Should().BeNull();
        check.Refusal("Acme", "DWIS Blackboard deployment", null, "remove").Should().BeNull("a certificate's common name is an identity too");
        check.Refusal("Acme", "bob", "local", "prepare").Should().Contain("'bob'").And.Contain("'Acme'").And.Contain("prepare").And.Contain("T-SEC-3");
        check.Refusal("Other", "alice", "local", "prepare").Should().Contain("'Other'", "a provider not in the file may be changed by nobody");
        check.Refusal("Nobody", "alice", "local", "update").Should().NotBeNull("a provider with no identity may be changed by nobody");
        check.Refusal("acme", "alice", "local", "prepare").Should().NotBeNull("provider names compare exactly");
        check.Refusal("Acme", "", "local", "prepare").Should().StartWith("An anonymous caller", "an empty caller is nobody on a local manifest");
        check.Refusal("Acme", null, null, "remove").Should().NotBeNull("a removal with no caller is refused");
    }

    [Fact]
    public void A_hub_peers_manifest_passes_without_a_caller_but_not_with_a_wrong_one()
    {
        var check = new ManifestAuthorization(SecurityProfile.Production, Bindings);

        check.Refusal("Acme", "", "hub:rig-7:peer", "prepare").Should().BeNull("the hub's credentials are the trust (D-80, D-86)");
        check.Refusal("Other", "", "hub:rig-7:peer", "prepare").Should().BeNull("even for a provider not in the file");
        check.Refusal("Acme", "bob", "hub:rig-7:peer", "prepare").Should().NotBeNull("a caller that is given is checked whatever the origin");
    }

    [Fact]
    public void In_the_lab_everything_is_allowed_and_without_a_file_production_allows_nobody()
    {
        var lab = new ManifestAuthorization(SecurityProfile.Lab, ProviderBindings.Empty);
        lab.Refusal("Acme", "anonymous", "local", "prepare").Should().BeNull();
        lab.Refusal("Other", "", null, "remove").Should().BeNull();

        var production = new ManifestAuthorization(SecurityProfile.Production, ProviderBindings.Empty);
        production.Refusal("Acme", "alice", "local", "prepare").Should().NotBeNull("no file, no binding");
    }
}
