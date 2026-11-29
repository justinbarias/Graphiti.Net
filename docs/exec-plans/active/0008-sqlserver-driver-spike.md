# 0008 SQL Server driver spike

A feasibility spike for milestone M6. On 2026-11-30 the maintainer chose SQL Server as the first relational target, before PostgreSQL.
The plan placed the spike after M1, which plan 0005 ends. On 2026-11-30 the maintainer chose to start it before that. [Plan 0006](0006-postgresql-driver-spike.md) for PostgreSQL waits for the gate of this plan.
[The Azure driver exploration](../../design-docs/azure-driver-exploration.md) holds the comparison of the databases and the facts about Azure SQL Database with their sources.

## Goal

Show with a running slice that Graphiti.Net can use SQL Server 2025 or Azure SQL Database as its graph database, with the built-in full-text search.
The spike ends with a report. The maintainer decides the build from the report.

## Decisions of the maintainer

| # | Question | Decision on 2026-11-30 |
| --- | --- | --- |
| 1 | Which relational database comes first? | SQL Server. The PostgreSQL spike comes after it. |
| 2 | How does the driver rank full-text results? | With the built-in full-text search of SQL Server, not with a keyword index in tables. |
| 3 | How do the tests run on the arm64 development machine? | In a container image that this repository builds, with the package `mssql-server-fts`. |

## Scope

- The slice covers four kinds: entity node, episodic node, entity edge, and episodic edge.
- The slice covers save, bulk save in one transaction, read by uuid, read by group, and the three searches for nodes and edges.
- Spike code lives in `spikes/sqlserver/`. It is not a product project and it is not packed.
- The spike changes no file in `src/`, `port/judge/`, or `.upstream/`.

Out of scope: communities, sagas, the public registration call, the hook methods in the core, a NuGet package, and the vector index (DiskANN), which is in preview on SQL Server 2025.

## Known facts and open facts

The exploration recorded these facts from Microsoft's pages on 2026-11-28:

- The `vector` type holds at most 1,998 dimensions as float32. `VECTOR_DISTANCE` is always exact, and the cosine distance is from 0 to 2.
- `FREETEXTTABLE` ranks with the Okapi BM25 formula. `CONTAINSTABLE` uses another formula. The rank is a number from 0 to 1,000.
- A full-text index fills through a population process after the data changes. Nobody measured the delay.
- Microsoft supports the SQL Server container only on x86-64 hosts. Emulation is not tested and not supported.
- Full-text search on Linux is the separate package `mssql-server-fts`.

The spike must prove these points, because no source in this repository settles them:

- That the x86-64 image runs under emulation on this arm64 machine, with full-text search, well enough for tests.
- How long a new row stays invisible to a full-text query, and how the driver waits for the index.
- How the word breaker and the stop list change the result set against Lucene's standard tokenizer.
- That a recursive common table expression gives the breadth-first search with a depth limit and no repeated node.

## Ask-first items

Each of these stops for the maintainer before work continues.

| Item | Step |
| --- | --- |
| A pull of the SQL Server image and the build of the test image, because the Docker disk was full on 2026-11-28 | 1 |
| The acceptance of the license terms of the SQL Server image (`ACCEPT_EULA`) | 1 |
| The table schema, which is a stored data shape | 2 |
| The `sqlserver` service in `docker-compose.yml`, which the gate uses | 2 |
| The client package `Microsoft.Data.SqlClient`, which is a library choice | 3 |
| The name of the package | 7 |
| The list of new hook methods and the new `GraphProvider` member, which change ported code | 7 |
| An Azure SQL database, an Azure identity, and any spend | 8 |

## Tasks

| # | Task | Owner, model, effort | Acceptance evidence |
| --- | --- | --- | --- |
| 1 | Done 2026-11-30. Write a Dockerfile in `spikes/sqlserver/` that starts from the SQL Server 2025 image and installs `mssql-server-fts`. With approval, build it and start it on this machine. This task comes first, because each later task needs the container. | Lead, Fable 5.2, medium | The container reaches a healthy state. `SELECT FULLTEXTSERVICEPROPERTY('IsFullTextInstalled')` returns 1. A `vector(1024)` column accepts a row. The report gives the image size, the start time, and each warning of the emulation. If the container does not run here, the task stops and the maintainer decides. |
| 2 | Done 2026-11-30. Write the schema for the four kinds: tables, indexes, the `vector` columns, and one full-text index for each table with the stop list off. Create the schema under `sp_getapplock`, and create only the objects that are missing. Bring the schema to the maintainer. | Lead, Opus 5.5, medium | The schema file. Each `CREATE` statement runs on the container. Two processes that create the schema at the same time both end with no error, and a second run changes nothing. The maintainer approved the schema. |
| 3 | Write save, bulk save, the transaction forms, read by uuid, and read by group. A bulk save sends its rows as one JSON parameter, so that no statement nears the limit of 2,100 parameters. | Workhorse, Sonnet 5.5, medium | A test for each operation passes on the container. A failed statement inside a transaction leaves no row. A bulk save of 1,000 rows passes. |
| 4 | Measure the full-text index delay. Write a row, then query for it in a loop, for 1 row and for a bulk save of 500 rows. Then write the wait step of the driver: after a write, wait until the table has no pending full-text change, with a time limit. | Workhorse, Opus 5.5, medium | The report gives the delay as a median and a maximum of 50 runs for each size. With the wait step, a search directly after a save finds the row in 50 of 50 runs. The report gives the time that the wait step adds to a save. |
| 5 | Write the full-text search, the vector search, and the breadth-first search for nodes and for edges, with the `SearchFilters` builder. The full-text search uses `FREETEXTTABLE` and also has a `CONTAINSTABLE` form with the terms joined by `OR`. The breadth-first search is one recursive statement with a depth limit. Run one search with the default concurrency limit of the core. | Workhorse, Opus 5.5, medium | A test for each search passes. The vector score of a known pair equals the Neo4j value to 6 decimal places. The breadth-first search to depth 3 returns the same node set as Neo4j, in one round trip. The group filter is a `WHERE` clause, and a query for one group returns no row of another group. |
| 6 | Run the same fixtures on Neo4j and on SQL Server. Report the differences. For each flow case of the judge with a full-text search, a script in `spikes/sqlserver/` compares the return value of the search step with the golden file. The script changes no file in `port/judge/`. | Workhorse, Sonnet 5.5, medium | A table with one row for each fixture query: set equality for reads, the overlap of the top 10 full-text results for `FREETEXTTABLE` and for `CONTAINSTABLE`, and the time of each query. The count of judge search steps with the same result list and with a different one. |
| 7 | Write the list of hook methods that the core needs, the new `GraphProvider` member, the package name, and the `InternalsVisibleTo` entry, as a proposal. Write no code in `src/`. The first task of plan 0006 lists the Cypher call sites, and this task uses the same script. | Lead, Fable 5.2, medium | The proposal names each method with its signature and its upstream site. The maintainer accepted or changed it. |
| 8 | With approval, run the suite of steps 3 to 5 on an Azure SQL database with a managed identity or a user token. | Workhorse, Sonnet 5.5, medium | The run output. The report states the service tier, the compatibility level, and the cost of the run. |
| 9 | Write the spike report with a build recommendation. It has a section on PostgreSQL: for each SQL Server feature that the slice uses, the PostgreSQL equivalent and the part of the code that a shared SQL layer can hold. Run one adversarial review of the report and the spike code. | Lead, Fable 5.2, medium. Reviewer of the maintainer's choice. | The report answers each row of the risk table. No open `important` finding. The maintainer recorded the build decision. |

## Expected values

- Vector score: `(2 - cosine distance) / 2`. For two equal vectors the score is 1. For two opposite vectors the score is 0.
- The default limit of the vector score is 0.6, and the default depth of the breadth-first search is 3.
- The default embedding has 1,024 dimensions, which is under the limit of 1,998.
- A full-text rank is a number from 0 to 1,000. Only the order matters, because the core does not compare a full-text score with a limit.
- Step 6 sets no pass limit for the full-text overlap. It reports the number, and the maintainer decides.

## Risks

| Risk | Effect | How the spike answers it |
| --- | --- | --- |
| The container does not run on arm64 under emulation | No local test, so each test run needs CI or Azure | Task 1 comes first and stops the spike if it fails |
| The full-text index fills after the write | The deduplication of `add_episode` searches for a node that it wrote a moment before, and misses it | Task 4 measures the delay and proves the wait step |
| The wait step makes each save slow | Ingestion takes longer than on Neo4j | Task 4 reports the added time. The report names the other design: a keyword index in plain tables, as the other port has. |
| The word breaker differs from Lucene's tokenizer | Search results and the candidate lists in prompts differ from Neo4j | Task 6 reports the overlap for both query forms |
| `FREETEXTTABLE` adds word forms that Lucene does not match | More results than Neo4j for the same query | Task 6 compares it with `CONTAINSTABLE`, which matches the given terms only |
| A recursive statement visits a node more than one time | Wrong distances, or a slow query on a dense graph | Task 5 tests a graph with a cycle. The fallback is a loop over a temporary table, as the other port has. |
| No oracle | A wrong result has no golden file to fail against | Tasks 5 and 6 run each fixture on both databases |
| More Cypher sites with no hook than the scan found | A call fails at run time with `NotSupportedException` | Task 7 lists each new hook |
| Azure SQL differs from the container | The driver works in the container and fails on Azure | Task 8 runs the suite on a real database, with approval |

## Notes from another port

A read of [tekthar/graphiti-net](https://github.com/tekthar/graphiti-net) (Apache-2.0) on 2026-11-29 gave these notes. The spike takes ideas and copies no code. Nobody built or ran that code for this plan.

| Their choice | This plan |
| --- | --- |
| Nine plain tables, with lists and attributes as JSON in `nvarchar(max)` | The same shape for the four kinds of the slice. The schema task decides the JSON column type. |
| Ids and names with the binary collation `Latin1_General_100_BIN2`, so that a lookup is exact and paging is ordinal | Take it. Neo4j compares strings exactly. |
| Times as `datetimeoffset` | Take it. |
| A persisted SHA-256 of the entity name with an index, for the lookup by exact name | Consider it in the schema task, because an index key has a size limit. |
| `vector(N)` with `VECTOR_DISTANCE('cosine')`, always exact, and no vector index | The same. |
| Writes as `MERGE ... WITH (HOLDLOCK)` that reads one JSON parameter through `OPENJSON` | Take it for the bulk save. |
| The schema creation under `sp_getapplock` | Take it. |
| A keyword index in two plain tables with BM25 in SQL, and no built-in full-text search | Not taken (decision 2). It stays the fallback if the index delay or the word breaker fails the spike. |
| The breadth-first search as a loop over table variables | The spike tries one recursive statement first. The loop is the fallback. |
| An edge is stored when an end node is missing | Not taken. Neo4j skips such an edge. |

## Gate

The maintainer reads the report and decides one of four things: build the SQL Server driver as M6, build both drivers on a shared SQL layer, change the target to PostgreSQL, or stop.

## Results

### Task 1: the container (2026-11-30)

The maintainer approved the image pull, the license terms, and the build on 2026-11-30, and chose to start the spike before M1 ends.
The container runs on this machine with full-text search and the `vector` type. Each acceptance point passed.

The machine is an arm64 Mac with Docker Desktop 29.9.3. Docker Desktop has the Rosetta emulation for x86-64 images on.

| Point | Result |
| --- | --- |
| Base image | `mcr.microsoft.com/mssql/server:2025-latest`, pinned by digest in the Dockerfile. SQL Server 17.0.5065.9 (RTM-CU11) on Ubuntu 24.04. 1.71 GB. |
| Test image | `graphitinet-sqlserver-fts:spike`, 4.29 GB. The build took 57 seconds. |
| Start time | The container was healthy 13 seconds after `docker run`, with an empty data directory. |
| `FULLTEXTSERVICEPROPERTY('IsFullTextInstalled')` | 1 |
| `vector(1024)` | Two rows went in. `VECTOR_DISTANCE('cosine', ...)` of two equal vectors returned 0.0. |
| Full-text query | `FREETEXTTABLE` for `fox jumping` found the row with "fox jumps". `CONTAINSTABLE` for `"fox" OR "databases"` found both rows. |
| Emulation warnings | None in the 216 lines of the server log. `uname -m` in the container gives `x86_64`. |
| Memory | 1.1 GiB after the start, in a Docker virtual machine with 7.7 GiB. |

Other facts from the task:

- The base image holds the server as plain files, not as a package. The package `mssql-server-fts` depends on the package `mssql-server`. The Dockerfile thus installs both, in the version of the server in the base image. That is why the test image is 2.6 GB larger than the base image.
- A new database has the compatibility level 170.
- The first full-text query after `CREATE FULLTEXT INDEX` found its row after 1.8 seconds, on a table with two rows. That is the first population of a new index. It is not the delay after a write, which task 4 measures.
- The server log has one line `Error: 18456` (a failed login) at the start. It comes from a health check that ran before the server set the administrator password.
- `docker build` gives one warning, `FromPlatformFlagConstDisallowed`. The constant platform is intended, because the image exists only for x86-64.
- The Docker disk had 12.8 GB free before the task and 8.6 GB after it.

Commands, from `spikes/sqlserver/`. The file `.env` is git-ignored. It holds `ACCEPT_EULA=Y`, `MSSQL_PID=Developer`, and `MSSQL_SA_PASSWORD`.

```bash
docker build --platform linux/amd64 -t graphitinet-sqlserver-fts:spike .
docker run -d --platform linux/amd64 --name graphitinet-sqlserver-spike --env-file .env -p 127.0.0.1:1433:1433 graphitinet-sqlserver-fts:spike
```

The container has no volume, so its data ends with the container. The `sqlserver` service in `docker-compose.yml` is an ask-first item of task 2.

### Task 2: the schema (2026-11-30)

The schema is the file `spikes/sqlserver/schema.sql`. It is one batch with no `GO`, so a client can send it as one command.
The caller gives one value, the embedding dimension. The maintainer approved the schema for the spike on 2026-11-30.

| Object | Content |
| --- | --- |
| `graphiti.schema_info` | One row with the schema version and the embedding dimension |
| `graphiti.entity_node` | `uuid`, `group_id`, `name`, `summary`, `labels` (JSON), `attributes` (JSON), `name_embedding`, `created_at`, and a persisted SHA-256 of `name` |
| `graphiti.episodic_node` | `uuid`, `group_id`, `name`, `source`, `source_description`, `content`, `entity_edges` (JSON), `created_at`, `valid_at` |
| `graphiti.entity_edge` | `uuid`, `group_id`, `source_node_uuid`, `target_node_uuid`, `name`, `fact`, `fact_embedding`, `episodes` (JSON), `attributes` (JSON), `created_at`, `expired_at`, `valid_at`, `invalid_at`, `reference_time` |
| `graphiti.episodic_edge` | `uuid`, `group_id`, `source_node_uuid`, `target_node_uuid`, `created_at` |
| Full-text catalog `graphiti_ft` | Three indexes with the columns of the Neo4j full-text indexes, without `group_id`: neutral language, stop list off, automatic change tracking |

Design choices, each with its reason:

- `uuid` is `nvarchar(255)` and `group_id` is `nvarchar(128)`, both with the collation `Latin1_General_100_BIN2`. A clustered index key holds at most 900 bytes, and the key (`group_id`, `uuid`) needs 766. Neo4j has no length limit.
- The primary key is `uuid`, not clustered. The rows are in the order of (`group_id`, `uuid`), because each search reads one group.
- A list or a dictionary is JSON text in `nvarchar(max)` with an `ISJSON` check. The native `json` type changed the number `1e2` to `100.0000000000` in a test. The text type returned each number as written.
- Each time is `datetimeoffset(7)`, which holds the 100-nanosecond ticks and the offset of a .NET `DateTimeOffset`.
- Each edge has two foreign keys to its end nodes. An edge with a missing end node fails with error 547. The driver must filter such an edge before the write, because Neo4j skips it with no error.
- A foreign key cannot cascade on two paths to one table. The driver thus deletes the edges of a node before the node.
- The episodic edge has no full-text index, because it has no text. Neo4j has none for `MENTIONS`.
- Of the 27 range indexes of Neo4j, the schema has the ones that a query of the slice uses: the group, the uuid, the two ends of each edge, the entity name, and `valid_at` of an episode.
- The script holds an application lock of the session, not of a transaction, because `CREATE FULLTEXT INDEX` cannot run inside a user transaction.

Evidence, on the container of task 1 with the dimension 1024:

| Check | Result |
| --- | --- |
| Each `CREATE` statement runs | Exit code 0. 5 tables, 14 indexes, 4 foreign keys, 6 check constraints, 3 full-text indexes. |
| A run on a half-made database | The first run stopped after the first table (see below). The next run made the other objects. |
| A second run | Exit code 0. A snapshot of 42 catalog rows with the creation and change dates is equal before and after. |
| Two processes at the same time, new database, 5 rounds | Both exit codes 0 in 5 of 5 rounds, with 21 objects and 3 full-text indexes each time |
| Control: the same script with no lock, 5 rounds | One process failed in 5 of 5 rounds (error 2714 or 1913: the object exists) |
| Another dimension on the same database | Error 50002 with a clear sentence, exit code 1 |
| Rows | The exact name lookup separates `Alice` from `alice`. A time with 7 decimal places and `{"age": 30.0}` come back as written. A wrong JSON text fails. |

Facts for the later tasks:

- The persisted hash column needs the session setting `QUOTED_IDENTIFIER ON` for the creation and for each write. `Microsoft.Data.SqlClient` has it on by default. `sqlcmd` has it off unless it gets the option `-I`. The first run of the script failed with error 1934 for that reason. The script now sets it.
- A new row was visible to a full-text query after about 2.4 seconds, in 2 of 2 tries with one row. Task 4 measures this with 50 runs.
- `FREETEXTTABLE` adds English word forms even with the neutral language: a query for `work` found a row with `works`. `CONTAINSTABLE` with a quoted term found only the exact term, with no regard to case. Tasks 5 and 6 compare the two forms.
- The neutral word breaker keeps `alice's`, `e-mail`, and `a.b@acme.com` as terms, and also gives the parts `a`, `b`, `acme`, `com`. Lucene's standard tokenizer splits these in another way. Task 6 reports the effect.

Decisions of the maintainer on 2026-11-30, for the spike:

1. `uuid` has at most 255 characters and `group_id` at most 128. The driver gives a clear error for a longer value.
2. Each edge keeps its two foreign keys. The driver filters an edge with a missing end node before the write.
3. The full-text indexes use the neutral language.
4. The schema name `graphiti`, the table names, and the reduced set of indexes hold for the spike. The report of task 9 proposes the final set.

The `sqlserver` service in `docker-compose.yml` is still open. The spike tests use the container of task 1 until the maintainer decides it.
