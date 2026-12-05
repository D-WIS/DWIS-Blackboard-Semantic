using DWIS.Blackboard.Contracts;
using DWIS.Blackboard.Contracts.Manifests;

namespace DWIS.Semantic.Manifest;

/// <summary>The outcome of <see cref="ManifestPreparation.Prepare"/>.</summary>
/// <param name="Completed">The manifest with validity flags added and injected variables removed. Names and namespaces are as the provider wrote them; translation happens in the graph.</param>
/// <param name="AddedValidityFlags">The variable ids that received a validity flag.</param>
/// <param name="Notes">What was dropped or guessed.</param>
public sealed record PreparedManifest(
    Blackboard.Contracts.Manifests.Manifest Completed,
    IReadOnlyList<string> AddedValidityFlags,
    IReadOnlyList<ManifestNote> Notes);

/// <summary>
/// Appendix C.2: completes the validity flags and drops injected variables. Pure: the same manifest
/// gives the same result, and a manifest that already has its flags comes back unchanged.
/// </summary>
public static class ManifestPreparation
{
    /// <summary>Note code: an injected variable was dropped (decision D-26, R-BC-3).</summary>
    public const string InjectedVariableDropped = "injected-variable-dropped";

    /// <summary>Note code: a validity flag was added for a variable (decision D-23).</summary>
    public const string ValidityFlagAdded = "validity-flag-added";

    /// <summary>Note code: the same variable id or unique name is listed more than once; the first entry is kept (note 57 of the design repository, M6.13).</summary>
    public const string DuplicateId = "duplicate-id";

    /// <summary>Note code: the manifest has no <c>InjectionInformation</c>; the default aliases are used (note 64 of the design repository, M6.13).</summary>
    public const string InjectionInformationDefaulted = "injection-information-defaulted";

    /// <summary>Completes the flags and drops injected variables.</summary>
    public static PreparedManifest Prepare(Blackboard.Contracts.Manifests.Manifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var notes = new List<ManifestNote>();
        foreach (var dropped in manifest.InjectedVariables)
        {
            notes.Add(new ManifestNote(NoteSeverity.Warning, InjectedVariableDropped,
                $"Injected variable '{dropped.InjectedName}' is not supported by the Rig Edition and was dropped.", dropped.InjectedName));
        }

        // A manifest serialised by the old DTOs may carry an explicit null here (the old performance suite's
        // ManifestFactory does); the old server took it, so the defaults of the contract apply.
        var info = manifest.InjectionInformation;
        if (info is null)
        {
            info = new InjectionInformation();
            notes.Add(new ManifestNote(NoteSeverity.Info, InjectionInformationDefaulted,
                $"The manifest has no InjectionInformation; the default aliases are used ({info.InjectedNodesNamespaceAlias}, {info.ProvidedVariablesNamespaceAlias}, {info.InjectedVariablesNamespaceAlias}, {info.InjectedVocabularyNamespaceAlias}).", null));
        }

        // The same id listed more than once (the old server's own CLI example lists DownholePressure twice among its
        // variables and its nodes): one entry is kept, the author hears about it.
        var providedVariables = KeepFirst(manifest.ProvidedVariables, v => v.VariableID, "Variable id", "the provided variables", notes);
        var injectedNodes = KeepFirst(manifest.InjectedNodes, n => n.UniqueName, "Unique name", "the injected nodes", notes);

        var alias = info.ProvidedVariablesNamespaceAlias;
        var subjectsWithFlag = new HashSet<string>(StringComparer.Ordinal);
        var flagsThemselves = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in manifest.InjectedReferences)
        {
            if (Namespaces.ToCanonical(reference.VerbURI) != Vocabulary.IsValidBy)
            {
                continue;
            }

            if (reference.Subject.NameSpace == alias)
            {
                subjectsWithFlag.Add(reference.Subject.ID);
            }

            if (reference.Object.NameSpace == alias)
            {
                flagsThemselves.Add(reference.Object.ID);
            }
        }

        var variables = new List<ProvidedVariable>(providedVariables);
        var references = new List<InjectedReference>(manifest.InjectedReferences);
        var added = new List<string>();
        foreach (var variable in providedVariables)
        {
            if (subjectsWithFlag.Contains(variable.VariableID) || flagsThemselves.Contains(variable.VariableID))
            {
                continue;
            }

            var flagId = ManifestIris.ValidityFlagId(variable.VariableID);
            variables.Add(new ProvidedVariable { VariableID = flagId, DataType = "bool", InitialValue = "true", Rank = 0, Dimensions = null });
            references.Add(new InjectedReference
            {
                Subject = new NodeIdentifier { NameSpace = alias, ID = variable.VariableID },
                VerbURI = Namespaces.ToLegacy(Vocabulary.IsValidBy),
                Object = new NodeIdentifier { NameSpace = alias, ID = flagId },
            });
            added.Add(variable.VariableID);
            notes.Add(new ManifestNote(NoteSeverity.Info, ValidityFlagAdded, $"Validity flag '{flagId}' added for variable '{variable.VariableID}'.", variable.VariableID));
        }

        var completed = manifest with
        {
            InjectionInformation = info,
            InjectedVariables = [],
            InjectedNodes = injectedNodes,
            ProvidedVariables = variables,
            InjectedReferences = references,
        };
        return new PreparedManifest(completed, added, notes);
    }

    /// <summary>Keeps the first entry of every id, in order, and notes each id that appears more than once.</summary>
    private static List<T> KeepFirst<T>(IReadOnlyList<T> entries, Func<T, string> idOf, string what, string where, List<ManifestNote> notes)
    {
        var kept = new List<T>(entries.Count);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var id = idOf(entry) ?? "";
            if (seen.TryGetValue(id, out var count))
            {
                seen[id] = count + 1;
                continue;
            }

            seen[id] = 1;
            kept.Add(entry);
        }

        foreach (var (id, count) in seen.Where(p => p.Value > 1))
        {
            notes.Add(new ManifestNote(NoteSeverity.Warning, DuplicateId,
                $"{what} '{id}' appears {count} times among {where}; the first entry is kept.", id));
        }

        return kept;
    }
}
