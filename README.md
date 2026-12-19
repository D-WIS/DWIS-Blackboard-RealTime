# DWIS Blackboard Rig Edition: real-time process

Part of DWIS Blackboard Rig Edition (GitHub topic `dwis-blackboard-rig-edition`); design and decisions in [DWIS-Blackboard-Design](https://github.com/D-WIS/DWIS-Blackboard-Design).

**Holds:** the real-time process: `DWIS.RealTime.Core` (no OPC UA dependency), the OPC Foundation adapter, the method façade, the hub role, unit tests, the Dockerfile.

**Produces:** image `digiwells/dwis.blackboard.realtime` (`sha-<commit>` and `edge` from every merge to `main`; the version from a tag, `latest` for a stable one); the NuGet packages `DWIS.RealTime.Core` (with the adapter contract tests as a source file inside it, Appendix H.2) and `DWIS.RealTime.OpcFoundation` (decision D-85), `1.0.0-edge.<run>` from every merge and the released versions from tags, each release with its page, the packages and the image's SBOM attached.

**Depends on:** `DWIS-Blackboard-Contracts` (the manifest and report shapes, the configuration layers, the gRPC client of the semantic service); the OPC Foundation stack (`OPCFoundation.NetStandard.Opc.Ua.Server`, the version of the old server).

## Status

Milestone 4.0 (November 2026): the skeleton. The `DDHubServer` object with its nine methods and two diagnostics is served with the argument declarations of the old server; the four adapter interfaces of decision D-54 are frozen with a test double and a contract test each; the compile-only stub adapter of D-55 builds. The host ran the lab security profile only until milestone 5.7 (November 2026), which added the production profile: `SignAndEncrypt` endpoints only, a user name and password or a client certificate, the mounted deployment certificate, nothing accepted on trust, and the lab profile kept for the unchanged clients (specification section 7, Appendix E, decisions D-60 and D-66 to D-69).

Milestone 4.1: the injection side. `Inject` and `Update` run the two-phase injection over the gRPC contract (prepare, create the provider folder and the variables with their validity booleans, commit with their addresses); the same content again is `already_live` and creates nothing; a failed commit keeps the nodes of the live version (D-52) and aborts; `Delete` removes the manifest from the service, then its variables, and the provider folder when it was the provider's last. The answer of `Inject` and `Update` is the `ManifestInjectionResult` JSON of the old API; `Delete` answers a boolean. At start-up Core asks the service for its manifests and creates what is missing, asks again until the service answers, then once more (R-RT-6, D-52). The service unreachable or too slow answers `BadCommunicationError` within the deadline; values keep flowing (R-RT-1, R-RT-2). `Register` and `Resolve` stay `BadNotSupported` (R-BC-2).

Milestone 4.2: the query side. `ResolveQuery` and `GetResources` go straight to the service and answer the old `QueryResult` and `ResourceFile` JSON, every IRI rewritten to `http://ddhub.no/` and split at its last slash into a (namespace, id) pair, a resource without an OPC UA node being the plain pair (D-31). `RegisterQuery` registers the query for the calling session, creates its `QueryClient` object and `QueryDiff` string variable, and answers the snapshot as the first `QueryResultsDiff` with the diff variable's node id, which the client subscribes to; `UnregisterQuery` releases the session's hold and deletes its nodes; a session close releases everything it held. One watch stream carries every diff of every registered query (D-53) and Core writes each to the diff variable of every session holding the query; when the stream ends, Core waits the retry delay, registers every query again (the service's ids change, the nodes do not) and writes the change since as one diff (T-QR-4). Since decision D-92 (December 2026, the old server's pull request 12) a diff of a query with an ORDER BY also reports a change of order: the JSON then carries `Ordered`, all the rows in their order, and is left out otherwise, so an older client sees no difference; the C# client from 2.2.58 replaces its list with it. Since M5.2 every registration names this process as its watcher and the first stream of a life is opened `fresh`, so that the service releases the sessions of the life before; a stream reopened after a drop is not (decision D-61).

Milestone 5.2: the hub role (specification section 6, R-HUB-1 to R-HUB-3, decision D-63). With a hub URL set, Core connects to the old DWIS hub, registers to the group with its password, takes the manifests the hub kept, then every batch period (200 ms) sends the values clients wrote since (the latest per variable, as the OPC UA binary node id and data value arrays with this process's namespace table, R-HUB-2) and the manifests that went live here. A peer's values are written to the local variables of that provider through `IAddressSpace.WriteValue`, which raises nothing, so nothing is echoed; a peer's manifests go through the injection path with the origin `hub:{group}:{sender}` in the provenance graph (R-HUB-3). Two interfaces next to the four of D-54 make it stack-neutral: `IValueEvents` (Core hears a client's write from the adapter) and `IReplicationCodec` (the adapter encodes and decodes the wire format). The old protocol carries a sender id, not a site name.

Milestone 6 (December 2026): the release. The session identity (the user name of a token, the common name of a certificate, `anonymous` in the lab) is carried as the `caller` of prepare and remove and checked against the providers file by the semantic service; the process itself checks every write of a provided variable or its validity boolean against the same file in production and answers `BadUserAccessDenied` (T-SEC-3, decisions D-82 and D-86). The hub role injects a peer's manifests off the message loop, connects again with a back-off when the hub closed the connection for good, and claims a new provider's namespace outside the node manager's lock (M6.14). `DWIS.RealTime.Core` (with the adapter contract tests as a content file) and `DWIS.RealTime.OpcFoundation` are NuGet packages, pushed `edge` on every merge and at the version on a tag; the image likewise. Release 1.0.0-alpha.1 (tag `v1.0.0-alpha.1`) is the first; the Contracts packages are pinned to it.

## Layout

One solution, `DWIS.Blackboard.RealTime.slnx`, .NET 10, with the split of specification 3.1 (R-MOD-2):

| Project | Responsibility |
|---|---|
| `src/DWIS.RealTime.Core` | the façade logic over the four adapter interfaces (`IAddressSpace`, `IMethodHost`, `IQueryNodes` implemented by an adapter, plus `IReplicationCodec` and `IValueEvents` for the hub role, D-63; `ISessionEvents` implemented by Core), the names clients depend on (`Naming`), the method declarations (`DDHubMethods`), the settings; `Semantic/`: the service as Core sees it (`ISemanticService`, the gRPC client with deadlines and the status mapping); `Injection/`: the manifest key, the table of live manifests, the injector (two-phase injection, delete, rebuild), the result JSON; `Queries/`: the query façade (resolve, resources, register, unregister, the session close, the watch loop), the registry of queries and sessions with the service's ids kept apart from the local ones, the query JSON of the old API; references the contracts only, never an OPC UA assembly (a test checks it) |
| `src/DWIS.RealTime.OpcFoundation` | the adapter for the OPC Foundation stack: `BlackboardNodeManager` (the three interfaces over a node manager; the `DDHubServer` object, provider folders and variables with their validity booleans, query nodes), `BlackboardServer` (the server with the session hooks), `ServerHost` (start and stop with either security profile, the configuration built in code; the certificate check of D-60), `ServerSettings` (what a profile needs) |
| `src/DWIS.RealTime.StubAdapter` | the compile-only second adapter (D-55, T-MOD-6): the three interfaces with no stack behind them; the outline for an adapter to another stack |
| `src/DWIS.RealTime.Hub` | the SignalR client of the hub role (decision D-63): Core's `IHubConnection` over the old DWIS hub (`/dwishub`, MessagePack, the old DTOs property for property, automatic reconnection), so that Core takes no SignalR dependency |
| `src/DWIS.RealTime.Host` | the process: the five configuration layers of specification section 8 (`RealTime:SemanticAddress`, `RealTime:DeadlineSeconds`, `RealTime:EndpointUrl`, `RealTime:PkiRoot`), logging, the server, Core; the hub role's settings `RealTime:Hub:Url`, `Group`, `Site`, `Password`, `BatchMilliseconds`, off while the URL is empty; the security profile `RealTime:Profile` (`DWIS_PROFILE` as its default), the deployment certificate `RealTime:Certificate:File`, `KeyFile`, `KeyPasswordFile`, the users file `RealTime:Users:File`, and the `hash-password` command |
| `tests/DWIS.RealTime.Core.Tests` | the test double adapter and a fake semantic service in memory, Core's behaviour against them (the injection scenarios of M4.1, the query scenarios of M4.2 with a watch stream the test drives), the no-OPC-UA check (T-MOD-4), the contract tests against the double (T-MOD-5) |
| `tests/DWIS.RealTime.OpcFoundation.Tests` | the same contract tests against the adapter on an in-process server; a client round trip over the wire: the object found by browse name (D-57), the methods and their declarations, a call answered with a status, a variable read and written; and, only when `DWIS_SEMANTIC_ADDRESS` names a running semantic service, an inject and a delete over the wire through that service |
| `tests/Shared/AdapterContractTests.cs` | the contract tests, one source file compiled into both test projects; a company with another stack runs them against its adapter: the file travels in the `DWIS.RealTime.Core` package as `contentFiles/cs/any/AdapterContractTests.cs` (build action none, so it compiles into nothing by itself); with `GeneratePathProperty="true"` on the package reference, `<Compile Include="$(PkgDWIS_RealTime_Core)/contentFiles/cs/any/AdapterContractTests.cs" />` in a test project with xUnit v3 and FluentAssertions compiles it, and a class deriving from `AdapterContractTests` gives it the adapter |

Shared settings live in `Directory.Build.props` (nullable, analyzers, warnings as errors, .NET 10; globalization is not invariant because the OPC Foundation stack needs named cultures) and `Directory.Packages.props` (central package versions). Tests use xUnit v3 on the Microsoft Testing Platform (opt-in in `global.json`) with FluentAssertions 7.

## Building and running

```bash
dotnet build DWIS.Blackboard.RealTime.slnx -c Release
```

```bash
dotnet test DWIS.Blackboard.RealTime.slnx -c Release --no-build --report-trx --results-directory TestResults
```

```bash
dotnet run --project src/DWIS.RealTime.Host -- --RealTime:EndpointUrl=opc.tcp://localhost:48030 --RealTime:SemanticAddress=http://localhost:8081
```

The host serves `opc.tcp://localhost:48030` by default, the old server's address, so the samples connect unchanged, and talks to the semantic service at `RealTime:SemanticAddress` (`http://semantic:8081` by default, the compose stack's name; `http://localhost:8081` from the host machine) with `RealTime:DeadlineSeconds` (30) on every call and `RealTime:RetrySeconds` (5) between the attempts to list its manifests at start-up. The OPC UA stack keeps its trust stores, and in the lab profile its application certificate, under its default folder or under `RealTime:PkiRoot`.

### Security profiles

The process runs the **production** profile unless `DWIS_PROFILE=lab` (or `RealTime:Profile`) says otherwise (specification section 7, R-SEC-1 to R-SEC-3, Appendix E; decision D-69: the plain variable is the default of the setting, so the configuration layers still override it). Production (Appendix E.3): `SignAndEncrypt` endpoints only with the policies `Basic256Sha256`, `Aes128_Sha256_RsaOaep` and `Aes256_Sha256_RsaPss`; a user name and password or a client certificate, no anonymous user; client certificates must be in the `trusted` store under the PKI root, nothing is accepted on trust, SHA-1 is refused, keys are 2048 bits at least; the application certificate is the deployment certificate of Appendix E.2, a PEM certificate and a PEM key named by `RealTime:Certificate:File` and `RealTime:Certificate:KeyFile` (`KeyPasswordFile` for an encrypted key; decision D-68), which must name this host and carry the application URI `urn:d-wis:blackboard:realtime` among its subject alternative names; the same certificate is presented to the semantic service when its address is `https://` (mutual TLS, the service side in milestone 5.8). The users come from a JSON file named by `RealTime:Users:File` (`/config/users.json` by default; decision D-67): `{ "users": [ { "name": "…", "hash": "pbkdf2-sha256$…" } ] }`, the hash made by the host itself, the password on standard input:

```bash
echo 's3cret' | dotnet DWIS.RealTime.Host.dll hash-password provider-a --file users.json
```

Client-certificate users are the certificates of the `trustedUser` store under the PKI root (`issuerUser` for their issuers). The users file and the providers file are read again within two seconds of a change, whole, no restart; a file that fails to parse is logged as a warning and the one in force kept (decision D-88, `FileReloader`). Without the certificate or the users file the production profile refuses to start and says so (decision D-66); a certificate that does not fit this host (expired, another host name, no application URI) is refused with the reason (decision D-60).

Who may change what (T-SEC-3, decision D-82, M6.4): the providers file named by `RealTime:Providers:File` (`/config/providers.json` by default) binds each provider name to the identities allowed to inject, update and delete its manifests and to write its provided variables: `{ "providers": [ { "name": "provider-a", "identities": [ "provider-a", "CN-of-a-client-certificate" ] } ] }`. An identity is the user name of a `UserName` token or the subject common name of a client certificate; the provider name is the one the manifest carries, made IRI-safe (`Names.IriSafe`), case included. In production the process reads the file at start-up (and refuses to start without it), carries the identity of the calling session as the `caller` of every prepare and remove to the semantic service, which answers `PermissionDenied` for a provider the file does not bind to that identity (the client sees `BadUserAccessDenied`), and checks every client write to a provided variable or its validity boolean against the same file itself, with no round trip, answering `BadUserAccessDenied` and a warning in the log. A provider not in the file may be changed by nobody. The hub role's writes and manifests are a peer's (the origin says so) and are not checked here. In the lab profile everything is allowed and the file is not read. The same file is mounted in the semantic service (`Semantic:Providers:File`); both read the shared shape of `DWIS.Blackboard.Configuration.Security.ProviderBindings`.

Lab (Appendix E.4, `DWIS_PROFILE=lab`): a `None` endpoint and anonymous users next to the secure endpoints, every client certificate accepted, a self-signed application certificate made in the `own` store and replaced, with a log line, when it no longer fits the host (a container recreated with another name; D-60). The first log line and the server description say `LAB PROFILE: no security` (T-SEC-5). The Tests stack runs this profile; its production profile comes with milestone 5.9.

Against the compose stack of the Tests repository (`FUSEKI_TAG=edge SEMANTIC_TAG=edge docker compose -f compose/compose.yaml up -d` there, then its vocabulary loader), the live test runs with:

```bash
DWIS_SEMANTIC_ADDRESS=http://127.0.0.1:8081 dotnet test DWIS.Blackboard.RealTime.slnx -c Release --no-build
```

### The image

```bash
docker build -t digiwells/dwis.blackboard.realtime:dev .
```

The image runs the host as the `app` user with the plain .NET runtime (not ASP.NET: the process serves OPC UA, not HTTP) and keeps ICU, which the OPC Foundation stack needs. It serves `opc.tcp://localhost:48030` by default and talks to `http://semantic:8081`, the compose stack's name for the semantic service; override both with `DWIS__RealTime__EndpointUrl` and `DWIS__RealTime__SemanticAddress`. The trust stores, and the lab profile's self-signed certificate, live under `/app/pki` (`DWIS__RealTime__PkiRoot`); mount a volume there to keep them across restarts. The image runs the production profile by default: mount the deployment certificate, the users file and the providers file and name them with `DWIS__RealTime__Certificate__File`, `DWIS__RealTime__Certificate__KeyFile`, `DWIS__RealTime__Users__File` and `DWIS__RealTime__Providers__File`, or set `DWIS_PROFILE=lab` as the Tests stack does. The merge workflow builds the image, scans it with Trivy, pushes the `sha-<commit>` and `edge` tags to Docker Hub and tells the Tests repository (`realtime-edge`); the pull request workflow builds and scans it without pushing and starts it once to check that the port answers and that the process keeps retrying a missing semantic service (R-RT-2).

## How to work here

Trunk-based (specification 10.2 in the design repository): branch from `main` as `feature/…`, `fix/…` or `chore/…`, open a pull request early, one approval and green CI, squash merge. Releases are git tags `vX.Y.Z[-alpha.N]` on `main`. The Blackboard API stays at version 2; Rig Edition artefacts start at 1.0.0.

Work items live as issues with milestones M1 to M6 and are tracked on the organisation project [Rig Edition](https://github.com/orgs/D-WIS/projects/5).

## Cutting a release

A release is a tag on `main` (specification 10.2 and 10.3, decision D-81); the owner pushes it, after the Contracts release of the same version and a pull request that moves the Contracts pin in `Directory.Packages.props` to it. `.github/workflows/release.yml` does the rest: it builds and tests the tagged commit, packs `DWIS.RealTime.Core` and `DWIS.RealTime.OpcFoundation` with the tag's version and pushes them to nuget.org with trusted publishing (the same login as the `edge` packages of `merge-main.yml`), builds the image with that version and pushes it as `digiwells/dwis.blackboard.realtime:<version>` (and `latest` when the version has no prerelease part), scans it, writes its CycloneDX SBOM, and creates the GitHub release on the tag with the notes generated from the pull requests merged since the previous tag, the packages and the SBOM attached. A version with a prerelease part (`1.0.0-alpha.1`) makes a prerelease page. A tag that is not on `main` fails the workflow.

```powershell
git tag v1.0.0-alpha.1 main
git push origin v1.0.0-alpha.1
```

The order across the repositories, one tag each, the same version: Contracts first; then Semantic and this repository; then Tests, whose release runs the suites against the tagged images; then DevKit; the Design repository last. A dry run pushes nothing and creates no release: Actions, Release, "Run workflow" with a version, or any pull request that changes `release.yml`, which runs it with `0.0.0-pr.<run>`. The packages and the SBOM of a dry run are in the run's artifacts.

## Licence

MIT, see [LICENSE](LICENSE).
