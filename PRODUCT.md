# CodeVisor product boundary

## Supported language subset

CodeVisor is a desktop C# graph editor for one project, its types, and the methods belonging to those types.

Supported graph payloads:

| Payload | Ports and settings | Supported behavior |
|---|---|---|
| Entry | One execution output | Method entry point |
| Return | Execution input; optional required value input | Return statements |
| If | Execution input, required condition, true/false execution outputs, optional sequential output | Conditional execution |
| While | Execution input, required condition, body/completed outputs | While loops |
| ForEach | Execution input, required collection, body/completed/item outputs, item identifier setting | Foreach loops |
| DeclareVariable | Execution input/output, optional value input, type/name settings | Local variable declaration |
| GetVariable | Value output, variable-name setting | Local variable read |
| SetVariable | Execution input/output, required value input, variable-name setting | Local variable assignment |
| NullLiteral | Untyped null value output | Context-typed C# null literal |
| Literal | Typed value output | int, float, bool, string, and parsed literal values |
| ListLiteral | Value output plus dynamic ItemN inputs | Collection literals |
| BinaryOperator | Required A/B inputs and result output | Arithmetic, comparison, logical, bitwise, and shift operators |
| ConstructObject | Instance output plus dynamic arguments | Object construction |
| InvokeMethod | Execution input/output, optional target, dynamic arguments, result output | Target-aware method selector with stable project-symbol identity |
| MemberAccess | Optional target input and value output | Target-aware field/property selector |
| SetMember | Execution input/output, target/value inputs | Target-aware writable field/property selector |
| TypeReference | Type output and a project/framework type selector | Emits a type reference for type tests and static member targets |
| Is | Required value and type-reference inputs, boolean result | C# runtime type test |
| As | Required value and type-reference inputs, result | C# safe cast |
| RawCodeFallback | Statement execution ports or expression result | Visible opaque C# for unsupported/currently unmodeled syntax |

## Graph visual language

Execution ports use triangles and blue wires. Data ports use circles; collection-valued ports
use a 3×3 grid. Data wires are colored by their resolved type: booleans red, strings green,
numeric values orange, and object types magenta. Unknown types use a neutral color. Node headers
and matching context-menu categories share a consistent category palette.

## Unsupported import policy

Unsupported or unprojected C# constructs use `RawCodeFallbackPayload` for the statement or expression that cannot be represented faithfully. Raw nodes are explicitly shown in the graph and carry visible C# code. They are diagnostics-aware, but they must not be mistaken for a typed, semantically projected node.

No imported source path is considered complete until it defines the actual payload, ports, emitter, and projection behavior for the construct.

## Build/export policy

- Generated source is text emitted from the active graph.
- `build to DLL` means compiling the generated source as a dynamically linked library.
- `build to EXE` requires an explicit entry-point policy and is not part of the current core baseline.
- A successful Roslyn parse does not constitute a successful build. Compilation completion and emitted diagnostics are separate outcomes.

## Architecture boundaries

- **Core model:** projects, types, members, methods, graphs, nodes, ports, edges, and type references.
- **Graph operations:** creation, mutation, connection rules, layout, and graph-owned invariant operations.
- **Language services:** source projection, structural and Roslyn semantic validation, and C# emission.
- **Persistence:** versioned project files and migrations; UI-only workspace state is stored
  separately from project data.
- **Desktop UI:** Avalonia windows and view models.
- **Build/export:** generated source and compiler output.

The graph kernel must remain independent of Avalonia and desktop view-model types.

## Baseline invariants

1. Every method graph starts with exactly one Entry node.
2. Port names, directions, and categories are unique within a node.
3. Every edge endpoints to graph-owned existing ports.
4. Input/output and execution/data direction compatibility are enforced at connection time.
5. Required input ports are validated separately from optional ports.
6. Graph cycles are rejected by graph connection operations.
7. Entry reachability and upstream data dependencies are used for unreachable-node diagnostics.
8. Dynamic collection and argument ports reflect their payload state.

## First-release completion status

The core now has graph-owned payload/port mutation, capability-based payload contracts,
typed emitter registration, structural validation, and baseline automated tests.

Remaining roadmap work is intentionally not represented as completed:

- Public graph collections and the versioned persistence DTO/file format are complete.
- Undo/redo remains planned; debounced project shadow saving and recovery are implemented.
- Build/export needs compiler artifact handling and explicit executable entry-point policy.
- Projection should be split into dedicated statement/expression visitors and registered services.
- Expression source spans still use generated-text matching and should be replaced by exact writer spans.
- Syntax highlighting and generated-diagnostic navigation remain UI work.

## Implemented first-release additions

- Versioned `.cvproj` save/load with atomic temporary-file replacement.
- Open, Save, Save As, generated C# export, and DLL build actions in the desktop file menu.
- Debounced recovery snapshots with a 1.75-second quiet period, a 10-second maximum wait,
  save-on-deactivation, shutdown flushing, and recovery for both saved and unsaved projects.
- Separate debounced workspace cache for node positions, viewport location, and zoom; legacy
  project-file positions migrate into the cache, and workspace edits do not dirty project data.
- Project schema v6 omits UI node positions while preserving node, graph, port, project-type,
  variable, and resolved CLR type identities. Assembly references are stored relative to the
  project file and loaded for reflection-based type selection.
  Loads reject duplicate IDs, unknown payload port keys, and edges with missing port endpoints
  rather than silently dropping connections.
- Namespace-aware project type resolution prefers the current namespace and rejects ambiguous
  unqualified type names instead of choosing a declaration arbitrarily. Project type references
  bind stable declaration IDs, and graph validation reports ambiguous or stale project references.
- Variable declarations and references carry stable IDs; legacy name-only references are bound
  only when their declaration is unique, and renames update references by ID. CLR type
  references retain assembly/type metadata identity and do not silently fall back by name when
  that identity is stale.
- New Get/Set Variable nodes choose declarations visible on the current execution continuation
  or method parameters, and are not created when no variable is in scope.
- Project method/member references retain declaration IDs; deleting a referenced declaration
  leaves it visibly unavailable and adds a structural diagnostic rather than falling back to
  a same-named symbol.
- Types, methods, members, parameters, and graph variables can be renamed inline. Enter or
  focus loss commits a valid name, Escape cancels, and existing identity-based rename propagation
  updates references.
- Members, methods, and parameters can be reordered in the project editor; saved ordering is
  reflected in generated C#.
- CLR type selectors and runtime member discovery use Roslyn-bound types; reflected member
  selector keys use module and metadata-token identity rather than display names. The type
  catalog, semantic validation, source projection, and DLL builds share metadata references for
  trusted platform and loaded assemblies, including assemblies loaded after the catalog starts.
- In-memory multiple-project manager and project selection state.
- Read-only public graph node, edge, and parameter views with graph-owned mutation methods.
- Payload-owned port definitions, `GraphNode.Create(payload)`, and payload/port reconciliation.
- Typed statement/expression emitter registration.
- Syntax-colored generated-source preview lines.
- Common first-release node families for arrays, ternaries, casts, coalescing, collection add/remove,
  for/do-while loops, break, continue, throw, and array access.

## Current connection ID policy

Connection operations are defined in terms of graph-owned port IDs. Callers must obtain IDs from the graph, and invalid external IDs are not a supported public input state. Phase 2 will make this policy explicitly safe or replace it with `TryConnect` failure behavior.
