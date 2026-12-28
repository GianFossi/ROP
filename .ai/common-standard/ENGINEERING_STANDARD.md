# Engineering standard

Standard version: 2.0.0

## ENG-001 — Engineering domain

- **Traceability**: every formula cites standard, edition and paragraph in
  its XML doc (e.g. `ASME VIII-1, UG-27(c)(1), 2023 ed.`). Results carry the
  edition used.
- **Units**: no bare floats for physical quantities. Internal system is
  declared in one place (default: mm, N, MPa, degC). Convert only at the
  boundaries. In F# use units of measure.
- **No magic numbers**: constants and coefficients live in named modules or
  data tables with a source reference.
- **Applicability limits**: every formula checks its validity range. Outside
  the range the function returns an explicit error, never a plausible number.
- **Single source of truth**: formulas and tables exist once, in the core.
  UI, reports and scripts never recompute them.
- **Explainable results**: calculations return intermediate steps and the
  inputs used, so a reviewer can verify them by hand.
- **Determinism**: same input gives same output. No `DateTime.Now`, random
  values or global state in the core; pass them as parameters.
- **Reproducibility**: versioned normative data; a result can be reproduced
  after the tables are updated.

## NUM-001 — Numerical methods

- Specify convergence criteria, tolerances, units, physical validity, conditioning and failure behavior where applicable. Reject non-finite or physically invalid results rather than silently accepting them.
- Compare alternative algorithms using accuracy, robustness, runtime and memory measurements when the choice is consequential. Separate numerical error from model and input uncertainty.
- Preserve provenance and revision identifiers of normative source data. This does not mandate versioned application persistence or migrations.
