
# QuantDesk M03 - Research Blueprints v1.0

## 1. Purpose

Research Blueprints provide optional, structured
starting points for quantitative research projects.

They describe research organization and methodology
rather than predefined financial strategies.

The previous Momentum and Options project templates
are superseded by methodology-oriented blueprints.

Researchers remain responsible for their hypotheses,
mathematical models, numerical methods, financial
assumptions and implementation decisions.

## 2. Design principles

Research blueprints must be:

- Independent of financial strategies.
- Independent of asset classes.
- Independent of execution modes.
- Independent of numerical libraries.
- Editable after project creation.
- Reproducible and versioned.
- Compatible with the virtual workspace model.
- Compatible with immutable source archives.
- Compatible with future execution environments.

A blueprint is an initial workspace organization.

It is not a mandatory software architecture,
execution contract or financial model.

The platform must not enforce the original blueprint
directory structure after project creation.

## 3. Blueprint catalog

The initial catalog contains five blueprints.

| Identifier | Display name | Version |
|---|---|---|
| blank | Blank Workspace | 1.0 |
| exploratory | Exploratory Research | 1.0 |
| modular | Modular Quantitative Research | 1.0 |
| experiment | Experiment-Driven Research | 1.0 |
| pipeline | Research Pipeline | 1.0 |

Identifiers are stable, lowercase wire values.

Display names and descriptions are presentation
metadata and are not used as persistent identities.

Blueprint versions identify immutable scaffold
definitions.

Publishing a new blueprint version must not
modify existing research projects.

## 4. Blank Workspace

Identifier: blank

Version: 1.0

Complexity: unrestricted

Purpose:

Provide a completely empty virtual workspace
for researchers who prefer their own methodology.

Initial workspace:

    project/

Generated node count: 0

Default entry point: none

No files, folders, dependencies or sample code
are generated.

Project creation still creates revision 1 using
a valid manifest-only source archive.

## 5. Exploratory Research

Identifier: exploratory

Version: 1.0

Complexity: lightweight

Purpose:

Investigate financial questions, explore market
data and evaluate statistical hypotheses.

Recommended workflow:

1. Define the research question.
2. Identify relevant data.
3. Explore and validate the data.
4. Formulate a measurable hypothesis.
5. Conduct statistical analysis.
6. Evaluate findings and limitations.

Initial workspace:

    project/
    ├── README.md
    ├── research/
    │   ├── explore.py
    │   └── hypothesis.py
    ├── utils/
    └── requirements.txt

Suggested entry point:

    research/explore.py

Recommended applications:

- Financial data exploration.
- Return distribution analysis.
- Statistical hypothesis testing.
- Correlation and dependence analysis.
- Exploratory factor research.
- Econometric studies.

Directory responsibilities:

research/

    Contains exploratory research and hypothesis
    testing scripts.

utils/

    Contains reusable numerical or data-processing
    helper functions.

README.md

    Describes the research question, data,
    assumptions and validation methodology.

requirements.txt

    Documents requested Python dependencies.

No actual financial strategy or statistical
model is generated.

## 6. Modular Quantitative Research

Identifier: modular

Version: 1.0

Complexity: intermediate

Purpose:

Separate quantitative research responsibilities
into reusable and independently testable modules.

Initial workspace:

    project/
    ├── README.md
    ├── main.py
    ├── config/
    ├── src/
    │   ├── __init__.py
    │   ├── data/
    │   ├── models/
    │   ├── signals/
    │   ├── portfolio/
    │   ├── risk/
    │   └── evaluation/
    ├── tests/
    └── requirements.txt

Suggested entry point:

    main.py

Module responsibilities:

config/

    Research parameters and configuration.

src/data/

    Authorized dataset access, transformations
    and data quality checks.

src/models/

    Mathematical, statistical and computational
    model implementations.

src/signals/

    Factors, indicators and quantitative signals.

src/portfolio/

    Portfolio construction, allocation and
    optimization methods.

src/risk/

    Risk measurement, exposure analysis and
    research constraints.

src/evaluation/

    Model evaluation, performance analysis,
    backtesting and robustness checks.

tests/

    Numerical correctness tests and regression
    tests for research implementations.

Recommended applications:

- General quantitative research.
- Financial engineering.
- Systematic investment research.
- Derivative pricing.
- Portfolio optimization.
- Quantitative risk modeling.

The researcher may remove unused modules.

The blueprint does not require every research
project to generate signals or construct portfolios.

## 7. Experiment-Driven Research

Identifier: experiment

Version: 1.0

Complexity: advanced

Purpose:

Organize reproducible quantitative experiments
around explicit hypotheses and configurations.

Initial workspace:

    project/
    ├── README.md
    ├── experiments/
    │   └── experiment_001.py
    ├── configs/
    ├── src/
    │   ├── models/
    │   ├── metrics/
    │   └── validation/
    ├── tests/
    └── requirements.txt

Suggested entry point:

    experiments/experiment_001.py

Directory responsibilities:

experiments/

    Independently executable research experiments.

configs/

    Experiment parameters and configurations.

src/models/

    Reusable mathematical and numerical models.

src/metrics/

    Evaluation metrics and comparative statistics.

src/validation/

    Robustness tests, out-of-sample evaluation
    and other validation procedures.

tests/

    Numerical correctness and reproducibility tests.

Recommended applications:

- Machine learning research.
- Model calibration.
- Monte Carlo simulation.
- Sensitivity analysis.
- Hyperparameter research.
- Model comparison.
- Stochastic modeling.

The research guide should encourage:

- Explicit dataset versions.
- Documented random seeds.
- Controlled experiment parameters.
- Comparable evaluation metrics.
- Out-of-sample validation.
- Reproducible numerical results.

Experiment results belong to QuantDesk execution
artifacts rather than persistent source archives.

## 8. Research Pipeline

Identifier: pipeline

Version: 1.0

Complexity: advanced

Purpose:

Organize repeatable quantitative workflows as
explicit computational stages.

Initial workspace:

    project/
    ├── README.md
    ├── pipeline.py
    ├── stages/
    │   ├── prepare.py
    │   ├── features.py
    │   ├── fit.py
    │   └── evaluate.py
    ├── configs/
    ├── tests/
    └── requirements.txt

Suggested entry point:

    pipeline.py

Stage responsibilities:

prepare.py

    Load authorized inputs, validate observations,
    align timestamps and prepare research data.

features.py

    Construct explanatory variables, factors
    and other model inputs.

fit.py

    Estimate, calibrate or train research models.

evaluate.py

    Evaluate model behavior, numerical accuracy
    and research performance.

pipeline.py

    Provides the researcher-controlled entry
    point for coordinating computational stages.

Recommended applications:

- Systematic quantitative research.
- Factor modeling.
- Repeated model estimation.
- Data transformation workflows.
- Sequential numerical experiments.

No external workflow orchestration framework
is required.

The initial pipeline is ordinary Python source
code and does not establish a QuantDesk-managed
DAG execution engine.

## 9. Generated source policy

Generated Python files contain documentation
and lightweight implementation skeletons.

They must not contain:

- Predefined trading strategies.
- Financial predictions.
- Automatically generated trading signals.
- Hardcoded market instruments.
- Hardcoded financial assumptions.
- Automatically submitted orders.
- Embedded market datasets.
- External service credentials.
- Network-dependent initialization.
- Automatically installed dependencies.

The researcher implements the actual financial
and mathematical logic.

Generated Python skeletons must be syntactically
valid.

Suggested entry points must refer to existing
Python source files within the generated workspace.

A suggested entry point is advisory.

It does not automatically execute a file or
create an execution request.

Blank workspaces have no suggested entry point.

## 10. Research documentation policy

Each nonblank blueprint includes a README.md.

The README explains:

- Blueprint purpose.
- Intended research methodology.
- Directory responsibilities.
- Suggested entry point.
- Hypothesis formulation.
- Data requirements.
- Mathematical assumptions.
- Validation methodology.
- Reproducibility requirements.
- Risk and research limitations.
- Interpretation of results.

Documentation must explain that the researcher
may freely modify the generated structure.

The README is a source workspace file and can
be edited by the researcher.

The backend catalog also retains independent
blueprint descriptions for future UI guidance.

## 11. Dependency management

Nonblank blueprints include requirements.txt.

The initial requirements file contains comments
or is empty.

No third-party Python library is mandatory.

A researcher may request libraries appropriate
to the chosen methodology.

The requirements file documents dependencies.

It does not authorize arbitrary installation
inside execution sandboxes.

Runtime dependencies remain controlled by
QuantDesk environment profiles and future
environment resolution services.

## 12. Market data separation

Research blueprints must respect the existing
QuantDesk source-only archive architecture.

Generated source folders may contain data access
logic and data transformation code.

They must not contain downloaded market datasets.

Market data remains managed through:

- The centralized Market Data module.
- Authorized dataset selection.
- Immutable dataset versions.
- Dataset attachments.
- Execution-specific data resolution.

Authorized datasets will be mounted into execution
sandboxes through the execution infrastructure.

Dataset storage is independent of blueprint
selection.

## 13. Execution output separation

Research blueprints must not establish persistent
source folders for generated runtime results.

Execution outputs remain managed through:

- Execution artifacts.
- Numerical results.
- Research metrics.
- Diagnostic messages.
- Execution history.

Generated artifacts are not automatically
included in subsequent source workspace archives.

## 14. Blueprint and execution independence

Blueprint selection does not determine
the QEC execution mode.

Supported execution modes remain:

- SCRIPT.
- RESEARCH.
- MODEL.
- BACKTEST.
- SIMULATION.

Runtime availability of these modes remains
governed by their implementation status.

A blueprint does not grant additional
execution permissions or resources.

Execution configurations, environment profiles,
resource profiles and dataset bindings remain
independent application concepts.

## 15. Blueprint catalog architecture

The initial blueprint catalog is backend-managed
and implemented as versioned definitions.

No dedicated database catalog table is required
for the initial static catalog.

Each definition exposes:

- Stable identifier.
- Version.
- Display name.
- Description.
- Complexity.
- Recommended research applications.
- Research methodology.
- Workspace structure preview.
- Optional suggested entry point.

The catalog must return only active,
selectable blueprint definitions.

Blueprint definitions are immutable once
published under a specific version.

A changed scaffold requires a new version.

## 16. Workspace generation

Blueprint workspace generation is a pure
backend operation.

The generator receives a selected blueprint
identifier and supported version.

It returns a validated WorkspaceSnapshot.

Generated nodes must have stable identifiers
within the workspace.

Node identifiers are deterministic for the
same blueprint version.

Node identifiers are scoped to their workspace
and are not globally unique database identities.

After creation, renaming or moving a node
must preserve its existing identifier.

The generator must reuse:

- WorkspaceNode.
- WorkspaceSnapshot.
- WorkspacePathRules.
- WorkspaceLimits.
- Existing domain validation.

The generator must not access:

- PostgreSQL.
- The host filesystem.
- Market data providers.
- Docker.
- Execution workers.
- External services.

## 17. Initial project creation

New project creation materializes the selected
blueprint into its initial workspace.

The creation service must:

1. Validate the trusted owner identifier.
2. Validate the project name.
3. Resolve the selected blueprint and version.
4. Generate the initial WorkspaceSnapshot.
5. Create the ResearchProject aggregate.
6. Generate the immutable source archive.
7. Create workspace revision 1.
8. Persist the complete graph atomically.

The PostgreSQL transaction includes:

- Research project metadata.
- Initial source archive.
- Initial workspace revision.
- Current revision pointer.

If any persistence operation fails, all new
project records must be rolled back.

Successful new projects have:

    CurrentRevisionId != null
    CurrentRevisionNumber = 1
    Version = 1

The same rules apply to Blank Workspace,
which has an empty logical workspace and
a manifest-only source archive.

## 18. Existing project compatibility

The existing persisted template values are:

- Blank.
- Momentum.
- Options.

Momentum and Options become legacy values.

Existing projects using these values remain
readable, editable, savable and deletable.

They must not be silently converted into
different blueprint architectures.

Momentum and Options must no longer be offered
for new project creation.

New selectable blueprint values are:

- Blank.
- Exploratory.
- Modular.
- Experiment.
- Pipeline.

Existing metadata-only projects may have no
initial workspace revision.

They remain supported by existing load
and initial-save behavior.

No existing project contents are overwritten
during the blueprint migration.

## 19. Blueprint version provenance

Newly created projects should retain the
identifier and version of the blueprint
used during project creation.

Existing projects may have unknown blueprint
version provenance.

Legacy records must not be falsely assigned
a version that was never materialized.

A forward database migration will extend the
existing template constraint and introduce
blueprint version provenance.

The exact domain mapping and migration are
implemented in Phase 4.6E.2.

Blueprint provenance is descriptive metadata.

It does not restrict future workspace editing.

## 20. REST API direction

Proposed blueprint discovery endpoints:

    GET /api/research/blueprints

    GET /api/research/blueprints/{blueprintId}

The catalog endpoints expose descriptions and
workspace structure previews.

Blueprint discovery requires an authenticated
player under the existing PlayerOnly policy.

Project creation continues to use:

    POST /api/research/projects

The existing template wire field is retained
initially to minimize compatibility changes.

New template values represent research
blueprint identifiers.

New project creation will also support
explicit blueprint version selection.

The final request and response contracts are
defined during the API implementation.

Unsupported or retired blueprint selections
must be rejected using a documented client error.

## 21. Future frontend integration

The Research Studio project creation interface
will replace strategy-specific template cards
with blueprint selection cards.

Each card will expose:

- Display name.
- Description.
- Complexity.
- Recommended research applications.
- Workspace structure preview.

The interface must include Blank Workspace.

A future Research Guide panel may explain
the selected blueprint and its methodology.

The guide provides recommendations rather
than mandatory steps.

Researchers can rename, move, delete and add
workspace nodes freely within existing limits.

The frontend must not independently generate
production blueprint source trees.

The backend is the authoritative generator.

Frontend implementation belongs to Phase 5.

## 22. Deferred blueprints

An Event-Driven Strategy blueprint may be
introduced later.

It depends on stable contracts for:

- Market events.
- Strategy signals.
- Portfolio state.
- Order decisions.
- Risk evaluation.
- Backtesting.
- Simulated execution.

It must not introduce speculative interfaces
before these runtime contracts are available.

Notebook-based research is also deferred until
the execution environment explicitly supports it.

## 23. Security and resource requirements

All generated workspaces must satisfy existing
workspace and source archive constraints.

Blueprint generation does not bypass:

- Node identifier validation.
- Path validation.
- Unicode collision detection.
- File size limits.
- Workspace size limits.
- ZIP entry limits.
- Compression limits.
- Archive integrity verification.

The catalog does not execute user source code.

Selecting a blueprint does not create a
container or allocate a dedicated worker.

Existing authentication and ownership policies
remain mandatory.

## 24. Acceptance criteria

The initial implementation is accepted when:

- Exactly five active v1.0 blueprints exist.
- Every active blueprint generates a valid workspace.
- Blank produces an empty workspace.
- Generated structures match their specifications.
- Generated Python files are syntactically valid.
- Suggested entry points are valid when present.
- Stable identifiers are deterministic.
- All generated workspaces survive archive round trips.
- No predefined financial strategy is generated.
- Legacy persisted templates remain accessible.
- Retired templates cannot create new projects.
- New projects receive immutable revision 1.
- Initial project creation is atomic.
- Failed creation leaves no orphan records.
- Blueprint versions do not mutate existing projects.
- Existing regression suites remain green.

## 25. Implementation sequence

4.6E.1 - Research blueprint specification.

4.6E.2 - Blueprint domain and database compatibility.

4.6E.3 - Versioned backend blueprint catalog.

4.6E.4 - Deterministic workspace scaffolding generator.

4.6E.5 - Atomic project creation with initial revision.

4.6E.6 - Blueprint discovery REST endpoints.

4.6E.7 - Blueprint integration and regression validation.

4.6F - Workspace REST endpoints.

4.6G - Final workspace integration and concurrency tests.

## 26. Architectural conclusion

Research Blueprints organize research source code.

They do not define financial strategies,
execution permissions or mandatory workflows.

QuantDesk supplies the infrastructure required
for rigorous quantitative research.

Researchers retain control over their financial
questions, mathematical models, algorithms and
validation methodology.
## 27. Phase 4.6E.2A - Blueprint domain identities

ResearchProjectTemplate retains its original
persisted enum identities:

- Blank = 1.
- Momentum = 2.
- Options = 3.

Four methodology-oriented identities are added:

- Exploratory = 4.
- Modular = 5.
- Experiment = 6.
- Pipeline = 7.

ResearchBlueprintRules centralizes blueprint
identity and selection validation.

Persisted template validity is distinct from
new blueprint selectability.

Momentum and Options remain valid persisted
identities but are retired from the new
blueprint selection model.

Stable wire identifiers are lowercase and
matched using exact ordinal semantics.

ResearchBlueprintSelection is an immutable
domain value object containing a validated
blueprint identity and version.

The value object implements value equality.

The initial supported blueprint version is 1.0.

Unsupported identifiers, retired selections
and unsupported versions are rejected.

Blueprint versions remain independent of
workspace revision identities and numbers.

Thirty-three unit test cases validate the
new blueprint domain rules.

The existing ResearchProject aggregate,
database mappings and HTTP creation endpoints
remain unchanged in this checkpoint.

The new selectable blueprint identities are
not yet exposed through production endpoints.

Persistence of new blueprint values requires
the Phase 4.6E.2B database migration.

No external dependency is introduced.
## 29. Phase 4.6E.3 - Versioned research blueprint catalog

IResearchBlueprintCatalog defines read-only blueprint
discovery and exact version resolution.

ResearchBlueprintCatalog provides five active
methodology-oriented blueprint definitions:

- Blank.
- Exploratory.
- Modular.
- Experiment.
- Pipeline.

Every initial definition uses version 1.0.

Definitions contain display metadata, complexity,
recommended research applications, methodology,
workspace node definitions and optional entry points.

Workspace node definitions describe relative paths,
node kinds and research responsibilities.

The catalog is the authoritative source for both
workspace previews and future scaffold generation.

Catalog definitions and collections are immutable
from the perspective of consumers.

The catalog performs exact identifier and version
matching using ordinal string comparison.

Retired and unsupported selections are not resolved.

Parent folder definitions precede child nodes.

The catalog does not contain financial algorithms,
market datasets or mandatory library dependencies.

Twenty-eight unit test cases validate catalog
metadata, exact structure, version resolution,
collection immutability and workspace domain
compatibility.

The static catalog requires no database table,
migration or external service.

Actual source generation remains Phase 4.6E.4.

Production dependency injection and catalog HTTP
discovery remain subsequent implementation work.
## 30. Phase 4.6E.4 - Deterministic workspace scaffolding

IResearchWorkspaceScaffoldGenerator defines the
workspace generation abstraction.

ResearchWorkspaceScaffoldGenerator resolves exact
blueprint selections through IResearchBlueprintCatalog.

The catalog is the authoritative source of
workspace paths, node kinds and responsibilities.

Node identifiers are derived from SHA-256 over
a versioned namespace, blueprint identifier,
blueprint version and relative path.

Generated node identifiers are deterministic
and scoped to their project workspace.

Generation preserves the catalog's directory
structure and explicit parent relationships.

All generated nodes pass the existing domain
workspace validation.

Generated workspace paths are checked against
the catalog definitions.

Blank Workspace contains zero nodes.

Nonblank blueprints include methodology-specific
README.md documentation and a requirements.txt
containing comments only.

Generated Python files contain module docstrings.

No financial models, trading strategies, imports,
network initialization or mandatory dependencies
are generated.

Generated source content uses LF line endings.

Suggested entry points refer to existing Python
files within the generated workspace.

The generator does not access PostgreSQL, the
filesystem, market data providers or workers.

Twenty-three new unit tests validate generation,
determinism, parent relationships, archive
compatibility and documentation policy.

An independent Python validation script checks
the syntax and abstract syntax tree of all ten
generated Python files.

Python source validation does not execute code.

The generator is not yet exposed through the
production project creation service.

Atomic project creation remains Phase 4.6E.5.

No external dependency or migration is introduced.
## 31. Phase 4.6E.5A - Atomic blueprint project creation

IResearchBlueprintProjectCreationService defines
the version-aware project creation operation.

ResearchBlueprintProjectCreationService validates
the trusted owner, project name, blueprint
identifier and blueprint version.

Retired and unsupported blueprint selections
are rejected.

Workspace scaffolding and archive generation
occur before the database transaction begins.

Project creation owns an independent PostgreSQL
transaction and rejects unrelated pending changes.

The transaction persists:

1. Research project metadata.
2. Initial immutable source archive.
3. Workspace revision 1.
4. Current revision pointer and project version.

All new blueprint projects begin at revision 1
with project concurrency version 1.

Blank projects receive a manifest-only archive.

The owner-scoped active project name unique index
remains the authoritative duplicate-name guard.

Database name conflicts are converted into the
existing ResearchProjectCommandResult.

Failed creation rolls back the entire transaction.

Created candidate entities are detached after
the operation.

Unexpected persistence failures propagate.

Seventeen PostgreSQL integration test cases
validate atomic creation, all five blueprints,
ownership, invalid selections, transaction rollback,
cancellation and persistence context isolation.

The existing current-workspace and revision
history services can read newly created projects.

The existing HTTP creation endpoint remains
unchanged during this transitional checkpoint.

Production API integration is Phase 4.6E.5B.

No database migration or external dependency
is introduced.
## 33. Phase 4.6E.6 - Blueprint discovery API

The Research Studio exposes an authenticated,
read-only blueprint discovery API.

Available endpoints:

GET /api/research/blueprints

GET /api/research/blueprints/{blueprintId}

GET /api/research/blueprints/{blueprintId}?version=1.0

The catalog endpoint returns all active research
blueprint definitions in deterministic catalog order.

Individual discovery resolves the active version
when no explicit version is supplied.

Explicit version selection uses exact ordinal
identifier and version matching.

Unknown, retired and unsupported blueprint
selections return HTTP 404.

Empty, whitespace-only and repeated version
parameters return HTTP 400.

Public response contracts expose:

- Blueprint identifier and version.
- Display name and description.
- Complexity.
- Recommended research applications.
- Suggested methodology.
- Workspace structure and node responsibilities.
- Suggested entry point.

Node kinds and complexity values use explicit
lowercase wire identifiers.

Discovery does not expose source file contents,
archive metadata, owner identities or internal
domain selection objects.

The endpoints enforce PlayerOnly authorization
and a valid internal player identity.

Responses produced by the authorized endpoints
use a no-store cache policy.

Read-only discovery does not require antiforgery.

Discovery does not create projects, generate
workspaces or persist records.

The frontend will consume the authoritative
backend catalog during Phase 5.

Twenty-four HTTP integration test cases validate
catalog discovery, exact version resolution,
response consistency, invalid requests,
authentication and authorization.

No database migration or external dependency
is introduced.
## 34. Phase 4.6E.7 - End-to-end blueprint acceptance

The complete research blueprint workflow is
validated against the production HTTP endpoints
and PostgreSQL persistence services.

The acceptance tests discover each active
blueprint through the authenticated API and
submit its exact identifier and version to
the production project creation endpoint.

Independent database contexts verify that
creation commits:

- Research project metadata.
- Blueprint identifier and version.
- Initial immutable source archive.
- Initial workspace revision.
- Current revision pointer.
- Project concurrency version.

All five active blueprints are validated.

Advertised blueprint paths and node kinds are
compared with the persisted workspace.

Deterministic scaffold identities and source
contents are verified after archive restoration.

Workspace and revision history services enforce
owner isolation.

Project creation does not automatically create
run configurations or dataset attachments.

Legacy Blank, Momentum and Options projects
remain accessible without assigning fabricated
blueprint provenance.

Momentum and Options remain retired for new
production project creation.

Generated workspaces are fully editable.

Saving an edited workspace creates a new
immutable revision while preserving the
original blueprint identifier and version.

Historical revisions remain accessible.

Identical workspace saves do not generate
redundant revisions.

Nine end-to-end acceptance test cases validate
the complete blueprint architecture.

No new production service, database migration
or external dependency is introduced.

## 35. Research blueprint implementation completion

The backend research blueprint implementation
is complete following successful validation
of Phase 4.6E.7.

Completed components:

- Versioned domain blueprint identities.
- Immutable project blueprint provenance.
- PostgreSQL persistence and migration.
- Authoritative static blueprint catalog.
- Deterministic workspace scaffold generator.
- Atomic project and revision creation.
- Authenticated production creation API.
- Authenticated blueprint discovery API.
- Legacy project compatibility.
- End-to-end acceptance validation.

The frontend migration remains Phase 5.

Workspace loading, saving and revision history
will be exposed through REST in Phase 4.6F.

Concurrency and transaction race validation
remain Phase 4.6G.