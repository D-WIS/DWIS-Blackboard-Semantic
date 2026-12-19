using System.Text.RegularExpressions;
using VDS.RDF;
using VDS.RDF.Parsing;

namespace DWIS.Semantic.QueryRegistration;

/// <summary>
/// Whether a query has an ORDER BY clause (decision D-92, the old server's pull request 12). With one, the order of
/// the rows has a meaning, so a diff of the query also reports a change of order (<see cref="QueryDiff.Ordered"/>).
/// </summary>
public static partial class SparqlOrderBy
{
    /// <summary>
    /// True when the text parses as a SPARQL query with an ORDER BY. A text the parser cannot read (the store may
    /// still answer it) is searched for the words instead, with its string literals and comments taken out.
    /// </summary>
    public static bool Has(string? sparql)
    {
        if (string.IsNullOrWhiteSpace(sparql))
        {
            return false;
        }

        try
        {
            return new SparqlQueryParser().ParseFromString(sparql).OrderBy is not null;
        }
        catch (RdfException)
        {
            return OrderByWords().IsMatch(LiteralsAndComments().Replace(sparql, " "));
        }
    }

    [GeneratedRegex(@"\bORDER\s+BY\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OrderByWords();

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'|#[^\r\n]*")]
    private static partial Regex LiteralsAndComments();
}
