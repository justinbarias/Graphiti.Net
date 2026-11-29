# 0006 PostgreSQL driver spike

The feasibility spike of milestone M6. It starts after M1, which plan 0005 ends.
On 2026-11-30 the maintainer chose SQL Server as the first relational target. This plan waits for the gate of [plan 0008](0008-sqlserver-driver-spike.md).
[The Azure driver exploration](../../design-docs/azure-driver-exploration.md) holds the comparison, the driver sketch, and the decisions of the maintainer.

## Goal

Show with a running slice that Graphiti.Net can use PostgreSQL with pgvector as its graph database.
The spike ends with a report. The maintainer decides the build from the report.

## Scope

- The slice covers four kinds: entity node, episodic node, entity edge, and episodic edge.
- The slice covers save, bulk save in one transaction, read by uuid, read by group, and the three searches for nodes and edges.
- Spike code lives in `spikes/postgresql/`. It is not a product project and it is not packed.
- The spike changes no file in `src/`, `port/judge/`, or `.upstream/`.

Out of scope: communities, sagas, the public `AddPostgreSql` call, the hook methods in the core, and a NuGet package.

## Ask-first items

Each of these stops for the maintainer before work continues.

| Item | Step |
| --- | --- |
| The table schema, which is a stored data shape | 2 |
| A pull of a database image, because the Docker disk was full on 2026-11-28 | 2 |
| The `postgres` service in `docker-compose.yml`, which the gate uses | 2 |
| The list of new hook methods and the new `GraphProvider` member, which change ported code | 6 |
| An Azure server, an Azure identity, and any spend | 7 |

## Tasks

| # | Task | Owner, model, effort | Acceptance evidence |
| --- | --- | --- | --- |
| 1 | Write a script that lists each call of `ExecuteQueryAsync`, `Transaction.RunAsync`, and `GraphDriverSession.RunAsync` in the core, with its method and its hook status. Compare the result with the exploration. | Workhorse, Sonnet 5.5, medium | The script and its output. The exploration counted 97 call sites, 77 methods with a hook, and 7 methods with no hook. Each difference has an explanation. |
| 2 | Write the schema for the four kinds, with the indexes and the generated `tsvector` columns. Add the container. Create the schema in one transaction that holds `pg_advisory_xact_lock`, and create only the objects that are missing. Bring the schema to the maintainer. | Lead, Opus 5.5, medium | The schema file. `CREATE EXTENSION vector` and each `CREATE` statement run on the container. Two processes that create the schema at the same time both end with no error, and a second run changes nothing. The maintainer approved the schema. |
| 3 | Write save, bulk save, the transaction forms, read by uuid, and read by group. Measure the largest episode text that a `tsvector` accepts. | Workhorse, Sonnet 5.5, medium | A test for each operation passes on the container. A failed statement inside a transaction leaves no row. The report gives the text limit in characters. |
| 4 | Write the full-text search, the vector search, and the breadth-first search for nodes and for edges, with the `SearchFilters` builder. The breadth-first search is one `WITH RECURSIVE` statement: the seeds are the entities and the entities that the seed episodes mention, and a depth limit ends it. Run one search with the default concurrency limit of the core. | Workhorse, Opus 5.5, medium | A test for each search passes. The vector score of a known pair equals the Neo4j value to 6 decimal places. The breadth-first search to depth 3 returns the same node set as Neo4j, in one round trip to the database. |
| 5 | Run the same fixtures on Neo4j and on PostgreSQL. Report the differences. | Workhorse, Sonnet 5.5, medium | A table with one row for each fixture query: set equality for reads, the overlap of the top 10 results for full-text search with `simple` and with `english`, and the time of each query. The answer to the full-text question below, with its numbers. |
| 6 | Write the list of hook methods that the core needs, the new `GraphProvider` member, and the `InternalsVisibleTo` entry, as a proposal. Write no code in `src/`. | Lead, Fable 5.2, medium | The proposal names each method with its signature and its upstream site. The maintainer accepted or changed it. |
| 7 | With approval, run the suite of steps 3 and 4 on an Azure flexible server with a managed identity or a user token. | Workhorse, Sonnet 5.5, medium | The run output. The report states the server tier, the PostgreSQL version, the `azure.extensions` value, and the cost of the run. |
| 8 | Write the spike report with a build recommendation. Run one adversarial review of the report and the spike code. | Lead, Fable 5.2, medium. Reviewer of the maintainer's choice. | The report answers each row of the risk table of the exploration. No open `important` finding. The maintainer recorded the build decision. |

## Expected values

- Vector score: `(2 - cosine distance) / 2`. For two equal vectors the score is 1. For two opposite vectors the score is 0.
- The default limit of the vector score is 0.6, and the default depth of the breadth-first search is 3.
- The default embedding has 1,024 dimensions.
- Step 5 sets no pass limit for the full-text overlap. It reports the number, and the maintainer decides (decision 8 of the exploration).

## The full-text question

Decision 8 of the exploration ranks full-text results with `ts_rank_cd`. Neo4j ranks with Lucene BM25, and the golden files of the judge hold results in that order. The spike answers one question: is the order of `ts_rank_cd` near enough to the Lucene order?

Step 5 measures it in two ways:

1. The overlap of the top 10 results for each fixture query, as the task row says.
2. For each flow case of the judge with a full-text search, a script in `spikes/postgresql/` compares the return value of the search step with the golden file. The script reads the golden files and changes no file in `port/judge/`. The report gives the count of steps with the same result list and the count with a different one.

If the order differs, the report describes the other design and its cost: Lucene BM25 computed in SQL. That design has these parts:

- A tokenizer in .NET that follows the rules of Lucene's standard tokenizer.
- The term counts and the field lengths in each row.
- A statistics table for the document count and the lengths. Triggers write small delta rows, and a fold step takes `pg_try_advisory_xact_lock`, so that writers do not wait for each other.
- The Lucene defaults `k1` = 1.2 and `b` = 0.75, with the UUID as the tie-break.
- The statistics reads of one search in one `REPEATABLE READ` snapshot.

The known costs of that design are slower saves, statistics that span all groups, and no search for a row that another program wrote. The spike does not build this design. The maintainer decides from the report.

## Later improvements

These are not part of the spike.

- An option for approximate vector search with an HNSW index. Exact search stays the default. With the option, filters apply after the index scan, so a result can have fewer rows than the limit. An HNSW index accepts at most 2,000 dimensions.

## Sources

The recursive statement, the schema lock, the BM25 design, and the approximate search option come from a read of another .NET port, [tekthar/graphiti-net](https://github.com/tekthar/graphiti-net) (Apache-2.0), on 2026-11-29. The spike takes the ideas and copies no code. Nobody built or ran that code for this plan, so the spike must prove each idea itself.

## Gate

The maintainer reads the report and decides one of three things: build the driver as M6, change the target, or stop.

## Results

None yet.
