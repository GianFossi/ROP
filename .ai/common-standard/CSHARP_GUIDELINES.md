# C# guidelines

Standard version: 2.0.0

## CSH-001 — C# golden rules

- `Nullable` enabled, `TreatWarningsAsErrors=true`, analyzers on. No
  `null`-based control flow.
- Thin UI: no engineering rules in views, code-behind or view-models. Call
  the F# core.
- Domain data as immutable `record`s. Small classes, constructor injection.
- Clear separation: views, view-models, services, infrastructure adapters.
- Async is explicit: `CancellationToken` as last parameter; no `async void`
  (except event handlers); never block with `.Result` or `.Wait()`.
- Expected failures come back as results from the core; exceptions are for
  programming and infrastructure errors only.
- At the F#/C# boundary, expose C#-friendly types through an adapter; do not
  leak F# `option`, unions or curried functions into C# code.
