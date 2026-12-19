# DWIS Blackboard Rig Edition: semantic service

Part of DWIS Blackboard Rig Edition (GitHub topic `dwis-blackboard-rig-edition`); design and decisions in [DWIS-Blackboard-Design](https://github.com/D-WIS/DWIS-Blackboard-Design).

**Holds:** the semantic service: the `DWIS.Semantic.*` libraries (manifest, validation, store, query registration), the host, unit and contract tests, the Dockerfile.

**Produces:** image `digiwells/dwis.blackboard.semantic` (`sha-<commit>` and `edge` from every merge to `main`; the version from a tag, `latest` for a stable one); the five libraries as NuGet packages `DWIS.Semantic.Manifest`, `.Validation`, `.Store`, `.Ingest` and `.QueryRegistration` (decision D-85), `1.0.0-edge.<run>` from every merge and the released versions from tags, each release with its page, the packages and the image's SBOM attached.

**Depends on:** `DWIS-Blackboard-Contracts`; Apache Jena Fuseki as the store (image built in `DWIS-Blackboard-Tests`).

## Layout

One solution, `DWIS.Blackboard.Semantic.slnx`, .NET 10, with the libraries of specification 3.2:

| Project | Responsibility |
|---|---|
| `src/DWIS.Semantic.Manifest` | manifest JSON to RDF, namespace translation, validity flag completion, core-versus-rest split |
| `src/DWIS.Semantic.Validation` | pre-processing pass: term checks, domain and range, SHACL with dotNetRDF, unit dimensions, the validation policy; the rule catalogue is its [README](src/DWIS.Semantic.Validation/README.md) |
| `src/DWIS.Semantic.Store` | store client (`ITripleStore`: named graphs, SPARQL query with time and row limits, update, SHACL endpoint, health) behind a store-agnostic interface; `FusekiStore` first |
| `src/DWIS.Semantic.QueryRegistration` | the ported `QueryManager` (one entry per query text, owners, the stored answer as the snapshot of a new subscriber, diffs by row value (and by order for a query with an ORDER BY, decision D-92), one evaluation at a time), `StoreQueryEvaluator` (a SELECT on the live dataset under the query limits; a cut answer counts as a failure), `QueryRoundObserver` (a round after every commit, remove and re-derive, its diffs to the `IQueryDiffSink`s) and `QueryDiffBroadcaster` (the sink that fans the diffs out to the gRPC streams and the server-sent events, one bounded queue per subscriber) |
| `src/DWIS.Semantic.Ingest` | the injection pipeline (`IngestPipeline`): prepare (names, triples, pre-processing pass, core-versus-rest split) and commit (the asserted graph; then the inferred graph, derived by the SPARQL rules of `inference-rules.json` from the staging graph over the closed vocabulary and units (decisions D-47, D-64 and D-65, M5.6: every rule listed, on or off, with a description; the subproperty, inverse, someValuesFrom and subclass rules on, the domain and range rules off by default, without the `DWISVerb` values and the `DWISNoun` types) and reduced by `inference-answer.sparql` to what the live data lacks; the view `/dwis-inf` is no longer asked; then the provenance; quarantine when rejected); manifest ids `{provider}/{name}` and the graph names of Appendix C.8 |
| `src/DWIS.Semantic.Host` | the service: HTTP routes under `/api/v1` (below), the five configuration layers of specification section 8 through `DWIS.Blackboard.Configuration`, the vocabulary read from the store at start-up, health |
| `tests/<project>.Tests` | one xUnit project per library; the store's and the host's tests run against a real Fuseki, and since M5.8 the security tests against a second one that serves HTTPS and asks a password (`SecuredFusekiFixture`: the same image with `--https`, `--passwd` and `--auth=basic`, the files made by the test) |

Shared settings live in `Directory.Build.props` (nullable, analyzers, warnings as errors, .NET 10) and `Directory.Packages.props` (central package versions). Tests use xUnit v3 on the Microsoft Testing Platform (opt-in in `global.json`) with FluentAssertions 7.

## Building and running

```bash
dotnet build DWIS.Blackboard.Semantic.slnx -c Release
```

```bash
dotnet test DWIS.Blackboard.Semantic.slnx -c Release --no-build --report-trx --results-directory TestResults
```

```bash
docker build -t digiwells/dwis.blackboard.semantic:dev .
```

### The host

Routes of milestone 1 (specification 3.4), all under `/api/v1`:

| Route | What it does |
|---|---|
| `POST /manifests` | takes a manifest JSON (the `DWIS.API.DTO` shape, either namespace), runs the pipeline and writes the asserted, inferred and provenance graphs; answers with the report of Appendix C.9 (`accepted`, findings, `live`, statistics). Same manifest again: the stored report, nothing written; a live id with other content: replaced |
| `POST /manifests/validate` | runs the pure part of the pipeline on a manifest JSON (names and validity flags, the triples, the pre-processing pass, the split: Appendix C.2 to C.5) and answers with the report so far (`accepted`, the findings, `live`; no statistics); nothing is written, no manifest goes live. What the DevKit's `validate_manifest` tool calls (Appendix I, M5.11) |
| `PUT /manifests/{provider}/{name}` | the same for a manifest whose own id must match the route (C.7, update); the graphs are replaced in one update once the new ones are computed, so a reader sees the old manifest, the new one or none, never a mix |
| `DELETE /manifests/{provider}/{name}` | drops the manifest's graphs, quarantine included (C.7, remove); 204, or 404 when the id is not live |
| `GET /manifests`, `GET /manifests/{provider}/{name}` | the live manifests from their provenance, each with its `origin` (`local`, or `hub:{group}:{sender}` for a manifest a peer sent through the hub, as the real-time process says at prepare; M5.3); one stored report |
| `GET /sparql?query=`, `POST /sparql` | SPARQL 1.1 protocol, read-only, with the time and row limits of `Query:TimeoutSeconds` and `Query:RowLimit`; `http://ddhub.no/` IRIs in the query are read as `http://d-wis.org/`; results JSON, CSV or XML for tables, Turtle or N-Triples for graphs by `Accept`; `DWIS-Truncated: true` when a limit cut the answer |
| `GET /vocabulary` | the version in force, the two graph IRIs, sizes, the policy |
| `PUT /vocabulary` | `{"version": "…"}`: switch to a version whose graphs the loader has put in the store (404 when they are not there), drop the previous version's graphs so that the inference rules read one vocabulary (a version loaded without its closure markers is refused, 404 with the reason), re-derive every live manifest from the manifest JSON kept with its provenance (prepare and commit again); answers with one line per manifest and the list of those that became core-only, the signal to load the previous version again and put it back (C.7) |
| `POST /queries` | `{"query": "SELECT …"}`: registers the query for the owner `http` (the same text is the same query) and answers with its id and full answer (`variables`, `rows`); 400 when it cannot be answered |
| `DELETE /queries/{id}` | releases the `http` owner; the query lives on while a stream owns it; 404 when the owner did not hold it |
| `GET /queries/{id}/events` | server-sent events: `snapshot` (the full answer) then one `diff` (`added`, `removed` rows; `ordered`, all the rows in their order, when the query has an ORDER BY and the order moved, decision D-92) after every commit, remove or re-derive; the stream owns the query while it is open; 404 for an unknown id |
| `GET /health` | 200 when the store answers and the vocabulary is loaded, else 503 with the reason per check |

The gRPC service of specification 3.3 (`proto/semantic.proto` in DWIS-Blackboard-Contracts, decision D-10) is served on port 8081: HTTP/2 without TLS inside the Docker network in the lab profile (a `Grpc.Net.Client` channel on `http://semantic:8081`), HTTP/2 over TLS with the client certificate required in production (`https://semantic:8081`; see "Security profiles" below). It keeps a port of its own in both profiles: without TLS there is no protocol negotiation, so Kestrel serves HTTP/2 only on an endpoint that is HTTP/2 only (the `Kestrel` section of `appsettings.json`; the HTTP API stays on 8080), and with TLS nothing changes for the clients. Since M3.3: `PrepareManifest` (validate, pre-reason, stage in memory; the variables to create with their validity flags; identical live content answers `already_live`), `CommitManifest` (the staged manifest goes live with the OPC UA endpoints the real-time process reports, kept in the graph `http://d-wis.org/endpoints`), `AbortManifest`, `RemoveManifest` (the endpoints go with the manifest), `ListManifests` (with the variables and the endpoints, for the rebuild after a restart), `Query` (a SELECT under the query limits), `GetResources` (individuals and sentences of the asserted graphs), `GetVocabulary`. A staged manifest waits `Staging:TimeLimitSeconds` (60) for its commit, then its entry is dropped and a commit answers NOT_FOUND. Since M3.4: `RegisterQuery` (a SELECT for an owner, the session id the real-time process reports, `real-time` when empty; the answer is the full snapshot: the stored answer of the query, evaluated only when the query has none), `UnregisterQuery`, `ReleaseOwner` (a session closed), `WatchQueries` (one stream per real-time process with every diff of every registered query after each change; a stream that falls 10,000 diffs behind is ended with RESOURCE_EXHAUSTED and the watcher registers again; since M5.1 a registration names its watcher and a stream opened with `fresh` first releases every owner that watcher registered before, as `ReleaseOwner` would, decision D-61). Nothing is persisted: after a restart of the service the registrations are gone and the streams end; the real-time process reconnects and registers again (R-SEM-7).

Settings (defaults in code, then `appsettings.json`, the shared file `DWIS_CONFIG_FILE`, environment variables `DWIS__Section__Key`, command line `--Section:Key=`): `Semantic:Profile` (`production`, or `lab`; the plain variable `DWIS_PROFILE` is its default), `Semantic:Certificate:File`, `KeyFile`, `KeyPasswordFile` (the deployment certificate, below), `Store:BaseUrl` (`http://localhost:3030/`; `https://` in production), `Store:Username` and `Store:PasswordFile` (the store's user and the file with its password, production), `Store:LiveDataset`, `Store:QuarantineDataset`, `Store:InferenceDataset`, `Vocabulary:Version` (`2026-10-14`: the graphs `http://d-wis.org/vocabulary/{version}` and `http://d-wis.org/units/{version}`, put there by the loader of the compose stack in `DWIS-Blackboard-Tests`), `Vocabulary:RetrySeconds`, `Validation:PolicyFile` (the policy of decisions D-45 and D-46; empty means every rule at its designed level), `Query:TimeoutSeconds`, `Query:RowLimit`, `Staging:TimeLimitSeconds`, `Inference:RulesFile` and `Inference:AnswerFile` (a rules file and a SPARQL CONSTRUCT file in place of the embedded `inference-rules.json` and `inference-answer.sparql` of `DWIS.Semantic.Ingest`, decisions D-64 and D-65; both name the staging graph as `{source}` and the scratch graph as `{scratch}`; empty means the embedded ones; see "Reasoning rules" below). The effective configuration with the source of each value is logged at start-up, and so are the reasoning rules that are on and off.

Run it against the compose stack of `DWIS-Blackboard-Tests` (Fuseki on `localhost:3030`, vocabulary loaded), in the lab profile:

```bash
DWIS_PROFILE=lab dotnet run --project src/DWIS.Semantic.Host -- --Validation:PolicyFile=../DWIS-Blackboard-Tests/fixtures/vocabulary/validation-policy.json
```

### Security profiles

The service runs the **production** profile unless `DWIS_PROFILE=lab` (or `Semantic:Profile`) says otherwise (specification section 7, R-SEC-1 to R-SEC-3, Appendix E; decisions D-69 and D-72; milestone 5.8). Production: both ports serve TLS from the deployment certificate of Appendix E.2, a PEM certificate and a PEM key named by `Semantic:Certificate:File` and `Semantic:Certificate:KeyFile` (`KeyPasswordFile` for an encrypted key, decision D-68), the same files the real-time process takes; every call, gRPC or HTTP, must present a client certificate, accepted when it chains to an authority the host trusts or when it is the deployment certificate itself (one certificate for the whole deployment: the real-time process presents it, and so must the tools until the HTTP API opens with tokens, D-16). The store is reached over TLS only (`Store:BaseUrl` must be `https://`; Fuseki serves it from the same certificate, turned into a PKCS12 keystore by the install step, `--https`), the certificate trusted the same way, and with a user name and a password (`Store:Username`, `Store:PasswordFile`; Fuseki's `--passwd` file and `--auth=basic`): Fuseki cannot ask for a client certificate, so the password is the service's identity towards the store. Without the certificate, with a plain store address, without the store credentials or without the providers file the service refuses to start and says so on its error output.

Who may change what (T-SEC-3, decision D-82, M6.5): the providers file named by `Semantic:Providers:File` (`/config/providers.json` by default; the same file the real-time process mounts as `RealTime:Providers:File`) binds each provider name to the identities allowed to inject, update and delete its manifests: `{ "providers": [ { "name": "provider-a", "identities": [ "provider-a", "CN-of-a-client-certificate" ] } ] }`, read at start-up through `DWIS.Blackboard.Configuration.Security.ProviderBindings` and again within two seconds of a change, no restart, a file that fails to parse logged and the bindings in force kept (decision D-88, `ProvidersFileWatch`). The provider name is the manifest's, made IRI-safe (the first segment of the manifest id, case included). In production a `PrepareManifest` or `RemoveManifest` whose `caller` (the identity of the OPC UA session, which the real-time process fills in: the user name of a `UserName` token or the subject common name of a client certificate) is not bound to the manifest's provider answers `PERMISSION_DENIED` with the reason, before the vocabulary is even looked at; a provider not in the file may be changed by nobody; an empty caller is nobody, except on a manifest a hub peer sent (its origin starts with `hub:`), which the hub's credentials vouch for. On the HTTP API the caller is the subject common name of the client certificate the connection presented, so a tool that injects through the API in production is bound under that name (the deployment certificate's, until the API opens with tokens). A refused request answers 403 with the reason and leaves a warning in the log. In the lab profile everything is allowed, the HTTP caller is `anonymous` and the file is not read.

Lab (`DWIS_PROFILE=lab`): plain HTTP on both ports and towards the store, no password, nothing asked of the clients; the first log line after the effective configuration says `LAB PROFILE: no security` (T-SEC-5). The compose stack of `DWIS-Blackboard-Tests` runs this profile; its production profile, with the certificate and the password made at start, came with milestone 5.9, and takes the providers file in M6.6.

### Contract tests

`tests/DWIS.Semantic.Store.Tests` and `tests/DWIS.Semantic.Host.Tests` run against a real Fuseki with the Rig Edition datasets (Appendix G.1). The fixture looks, in this order, for:

1. `DWIS_FUSEKI_URL`: a running Fuseki, for example the compose stack of `DWIS-Blackboard-Tests` (`http://localhost:3030`). The tests write only graphs under `http://d-wis.org/test/` and delete them.
2. `DWIS_FUSEKI_IMAGE`: an image to start with Testcontainers. CI builds `digiwells/dwis.blackboard.fuseki` from `DWIS-Blackboard-Tests` and sets this, so the real image is what gets tested.
3. Otherwise a throwaway image built from `tests/DWIS.Semantic.Store.Tests/Fixtures/fuseki` (the Fuseki jar from Maven Central on the stock Temurin runtime, with a copy of the dataset configuration), started with Testcontainers. Needs Docker and network access.

Without any of these the contract tests are skipped with the reason in the test output; set `DWIS_FUSEKI_REQUIRED=true` to make them fail instead (CI does). The host tests load the vocabulary fixtures under a version of their own, start the host through the test server and run the milestone 1 acceptance of roadmap F.3 (the SmartConnect manifest accepted, the two queries with either prefix returning the same signal, the kilogram copy core-only with one error). They also inject the manifest library (`tests/DWIS.Semantic.Validation.Tests/Fixtures/manifests/library`, a copy of the one in `DWIS-Blackboard-Tests`) next to the SmartConnect manifest and compare every report with the expected one pinned there, as the smoke of the Tests repository does.

### Reasoning rules

What the commit entails about a manifest is a list of rules in `src/DWIS.Semantic.Ingest/inference-rules.json` (decisions D-64 and D-65): every rule is listed with a name, `enabled` true or false, a description in plain words of what it derives, the name of the Jena rule it mirrors, and the SPARQL update that does it. The service runs the enabled ones in order, from the staging graph into a scratch graph, over the closed vocabulary and units, and logs at start-up which rules are on and off. The defaults:

| Rule | On | What it derives |
|---|---|---|
| `sub-property` | yes | a value given through a verb is a value of every broader verb above it |
| `inverse` | yes | a value the other way round, when the verb has an inverse |
| `domain` | no | the subject of a verb or attribute is of the declared domain class |
| `range` | no | the object of a verb is of the declared range class |
| `some-values-from` | yes | a thing with a value of class D through verb p is of the classes defined as "some p value is a D" and their named equivalents |
| `sub-class` | yes | a thing of a class is of every broader class above it |

The domain and range rules are off because the domain and range axioms of the vocabulary of 2026-10-14 are not reliable enough to add types from (decision D-65); the checks `domain-mismatch` and `range-mismatch` of the validation policy are separate and stay useful to find the bad axioms. To change a rule, copy the file, edit it, and set `Inference:RulesFile` to the copy; a missing `enabled`, a repeated name, an unknown property or an update that does not write to `{scratch}` is an error when the file is read. The view `/dwis-inf` of the Fuseki configuration is not governed by this file: it runs the full OWL micro rule set, domain and range included, for questions by hand.

## How to work here

Trunk-based (specification 10.2 in the design repository): branch from `main` as `feature/…`, `fix/…` or `chore/…`, open a pull request early, one approval and green CI, squash merge. Releases are git tags `vX.Y.Z[-alpha.N]` on `main`. The Blackboard API stays at version 2; Rig Edition artefacts start at 1.0.0.

Work items live as issues with milestones M1 to M6 and are tracked on the organisation project [Rig Edition](https://github.com/orgs/D-WIS/projects/5).

## Cutting a release

A release is a tag on `main` (specification 10.2 and 10.3, decision D-81); the owner pushes it, after the Contracts release of the same version and a pull request that moves the Contracts pin in `Directory.Packages.props` to it. `.github/workflows/release.yml` does the rest: it builds and tests the tagged commit, packs the five libraries with the tag's version and pushes them to nuget.org with trusted publishing (the same login as the `edge` packages of `merge-main.yml`), builds the image with that version and pushes it as `digiwells/dwis.blackboard.semantic:<version>` (and `latest` when the version has no prerelease part), scans it, writes its CycloneDX SBOM, and creates the GitHub release on the tag with the notes generated from the pull requests merged since the previous tag, the packages and the SBOM attached. A version with a prerelease part (`1.0.0-alpha.1`) makes a prerelease page. A tag that is not on `main` fails the workflow.

```powershell
git tag v1.0.0-alpha.1 main
git push origin v1.0.0-alpha.1
```

The order across the repositories, one tag each, the same version: Contracts first; then this repository and RealTime; then Tests, whose release runs the suites against the tagged images; then DevKit; the Design repository last. A dry run pushes nothing and creates no release: Actions, Release, "Run workflow" with a version, or any pull request that changes `release.yml`, which runs it with `0.0.0-pr.<run>`. The packages and the SBOM of a dry run are in the run's artifacts.

## Licence

MIT, see [LICENSE](LICENSE).
