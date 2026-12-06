using DWIS.Blackboard.Contracts.Manifests;

namespace DWIS.Semantic.Manifest.Tests;

/// <summary>Appendix C.2: validity flags completed, injected variables dropped (R-RT-4, R-BC-3).</summary>
public sealed class ManifestPreparationTests
{
    [Fact]
    public void Every_SmartConnect_variable_gets_a_validity_flag()
    {
        var prepared = ManifestPreparation.Prepare(Fixture.SmartConnect());

        prepared.AddedValidityFlags.Should().HaveCount(254);
        prepared.Completed.ProvidedVariables.Should().HaveCount(508);
        prepared.Completed.InjectedReferences.Should().HaveCount(1537 + 254);
        prepared.Completed.InjectedNodes.Should().HaveCount(391);
        prepared.Notes.Should().OnlyContain(n => n.Code == ManifestPreparation.ValidityFlagAdded && n.Severity == NoteSeverity.Info);

        var flag = prepared.Completed.ProvidedVariables.Single(v => v.VariableID == "circulationBaseOil10s_volume_validitySignal");
        flag.Should().BeEquivalentTo(new ProvidedVariable { VariableID = "circulationBaseOil10s_volume_validitySignal", DataType = "bool", InitialValue = "true", Rank = 0 });
        prepared.Completed.InjectedReferences.Should().ContainEquivalentOf(new InjectedReference
        {
            Subject = Fixture.Variables("circulationBaseOil10s_volume"),
            VerbURI = "http://ddhub.no/IsValidBy",
            Object = Fixture.Variables("circulationBaseOil10s_volume_validitySignal"),
        });
    }

    [Fact]
    public void A_variable_that_already_has_a_flag_gets_none_and_the_flag_gets_none_either()
    {
        var manifest = Fixture.Small(new InjectedReference { Subject = Fixture.Variables("spp"), VerbURI = "http://d-wis.org/IsValidBy", Object = Fixture.Variables("sppOk") }) with
        {
            ProvidedVariables = [new ProvidedVariable { VariableID = "spp", DataType = "double" }, new ProvidedVariable { VariableID = "sppOk", DataType = "bool" }],
        };

        var prepared = ManifestPreparation.Prepare(manifest);

        prepared.AddedValidityFlags.Should().BeEmpty();
        prepared.Completed.ProvidedVariables.Should().HaveCount(2);
    }

    [Fact]
    public void Preparing_twice_changes_nothing_the_second_time()
    {
        var once = ManifestPreparation.Prepare(Fixture.SmartConnect());

        var twice = ManifestPreparation.Prepare(once.Completed);

        twice.AddedValidityFlags.Should().BeEmpty();
        twice.Completed.Should().BeEquivalentTo(once.Completed);
    }

    [Fact]
    public void Injected_variables_are_dropped_with_one_warning_each()
    {
        var manifest = Fixture.Small() with
        {
            InjectedVariables = [new InjectedVariable { InjectedName = "mirror1", DataType = "double" }, new InjectedVariable { InjectedName = "mirror2", DataType = "double" }],
        };

        var prepared = ManifestPreparation.Prepare(manifest);

        prepared.Completed.InjectedVariables.Should().BeEmpty();
        prepared.Notes.Where(n => n.Code == ManifestPreparation.InjectedVariableDropped).Select(n => n.Subject).Should().Equal("mirror1", "mirror2");
        prepared.Notes.Where(n => n.Code == ManifestPreparation.InjectedVariableDropped).Should().OnlyContain(n => n.Severity == NoteSeverity.Warning);
    }

    [Fact]
    public void The_original_manifest_is_not_changed()
    {
        var manifest = Fixture.Small();
        var before = ManifestJson.Serialize(manifest);

        ManifestPreparation.Prepare(manifest);

        ManifestJson.Serialize(manifest).Should().Be(before);
    }

    [Fact]
    public void A_manifest_without_injection_information_gets_the_default_aliases_and_a_note()
    {
        // Note 64 of the design repository (M6.13): the old DTOs serialise an explicit null, which the old server took.
        const string json = """
            {
              "ManifestName": "bare",
              "Provider": { "Name": "Rig", "Company": "Test" },
              "InjectionInformation": null,
              "InjectedVariables": null,
              "InjectedNodes": [ { "TypeDictionaryURI": "Measurement", "UniqueName": "spp#01" } ],
              "InjectedReferences": [ { "Subject": { "NameSpace": "Nodes", "ID": "spp#01" }, "VerbURI": "http://ddhub.no/HasDynamicValue", "Object": { "NameSpace": "ProvidedVariables", "ID": "spp" } } ],
              "ProvidedVariables": [ { "VariableID": "spp", "DataType": "double" } ]
            }
            """;

        var prepared = ManifestPreparation.Prepare(ManifestJson.Parse(json));

        prepared.Completed.InjectionInformation.Should().BeEquivalentTo(new InjectionInformation());
        prepared.AddedValidityFlags.Should().Equal("spp");
        prepared.Notes.Should().NotContain(n => n.Code == "injection-information-defaulted", "the contract reads a null as the default aliases itself since 1.0.0-edge.10 (M6.3), so the service has nothing to default and nothing to say");

        // The graph builds on the defaults as if the manifest had declared them.
        var graph = ManifestGraphBuilder.Build(prepared);
        graph.Notes.Should().BeEmpty();
        graph.References.Should().Be(1 + 1);
    }

    [Fact]
    public void A_repeated_variable_id_or_unique_name_is_kept_once_with_a_warning()
    {
        // Note 57 of the design repository (M6.13): the old server's CLI example lists DownholePressure twice in both lists.
        var manifest = Fixture.Small() with
        {
            ProvidedVariables = [new ProvidedVariable { VariableID = "spp", DataType = "double" }, new ProvidedVariable { VariableID = "spp", DataType = "float" }, new ProvidedVariable { VariableID = "wob", DataType = "double" }],
            InjectedNodes =
            [
                new InjectedNode { UniqueName = "spp#01", TypeDictionaryURI = "Measurement" },
                new InjectedNode { UniqueName = "spp#01", TypeDictionaryURI = "Measurement" },
                new InjectedNode { UniqueName = "spp#01", TypeDictionaryURI = "Measurement" },
                new InjectedNode { UniqueName = "window", TypeDictionaryURI = "TimeWindow" },
            ],
        };

        var prepared = ManifestPreparation.Prepare(manifest);

        prepared.Completed.ProvidedVariables.Select(v => v.VariableID).Should().Equal("spp", "wob", "spp_validitySignal", "wob_validitySignal");
        prepared.Completed.ProvidedVariables[0].DataType.Should().Be("double", "the first entry is kept");
        prepared.Completed.InjectedNodes.Select(n => n.UniqueName).Should().Equal("spp#01", "window");
        prepared.AddedValidityFlags.Should().Equal("spp", "wob");
        var duplicates = prepared.Notes.Where(n => n.Code == ManifestPreparation.DuplicateId).ToList();
        duplicates.Should().HaveCount(2).And.OnlyContain(n => n.Severity == NoteSeverity.Warning && n.Subject == (n.Message.StartsWith("Variable") ? "spp" : "spp#01"));
        duplicates.Select(n => n.Message).Should().Equal(
            "Variable id 'spp' appears 2 times among the provided variables; the first entry is kept.",
            "Unique name 'spp#01' appears 3 times among the injected nodes; the first entry is kept.");
    }
}
