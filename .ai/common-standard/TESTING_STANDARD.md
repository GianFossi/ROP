# Testing and validation

Standard version: 2.0.0

## TST-002 — Testing rules

- Add or update tests for any change in rules, formulas, tables or scenario data.
- **Golden tests**: reference cases from the standard's examples or from
  certified software, with the tolerance declared in the test.
- **Property-based tests** (FsCheck / Hypothesis) for invariants: monotonic
  behavior, bounds, symmetry, no NaN or infinity.
- **Boundary tests**: values at the edges of each validity range, and
  explicit errors just outside it.
- **Data tests**: every material or table entry is checked for completeness,
  units and expected trends.
- Before changing legacy code, write characterization tests first.
- A failing test is never deleted or loosened to make the build pass; explain
  and ask instead.

- **Independent validation**: where practical, compare engineering algorithms
  against analytical solutions, independent implementations or suitable external
  tools (e.g. OpenCascade or BRL-CAD for geometry). Record shared-engine
  limitations; do not treat two wrappers of the same engine as independent.
- Assess numerical robustness, accuracy, runtime and memory use with
  representative and difficult cases. Optimize only against measured baselines.

## PERF-001 — Performance, numerical robustness and stress

- Where performance matters, use measured baselines for runtime, allocations and retained memory (e.g. BenchmarkDotNet). Declare tolerances and machine/environment limitations; do not weaken thresholds just to pass.
- Select scaling, stress, fuzz, soak, edge and concurrency tests according to risk. Convert reproducible failures into regression tests; preserve deterministic seeds where used.
- Use xUnit or Expecto for unit testing and FsCheck for F# properties, following the repository's existing framework.
- Record expected versus obtained values, absolute/relative error, declared tolerance, test date, build version and commit in engineering validation reports; avoid undefined relative errors for zero reference values.

## TST-003 — Public API compatibility

- For reusable libraries and NuGet packages, check public API and package compatibility against the last supported release (e.g. .NET Package Validation where configured). Treat intentional breaking changes as explicit decisions; document impact and release implications.
- Run tests for each supported target framework where applicable; retain established release and allocation gates.
