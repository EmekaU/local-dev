# localdev — Architecture

`localdev` is a CLI that spins up a local, AWS-mirroring development
environment from a single declarative file (`.localdev/config.yaml`). It
builds your containers, runs your databases, provisions S3/SQS/SNS/Lambda
inside a shared [LocalStack](https://localstack.cloud), wires everything onto
Docker networks, and writes `.env` files your app can consume — all from one
command: `localdev up`.

This document describes how the code is organized and why. It is the
canonical reference for the section numbers cited in source comments
(e.g. *"per architecture doc §5"*).

---

## 1. Purpose & Scope

The goal is **production parity without the cloud**: a developer should be able
to run the same services, talking to the same kinds of AWS primitives, with the
same environment-variable contract they get in a deployed environment — but
entirely on their laptop, offline, and reproducibly.

Design priorities, in order:

1. **Declarative & idempotent.** Every command converges the world toward the
   config. Running `up` twice is a no-op; running it after an edit reconciles
   only the difference.
2. **Stateless by default.** The tool never trusts an in-memory or on-disk
   cache as the source of truth. Running state is always reconstructed from
   Docker itself (see §9).
3. **Clean, testable seams.** All side-effecting dependencies (Docker, AWS)
   sit behind narrow interfaces so the orchestration logic is unit-testable
   without a daemon or a network.
4. **One file to learn.** Adding a new service or resource type touches exactly
   one translation file (§12); everything downstream works through interfaces.

Non-goals: multi-machine orchestration, production deployment, and full AWS API
fidelity beyond what LocalStack provides.

---

## 2. The Core Model: Plan → Apply → Observe

Everything the orchestrator does is an instance of one pipeline:

```
config.yaml ──► Translate ──► [Services] + [Resources]
                                   │
                                   ▼
                              Plan (topological)
                                   │
                                   ▼
                              Apply (execute)
                                   │
                                   ▼
                              Observe (read back from Docker)
                                   │
                                   ▼
                          .env / .env.container
```

- **Translate** turns config records into domain objects implementing
  `IService` / `IResource` (§4, §5).
- **Plan** orders those objects by their declared dependencies into parallel
  layers using a topological sort (§6).
- **Apply** executes the plan against Docker and LocalStack (§6).
- **Observe** reconstructs the resulting state purely from Docker labels (§9).

This pipeline backs `up`. Teardown does not need a plan: `down` works directly
from live state, removing everything that carries the project's labels (§6.2).

---

## 3. Assemblies & Dependency Rules

The solution (`localdev/localdev.sln`) is five production projects plus their
test projects. Dependencies point **inward** toward `Core`; nothing depends on
the CLI.

| Assembly         | Root namespace        | Depends on            | Responsibility |
|------------------|-----------------------|-----------------------|----------------|
| **Core**         | `Localdev`            | YamlDotNet            | Interfaces, domain records, config parsing/validation, planning, execution, observation. No Docker or AWS SDK. |
| **Docker**       | `Localdev.Docker`     | Core, Docker.DotNet   | The one concrete `IDockerClient` implementation. |
| **LocalStack**   | `Localdev.LocalStack` | Core, AWS SDK         | The concrete cloud backend: one module per capability seam (`S3Gateway`, `SqsGateway`, `SnsGateway`, `LambdaGateway`, `LocalStackInspector`), bundled by `LocalStackProvider`. Also owns the LocalStack container lifecycle (`LocalStackManager`). Owns all AWS SDK usage. |
| **Infrastructure** | `Localdev`          | Core                  | Concrete `IService`/`IResource` types, translation, env generation. No AWS SDK. |
| **localdev**     | `Localdev`            | Core, Docker, LocalStack, Infra | The executable: CLI parsing, the `Orchestrator` composition root, terminal rendering (Spectre.Console). |

```
            ┌───────────┐
            │  localdev │  (exe / composition root)
            └─────┬─────┘
      ┌───────┬───┴───┬──────────────┐
      ▼       ▼       ▼              ▼
 ┌────────┐ ┌──────┐ ┌────────────┐ ┌────────────────┐
 │ Docker │ │ Core │ │ LocalStack │ │ Infrastructure │
 └───┬────┘ └──▲───┘ └─────┬──────┘ └───────┬────────┘
     └─────────┴───────────┴────────────────┘
                all point at Core
```

Key consequences of this layout:

- **Infrastructure references neither Docker nor the AWS SDK.** Concrete services
  and resources depend only on the `IDockerClient` and the per-capability gateway
  *interfaces* (`IBucketGateway`, `IQueueGateway`, `ITopicGateway`,
  `IFunctionGateway` — all in Core). The executable injects the real `DockerClient`
  and the `LocalStackProvider`'s modules. The AWS SDK is sealed inside the
  LocalStack assembly — this is the exact symmetry of how Docker.DotNet is sealed
  inside the Docker assembly.
- **Core is pure.** Planning, execution, and observation have no third-party
  dependency beyond YAML parsing, so the bulk of the logic is trivially testable.
- **`internal` types stay internal.** `EcsService`, `DatastoreService`,
  `LambdaService`, and the `*Resource` types are `internal sealed`; only
  `Infrastructure.Tests` sees them (via `InternalsVisibleTo`). Cross-cutting
  features that the CLI must drive go through **Core interfaces**, never
  concrete Infrastructure types (this is why `IHostEnvContributor` exists — §8).

All projects target **net9.0** with `ImplicitUsings` and `Nullable` enabled.

---

## 4. Core Abstractions

Domain objects are modeled by small interfaces in `Core`. The orchestrator,
planner, and executor work **only** against these — they never know whether a
thing is a database, an ECS container, or a Lambda.

| Interface | File | Meaning |
|-----------|------|---------|
| `IService` | `Core/IService.cs` | A component with a container lifecycle: `StartAsync`, `StopAsync`, `HealthcheckAsync`, plus `Name` and `DependsOn`. ECS components, datastores, and Lambdas are all services. |
| `IResource` | `Core/IResource.cs` | Declarative state inside LocalStack (S3/SQS/SNS). No container lifecycle of its own — it exists or it doesn't. `CreateAsync` / `DeleteAsync`. |
| `IEnvContributor` | `Core/IEnvContributor.cs` | Optional capability: "I contribute environment variables." Discovered by type-check, not required of every service. |
| `IHostEnvContributor` | `Core/IHostEnvContributor.cs` | Refines `IEnvContributor` for things whose host-facing values depend on a runtime-assigned host port (datastores). Returns the `localhost:<published-port>` view. |
| `IDockerClient` | `Core/Docker/IDockerClient.cs` | The narrow set of Docker operations the tool needs. Implemented once in the Docker assembly. |
| `IBucketGateway` | `Core/LocalStack/IBucketGateway.cs` | Object-store provisioning (S3): create/delete buckets. AWS-SDK-free. |
| `IQueueGateway` | `Core/LocalStack/IQueueGateway.cs` | Message-queue provisioning (SQS): create/delete queues, optional DLQ. AWS-SDK-free. |
| `ITopicGateway` | `Core/LocalStack/ITopicGateway.cs` | Pub/sub topic provisioning (SNS): create/delete topics. AWS-SDK-free. |
| `IFunctionGateway` | `Core/LocalStack/IFunctionGateway.cs` | Container-based function provisioning (Lambda) plus S3/SQS/SNS trigger wiring; upsert registration and full removal. AWS-SDK-free. |
| `ILocalStackInspector` | `Core/LocalStack/ILocalStackInspector.cs` | Read-only seam for the observer: "what resources actually exist in LocalStack?" Implemented once in the LocalStack assembly. |
| `LocalStackDefaults` | `Core/LocalStack/LocalStackDefaults.cs` | Fixed coordinates of the shared LocalStack instance (container name, network, image, port). Domain facts, so Infrastructure services can attach to the shared network without depending on the LocalStack assembly. |

**Optional capabilities are discovered by type-checking**, e.g.
`if (svc is IEnvContributor ec)`. This keeps the base interfaces minimal — a
worker service that contributes no env vars simply doesn't implement that
interface, and the orchestrator skips it automatically.

Supporting domain records (also in Core): `ContainerSpec` / `VolumeMount` /
`ContainerHealthcheck` / `ContainerInfo` (`Core/Docker/ContainerSpec.cs`)
decouple callers from Docker.DotNet's configuration types.

---

## 5. Type Translation (config → domain)

`Infrastructure/Translator.cs` is the **only** place config types become domain
objects. When a new service or resource type is added, this file is the single
point of change; everything downstream is interface-driven.

```
Config.Ecs[]        ──► EcsService        (IService)
Config.Datastores[] ──► DatastoreService  (IService, IEnvContributor, IHostEnvContributor)
Config.Lambdas[]    ──► LambdaService     (IService, IEnvContributor)
Config.Resources.S3[]  ──► S3BucketResource  (IResource, IEnvContributor)
Config.Resources.SQS[] ──► SqsQueueResource  (IResource, IEnvContributor)
Config.Resources.SNS[] ──► SnsTopicResource  (IResource, IEnvContributor)
```

Config is plain YAML-bound records (`Core/Config/Config.cs`), discovered by
walking up from the working directory until a `.localdev/config.yaml` is found
(`ConfigDiscover`, the same strategy as `git` / `package.json`), parsed
(`ConfigParser`), and validated (`ConfigValidator`) before translation.

### 5.1 Datastore engine map

Datastores are declared by **AWS service name** but run as the **equivalent
open-source engine** in Docker. The mapping is a hardcoded table in
`DatastoreService` (this is the table the source comment refers to as
*"the architecture doc §5"*):

| AWS type (`type:`)       | Docker engine | Default container port |
|--------------------------|---------------|------------------------|
| `aurora-mysql`           | `mysql`       | 3306 |
| `aurora-postgres`        | `postgres`    | 5432 |
| `rds-mysql`              | `mysql`       | 3306 |
| `rds-postgres`           | `postgres`    | 5432 |
| `rds-mariadb`            | `mariadb`     | 3306 |
| `documentdb`            | `mongo`       | 27017 |
| `elasticache-redis`      | `redis`       | 6379 |
| `elasticache-memcached`  | `memcached`   | 11211 |
| `keyspaces`              | `cassandra`   | 9042 |

The image tag is `{engine}:{version}` where `version` comes verbatim from
config. Per-engine defaults (admin user, default database, container port, and
healthcheck command) live in the `EngineDefaults` table alongside the map. An
unknown `type` throws at construction time. Connection-string format is chosen
by engine: ADO.NET-style for SQL engines, a `mongodb://` URI for Mongo, and a
generic `{engine}://` URL otherwise.

---

## 6. Lifecycle

### 6.1 `up` (`Orchestrator.UpAsync`)

1. **Discover & load config**, validate; abort with a readable error on failure.
2. **Ensure the project network** (`localdev-<project>`) exists, labeled as
   managed.
3. **Start shared LocalStack** (refcounted — §10). Idempotent across CLI runs.
4. **Translate** config to services + resources.
5. **Reconcile.** Everything goes through the plan each run. An ECS service's
   `StartAsync` rebuilds the image (a cache hit when unchanged) and recreates
   the container only when the image changed, the config-derived spec changed
   (detected via the spec-hash label — §7.2), or it is not running. Datastores
   no-op when already running (never recreated implicitly — that would drop
   data). Resource creation is idempotent (create-if-missing), so resources are
   not pre-diffed — they must stay in the plan anyway because services declare
   them in `depends_on`.
6. **Build the plan** (`PlanBuilder.BuildUp`) — a topological sort (Kahn's
   algorithm) producing **layers**: layer 0 has everything with no
   dependencies, each later layer depends only on earlier ones. Cycles and
   references to unknown components are detected and reported.
7. **Execute** (`Executor.ExecuteAsync`) — layers run **sequentially**, steps
   **within a layer run concurrently** (`Task.WhenAll`).
8. **Wait for health** — poll each service's `HealthcheckAsync` (up to 180s;
   a datastore's first run initializes its data directory, which alone can
   take a minute or two).
9. **Observe final state once** — this yields the dynamically-assigned host
   ports needed for env generation.
10. **Generate env files** from that state (§8).

Progress is surfaced through an `IProgress<OrchestratorStep>` that the CLI
renders as a live Spectre.Console tree.

### 6.2 `down` (`Orchestrator.DownAsync`)

Teardown works from **live state**, not the config — it needs only the project
name (read from config, unvalidated), so a broken config can never block a
teardown. It:

- **removes every container** carrying this project's label (query Docker by
  `managed-by` + `project`, stop + remove each),
- **deletes the project's LocalStack resources by prefix** (`localdev-<project>-`,
  enumerated via `ILocalStackInspector` and deleted through the resource and
  function gateways — buckets, queues, topics, and Lambda functions together
  with their event source mappings),
- **removes the project network**, and
- **decrements the LocalStack refcount** — LocalStack stops only when no project
  is left.

Every step is best-effort and logged; one stuck component never blocks the rest.

### 6.3 Plan vocabulary

`Core/Plan/PlanStep.cs` defines a sealed record hierarchy
(`StartServiceStep`, `CreateBucketStep`, `CreateQueueStep`, `CreateTopicStep`),
so the executor dispatches by type with exhaustive `switch` — adding a step type
surfaces every place that must handle it. The planner is **up-only**: teardown
runs directly against live Docker/LocalStack state (§6.2), not through a plan.
`Plan` = ordered `PlanLayer`s; `PlanLayer` = a set of independent `PlanStep`s.

---

## 7. Docker Conventions

The tool owns a predictable slice of Docker namespace so it can always find its
own artifacts without an external registry.

### 7.1 Naming (`Core/Docker/Naming.cs`)

- Container: `localdev-<project>-<component>`
- Project network: `localdev-<project>`
- Shared network: `localdev-shared`
- Volume: `localdev-<project>-<volume>`
- LocalStack resource (bucket/queue/topic): `localdev-<project>-<name>`

The resource prefix is what scopes the shared LocalStack instance: it prevents
cross-project name collisions, lets `down` delete a project's resources without
the config, and lets the inspector attribute resources to a project (§9). The
application never sees it — `param_name` env values carry the physical name.

Project and component names are validated to
`^[a-z](?:[a-z0-9-]{0,16}[a-z0-9])?$` (lowercase, ≤18 chars) to keep generated
names DNS-safe (S3 bucket names must be).

### 7.2 Labels (`Core/Docker/Labels.cs`)

Every artifact carries:

- `localdev.managed-by = localdev`
- `localdev.project = <project>`
- `localdev.component = <name>`
- `localdev.component.type = ecs | datastore | lambda | localstack`
- `localdev.version`
- `localdev.spec-hash` (ECS) — hash of the config-derived container spec,
  stamped at create time so a later `up` detects config drift (port, env,
  volumes, healthcheck) even when the image is unchanged.

These labels are the **system of record** for observation (§9). `clean` finds
everything to remove by the `managed-by` label; `ps --all` enumerates projects
by reading the `project` label off every managed container.

### 7.3 Ports

Two policies, by service kind:

- **ECS services pin host = container port.** `port: 8080` in config means
  `localhost:8080`, stable across recreates — the entry point a developer
  types into a browser or frontend config should never move. Intra-project
  duplicates are rejected at validation; a port already held elsewhere fails
  container start with a teaching error.
- **Datastores publish on a dynamic host port** (`0` = auto-assign) — every
  mysql project would otherwise fight over host 3306. The assigned port is
  only known *after* the container starts, which is why env generation
  happens after the final observe (§6.1 step 9), and it reaches the app via
  the generated `.env`.

### 7.4 Networks & DNS aliases

Every project container joins **two** networks:

- the **project network** (`localdev-<project>`) — isolates project peers, and
- the **shared network** (`localdev-shared`) — reaches LocalStack.

On a user-defined bridge network, containers resolve each other by name. To
give components stable, short names, each container is created with a network
**alias** equal to its component name (`primary-db`, `api`, …; LocalStack's is
`localstack`). `ContainerSpec.Aliases` carries these; `DockerClient` applies
them to the **primary** network via `NetworkingConfig.EndpointsConfig` at
create time and to **additional** networks via `NetworkConnectParameters`
when connecting. This is what makes the generated `*_HOST` values resolvable
from inside other containers.

---

## 8. Environment Generation

`EnvGenerator` (`Infrastructure/Env/EnvGenerator.cs`) aggregates the
contributions of every `IEnvContributor`, detecting conflicts (the same key set
to two different values throws), and layering in LocalStack/AWS defaults
(`AWS_ENDPOINT_URL`, region, dummy `test`/`test` credentials).

There are **two consumers with two different network vantage points**, so two
files are produced:

| File | Audience | Datastore host:port | LocalStack endpoint |
|------|----------|---------------------|---------------------|
| `.env` | A process on the **host** | `localhost:<assigned-host-port>` | `http://localhost:4566` |
| `.env.container` | Code running **inside** a container | `<alias>:<container-port>` | `http://localstack:4566` |

- `Generate(contributors)` builds the **container view**: datastores use their
  in-container contribution (alias + container port). This becomes the source
  for `.env.container` — `WriteContainerEnvAsync` rewrites the host LocalStack
  endpoint to the `localstack` alias in **every value** (endpoint variables,
  SQS queue URLs, anything future), not just known keys.
- `GenerateHostEnv(contributors, hostPorts)` builds the **host view**: any
  contributor that is both an `IService` and an `IHostEnvContributor` and has a
  known host port is remapped to `localhost:<port>` (with its connection string
  rebuilt accordingly); everything else falls back to its default contribution.
  This is written directly to `.env`.

`hostPorts` is a `name → host-port` map derived from the final observe. The
`IHostEnvContributor` indirection exists precisely because `DatastoreService`
is `internal`: the CLI/orchestrator cannot reference it, so the host-port
remapping is expressed through a public Core interface (§3).

Resources contribute their production-compatible `param_name` env var (e.g. an
SQS queue exposes
`<ParamName> = http://localhost:4566/000000000000/localdev-<project>-<queue>`),
so application code reads the same variable names it uses in a deployed stack —
the project prefix lives only in the *value*.

---

## 9. State & Observation

The tool holds **no persisted state**: current state is always *queried*, and
the config is the *desired* state. `Observer` (`Core/Observe/Observer.cs`)
reconstructs a `State` snapshot by listing Docker containers filtered to the
project's labels on **every command**. Names, types, running/health status, and
published host port all come from Docker — never from a cache. External changes
(a manually stopped container, a crash) are therefore reflected immediately and
the tool can never act on stale state.

The `Resources` portion of observed state flows through `ILocalStackInspector`
(`LocalStack/Inspection/LocalStackInspector.cs`), which queries LocalStack for
the live S3 buckets, SQS queues, SNS topics, and Lambda functions and scopes them to the project
by their `localdev-<project>-` name prefix (§7.1), reporting each under its
logical config name. When the LocalStack container is not running, the observer
skips the query entirely rather than letting the AWS SDK retry against a dead
endpoint — this is what keeps `ps` fast on a quiet machine.

---

## 10. Shared LocalStack

There is **one LocalStack per machine**, shared by all projects, managed by
`LocalStackManager` (`LocalStack/LocalStackManager.cs`):

- Container `localdev-localstack` on the `localdev-shared` network, reachable by
  containers at `http://localstack:4566` and by the host at
  `http://localhost:4566`. Those coordinates live in `LocalStackDefaults` (Core)
  so Infrastructure's services can attach to the shared network without a
  dependency on the LocalStack assembly.
- **Refcounting is derived from Docker, not a counter.** `StartAsync` is
  idempotent. `StopAsync` lists managed containers and only stops LocalStack
  when **no other project** still has running containers — making it safe across
  independent CLI invocations with no shared in-memory state.
- Readiness is gated on polling `/_localstack/health` (up to 60s).

`LocalStackManager` only manages the LocalStack **container** (it uses
`IDockerClient` plus an `HttpClient`, no AWS SDK), but it lives in the LocalStack
assembly because LocalStack is a fixed part of the application: its lifecycle and
its resource APIs are two halves of the same backend and belong together.

Provisioning *inside* LocalStack is split into one module per capability seam —
`S3Gateway`, `SqsGateway`, `SnsGateway`, `LambdaGateway` (each under
`LocalStack/<service>/`), plus `LocalStackInspector` — bundled by
`LocalStackProvider`, the single composition entry point. All AWS SDK usage lives
here. The clients are pre-configured by `AwsClients.ForLocalStack`
(`LocalStack/AwsClients.cs`, `internal`) with path-style addressing, HTTP, and
dummy credentials. Lambdas are registered as `PackageType.Image` under their
project-scoped name (`localdev-<project>-<name>`), so LocalStack runs the built
image on invocation; S3/SQS/SNS event sources are wired through `LambdaGateway`.
Registration is an upsert: the function's spec hash (image id, handler, limits,
env, triggers) is stored as a Lambda tag, an unchanged registration is a no-op,
and a changed one replaces the function and rewires its triggers. Infrastructure's
`*Resource` and `LambdaService` types are thin shells that delegate to their
respective capability seam and contribute env vars.

**Swapping providers** (Azure, a real AWS account, a custom S3) means writing a
sibling bundle that returns different implementations of the same capability
interfaces — no consumer changes, and you implement only the seams you need.

---

## 11. CLI Commands

The executable (`localdev/Program.cs`) is a thin dispatcher over `Orchestrator`;
all real work lives in the libraries. Output is rendered with Spectre.Console.

| Command | Purpose |
|---------|---------|
| `up` | Bring the project up (idempotent reconcile). |
| `down` | Tear the project down from live state. |
| `ps` / `ps --all` / `ps -o json` | Status for this project / all projects / machine-readable. |
| `recreate` | `down` then `up` — full reset. |
| `doctor` | Environment health check: Docker reachability/version, config validity, `.localdev/.dockerignore`, LocalStack image. |
| `clean` | Remove **all** localdev-managed containers, networks, and volumes. |
| `init` | Scaffold `.localdev/config.yaml` and `.localdev/.dockerignore`. |
| `help [command]` | Man-style overview, or per-command synopsis/options. |

Top-level exception handling maps domain exceptions
(`ConfigNotFoundException`, `ConfigException`, `DockerConnectionException`,
`LocaldevException`) to friendly messages; anything else is reported as a bug
with a shortened stack trace. `Ctrl+C` triggers cooperative cancellation.

---

## 12. Extending the System

**To add a new service or resource type** (the common case), the change is
localized:

1. Add the config record + YAML binding to `Core/Config/Config.cs` (and any
   validation to `ConfigValidator`).
2. Implement `IService` or `IResource` (plus `IEnvContributor` /
   `IHostEnvContributor` if relevant) in `Infrastructure/Services` or
   `Infrastructure/Resources`. Keep it `internal sealed` unless the CLI needs a
   concrete method.
3. Register it in `Infrastructure/Translator.cs`.
4. If it's a resource, add a `PlanStep` subtype and an `Executor`/`PlanBuilder`
   case so the type-switch stays exhaustive.

The planner, executor, observer, orchestrator, and CLI need **no changes** —
they operate entirely through the Core interfaces.

**To add a new Docker capability**, extend `IDockerClient` (Core) and implement
it in `DockerClient` (Docker). Callers stay testable against the interface.

**To add a new LocalStack/AWS capability**, add or extend the relevant capability
seam (`IBucketGateway`, `IQueueGateway`, `ITopicGateway`, `IFunctionGateway`, or
`ILocalStackInspector`) in Core and implement it in that service's module under
`LocalStack/<service>/`, then expose it from `LocalStackProvider`. Infrastructure
keeps its AWS-SDK-free shells and stays testable against the interface — the AWS
SDK never leaks past the LocalStack assembly. A brand-new service kind gets its
own seam + module rather than swelling an existing one.

---

## 13. Testing

Each production assembly has a sibling test project (`*.Tests`, xUnit + Moq):

- **Core.Tests** — config parse/validate/discover, plan building (ordering,
  cycles, unknown deps), executor dispatch, observation mapping. Pure, fast,
  no Docker.
- **Docker.Tests** — `DockerClient` mapping helpers (`ParseDuration`,
  `ToCreateParameters`, `ToContainerInfo`) including port bindings, volumes,
  healthchecks, network-alias wiring, and `.dockerignore` pattern matching.
- **Infrastructure.Tests** — datastore engine mapping and health semantics,
  ECS reconcile (spec-hash + image-id), env generation (container vs. host
  views, endpoint rewriting, conflict detection), resource env contributions,
  translation.
- **LocalStack.Tests** — `AwsClients` client construction.

Services and resources take `IDockerClient` and the per-capability gateway
interfaces by constructor injection, so they unit-test against mocks with no
daemon or network. The Core layer's purity is what keeps the bulk of the logic
covered by sub-second tests.

---

## 14. Error Handling Philosophy

- **Fail loud on misconfiguration** (`up`): validation errors, cycles, unknown
  dependencies, and unknown types throw immediately with actionable messages.
- **Fail soft on teardown** (`down` / `clean`): individual failures are caught,
  logged, and collected so one stuck artifact never blocks cleanup of the rest.
- **Never trust a cache for truth**: state is always reconciled against Docker,
  so recovery from a partial or externally-modified state is just "run the
  command again."
