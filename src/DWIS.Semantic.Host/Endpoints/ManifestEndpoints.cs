using System.Text.Json;
using DWIS.Blackboard.Contracts.Manifests;
using DWIS.Blackboard.Contracts.Reports;
using DWIS.Semantic.Host.Security;
using DWIS.Semantic.Ingest;
using DWIS.Semantic.Store;
using Microsoft.AspNetCore.Http.HttpResults;

namespace DWIS.Semantic.Host.Endpoints;

/// <summary>
/// <c>/api/v1/manifests</c> (specification 3.4): <c>POST</c> runs the whole pipeline with no OPC UA
/// endpoints and answers with the report of Appendix C.9 (a manifest whose id is live is replaced);
/// <c>PUT {provider}/{name}</c> does the same for a manifest whose id must match the route (C.7, update);
/// <c>DELETE {provider}/{name}</c> drops its graphs (C.7, remove); <c>GET</c> lists the live manifests
/// from their provenance; <c>GET {provider}/{name}</c> returns a stored report; <c>POST validate</c> runs the
/// pure part of the pipeline only (C.2 to C.5) and answers with its report, nothing written (Appendix I, the
/// DevKit's <c>validate_manifest</c>; M5.11). In production a write (<c>POST</c>, <c>PUT</c>, <c>DELETE</c>) whose
/// caller, the client certificate's common name, is not bound to the provider in the providers file answers 403 with
/// the reason (T-SEC-3, D-82, M6.5).
/// </summary>
public static class ManifestEndpoints
{
    /// <summary>Maps the routes.</summary>
    public static RouteGroupBuilder MapManifests(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/manifests");
        group.MapPost("/", (HttpContext context, IngestPipeline pipeline, VocabularyState vocabulary, ManifestAuthorization authorization, ILogger<IngestPipeline> logger, CancellationToken cancellationToken) =>
            InjectAsync(context, null, pipeline, vocabulary, authorization, logger, cancellationToken));
        group.MapPut("/{provider}/{name}", (string provider, string name, HttpContext context, IngestPipeline pipeline, VocabularyState vocabulary, ManifestAuthorization authorization, ILogger<IngestPipeline> logger, CancellationToken cancellationToken) =>
            InjectAsync(context, $"{provider}/{name}", pipeline, vocabulary, authorization, logger, cancellationToken));
        group.MapPost("/validate", ValidateAsync);
        group.MapDelete("/{provider}/{name}", RemoveAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/{provider}/{name}", GetAsync);
        return group;
    }

    /// <summary>The 503 to answer while the vocabulary is not loaded, or null.</summary>
    private static ProblemHttpResult? VocabularyProblem(VocabularyState vocabulary) =>
        vocabulary.Model is null ? TypedResults.Problem(vocabulary.Error ?? "The vocabulary is not loaded yet.", statusCode: StatusCodes.Status503ServiceUnavailable, title: "Vocabulary not loaded") : null;

    /// <summary>The 403 to answer when the caller may not change the provider's manifests (T-SEC-3), or null.</summary>
    private static ProblemHttpResult? Refusal(HttpContext context, ManifestAuthorization authorization, ManifestId id, string action, ILogger logger)
    {
        if (authorization.Refusal(id.Provider, authorization.CallerOf(context), null, action) is { } reason)
        {
            Log.ManifestRefused(logger, id.Value, action, reason);
            return TypedResults.Problem(reason, statusCode: StatusCodes.Status403Forbidden, title: "Not allowed");
        }
        return null;
    }

    /// <summary>Reads the manifest of the request body and checks that it has an id; else the problem to answer.</summary>
    private static async Task<(Blackboard.Contracts.Manifests.Manifest? Manifest, ManifestId? Id, ProblemHttpResult? Problem)> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        Blackboard.Contracts.Manifests.Manifest manifest;
        try
        {
            manifest = await ManifestJson.ParseAsync(request.Body, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException e)
        {
            return (null, null, TypedResults.Problem(e.Message, statusCode: StatusCodes.Status400BadRequest, title: "Not a manifest"));
        }

        if (string.IsNullOrWhiteSpace(manifest.Provider?.Name) || string.IsNullOrWhiteSpace(manifest.ManifestName))
        {
            return (null, null, TypedResults.Problem("A manifest needs a provider name and a manifest name.", statusCode: StatusCodes.Status400BadRequest, title: "Not a manifest"));
        }

        try
        {
            return (manifest, ManifestId.Of(manifest), null);
        }
        catch (ArgumentException e)
        {
            return (null, null, TypedResults.Problem(e.Message, statusCode: StatusCodes.Status400BadRequest, title: "Not a manifest"));
        }
    }

    private static async Task<Results<JsonHttpResult<IngestionReport>, ProblemHttpResult>> ValidateAsync(HttpRequest request, VocabularyState vocabulary, ILogger<IngestPipeline> logger, CancellationToken cancellationToken)
    {
        var (manifest, id, problem) = await ReadAsync(request, cancellationToken).ConfigureAwait(false);
        problem ??= VocabularyProblem(vocabulary);
        if (problem is not null)
        {
            return problem;
        }

        var staged = IngestPipeline.Prepare(manifest!, vocabulary.Model!, vocabulary.Policy);
        Log.ManifestValidated(logger, id!.Value, staged.Accepted, staged.Report.Counts.Errors, staged.Report.Counts.Warnings);
        return TypedResults.Json(staged.Report, ReportJson.Options);
    }

    private static async Task<Results<JsonHttpResult<IngestionReport>, ProblemHttpResult>> InjectAsync(HttpContext context, string? routeId, IngestPipeline pipeline, VocabularyState vocabulary, ManifestAuthorization authorization, ILogger<IngestPipeline> logger, CancellationToken cancellationToken)
    {
        var (manifest, id, problem) = await ReadAsync(context.Request, cancellationToken).ConfigureAwait(false);
        problem ??= id is null ? null : Refusal(context, authorization, id, routeId is null ? "inject" : "update", logger);
        problem ??= VocabularyProblem(vocabulary);
        if (problem is not null)
        {
            return problem;
        }

        var model = vocabulary.Model!;
        if (routeId is not null && routeId != id!.Value)
        {
            return TypedResults.Problem($"The manifest's id is '{id.Value}', the route says '{routeId}'. A manifest is updated under its own id; use POST or the matching route.", statusCode: StatusCodes.Status400BadRequest, title: "Id mismatch");
        }

        try
        {
            var report = await pipeline.InjectAsync(manifest!, model, vocabulary.Policy, cancellationToken).ConfigureAwait(false);
            Log.ManifestInjected(logger, id!.Value, report.Accepted, report.Counts.Errors, report.Counts.Warnings, report.Statistics.Asserted, report.Statistics.PreprocessingMs, report.Statistics.CommitMs);
            return TypedResults.Json(report, ReportJson.Options);
        }
        catch (StoreException e)
        {
            Log.StoreRefusedWrite(logger, e, id!.Value);
            return TypedResults.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway, title: "Store error");
        }
    }

    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RemoveAsync(string provider, string name, HttpContext context, IngestPipeline pipeline, ManifestAuthorization authorization, ILogger<IngestPipeline> logger, CancellationToken cancellationToken)
    {
        var id = ManifestId.Parse($"{provider}/{name}");
        if (id is null)
        {
            return TypedResults.NotFound();
        }
        if (Refusal(context, authorization, id, "remove", logger) is { } refused)
        {
            return refused;
        }

        try
        {
            if (!await pipeline.RemoveAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return TypedResults.NotFound();
            }

            Log.ManifestRemoved(logger, id.Value);
            return TypedResults.NoContent();
        }
        catch (StoreException e)
        {
            return TypedResults.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway, title: "Store error");
        }
    }

    private static async Task<Results<Ok<IReadOnlyList<ManifestSummary>>, ProblemHttpResult>> ListAsync(IngestPipeline pipeline, CancellationToken cancellationToken)
    {
        try
        {
            return TypedResults.Ok(await pipeline.ListAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (StoreException e)
        {
            return TypedResults.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway, title: "Store error");
        }
    }

    private static async Task<Results<ContentHttpResult, NotFound, ProblemHttpResult>> GetAsync(string provider, string name, IngestPipeline pipeline, CancellationToken cancellationToken)
    {
        var id = ManifestId.Parse($"{provider}/{name}");
        if (id is null)
        {
            return TypedResults.NotFound();
        }

        try
        {
            var report = await pipeline.GetReportAsync(id, cancellationToken).ConfigureAwait(false);
            return report is null ? TypedResults.NotFound() : TypedResults.Content(ReportJson.Serialize(report), "application/json");
        }
        catch (StoreException e)
        {
            return TypedResults.Problem(e.Message, statusCode: StatusCodes.Status502BadGateway, title: "Store error");
        }
    }
}
