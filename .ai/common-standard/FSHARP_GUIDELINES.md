# F# guidelines

Standard version: 2.0.0

## FSH-001 — F# golden rules

- Immutability by default. Records with copy-and-update. `mutable` only in a
  tightly scoped local loop.
- Pure core: no I/O, no hidden side effects. Effects live at the boundary.
- Strong types: discriminated unions and single-case wrappers with smart
  constructors instead of primitives and boolean flags. Make illegal states
  unrepresentable.
- Error handling uses the project ROP library (`Ganfoss.ROP`) as the mandatory
  standard. Prefer `Result<'T, DomainError>` with a typed error union;
  convert to text only at the boundary. Avoid exceptions for control flow.
- Total functions: no `List.head`, `Option.get`, `.Value`, `Map.find`,
  `failwith`, `Seq.item` in the core. Use safe alternatives.
- Pattern matches on domain unions are exhaustive and do not use the `_`
  wildcard, so new cases produce compiler warnings.
- Small, composable functions; dependencies passed as parameters. Parameter
  order is pipeline-friendly (data last).
- Prefer functional composition and pipelines over imperative orchestration.
- Public modules with a stable API get a `.fsi` signature file.
- Project settings: `TreatWarningsAsErrors=true`, `WarnOn=3390`.
- Naming: modules `PascalCase`, functions and values `camelCase`.
- Add English XML docs to every public symbol.

## FSH-002 — Compile order and ROP compatibility

- Keep `.fsproj` compile order explicit and dependency-aware. Split files by responsibility rather than by arbitrary line counts.
- Use the existing Ganfoss.ROP contracts and pinned version; do not introduce a dependency on the published ROP package into the ROP implementation itself. Preserve its native `Returns` type, warnings and compatibility gates.
- Respect established public contracts; do not migrate existing result types merely to satisfy the general standard. Document approved exceptions.
