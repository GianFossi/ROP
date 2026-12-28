# Python guidelines

Standard version: 2.0.0

## PY-001 — Auxiliary Python tools

- Type hints on all public code, checked with `mypy --strict`.
- `ruff` for lint and format. `pytest` for tests.
- Data as `@dataclass(frozen=True)` or validated models; no loose dicts
  crossing module boundaries.
- Pipelines are idempotent: rerunning on the same input yields the same
  output. Writes are atomic (transaction, or temp file then rename).
- Validate imported data (schema, ranges, units, monotonicity) before it
  reaches the database.
