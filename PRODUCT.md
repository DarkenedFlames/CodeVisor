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
| Literal | Typed value output | int, float, bool, string, and parsed literal values |
| ListLiteral | Value output plus dynamic ItemN inputs | Collection literals |
| BinaryOperator | Required A/B inputs and result output | Arithmetic, comparison, and boolean operators |
| ConstructObject | Instance output plus dynamic arguments | Object construction |
| InvokeMethod | Execution input/output, optional target, dynamic arguments, result output | Method invocation |
| MemberAccess | Optional target input and value output | Member read |
| SetMember | Execution input/output, target/value inputs | Member assignment |
| RawCodeFallback | Statement execution ports or expression result | Visible opaque C# for unsupported/currently unmodeled syntax |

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
- **Persistence:** a future versioned project file format and migration strategy.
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

- Public graph collections and a versioned persistence DTO/file format are not yet complete.
- Project/open/save, autosave, undo/redo, and recovery remain planned.
- Build/export needs compiler artifact handling and explicit executable entry-point policy.
- Projection should be split into dedicated statement/expression visitors and registered services.
- Expression source spans still use generated-text matching and should be replaced by exact writer spans.
- Syntax highlighting and generated-diagnostic navigation remain UI work.

## Implemented first-release additions

- Versioned `.cvproj` save/load with atomic temporary-file replacement.
- Open, Save, Save As, generated C# export, and DLL build actions in the desktop file menu.
- In-memory multiple-project manager and project selection state.
- Read-only public graph node, edge, and parameter views with graph-owned mutation methods.
- Payload-owned port definitions, `GraphNode.Create(payload)`, and payload/port reconciliation.
- Typed statement/expression emitter registration.
- Syntax-colored generated-source preview lines.
- Common first-release node families for arrays, ternaries, casts, coalescing, collection add/remove,
  for/do-while loops, break, continue, throw, and array access.

## Current connection ID policy

Connection operations are defined in terms of graph-owned port IDs. Callers must obtain IDs from the graph, and invalid external IDs are not a supported public input state. Phase 2 will make this policy explicitly safe or replace it with `TryConnect` failure behavior.
