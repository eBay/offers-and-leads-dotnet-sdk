# SDK contract regression

A language-neutral runner generates deterministic fixtures from OpenAPI specs
and, when present, GraphQL schemas and operations. It starts a loopback mock
server and runs an SDK adapter that calls public
SDK methods against it. It then checks the requests the SDK sent and the
results it decoded — no production credentials or live eBay calls needed.

## Workflow layout

From the repository root:

```text
.github/
|-- workflows/
|   |-- contract-regression.yml   .NET CI entry point
|   `-- dotnet-contract.yml       Reusable .NET job
`-- actions/contract-test/
    `-- action.yml                Node setup, self-tests, runner launch
tools/contract-test/
|-- lib/
|   |-- runner.cjs                Fixtures, mock, and comparison
|   |-- graphql.cjs               GraphQL fixtures
|   `-- test_runner.cjs           Runner tests
`-- adapters/dotnet/              Public .NET SDK calls
```

> **Key point:** [`contract-regression.yml`](../../.github/workflows/contract-regression.yml)
> calls the reusable [`dotnet-contract.yml`](../../.github/workflows/dotnet-contract.yml),
> which prepares the .NET SDK before invoking the shared
> [`action.yml`](../../.github/actions/contract-test/action.yml).

## High-level execution flow

The sequence below shows the main path for a case that sends an HTTP request.

```mermaid
sequenceDiagram
  participant C as CI action or local CLI
  participant R as Runner and mock
  participant A as SDK adapter
  participant S as Public SDK

  C->>R: Run with selected specs and adapter command
  R->>R: Generate fixtures and start loopback mock
  R->>A: Spawn with case manifest and results path
  loop Cases in order
    A->>S: Invoke public SDK method
    S->>R: HTTP request to mock
    R-->>S: Fixture HTTP response
    S-->>A: Decoded result or exception
    A->>A: Record result
  end
  A-->>R: Write results and exit
  R->>R: Compare requests and results against fixtures
  R-->>C: Case summary and exit code
```

> **Key point:** The mock lives inside the runner; the adapter is a separate
> process. `CONTRACT_CASES` and `CONTRACT_RESULTS` are file paths passed to it.

## Validation and comparison

```mermaid
flowchart LR
  Spec[OpenAPI specs] --> Fixture[Generated fixtures]
  Fixture --> Mock[Loopback mock]
  SDK[Public SDK] --> Mock
  Mock --> Request[Recorded requests]
  SDK --> Result[Decoded results]
  Fixture --> Check[Runner comparison]
  Request --> Check
  Result --> Check
  Check --> Verdict[PASS or FAIL]
```

> **Key point:** The mock serves responses; the runner compares evidence only
> after the adapter exits.

1. **Generate cases.** For each operation, use the lowest 2xx response;
   `--errors` adds the lowest declared 4xx. Ajv validates schema-sampled
   values; binary upload bytes use fixed test data.
2. **Serve and record.** The mock selects a fixture by `X-Contract-Case-Id`
   and records the request. Unknown or duplicate IDs receive 500. The mock
   does not validate the request.
3. **Call the SDK.** The adapter records the decoded response, 4xx status and
   decoded body when available, or an error for each case.
4. **Compare.** After the adapter exits, the runner checks the recorded HTTP
   request and SDK result against each fixture. Missing requests or results,
   adapter failures, unexpected IDs, and mismatched counts fail the run.

**Compared:** HTTP method, path, declared query/header values, bearer token,
non-null request body, and non-null expected response fields. For 4xx cases,
the status is also checked. Objects may have extra fields; arrays must match
in length and order. Extra query parameters and headers are allowed.

**Not directly compared:** null expected bodies, success status, and mock
response headers. `Content-Type`/`Accept` are not ordinary header checks;
binary and multipart bodies do check the `Content-Type` prefix. Actions logs
separate REST and GraphQL cases with collapsible `PASS`/`FAIL` entries and
section summaries; GraphQL also reports typed and raw counts. Failed cases
are listed separately. Expand a case in either list to inspect its mock
request/response and SDK request/response (recorded request headers are filtered,
but fixture values are logged). Runner unit tests print only failures. Do not
put secrets in contract specs.

## SDK integration

```mermaid
flowchart LR
  subgraph SDKRepos[Each SDK repo]
    DotNetSDK[.NET SDK, specs, caller workflow]
  end
  subgraph SharedRepo[Shared contract-test repo]
    DotNetJob[dotnet-contract.yml]
    Action[contract-test action]
    Runner[Runner and mock]
    DotNetAdapter[.NET adapter]
    DotNetJob --> Action
    Action --> Runner
    Runner --> DotNetAdapter
  end
  DotNetSDK --> DotNetJob
```

> **Key point:** The .NET SDK owns its specs and caller workflow. This payload
> supplies the .NET reusable workflow and adapter alongside the shared action
> and runner.

### .NET

#### Integration

The [workflow](../../.github/workflows/dotnet-contract.yml) installs
.NET 10, compiles the [adapter](adapters/dotnet/Program.cs) against the
caller's SDK project, and invokes the public REST facade against the mock.
It discovers the SDK project by requiring exactly one `.csproj` outside test,
sample, example, tool, and build-output directories. Repositories with multiple
SDK projects must resolve that ambiguity before using this workflow. The
adapter selects the unique facade/configuration pair from the SDK and its
referenced assemblies. When ambiguous, provide optional `assembly`,
`client-class`, and/or `config-class` (locally `CONTRACT_DOTNET_ASSEMBLY`,
`CONTRACT_DOTNET_CLIENT_CLASS`, and `CONTRACT_DOTNET_CONFIG_CLASS`). The adapter
reads each configuration property containing `BaseUrl`, retains the default URL
path, and points it at the mock. Invalid defaults fail before the SDK starts;
for unusual paths, set optional `base-urls`, for example
`'{"RestBaseUrl":"/api/v1"}'`. `token-property` defaults to
`AccessToken`. The facade must expose public REST client properties and a public
`(configuration, HttpMessageHandler)` constructor. Methods use PascalCase
`operationId + Async`, typed `requestOptions` with `Headers` or `AddHeader`, and
Kiota `IParsable` JSON models. The adapter's handler rewrites only trusted HTTPS
loopback requests to HTTP and forbids redirects. No production endpoint or
credentials are used.

```yaml
jobs:
  contract:
    uses: ./.github/workflows/dotnet-contract.yml
```

The SDK project must target .NET 10 (or multi-target it), reference Kiota JSON
serialization, and contain discoverable facade and configuration types in its
assembly. It must accept a primary `HttpMessageHandler` so requests can be
confined to the loopback mock. The adapter configures its base URLs as
`http://127.0.0.1:<port>` and adds that host to `AllowedHosts`; the handler
rejects requests to other destinations. If its token property is not `AccessToken`, set
`token-property` explicitly. Other SDK shapes need a custom adapter.

The distributed workflow calls its local shared action and runner.

`Content-Language` headers on bodyless GET requests are tested like any other
header (eBay's Account V1 API reads `Content-Language` on GET requests for
multi-locale marketplaces). The adapter sends them through `RequestOptions`;
the SDK's `ContentHeadersHandler` puts them on an empty request body because
.NET only sends content headers with content. Declared 4xx cases remain
opt-in via `include-errors`.

The .NET reusable workflow defaults to `specs/eBay_Graph.graphqls` and derives
the GraphQL operations directory as `graphql/operations` beside the discovered
SDK `.csproj`. When the schema is
absent, the action logs `SKIP GraphQL` and runs REST only. When present, each
operation generates a fixture for each reachable outer union member branch
(one if there are no such unions). Each fixture runs through the typed SDK
method and through
`ExecuteRawUnsafeAsync`; REST and GraphQL have separate case summaries.
Override `graphql-schema` and `graphql-operations` together for other layouts.

#### Run locally

From the .NET SDK repository root, with .NET 10 and Node.js 22 installed:

```bash
npm ci --prefix tools/contract-test
node tools/contract-test/lib/runner.cjs \
  --spec-directory specs/openapi \
  --graphql-schema specs/eBay_Graph.graphqls \
  --graphql-operations EBay.AccountManagement/graphql/operations -- \
  dotnet run --project tools/contract-test/adapters/dotnet/ContractAdapter.csproj \
  -p:ContractSdkProject="$PWD/EBay.AccountManagement/EBay.AccountManagement.csproj"
```

Add `--errors` before `--spec-directory` to check the declared 4xx responses.

### Adapter protocol

The .NET adapter uses the shared case manifest and result format:

- **Input (`CONTRACT_CASES`):** Path to `{ "port": 12345, "cases": [...] }`.
  Each case contains its unique `id`, `operationId`, method, path, parameters,
  `hasRequestBody`, body, expected status/response, and response headers.
  Binary bodies carry `dataBase64`.
- **Output (`CONTRACT_RESULTS`):** Path to a JSON array, one result per case in
  order: `{ "response": ... }`, `{ "status": <4xx>, "response": ... }`, or
  `{ "error": "reason" }`. Record per-case failures and continue with later
  cases; setup failures may abort the adapter.
- **Adapter contract:** Call the public SDK on `http://127.0.0.1:<port>` using
  bearer `contract-token` and `X-Contract-Case-Id: <id>`. Report the SDK-decoded
  response, never the expected fixture. Function names and method discovery
  are up to the adapter; it must not make HTTP calls directly.

Pass the adapter command to the runner after `--`.

### Limits

- **Scope:** One required-field success fixture per operation; `--errors`
  adds its first 4xx. `readOnly`/`writeOnly` fields are skipped. Optional-field
  combinations, other statuses, and pagination aren't covered. `204`
  has no body; a bare `type: object` response is counted but not compared.
  Only GET, POST, PUT, PATCH, and DELETE are selected; a selected operation
  without a 2xx response fails case generation.
- **Uploads:** Binary tests need `multipart/form-data` with a binary part, or
  `application/octet-stream` with a binary schema. Fixed bytes are checked
  against what's received; extra required multipart fields aren't fully sampled.
