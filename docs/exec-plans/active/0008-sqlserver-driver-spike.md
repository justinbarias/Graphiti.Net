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
| 5 | Is the driver a package before the build decision? | Yes, as an early preview: `Graphiti.Net.SqlServer` in version `0.1.0-preview.2` (decision D58). The maintainer chose it after the pull requests of the spike, with task 8 not run. The build decision of the gate is still open. |
| 4 | How far does the work go before the report? | The maintainer told the lead to finish the driver, to compare it with the golden files of the judge, and to test it with the quickstart server and page. The slice thus became a full driver project. |

## Scope

The first scope was a slice of four kinds in `spikes/sqlserver/` with no change in `src/`. Decision 4 changed it on 2026-11-30:

- The driver is the project `src/Graphiti.Net.SqlServer`. It covers each node kind and each edge kind, communities and sagas too, and each search.
- The project was not packed in the spike. Decision 5 made it a preview package. It is in the solution, so the gate builds, formats, and scans it.
- The driver changes no ported file of the core. It uses the two hook interfaces and the operations classes that the driver contract already has. Two project files of the core got an `InternalsVisibleTo` entry.
- The spike changes no file in `port/judge/` or `.upstream/`.
- `spikes/sqlserver/` holds the Dockerfile and the validation script.

Out of scope: a NuGet package (changed by decision 5), a new `GraphProvider` member, a SQL Server service in CI, the vector index (DiskANN), which is in preview on SQL Server 2025, and Azure SQL Database (task 8).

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
| 3 | Done 2026-11-30 (see Results). Write save, bulk save, the transaction forms, read by uuid, and read by group. A bulk save sends its rows as one JSON parameter, so that no statement nears the limit of 2,100 parameters. | Workhorse, Sonnet 5.5, medium | A test for each operation passes on the container. A failed statement inside a transaction leaves no row. A bulk save of 1,000 rows passes. |
| 4 | Done 2026-11-30 (see Results). Measure the full-text index delay. Write a row, then query for it in a loop, for 1 row and for a bulk save of 500 rows. Then write the wait step of the driver: after a write, wait until the table has no pending full-text change, with a time limit. | Workhorse, Opus 5.5, medium | The report gives the delay as a median and a maximum of 50 runs for each size. With the wait step, a search directly after a save finds the row in 50 of 50 runs. The report gives the time that the wait step adds to a save. |
| 5 | Done 2026-11-30 (see Results). The breadth-first search is a loop over table variables in one round trip, not a recursive statement. The `CONTAINSTABLE` form is the property `FullTextExactTerms` of the store. Write the full-text search, the vector search, and the breadth-first search for nodes and for edges, with the `SearchFilters` builder. The full-text search uses `FREETEXTTABLE` and also has a `CONTAINSTABLE` form with the terms joined by `OR`. The breadth-first search is one recursive statement with a depth limit. Run one search with the default concurrency limit of the core. | Workhorse, Opus 5.5, medium | A test for each search passes. The vector score of a known pair equals the Neo4j value to 6 decimal places. The breadth-first search to depth 3 returns the same node set as Neo4j, in one round trip. The group filter is a `WHERE` clause, and a query for one group returns no row of another group. |
| 6 | Done 2026-11-30 (see Results). The script runs each of the 34 flow cases, not only the cases with a full-text search, and it ran with each of the two search forms. It reports equal and different steps and the time of each step, not an overlap of the top 10. Run the same fixtures on Neo4j and on SQL Server. Report the differences. For each flow case of the judge with a full-text search, a script in `spikes/sqlserver/` compares the return value of the search step with the golden file. The script changes no file in `port/judge/`. | Workhorse, Sonnet 5.5, medium | A table with one row for each fixture query: set equality for reads, the overlap of the top 10 full-text results for `FREETEXTTABLE` and for `CONTAINSTABLE`, and the time of each query. The count of judge search steps with the same result list and with a different one. |
| 7 | Done in part 2026-11-30 (see Results). The driver needed no new hook and no new `GraphProvider` member. The package name is open. Write the list of hook methods that the core needs, the new `GraphProvider` member, the package name, and the `InternalsVisibleTo` entry, as a proposal. Write no code in `src/`. The first task of plan 0006 lists the Cypher call sites, and this task uses the same script. | Lead, Fable 5.2, medium | The proposal names each method with its signature and its upstream site. The maintainer accepted or changed it. |
| 8 | Not started. It needs an Azure subscription and spend, which the maintainer did not approve. With approval, run the suite of steps 3 to 5 on an Azure SQL database with a managed identity or a user token. | Workhorse, Sonnet 5.5, medium | The run output. The report states the service tier, the compatibility level, and the cost of the run. |
| 9 | Done 2026-11-30, except for the build decision of the maintainer: [the report](../../design-docs/sqlserver-driver-spike-report.md). Write the spike report with a build recommendation. It has a section on PostgreSQL: for each SQL Server feature that the slice uses, the PostgreSQL equivalent and the part of the code that a shared SQL layer can hold. Run one adversarial review of the report and the spike code. | Lead, Fable 5.2, medium. Reviewer of the maintainer's choice. | The report answers each row of the risk table. No open `important` finding. The maintainer recorded the build decision. |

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

The schema was the file `spikes/sqlserver/schema.sql`. Task 3 moved it to `src/Graphiti.Net.SqlServer/Schema.sql`. It is one batch with no `GO`, so a client can send it as one command.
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

### Tasks 3 to 7: the driver (2026-11-30)

Decision 4 of the maintainer changed the slice into a full driver. The driver is the project `src/Graphiti.Net.SqlServer`: 12 C# files with 3,984 lines, and `Schema.sql` with 255 lines.

| Part | Content |
| --- | --- |
| `SqlServerDriver` | The `GraphDriver` class, its session, and its transaction. A write function gets one SQL Server transaction, which commits when the function returns. |
| `SqlServerStore` | Each SQL statement of the driver. The other classes call it. |
| `SqlServerGraphOperations`, `SqlServerSearchInterface` | The two hook interfaces that the core calls before it builds Cypher |
| `SqlServerOperations` | The 11 operations classes that the namespaces call (`graphiti.nodes.entity.save` and the others) |
| `CypherShim` | The answer to the 13 Cypher texts of core functions that have no hook: ten fixed texts, and three texts that hold a filter text (`CypherShim.Relevant.cs`). Each other Cypher text throws `NotSupportedException`. |
| `AddSqlServer`, `SqlServerOptions` | The registration call for `AddGraphiti`, with the connection string, the embedding dimension, and the limit of the full-text wait |

How the driver works:

- The driver sends no Cypher and needed no change in a ported file. The core calls a hook first at most sites, and the shim covers the 13 sites with no hook. The driver reports the provider `Neo4j`, because the core reads the provider only where it builds Cypher. Thus the `GraphProvider` enumeration did not change.
- A write is one `MERGE ... WITH (HOLDLOCK)` statement that reads its rows from one JSON parameter through `OPENJSON`. A bulk save of any size has one parameter.
- The schema now has ten tables: the four of task 2, and `community_node`, `saga_node`, `community_edge`, `has_episode_edge`, `next_episode_edge`, and `schema_info`. The community name has a fourth full-text index.
- A delete of a node removes its edges first, as `DETACH DELETE` does. An edge with a missing end node is left out with no error. An attribute with no value is not stored, as `SET n = $map` of Neo4j removes it.
- The breadth-first search is a loop over two table variables in one round trip. It keeps the shortest depth of each node, so a cycle adds no row.
- A statement outside a transaction runs again when the server ends it as a deadlock victim (error 1205), up to 4 times.
- A host of the driver must set `InvariantGlobalization` to false. `Microsoft.Data.SqlClient` 8.0.0 throws in the invariant mode, and this repository sets that mode for each project.

The full-text search:

- Each indexed column has its own `FREETEXTTABLE` call, and the score of a row is the sum. Lucene sums the score of each field in the same way. One call for all columns gave a row with the word in the name and in the summary the same rank as a row with the word in the summary only.
- The rank of SQL Server is 0 for a word that more than half of the rows hold. On a graph of a few rows, most ranks are thus equal. The length of the indexed text then decides, shortest first, and the uuid decides after that. BM25 prefers the shorter text in the same way. This rule raised the count of equal steps from 620 to 636 at that time.
- A statement prefix waits until the index holds each change that was committed before the search. The wait ends when the table has no pending full-text change and no running population, or when a crawl that started after the search ended (see "The wait for the index under a constant writer"). It checks each 20 ms. After 30 seconds (`SqlServerOptions.FullTextWaitSeconds`) the search fails with `TimeoutException`, because a result that lacks a committed row is wrong with no sign. The statement gets the wait limit on top of the command time limit of the client. The value 0 turns the wait off.
- The store has a second search form, `FullTextExactTerms`. It uses `CONTAINSTABLE` with each word of the query in quotation marks, joined by `OR`. It finds only the words of the query, as Lucene does. `FREETEXTTABLE` was the default up to `0.1.0-preview.2`. The exact-term form is the default after it (see "The whole Act on SQL Server"). No public option selects the form: the validation host reads the variable `GRAPHITI_SQLSERVER_FULLTEXT`, with the values `exact` and `free`.

The tests are the project `tests/Graphiti.Net.SqlServer.Tests`: 41 tests on the container, 41 passed, 0 skipped, in 5 minutes 37 seconds. The numbers below come from that last run. The project is not in the solution, because CI has no SQL Server.

| Measurement | Result |
| --- | --- |
| Full-text search directly after a single save | The new node was found in 50 of 50 runs. The search took 3,539 ms at the median, 1,551 ms at the least, and 3,620 ms at the most. That time is the wait for the index. In another run, while another process used the same server, the median was 2,120 ms, the least 995 ms, and the most 4,944 ms. |
| Full-text search after a bulk save of 500 nodes | 5 of 5 sample searches found their node. The first search took 3,563 ms, and the next four took 2 to 4 ms each. |
| Bulk save of 1,000 entity nodes and 1,000 entity edges with 1,024-number vectors, in one transaction | 15.6 seconds. The default time limit of a command is 30 seconds. |
| Vector score | Cosine 0.5 gives 0.75, equal vectors give 1, and opposite vectors give 0. For three random pairs of 1,024 numbers, the score limit just below and just above the Neo4j score gave the row and no row. |
| Transaction | A failed statement in a write function leaves no row. A write function with a limit of 1 second on a locked row ended with `TimeoutException` after 1,012 ms. |
| Full-text search with a wait limit of 40 ms directly after a save | `TimeoutException` in 10 of 10 runs, and no result that lacks the row |
| Full-text search with a command time limit of 1 second directly after a save | 3 of 3 found the row. The longest search took 3,562 ms. |
| Full-text search of one group while another group saves with no pause | 12 of 12 found the row, in 3.9 to 7.1 seconds |
| Time values | A time keeps 6 decimal places and its offset. `PyDateTime` of the core holds microseconds. |

The wait is the cost of the built-in full-text search: from 1 to 5 seconds for the first search after a write, and about 3.5 seconds on a quiet server. An ingestion writes and then searches in each episode, so each episode pays this wait at least one time. The quickstart run below shows the effect.

```bash
(set -a; . spikes/sqlserver/.env; set +a; dotnet test --project tests/Graphiti.Net.SqlServer.Tests/Graphiti.Net.SqlServer.Tests.csproj)
```

### Task 6: the comparison with the golden files (2026-11-30)

The script `spikes/sqlserver/validate_flows.py` runs each of the 34 flow cases of the judge on the SQL Server driver, through the host `tests/Graphiti.Net.SqlServer.Validation`. The host has the protocol of the judge host and uses its stored model replies. The script compares each step and the graph at the end with the golden file. It leaves out the Cypher texts, and it changes no file of the judge.

```bash
dotnet build tests/Graphiti.Net.SqlServer.Validation/Graphiti.Net.SqlServer.Validation.csproj
(set -a; . spikes/sqlserver/.env; set +a; python3 -B spikes/sqlserver/validate_flows.py --verbose --out artifacts/sqlserver/flows.json)
(set -a; . spikes/sqlserver/.env; set +a; python3 -B spikes/sqlserver/validate_flows.py --skip-neo4j-errors --out artifacts/sqlserver/flows-skip.json)
(set -a; . spikes/sqlserver/.env; set +a; GRAPHITI_SQLSERVER_FULLTEXT=exact python3 -B spikes/sqlserver/validate_flows.py --out artifacts/sqlserver/flows-exact.json)
```

The script ran four times on 2026-11-30, on the code of `0.1.0-preview.2`: with each of the two search forms, and with and without the steps that fail on Neo4j. At that time `FREETEXTTABLE` was the default form. "The comparison with the golden files after the reviews" has the runs of the later code.

| Run | Options | Equal steps of 767 | Equal graphs of 34 |
| --- | --- | --- | --- |
| Default | None. `FREETEXTTABLE`. | 643 | 26 |
| No Neo4j error steps | `--skip-neo4j-errors`: a step whose golden result is an error of the Neo4j server does not run | 676 | 32 |
| Exact terms | `GRAPHITI_SQLSERVER_FULLTEXT=exact`: `CONTAINSTABLE` | 645 | 24 |
| Exact terms and no Neo4j error steps | Both | 680 | 30 |

The 124 different steps of the default run, by cause:

| Cause | Steps | Evidence |
| --- | --- | --- |
| The golden step is an error of the Neo4j server. For example, a save with no embedding fails on Neo4j (`ClientError`), and a delete fails (`DatabaseError`, upstream defect U1). SQL Server does the work in 31 steps. In 1 step of `recorded.custom_types`, a stored model reply is not found. | 32 | The error name in the golden file |
| A step after such an error reads a graph in another state. For example, the row that Neo4j did not delete is still there. | 35 | Each of the 35 steps is equal in the run with `--skip-neo4j-errors` |
| Word forms. `FREETEXTTABLE` finds "shoe" for the query "shoes" and "runner" for "Runners". Lucene does not. | 11 | With exact terms, 5 of the steps are equal. The other 6 no longer have the object too many, and they still differ in the order. |
| The same objects in another order, or another object inside a limit, in a full-text search | 10 | Read by hand. The rank of SQL Server is not the Lucene score. |
| `recorded.search_recipes`: one prompt lists its candidates in another order at step 3, so the stored reply is not found, and 15 later steps differ | 16 | Read by hand. The cause is the rank. |
| The text of `build_fulltext_query`. The Neo4j class returns a Lucene query with the group filter. This driver returns the plain text, because the group filter is a clause of the statement. | 6 | The call name |
| `recorded.concurrent`: the names of an embedder batch in another order (3 steps), and one search result in another order | 4 | Read by hand |
| A combining accent. The SQL Server word breaker drops the mark, so the query "Zoé" also finds "Zoe". | 3 | Read by hand |
| The order of custom attributes. Neo4j returns the attributes of a node in its storage order. This driver returns them in the order of the save. A prompt lists them, so the stored reply is not found in `recorded.custom_types_strong`. | 3 | Read by hand |
| Upstream defect U4. With two groups, the Lucene query of Neo4j returns matches of the last group only. This driver searches each group. | 2 | Read by hand |
| Japanese text. The neutral word breaker keeps a Japanese sentence as one word, so the query finds nothing. Neo4j finds 2 facts. | 1 | Read by hand |
| The saga read of the operations class. The Neo4j class reads only 4 fields of a saga. This driver returns each field. | 1 | Read by hand |

Facts from the four runs:

- The script checks two points on the raw result, with no golden file. A call returns only objects of its groups: the check ran in 328 steps. A read by uuid returns only the uuids of the call: the check ran in 47 steps. Both found 0 wrong steps in each run.
- No step failed with `NotSupportedException` or with an error of SQL Server.
- The run with `--skip-neo4j-errors` shows that the 35 steps differ only because the error step did its work. It does not show that the work of that step is right: the tests of the driver show that.
- The exact-term form is not nearer to the golden files as a whole. It removes the word forms, and its other rank formula gives 1 new stored reply that is not found (`recorded.communities`). The two counts are inside the difference between two runs.
- With the error steps not run, the graph at the end is equal in 32 of 34 cases. The other 2 cases stop at a stored reply that is not found (`recorded.search_recipes` and `recorded.custom_types_strong`).
- The 9 hand-made cases and `recorded.messages`, `recorded.lifecycle`, and `recorded.communities` are equal in each step of the default run.
- The counts move by one to four steps between two runs of one form. Two earlier default runs gave 641 and 643 equal steps. The steps are in `recorded.quickstart` and `recorded.concurrent`. For the search steps, the likely cause is the tie rule: the uuid decides a tie of score and text length, and a new uuid is random. This cause is not proven.
- The 55 full-text search steps of the default run took 5 ms at the median. The longest took 6,552 ms, after a write.

Two facts about the method:

- The script starts a new host process for each case, as the judge does. A public search writes its limit into a shared recipe object (upstream defect U8). With one process for all cases, `recorded.messages` got a limit of 1 from the case before it and failed.
- A UUID in a golden file has a name that the judge made from the Cypher texts too. A fixed UUID of a case gets its golden name from the input of the case and the golden file alone: the script finds the one golden object that has each content field of the input object. 266 UUIDs have such a name. The result of the driver has no part in it, so a read that returns the wrong object shows as a difference. A UUID that the run makes gets its name by the content of its object, then by the UUIDs that the object points at, then by its place. For such a UUID, and for a fixed UUID whose object is equal to another one in each content field, an object with the wrong uuid and the right content gets the golden name. The two checks on the raw result cover the reads by uuid and the groups, because they do not use the names.

### The quickstart on SQL Server (2026-11-30)

The quickstart in `examples/Quickstart` runs on SQL Server with `GRAPH_PROVIDER=sqlserver`. Neo4j is still the default. The README of the example has the steps.

| Step | Result |
| --- | --- |
| `ingest --sections 6,13,30,88,91` with the real chat model and embedder | 5 episodes in 1 minute 20 seconds with a window of 3. The command returned 39 entities and 40 facts. The database holds 25 entity nodes, 40 facts, 5 episodes, and 39 mention edges. |
| Model use of the ingestion | 73 calls, 165,450 input tokens, 21,695 output tokens |
| The server on port 8010 and the page on port 3010 | Both started. The page loaded with no error in the browser pane. |
| "What is a social media service under the Act?" | The agent called the search tool. The page drew 10 facts between 7 entities, the fact table, and the answer with a footnote to section 13. |
| "What can the eSafety Commissioner do about cyberbullying material that targets a child?" | Two more searches. The last one gave 10 facts between 11 entities, and the answer has footnotes to sections 30 and 6. |
| Logs | No error and no warning in the server log or the page log. Neither log holds the password or the key. |

After the second review, the quickstart ran again on the final code. `ingest --sections 6,13,30,88,91,92,163 --resume` ingested the 2 new sections in 37 seconds, with 16 model calls, 49,451 input tokens, and 4,833 output tokens. The page answered "What powers does the Commissioner have under section 163?" with 2 searches, 10 facts between 11 entities, and a footnote to section 163. The logs have no error and no secret.

The token use of the first two questions comes from a second run of those questions against the server, in one conversation. The `RUN_FINISHED` event of the server gives it. The first question used 6,260 input tokens and 143 output tokens with 1 search. The second question used 49,486 input tokens, of which 30,261 came from the cache, and 278 output tokens with 3 searches.

Not tested in the quickstart at that time: the whole Act (250 episodes), the Bill, and `reset`. The whole Act ran later with the approval of the maintainer (see "The whole Act on SQL Server"). The Bill and `reset` are still not tested on SQL Server.

### The gate (2026-11-30)

`scripts/check.sh --test` passed four times with the driver project and the validation host in the solution: before the first review, after its fixes, before the second review, and on the final code after the fixes of the second review. Each run had 0 warnings, the format check, 0 scan findings in `src/`, 19,458 tests, and the judge with 1,999 of 1,999 cases. The gate does not run the 41 tests of the driver (debt T37).

### The adversarial review (2026-11-30)

The maintainer chose Codex (`gpt-6-astra`, high effort) for the one review of the driver diff. The brief asked it to refute the work. It reported 10 important findings and 2 small ones. It found no SQL injection, no wrong match of the Cypher shim, no secret in a log, and no defect in the deadlock retry, the vector limit, or the dates.

| # | Finding | Result |
| --- | --- | --- |
| 1 | A clear of one group deleted a node of another kind and group with the same uuid, because the delete kept only the uuid. | Fixed. The delete keeps the node kind with each uuid, and it removes an edge only at an end of that kind. A test covers it. |
| 2 | The delete hooks dropped the group of the call. | Fixed. Each of the 9 hooks passes the group, and only a row of that group goes. A test covers it. The core passes no group to these hooks today. |
| 3 | A bulk save with one uuid two times lost the labels of the first row, and it lost an edge whose later row had a missing end node. | Fixed. The labels of the rows are joined, and the statement takes the last row with both end nodes. A test covers it. |
| 4 | The attribute lookup compared a whole number as a 64-bit float, and it matched no list. | Fixed. A whole number compares as a whole number, and a list compares by its JSON text. A test covers it. |
| 5 | The time limit of a write function did not reach the statements of the transaction. A negative limit turned the limit off. | Fixed. Each statement of the transaction reads the token of the limit. A negative limit or NaN throws `ArgumentException`, as in the Neo4j driver. A test covers it. |
| 6 | When the full-text wait ended at its limit, the search ran on an index that lacked a row, with no error. | Fixed. The search throws `TimeoutException`. The value 0 turns the wait off. A test covers it. |
| 7 | Three functions of `search_utils.py` send Cypher that the shim did not answer: `get_relevant_nodes`, `get_relevant_edges`, and `get_edge_invalidation_candidates`. | Fixed. `CypherShim.Relevant.cs` answers the three texts. It reads the filter text of the Cypher and throws `NotSupportedException` for a filter that it does not know. 2 tests cover the three functions. No function of the core calls them at the pinned version. |
| 8 | An attribute with the value null was stored. Neo4j removes it. | Fixed. A test covers it. |
| 9 | The UUID names of the validation script gave an object with the wrong uuid and the right content the golden name. | Fixed, and made stronger after the second review. A fixed UUID of a case gets its name from the input of the case and the golden file, with no use of the result (266 UUIDs). The script also has two checks on the raw result that use no names: a read by uuid returns only the uuids of the call, and a call returns only objects of its groups. Both found 0 wrong steps. A UUID that the run makes still gets its name by content, and the script text says so. |
| 10 | The labels of the script hid differences: each list was sorted for the label "order", and each difference after a Neo4j-only error got one label. | Fixed. Only a list of objects is sorted. The text of `build_fulltext_query` no longer gets the label. The run with `--skip-neo4j-errors` tests the cause: each of the 35 steps is equal when the error steps do not run. The one other step with the label is a word-form difference, and it is equal with exact terms. |
| 11 | The plan gave 7 steps for `build_fulltext_query`. The output has 6. | Fixed in the table above. |
| 12 | `port/DECISIONS.md` has no row for `Microsoft.Data.SqlClient`, which `REVIEW.md` asks for. | Fixed on 2026-11-30. Decision D58 of the maintainer added the row. |

### The second adversarial review (2026-11-30)

Task 9 asks for one review of the report and the spike code. The maintainer chose Codex again (`gpt-6-astra`, high effort). The scope was the report, the three shim handlers, the exact-term form, the fixes of the first review, and the script. It reported 12 important findings and 2 small ones. It recomputed each count of the report from the result files and found them correct. It found no SQL injection in the filter parser, no wrong order of the date groups, and no secret in a log.

| # | Finding | Result |
| --- | --- | --- |
| 1 | A clear of one group still removed a community membership of another group, when its target community had the uuid of a cleared entity. The community edge does not store the kind of its target. | Fixed for this case. A node delete keeps the edge when a node of the other kind has the uuid and stays. A test covers it. One case is left: see open point 10. |
| 2 | SQL Server compares two texts with no regard to the spaces at their ends, also with the binary collation. A group `tenant ` and a group `tenant` are thus one group. | Fixed for writes. A save refuses a uuid or a group that ends with a space, with `ArgumentException`. A test covers it. A read or a delete with such a value still matches the value without the space: see open point 11. |
| 3 | A bulk save of two edges with one uuid and different end nodes stores one edge. Neo4j has no uniqueness constraint and stores two relationships. | Not changed. The uuid is the primary key of each table. Open point 12 records it for the maintainer. |
| 4 | Two fixed UUIDs with one name and one group got no anchor, so a result with their contents swapped got the label "same". A failed save could give its UUID the name of another object. | Fixed. An anchor now compares each content field that the input gives, and a step that fails in the golden file gives no anchor. A probe with swapped contents gives a difference. Two objects that are equal in each content field still have no anchor, and the script text says so. |
| 5 | The exact-term form took `shoe*` as a search for each word that starts with "shoe". | Fixed. A star becomes a space. A test covers it. |
| 6 | One word of 4,000 characters in the exact-term form ended the search with no result. | Fixed. A word that does not fit in the condition of 4,000 characters is left out, and the next words still count. A test covers it. |
| 7 | `get_relevant_nodes` searched the group of the first node for each node. The Cypher text searches the group of each node and keeps the matches of the first group. | Fixed. A node of another group has no full-text match. A test covers it. |
| 8 | The command time limit of the client (30 seconds) could end the full-text wait before the wait limit, with `SqlException`. | Fixed. A statement that waits gets the wait limit on top of the command time limit. A test with a command time limit of 1 second covers it. |
| 9 | The attribute lookup compared a list by its JSON text, so `[1]` was not equal to `[1.0]`. | Fixed. The lookup compares the items one by one, and two numbers compare as numbers. A test covers it. |
| 10 | The two relevant-edge functions returned `reference_time`. Their Cypher texts do not return it. | Fixed. A test covers it. |
| 11 | A limit below zero gave no match in the relevant functions. `collect(...)[..$limit]` of Cypher counts such a limit from the end. | Fixed. A test covers it. |
| 12 | The script gave an error of the driver a harmless label, when the golden step was an error of Neo4j or came after one. The run with `--skip-neo4j-errors` does not show that the work of the skipped step is right. | Fixed for the labels. An error of the driver keeps the label "error" unless Graphiti itself raises that error. The plan and the report now state the limit of the skip run. |
| 13 | The report gave 67 reads by uuid with a check. 9 of them name no uuid, so the check does not run. | Fixed. The script counts the steps where each check ran, and the documents give those counts. |
| 14 | Three numbers of the report came from another run than the numbers of the plan. The store has about 60 methods, not 68. More than one test names a SQL Server type. | Fixed in the report. |

The review gave the strongest argument against the recommendation: the wait reads the state of the whole table, so one caller that writes with no pause can stop each search. The lead measured it, and it was true (see below). The wait rule changed for that reason.

### The wait for the index under a constant writer (2026-11-30)

A test saves nodes in one group with no pause (about 520 saves in a second) and searches in another group directly after a save there.

| Wait rule | Result |
| --- | --- |
| The first rule: wait until the table has no pending change and no running population | 0 of 5 searches ended. Each one failed with `TimeoutException` at the limit of 20 seconds. The index was never quiet: 800 to 3,000 changes were pending at each moment. |
| The second rule: also end the wait when a crawl of the index started after the search started, and that crawl ended | 12 of 12 searches found their row, in 3.9 to 7.1 seconds, while the other group saved 33,892 nodes |

SQL Server fills the index in crawls of 2 to 4 seconds, one after the other. The view `sys.fulltext_indexes` gives the start and the end of the last crawl.
The second rule assumes that a crawl reads each change that was committed before the crawl started. The documentation of SQL Server does not state this. The statement thus counts only a crawl that started after the end of a crawl that the statement saw.
The driver has the second rule now. The first state (a quiet index) still ends the wait at once, so a search with no write before it does not wait.

### The third adversarial review (2026-11-30)

The maintainer asked for one more review, of the final code after the merge. Codex (`gpt-6-astra`, high effort) read the range `eed4a1c..bfc736d`: the fixes of the second review and the release layer. It ran no build and no test. It reported 6 important findings and 1 small one. It found no defect in the release layer, the delete rules, the exact-term query, or the relevant helpers, and no secret in the repository.

Each of the 6 defects is in version `0.1.0-preview.2`, because the review ran after the tag. The fixes are in the pull request after the release.

| # | Finding | Result |
| --- | --- | --- |
| 1 | The attribute lookup compared a whole number with a number that has a fraction part as two 64-bit floats. So `9007199254740993` was equal to `9007199254740992.0`. Neo4j tells the two numbers apart. | Fixed, and fixed again after the fourth review, which showed that the first fix was wrong (finding 1 there). The lookup of one number sends the number as JSON text. A test covers it. |
| 2 | The wait limit of the full-text search counted rounds of 20 ms, not time. On a busy server one round takes longer, so the wait of 30 seconds can take 75 seconds or more. | Fixed. The limit is a time on the clock of the server. The fourth review showed that the first test did not prove it (finding 6 there), and the test changed. |
| 3 | A statement with the wait replaced the command time limit of the connection string with 30 seconds plus the wait limit. `Command Timeout=120` thus became 60 seconds. | Fixed. The statement adds the wait limit to the command time limit of the connection. The fourth review showed that the first test did not prove it (finding 6 there), and a second test reads the value. |
| 4 | The UUID names of the validation script did not compare custom attributes. Two fixed UUIDs with the same name, group, and summary and with different attributes got no name from the input, so a result with their contents swapped got the label "same". | Fixed in the script. The name of a fixed UUID needs each content field and each custom attribute of the input object. A probe with swapped attributes gets the label "ret". The fix lost each name of an episode (finding 2 of the fourth review). |
| 5 | The script still gave an error of the driver a harmless label, when the golden files have the same error name in some other step. | Fixed in the script. The list of error names is gone. A step with an error that is not the golden error keeps the label "error", also after an error of Neo4j. A probe covers it. |
| 6 | The test with the constant writer was able to pass with the first wait rule: it did not make sure that the writer ran and that the index was not quiet. | Fixed after the fourth review (finding 5 there). The first fix read the index state in a second statement, which proves nothing about the wait. |
| 7 | This plan said that `--resume` was not tested and that nobody measured a search under a constant writer. Both were done. | Fixed in the two sentences. |

After these fixes, the 43 tests of the driver passed in 5 minutes and 54 seconds, and `scripts/check.sh --test` passed.

### The fourth adversarial review (2026-11-30)

Codex (`gpt-6-astra`, high effort) read the diff with the fixes of the third review and the new default search form, before the commit. It ran no build and no test. It reported 8 important findings. It found no defect in the T-SQL of the time limit, in the label rule for an error of the driver, or in the exact-term query for a stop word or an operator word, and no secret.

| # | Finding | Result |
| --- | --- | --- |
| 1 | The number comparison of the third review was wrong in two ways. `decimal(38, 18)` rounds a number with more than 18 places, so 0.001 was equal to the next float, `0.0010000000000000002`. A float with an exponent in its JSON text went to the `float` branch, so `10000000000000001` was equal to `1e16`. | Fixed. A text with no point and no exponent is a whole number, and each other text is a float. Two equal texts are equal. Two whole numbers with different texts are not equal. Two floats compare as `float`. A whole number n and a float d are equal when n as a float is d and d as a `bigint` is n. SQL Server reads a float below the smallest normal float as zero, so such a float is not equal to zero. A probe on the server showed that the conversion from text to `float` tells 0.001 and its next float apart. A test covers each case. |
| 2 | The new name rule of the script compared the enum value of an episode source with its wrapper, so each episode lost its name: 221 UUIDs had a name, not 266. Two episodes with their contents swapped got the label "same". | Fixed in the script. The rule reads an enum value with no wrapper. 266 UUIDs have a name again, and 49 of the 56 episode inputs have one. A probe that swaps the uuids of two episodes gets the label "ret". With the fix off, the same probe finds no episode with a name. |
| 3 | The exact-term form put a whole word of the query in quotation marks. SQL Server cuts `alpha/beta` into two words and then asks for both as a phrase. Lucene asks for one of them. With the form as the default, such a query lost matches. | Fixed. The query is cut into terms where Lucene cuts it: at each character that is not a letter, a digit, a combining mark, or one of the characters inside `alice's`, `e-mail`, `example.com`, `foo_bar`, `12:30`, and `1,000`. A probe on the server confirmed the phrase rule: `"Commissioner/zzzqqq"` found 0 rows and `"Commissioner"` found 25. A test covers `/`, `(`, `;`, `@`, a point, and a comma. |
| 4 | The sum of the command time limit and the wait limit was a checked addition. `Command Timeout=2147483647` thus ended each full-text search with `OverflowException`. | Fixed. A sum above the largest value is the largest value, and a time limit of 0 (no limit) stays 0. A test covers both. |
| 5 | The test with the constant writer read the pending changes in a second statement after the search. A write between the two statements gave the same count with the first wait rule. The bound of 11 of 12 was also able to fail on a correct driver. | Fixed. The wait statement sets `@ft_done` to 1 at a quiet index and to 2 after the crawls. The test runs the wait statement of the driver with one more column for that value, and then searches with no wait. 12 of 12 waits ended after the crawls, in 3.5 to 5.9 seconds, and the index held the row each time, while the other group saved 30,535 nodes. The test fails if no wait ended after the crawls. |
| 6 | Two tests of the third review passed with their fix removed. The search with `Command Timeout=1` also passes with the fixed limit of 30 seconds. A limit of 25 rounds of 20 ms ends at about 500 ms on a quiet server, inside the bounds of the test. | Fixed. A new test reads the time limit of the command for six connection strings: `Command Timeout=120` and a wait of 30 seconds give 150. The limit test runs the wait statement of the driver with a delay of 200 ms in each round, as on a busy server. A limit of 600 ms ended it after 638 ms. With a limit that counts rounds, the statement can run for 6 seconds. The index is quiet before that, so the statement ends with no error and the test fails. |
| 7 | Two sentences of this plan about the validation runs were wrong: the same count of each label does not show that no label changed, and the two search forms differ in 6 cases, not 5. | Fixed. The section has the numbers of the runs after this review. |
| 8 | The diff changed the driver and the script that compares it with the golden files. A change cannot modify the check that judges it (invariant 9 of `AGENTS.md`). | Fixed in the pull requests. The script changes in a pull request of its own, and the driver changes in a second one on top of it. |

After the fixes, the 49 tests of the driver passed in 5 minutes and 51 seconds. `scripts/check.sh --test` passed with 0 warnings, 0 scan findings, 19,461 tests, and the judge with 1,999 of 1,999 cases. The gate does not run the tests of the driver (debt T37).

The exact-term form still differs from Lucene for a word with a hyphen: SQL Server keeps `e-mail` as one word, and Lucene cuts it. The form keeps the hyphen, so a query for `e-mail` finds `e-mail` and does not find `mail`.

### The whole Act on SQL Server (2026-11-30)

The maintainer approved the spend for the whole Act. `ingest --resume` ran on the 250 episodes with a window of 3, on the container of task 1. The Docker machine has 7.7 GiB, and SQL Server had a memory target of 3.43 GB. The database already held the 7 episodes of the sample. A probe run with `FREETEXTTABLE` added 6 episodes (sections 200 to 205) between the two rows of the table.

| Search form | Episodes | Time | Result |
| --- | --- | --- | --- |
| `FREETEXTTABLE`, the default of `0.1.0-preview.2` | 87 in 3 runs | 1,142 seconds | Failed. Run 1 ended after 84 episodes with a connection time-out. Runs 2 and 3 ended after 3 and 0 episodes with error 701 of SQL Server: "There is insufficient system memory in resource pool 'default' to run this query." |
| Exact terms (`CONTAINSTABLE`) | 150 in 3 runs | 1,426 seconds | Finished. Two of the runs stopped at a reply of the model (see below), and `--resume` continued. The last run ingested 100 episodes in 793 seconds. |

The cause of error 701 is the memory that SQL Server uses for a `FREETEXTTABLE` query. The error log of the server showed 1,530 MB in the memory clerk `MEMORYCLERK_FULLTEXT` at the first error. The memory of one query grows with the count of words in the query text. The ingestion searches with a whole name or fact as the query, and it runs some searches at the same time.

The table gives the highest value of that memory clerk during one query on the fact column of the quickstart database (492 facts):

| Words in the query | `FREETEXTTABLE` | Exact terms |
| --- | --- | --- |
| 1 | 0 MB, 1 ms | Not measured |
| 5 | 2 MB, 5 ms | Not measured |
| 15 | 21 MB, 14 ms | 0 MB, 3 ms |
| 30 | 40 MB, 27 ms | 0 MB, 7 ms |
| 100 | 123 MB, 103 ms | Not measured |

A sample during an ingestion with `FREETEXTTABLE` showed 330 to 700 MB with 1 to 4 such queries at the same moment. During the runs with exact terms, a script read the memory clerk each 10 seconds: it was 0 MB in each of the 136 samples, with up to 18 full-text queries at the same moment.

For this reason, the exact-term form is now the default form of the driver (choice 9 of the lead below). Not measured: `FREETEXTTABLE` with a limit on the count of words, and a server with more memory.

The graph at the end has 250 episodes, 368 entities, 1,041 facts, and 1,492 links from an episode to an entity. 128 entities have the label `Duty`, 81 `Party`, 79 `Instrument`, 32 `OnlineService`, and 24 `Authority`.

All runs together, with the failed runs and a probe of 6 sections, used 9,741,666 input tokens and 820,722 output tokens of `gpt-6-luna`. At the prices of the quickstart README, this is about 0.69 USD.

In 2 of the 1,054 calls of the prompt `dedupe_edges.resolve_edge` in the runs with exact terms, the reply of the model had neither `duplicate_facts` nor `contradicted_facts`. The model `EdgeDuplicate` needs both, so the call failed with `ValidationException`, and the `ingest` command stopped. The 841 calls of the runs with `FREETEXTTABLE` had no such reply. The driver has no part in this error. The quickstart README names it ("The ingestion can fail with a validation error"): each call sends its schema, which is not strict, so the model sometimes returns the wrong shape. The full run of the Act on Neo4j failed 2 times in about 1,100 calls of this kind, which is the same rate. Debt T33 holds the work on the schema (decision D57).

The page then ran against the whole Act. The question "What must a provider do after it gets a removal notice for cyber-abuse material targeted at an Australian adult, and what happens if it does not comply?" made 1 search, which returned 10 facts between 13 entities. The answer gave the time limit of 24 hours with a footnote to section 88. It gave the civil penalty of 500 penalty units with a footnote to section 91. The 10 facts came from 10 sections. 8 of them (sections 4, 7, 25, 29, 70, 87, 89, and 90) were not in the sample of 7 sections.

### The comparison with the golden files after the reviews (2026-11-30)

The default search form of the driver and three rules of the script changed, so the script ran four times again, on the code after the fourth review.

```bash
dotnet build tests/Graphiti.Net.SqlServer.Validation/Graphiti.Net.SqlServer.Validation.csproj
(set -a; . spikes/sqlserver/.env; set +a; python3 -B spikes/sqlserver/validate_flows.py --verbose --out artifacts/sqlserver/flows.json)
(set -a; . spikes/sqlserver/.env; set +a; python3 -B spikes/sqlserver/validate_flows.py --verbose --skip-neo4j-errors --out artifacts/sqlserver/flows-skip.json)
(set -a; . spikes/sqlserver/.env; set +a; GRAPHITI_SQLSERVER_FULLTEXT=free python3 -B spikes/sqlserver/validate_flows.py --verbose --out artifacts/sqlserver/flows-free.json)
(set -a; . spikes/sqlserver/.env; set +a; GRAPHITI_SQLSERVER_FULLTEXT=free python3 -B spikes/sqlserver/validate_flows.py --verbose --skip-neo4j-errors --out artifacts/sqlserver/flows-free-skip.json)
```

| Run | Options | Equal steps of 767 | Equal graphs of 34 |
| --- | --- | --- | --- |
| Default | None. Exact terms (`CONTAINSTABLE`). | 647 | 25 |
| No Neo4j error steps | `--skip-neo4j-errors` | 682 | 31 |
| `FREETEXTTABLE` | `GRAPHITI_SQLSERVER_FULLTEXT=free` | 640 | 26 |
| `FREETEXTTABLE` and no Neo4j error steps | Both | 677 | 32 |

Facts from the four runs:

- The default run has 120 different steps. 31 are an error of the Neo4j server, and 33 come after such an error. 12 have the same objects in another order, 30 have another return value, 7 have other model calls, and 7 have the label "error".
- Each of the 7 "error" steps is a stored model reply that is not found (`JudgeMissingReplyException`). They are in `recorded.custom_types` (3), `recorded.custom_types_strong` (2), `recorded.search_recipes`, and `recorded.communities`. No step of the four runs failed with `NotSupportedException` or with an error of SQL Server.
- 266 fixed UUIDs have a name from the input, as before the new rules. No step has an object with the wrong identity.
- The group check ran in 328 steps of the default run and the uuid check in 47 steps. Both found 0 wrong steps in each of the four runs.
- The two forms have another label or another graph in 6 cases. The exact-term form has more equal steps in `direct.ops_search_other` (49 against 48), `direct.isolation_search_recipes` (40 against 36), and `recorded.concurrent` (4 against 1). `FREETEXTTABLE` has more in `recorded.communities` (6 against 5). `direct.ops_search_nodes` and `recorded.quickstart` have the same count and another label in one step.
- The counts move between two runs of one form, as before. `recorded.concurrent` had 2 equal steps with exact terms in the run before the fourth review and 4 in this run.
- With the error steps not run, the graph at the end is equal in 31 of 34 cases with exact terms. The other 3 cases stop at a stored reply that is not found (`recorded.search_recipes`, `recorded.communities`, and `recorded.custom_types_strong`).
- The 55 full-text search steps of the default run took 3 ms at the median. The longest took 4,109 ms, after a write.

### The release of 0.1.0-preview.2 (2026-11-30)

| Run | Commit | Result |
| --- | --- | --- |
| 46343883817, tag `v0.1.0-preview.2` | `aa288e4` | Passed. The job `pack` ran the gate and `scripts/pack.sh --test --smoke`. The maintainer approved the job `publish` in the environment `nuget`. It pushed three packages and three symbol packages at 03:11 UTC. |

At 04:07 UTC, nuget.org listed version `0.1.0-preview.2` of `Graphiti.Net`, `Graphiti.Net.Neo4j`, and `Graphiti.Net.SqlServer`.

Known defects of this version of `Graphiti.Net.SqlServer`: the 6 findings of the third review, and the memory use of the default search form. With that form, an ingestion of some hundred episodes can end with error 701 on a server with about 3 GB of memory.

### Choices of the lead under decision 4

The maintainer did not decide these points one by one. Each is an ask-first item of this repository, and the gate of this plan confirms or changes it.

1. The client library is `Microsoft.Data.SqlClient` 8.0.0. Decision D58 confirmed it.
2. The driver is in `src/` and in the solution. It has two public types, `SqlServerOptions` and the class of `AddSqlServer`. Decision D58 made it the preview package `Graphiti.Net.SqlServer`.
3. The project files of the core and of `PyCompat` each have an `InternalsVisibleTo` entry for the driver, its tests, and the validation host.
4. The schema has the six tables and the fourth full-text index that task 2 did not have.
5. The driver does not copy upstream defect U4. A full-text search with two groups searches both.
6. The saga read of the operations class returns each field of the saga.
7. The full-text score is a sum over the columns, and the text length decides between equal scores.
8. The quickstart sets `InvariantGlobalization` to false.
9. The exact-term form is the default form of the full-text search, after `0.1.0-preview.2`. The cause is the memory use of `FREETEXTTABLE` (see "The whole Act on SQL Server"). The effect on a caller: a query for "shoes" no longer finds "shoe", as in Lucene, and the rank is not a BM25 rank. `FREETEXTTABLE` stays in the store as the second form, with no public option.

### Open points for the report (task 9)

1. A language with no spaces between words. With the neutral word breaker, a Japanese or Chinese sentence is one word, and a full-text search finds nothing. A language-specific word breaker is a property of an index column, so one index cannot serve each language.
2. The index wait of about 3 seconds after a write. The other design is a keyword index in plain tables, which the transaction of the write fills. The wait reads the state of the whole table. The lead measured a search while another process writes without a pause, after the second review. The wait rule changed (see "The wait for the index under a constant writer").
3. The rank on a small graph. Most ranks are 0, so the order comes from the text length. The order of the candidates in a deduplication prompt can thus differ from Neo4j.
4. The row order of a read with no `ORDER BY`. Neo4j returns rows in the order of their creation. This driver returns them in key order. A sequence column gives the Neo4j order, and it is a schema change.
5. Episode metadata. The driver does not store `episode_metadata`. The Neo4j read does not return it either.
6. CI. The tests of the driver need a SQL Server service, and the `sqlserver` service in `docker-compose.yml` is still open. Until then the gate does not build the test project.
7. Whether the driver gets its own `GraphProvider` member. The package name is `Graphiti.Net.SqlServer` (decision D58).
8. Word forms. `FREETEXTTABLE` adds them, and 11 steps differ for this cause. The exact-term form removes them and ranks with another formula. The two forms have about the same count of equal steps. The lead made the exact-term form the default because of the memory use of `FREETEXTTABLE` (choice 9), and the maintainer confirms or changes it.
9. Task 8 is not started: Azure SQL Database. It needs a subscription and spend.
10. One uuid for nodes of two kinds. A community edge does not store the kind of its target. If an edge points at an entity, a community with the same uuid comes later, and the entity is deleted, the edge stays and then points at the community. A column for the kind of the target removes the case, and it is a schema change. Generated uuids do not collide.
11. Spaces at the end of a text. SQL Server ignores them in a comparison. The driver stores no uuid and no group with such a space, and a read with such a value finds the row without the space. Neo4j and PostgreSQL compare each character.
12. One uuid for two edges. The uuid is the primary key of an edge table, so a second save with the uuid replaces the edge. Neo4j has no uniqueness constraint: a save with other end nodes makes a second relationship with the same uuid.
13. The wait rule for a table that is never quiet rests on an assumption about the crawl of SQL Server (see "The wait for the index under a constant writer"). A test checks it, and no document of Microsoft states it.
