# CodeVisor Remaining Work

Completed checklist items are intentionally omitted. Keep this list focused on open work;
remove items when their behavior and tests are complete.

## High priority: correctness and persistence

### Project persistence

- [x] Add a separate debounced workspace cache for node positions, viewport, zoom, and other
  UI-only state. Restore it on open and keep it out of project dirty tracking.
- [x] Audit serialization migrations and preserve explicit graph IDs and port-key connections
  while keeping UI-only state outside the project model.

### Symbols and types

- [x] Give project type references and variables stable identities; bind legacy references only
  when unambiguous, update project-type/variable renames by identity, and diagnose stale or
  ambiguous project type references. Project method/member references also report deleted
  declarations instead of silently resolving by name.
- [ ] Extend namespace-aware project type resolution into shared CLR/Roslyn symbol resolution.
  Separate stable symbol identity from display names.
  - [x] Resolve loaded CLR type names through Roslyn and use metadata identities for reflected
    member selectors; share metadata references across the type catalog, validation, projection,
    and DLL build. Register assemblies loaded after the resolver starts and refresh cached results.
  - [x] Persist resolved CLR type identities in type references and reject stale identities
    instead of falling back to matching display names.
  - [x] Support explicit project-relative assembly references, load them for reflection, and
    include their public types in project selectors.
- [x] Add inline renaming for types, methods, members, variables, and parameters. Validate
  before commit, support Enter/focus loss to accept and Escape to cancel, and update references
  by identity.
- [x] Resolve CLR type names through Roslyn symbols for runtime member discovery, and identify
  reflected CLR members by assembly-module and metadata-token identity instead of display text.
- [x] Complete first-class type references with generic type arguments and support in variables,
  parameters, returns, constructed objects, and resolved method signatures.
  - [x] Store nested CLR generic arguments as structured TypeRefs and preserve them through
    declaration, graph-node, and project persistence paths.
  - [x] Preserve generic arguments on closed CLR method return types and collection inference.
  - [x] Drive variable declarations, list/array creation, and casts from Type Reference inputs
    instead of type-specific creation menus.
- [x] Add struct, interface, interface implementation, and enum declarations.
- [x] Add nullable reference/value type distinctions.

### Language and collections

- [ ] Add compound assignment operators, switch expressions, and string formatting/interpolation.
- [ ] Add try/catch/finally.
- [ ] Remove ForLoop and DoWhileLoop; retain WhileLoop and ForEachLoop as the fundamental loops.
- [ ] Generalize ArrayAccess into collection indexing for arrays, lists, dictionaries, and
  eventually custom indexers.
- [ ] Revisit ListLiteral: represent collection creation through object construction and
  constructor/method initialization instead of a dedicated literal node.
- [ ] Prefer ordinary method invocation for collection Add/Remove and remove dedicated
  CollectionAdd/CollectionRemove nodes where feasible.
- [ ] Add generic collection support for List<T> and Dictionary<TKey, TValue>, including
  closed-generic method resolution and invocation pins generated from resolved signatures.

## Graph editing and presentation

### Editing

- [ ] Implement Undo/Redo for graph structure and node settings.
- [ ] Implement node Cut/Copy/Paste with fresh IDs and reconstructed internal connections.
- [ ] Implement drag selection and Shift/Ctrl-click multi-selection.
- [ ] Support moving multiple selected nodes together.

### Code generation and preview

- [ ] Reduce unnecessary parentheses and `this` qualifiers while preserving semantically
  required syntax.
- [x] Show each node's exact generated C# at its bottom edge in a monospace font and keep it
  synchronized with generation.

## Architecture and model integrity

- [ ] Define boundaries between structural declarations, execution graphs, symbol resolution,
  node definitions, syntax generation, and compilation; keep method bodies graph-native and use
  Roslyn for C# semantics.
- [ ] Review INodePayload/NodePayloadBase naming, port-definition ownership, and immutable
  node-definition design without moving graph mutation or UI responsibilities into definitions.
- [ ] Review model setters and construction: prefer init/restricted mutation where appropriate,
  remove redundant initializers, and make invalid declaration states unrepresentable.
- [ ] Redesign constructor representation so constructors cannot have independent names or
  non-void return types.
- [ ] Replace MemberDefinition.InitializerExpression's free-form string with a typed expression
  representation if the model requires it.
- [ ] Review graph factories, queries, and mutations for overlapping responsibilities; separate
  mutation rules from diagnostics.
  - [x] Return typed connection failure reasons.
- [ ] Preserve Roslyn SyntaxAnnotations from generated syntax back to nodes and ports; ensure
  diagnostics map to the right graph locations and retain graph reconstruction from source.
- [ ] Audit JSON serialization for stable type identifiers, explicit port keys, UI independence,
  valid reconstruction, and versioned migrations.

## UI and ViewModel improvements

- [ ] Extract method editing and parameter management from ProjectViewModel into a focused
  MethodDefinitionViewModel; evaluate a similarly focused TypeDefinitionViewModel.
- [ ] Consolidate canvas refresh and validation triggers; failed mutations should not refresh.
  - [x] Centralize graph mutation refresh/validation in MethodCanvasViewModel and keep failed
    connections from triggering rebuilds or validation.
- [ ] Separate graph validation from UI application of diagnostics; replace magic codes with
  typed diagnostic categories, distinguish fatal from nonfatal issues, and preserve previews
  whenever generation remains possible.
  - [x] Categorize structural, identity, and compiler diagnostics while retaining their codes.
  - [x] Represent code-generation blockers as typed diagnostic impact instead of checking codes.
  - [x] Preserve generated preview when diagnostics are nonblocking.

## Guiding constraints

- Prefer ordinary expressions, metadata, and method invocation when a graph node adds no useful
  spatial or execution-flow representation.
- Do not duplicate C# type semantics that Roslyn already provides.
- Avoid one node type per collection operation and unnecessary services/managers. Keep the
  existing emitter registry; add extension hooks only for a demonstrated extension requirement.
- Preserve useful graph reconstruction; do not make every graph mutation responsible for
  validation or UI updates.
