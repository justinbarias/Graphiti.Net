# Plans

An execution plan is a file in `exec-plans/`. It holds scope, tasks, acceptance criteria, decisions, and results.

## Lifecycle

1. A plan starts in `exec-plans/active/` with a number and a short name.
2. Each task names its model and effort, its acceptance evidence, and its expected values.
3. The person or agent that does a task records the commands and the results in the plan.
4. If every acceptance criterion passes, move the plan to `exec-plans/completed/` and update this index.
5. Work that a plan leaves open goes to the [debt tracker](exec-plans/tech-debt-tracker.md) with an exit criterion.

## Active

| Plan | Port phases | Depends on |
| --- | --- | --- |
| [0003 Rulebook, PyCompat, and pilot](exec-plans/active/0003-rulebook-and-pilot.md) | 4, 5 | Gate 2 |
| [0004 Translate the core](exec-plans/active/0004-translate-core.md) | 6 | 0003 |
| [0005 Parity, cutover, and release](exec-plans/active/0005-parity-and-release.md) | 7, 8 | 0004 |
| [0006 PostgreSQL driver spike](exec-plans/active/0006-postgresql-driver-spike.md) | None. Milestone M6. | 0005 (M1), and the gate of 0008 |
| [0008 SQL Server driver spike](exec-plans/active/0008-sqlserver-driver-spike.md) | None. Milestone M6. The first relational target. | 0005 (M1) |
| [0007 LongMemEval validation tier](exec-plans/active/0007-longmemeval-validation.md) | None. A test tier for answer quality. | None for the first run. Task 8 waits for 0005 task 11. |
| [0009 Quickstart memory tools](exec-plans/active/0009-quickstart-memory-tools.md) | None. The example. | None |

## Completed

| Plan | Result |
| --- | --- |
| [0001 Bootstrap](exec-plans/completed/0001-bootstrap.md) | Repository, guidance, environments, tooling, port phase 1 |
| [0002 Judge and source preparation](exec-plans/completed/0002-judge-and-source-prep.md) | The differential judge with 1,999 cases, 20 break tests, the gap list, gate 2 |
