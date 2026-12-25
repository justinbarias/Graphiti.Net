# SQL Server driver spike report

Status: report of [plan 0008](../exec-plans/active/0008-sqlserver-driver-spike.md), 2026-11-30. The build decision of the maintainer is open.
On 2026-11-30, after this report, the maintainer chose to release the driver as the early preview package `Graphiti.Net.SqlServer` in version `0.1.0-preview.2` (decision D58). The tasks of "Before a package" are thus open tasks of a package that exists.
The section "After the release" has the work that came after the release: two more reviews, the whole Act, and a change of the default search form. The other sections give the state at the release.
The plan holds each command and each measurement. This report gives the conclusions and the recommendation.

## Recommendation

Build the SQL Server driver as M6 from the code of this spike. Do not build a shared SQL layer now.
Take the shared layer out of this driver when the PostgreSQL spike (plan 0006) has a second set of statements to compare with.

Reasons:

- The driver is complete for the public surface. It ran each of the 34 flow cases of the judge with no `NotSupportedException` and no error of SQL Server.
- Each difference from the golden files has a named cause, and three more runs test the two largest causes (see "Evidence").
- The core needed no change. The driver uses the hooks that the driver contract already has.
- A shared layer needs two dialects to show where the seam is. Today 43% of the driver has no SQL text, and that part is the candidate.

The section "The argument against the recommendation" gives the other side. Five tasks come before a package (see "Before a package").

## After the release

Four things came after the tag `v0.1.0-preview.2`, all on 2026-11-30. Plan 0008 has the commands and the numbers.

A third review. Codex read the final code and reported 6 important findings. The attribute lookup compared a whole number with a number that has a fraction part as two floats. The wait limit counted rounds, not time. A statement with the wait replaced the command time limit of the connection string. The validation script still hid two kinds of difference. One test was able to pass with the first wait rule. Each finding has a fix with a test or a probe. Each of the 6 defects is in version `0.1.0-preview.2`.

A fourth review. Codex read the fixes of the third review and the new default search form before the commit, and it reported 8 important findings. Two fixes of the third review were wrong: the number comparison still took two different numbers for one, and the new name rule of the script lost the name of each episode. The exact-term form asked for a phrase where the query has a character such as `/` between two words. A large command time limit ended each search with an overflow error. Three tests did not prove their fix. Each finding has a fix, and the script changes in a pull request of its own.

The whole Act. With `FREETEXTTABLE`, the ingestion failed after 87 episodes with error 701 of SQL Server ("insufficient system memory"). The memory that SQL Server uses for one `FREETEXTTABLE` query grows with the count of words in the query: 21 MB for 15 words and 123 MB for 100 words. The ingestion searches with a whole name or fact, and it runs some searches at the same time. The server had a memory target of 3.43 GB, and its full-text memory held 1,530 MB at the first error. The exact-term form used 0 MB in the same measurement.

The default search form. For this reason, the exact-term form is now the default of the driver. With it, the other 150 episodes ran with 0 MB of full-text memory in each of 136 samples. The graph has 250 episodes, 368 entities, and 1,041 facts, and the page answered a question from sections that the sample did not hold. All runs together cost about 0.69 USD.

| Run on the later code | Equal steps of 767 | Equal graphs of 34 |
| --- | --- | --- |
| Default: exact terms | 647 | 25 |
| The same, and the Neo4j error steps do not run | 682 | 31 |
| `FREETEXTTABLE` (`GRAPHITI_SQLSERVER_FULLTEXT=free`) | 640 | 26 |
| `FREETEXTTABLE`, and the Neo4j error steps do not run | 677 | 32 |

The 49 tests of the driver passed. No step of the four runs failed with `NotSupportedException` or with an error of SQL Server.

The recommendation does not change. The finding adds one cost to the built-in full-text search: its word-form search is not usable for an ingestion on a small server. It also changes the search result for a caller: a query for "shoes" no longer finds "shoe", as in Neo4j.

Still open on SQL Server: the Bill, `reset`, and Azure SQL Database (task 8). Not measured: a `FREETEXTTABLE` query with a limit on the count of words, and a server with more memory. During the last runs, 2 of 1,054 replies of the model to one prompt had no field, and the `ingest` command stopped. `--resume` continued. The driver has no part in that error. The schema of the call is not strict, so the model sometimes returns the wrong shape, and the run on Neo4j failed at the same rate (the quickstart README has the numbers).

## What the spike built

| Part | Content |
| --- | --- |
| `src/Graphiti.Net.SqlServer` | The driver: 12 C# files with 3,984 lines, and `Schema.sql` with 255 lines. Not packed at the time of the report. |
| `tests/Graphiti.Net.SqlServer.Tests` | 41 tests on the container at the release, and 49 after the fourth review. Not in the solution, because CI has no SQL Server. |
| `tests/Graphiti.Net.SqlServer.Validation` | A host with the protocol of the judge host, for the flow cases |
| `spikes/sqlserver/validate_flows.py` | The comparison of each flow case with the golden file of the judge. It changes no file of the judge. |
| `spikes/sqlserver/Dockerfile` | SQL Server 2025 with full-text search |
| `examples/Quickstart` | `GRAPH_PROVIDER=sqlserver` selects the driver. Neo4j is still the default. |

The driver sends no Cypher. The core calls a hook of the driver contract first at most sites.
For the 13 Cypher texts of core functions that have no hook, the class `CypherShim` reads the text and runs SQL. Each other Cypher text throws `NotSupportedException`.
The driver reports the provider `Neo4j`, because the core reads the provider only where it builds Cypher.

## Evidence

### The tests of the driver

41 tests ran on the container, and 41 passed in 5 minutes 37 seconds. They cover each operation, each search, the transaction forms, the schema creation by two processes at the same time, and each finding of the two adversarial reviews that has a fix. The numbers come from that run.

| Measurement | Result |
| --- | --- |
| Full-text search directly after a single save, 50 runs | The row was found in 50 of 50 runs. The median was 3,539 ms, the least 1,551 ms, and the most 3,620 ms. |
| Full-text search after a bulk save of 500 nodes | The first search took 3,563 ms. The next four took 2 to 4 ms each. |
| Full-text search of one group while another group saves with no pause (about 520 saves in a second) | 12 of 12 searches found their row, in 3.9 to 7.1 seconds |
| Bulk save of 1,000 entity nodes and 1,000 entity edges with vectors of 1,024 numbers | 15.6 seconds in one transaction |
| Vector score | For three random pairs, a score limit just below the Neo4j score gave the row, and a limit just above it gave no row. |
| Write function with a limit of 1 second on a locked row | `TimeoutException` after 1,012 ms |
| Full-text search with a wait limit of 40 ms directly after a save | `TimeoutException` in 10 of 10 runs, and no result that lacks the row |

### The flow cases of the judge

The script runs each of the 34 flow cases on the driver and compares each of the 767 steps, and the graph at the end, with the golden file.
A golden file comes from upstream Graphiti on Neo4j. The script leaves out the Cypher texts.

The script ran four times, for the two search forms of the driver, and with and without the steps that fail on Neo4j.

| Run | Equal steps of 767 | Equal graphs of 34 |
| --- | --- | --- |
| `FREETEXTTABLE`, the default form at that time | 643 | 26 |
| The same, and a step whose golden result is an error of the Neo4j server does not run (`--skip-neo4j-errors`) | 676 | 32 |
| Exact terms: `CONTAINSTABLE` (`GRAPHITI_SQLSERVER_FULLTEXT=exact`) | 645 | 24 |
| Exact terms, and the Neo4j error steps do not run | 680 | 30 |

No step of the four runs failed with `NotSupportedException` or with an error of SQL Server.
The 55 full-text search steps of the default run took 5 ms at the median. The longest took 6,552 ms, after a write.

The 124 different steps of the default run, by cause:

| Cause | Steps | Evidence |
| --- | --- | --- |
| The golden step is an error of the Neo4j server. For example, a save with no embedding fails on Neo4j, and a delete fails (upstream defect U1). SQL Server does the work in 31 steps. In 1 step, a stored model reply is not found. | 32 | The error name in the golden file |
| A step after such an error reads a graph in another state | 35 | Each of the 35 steps is equal in the run where the error steps do not run |
| Word forms: "shoes" also finds "shoe" | 11 | With exact terms, 5 of the steps are equal. The other 6 no longer have the object too many, and they still differ in the order. |
| The same objects in another order, or another object inside a limit, in a full-text search | 10 | Read by hand. The rank of SQL Server is not the Lucene score. |
| `recorded.search_recipes`: one prompt lists its candidates in another order at step 3, so the stored model reply is not found, and 15 later steps differ | 16 | Read by hand. The cause is the rank. |
| The text that `build_fulltext_query` returns. The Neo4j class returns a Lucene query with the group filter, and this driver returns the plain text. | 6 | The call name |
| `recorded.concurrent`: the names of an embedder batch in another order (3 steps), and one search result in another order | 4 | Read by hand |
| A combining accent. The word breaker drops the mark, so the query "Zoé" also finds "Zoe". | 3 | Read by hand |
| Custom attributes in another order in a prompt, so the stored reply is not found (`recorded.custom_types_strong`) | 3 | Read by hand |
| Two groups in one full-text search. Neo4j returns matches of the last group only (upstream defect U4). This driver searches each group. | 2 | Read by hand |
| Japanese text: the query finds nothing | 1 | Read by hand |
| The saga read of the operations class returns each field. The Neo4j class reads only 4 fields. | 1 | Read by hand |

What the four runs show, and what they do not show:

- The run without the error steps shows that the 35 steps differ only because the error step did its work on SQL Server. It does not show that the work of that step is right. The tests of the driver show that for the delete and the save.
- The exact-term form is not nearer to the golden files as a whole. It removes the word forms, and its other rank formula gives 1 new stored reply that is not found. The two counts (645 and 643) are inside the difference between two runs.
- The counts move by one to four steps between two runs of one form. The steps are in `recorded.quickstart` and `recorded.concurrent`. For the search steps, the likely cause is the tie rule: the uuid decides a tie of score and text length, and a new uuid is random. This cause is not proven.
- With the error steps not run, the graph at the end is equal in 32 of 34 cases. The other 2 cases stop at a stored reply that is not found.

The script gives each UUID of a result the name that the golden file has, because the two runs make different UUIDs. Three rules limit what a wrong result can hide:

- A fixed UUID of a case gets its golden name from the input of the case and the golden file alone, by each content field of the input object. 266 UUIDs have such a name. A read that returns the wrong object of these, or an object with the content of another one, shows as a difference.
- A read by uuid returns only the uuids of the call. The check ran in 47 steps and found 0 wrong steps.
- A call returns only objects of the groups that it names. The check ran in 328 steps and found 0 wrong steps.

The limit that is left: a UUID that the run makes, and a fixed UUID whose object is equal to another one in each content field, get their names by content and place. For such objects, the wrong UUID with the right content still gets the golden name.

### The quickstart

The quickstart server and its page ran on SQL Server with the real chat model `gpt-6-luna` and the real embedder, two times: before the second review, and again on the final code.

| Step | Result |
| --- | --- |
| First run: ingestion of sections 6, 13, 30, 88, and 91 of the Act | 5 episodes in 1 minute 20 seconds with a window of 3. 25 entity nodes, 40 facts, 39 mention edges. 73 model calls, 165,450 input tokens, 21,695 output tokens. |
| First run: "What is a social media service under the Act?" in the page | 1 search. The page drew 10 facts between 7 entities, and the answer has a footnote to section 13. |
| First run: "What can the eSafety Commissioner do about cyberbullying material that targets a child?", in the same conversation | 2 searches. The answer has footnotes to sections 30 and 6. |
| Final code: ingestion of sections 92 and 163 with `--resume` | 2 episodes in 37 seconds. 16 model calls, 49,451 input tokens, 4,833 output tokens. |
| Final code: "What powers does the Commissioner have under section 163?" in the page | 2 searches. The page drew 10 facts between 11 entities, and the answer has a footnote to section 163. |
| Logs of both runs | No error and no warning. No log holds the password or the key. |

A run of the first two questions without the page gave the token use, from the `RUN_FINISHED` event of the server. The first question used 6,260 input tokens and 143 output tokens with 1 search. The second question used 49,486 input tokens, of which 30,261 came from the cache, and 278 output tokens with 3 searches.
Not run at the release: the whole Act (250 episodes), the Bill, `reset`, and a second process that ingests at the same time. The whole Act ran after the release (see "After the release").

### The gate

`scripts/check.sh --test` passed on the final code: 0 warnings, the format check, 0 scan findings in `src/`, 19,458 tests, and the judge with 1,999 of 1,999 cases.
The gate builds, formats, and scans the driver project and the validation host, because both are in the solution. It does not run the 41 tests of the driver, because CI has no SQL Server (debt T37).

### The two adversarial reviews

Codex (`gpt-6-astra`, high effort) reviewed the driver, and then this report with the later code. Each brief asked it to refute the work.
The first review gave 10 important findings, and the second gave 12. Plan 0008 has one row for each finding.
21 of the 22 have a fix with a test or a probe. Two of those fixes leave a smaller case open: one uuid for nodes of two kinds, and the spaces at the end of a text. 1 finding has no fix: one uuid for two edges. "Costs and limits" lists the three for the maintainer.
The second review recomputed each count of the first version of this report from the result files of the four runs. The fixes came after it. Two more reviews came after the release (see "After the release").

## The index wait

SQL Server adds a change to a full-text index after the commit. Graphiti searches for a row directly after it saves the row, so the driver waits before each full-text search.

| Wait rule | Search directly after a save | Search while another group saves with no pause |
| --- | --- | --- |
| First rule: wait until the table has no pending change and no running population | About 3.5 seconds | 0 of 5 searches ended. Each one failed with `TimeoutException` at the limit. |
| Second rule: also end the wait when a crawl of the index that started after the search has ended | About 3.5 seconds | 12 of 12 searches found their row, in 3.9 to 7.1 seconds |

The second review named the weak point of the first rule, and the measurement showed that it was true: the index of a table with a constant writer is never quiet.
The driver has the second rule now. SQL Server fills the index in crawls of 2 to 4 seconds, and `sys.fulltext_indexes` gives the start and the end of the last crawl.
The rule assumes that a crawl reads each change that was committed before the crawl started. The documentation of SQL Server does not state this. The statement thus counts only a crawl that started after the end of a crawl that the statement saw, and a test checks the result under a constant writer.
If the limit of the wait passes (30 seconds by default), the search fails with `TimeoutException`. It never returns a result that lacks a committed row, as long as the assumption holds.

## The answers to the risk table

| Risk of the plan | Answer |
| --- | --- |
| The container does not run on arm64 under emulation | It runs. The container is healthy 13 seconds after the start, and the server log has no emulation warning. Microsoft does not support this use. The test image has 4.29 GB. |
| The full-text index fills after the write | True. A new row is visible after 1 to 5 seconds, and after about 3.5 seconds on a quiet server. With the wait, a search directly after a save found the row in 50 of 50 runs. |
| The wait step makes each save slow | The save is not slower. The first full-text search after a write waits about 3.5 seconds, and 4 to 7 seconds while another caller writes with no pause. A search with no write before it takes 2 to 5 ms. An ingestion writes and then searches in each episode, so each episode pays the wait at least one time. The other design is a keyword index in plain tables, which the transaction of the write fills. |
| The word breaker differs from Lucene's tokenizer | Three effects in the flow cases. A Japanese sentence is one word, so a query finds nothing (1 step). A combining accent is dropped, so "Zoé" in the decomposed form finds "Zoe" (3 steps). The tokens of `alice's`, `e-mail`, and an e-mail address differ, with no effect in a flow case. |
| `FREETEXTTABLE` adds word forms that Lucene does not match | True: "shoes" finds "shoe". 11 steps differ for this cause. The driver has a second search form with `CONTAINSTABLE` and the exact terms. It removes the word forms and ranks with another formula, and its count of equal steps is about the same (645 against 643). |
| A recursive statement visits a node more than one time | The driver does not use a recursive statement. The breadth-first search is a loop over two table variables in one round trip. It keeps the shortest depth of each node. A test with a cycle passes, and the search to depth 3 returns the node set of the golden file. |
| No oracle | The golden files of the judge are the oracle. The driver ran each flow case against them. The names of the UUIDs limit what the comparison proves (see "Evidence"). |
| More Cypher sites with no hook than the scan found | 13 sites. The first 10 came from the flow cases. The first review found 3 more, in functions that no public call reaches. The shim now answers each of the 13, and tests cover the 3. |
| Azure SQL differs from the container | Open. Task 8 did not run, because it needs an Azure subscription and spend that the maintainer did not approve. |

## Costs and limits

1. The index wait. Each first full-text search after a write waits about 3.5 seconds, and longer on a busy server. The rule for a table that is never quiet rests on an assumption that Microsoft does not document. The numbers come from an emulated container, and nobody measured a native x86-64 host or Azure.
2. Languages with no spaces between words. The neutral word breaker makes one word of a Japanese or Chinese sentence. A language-specific word breaker is a property of an index column, so one index cannot serve each language.
3. The rank on a small graph. The rank of SQL Server is 0 for a word that more than half of the rows hold. The driver then orders by the length of the text and by the uuid. The order of the candidates in a deduplication prompt can thus differ from Neo4j, and 26 steps of the flow cases differ for this cause. A tie that the uuid decides has a random result, so two runs can give two orders.
4. The row order of a read with no `ORDER BY`. Neo4j returns rows in the order of their creation, and this driver returns them in key order. A sequence column gives the Neo4j order. That is a schema change.
5. One uuid for two edges. The uuid is the primary key of an edge table, so a second save with the uuid replaces the edge. Neo4j has no uniqueness constraint: a save with other end nodes makes a second relationship with the same uuid.
6. One uuid for nodes of two kinds. A community edge does not store the kind of its target. If an edge points at an entity, a community with the same uuid comes later, and the entity is deleted, the edge stays and then points at the community. A column for the kind removes the case, and it is a schema change. Generated uuids do not collide.
7. Spaces at the end of a text. SQL Server ignores them in a comparison, also with the binary collation. The driver refuses to store a uuid or a group with such a space. A read or a delete with such a value finds the row without the space. Neo4j compares each character.
8. Lengths. A `uuid` has at most 255 characters and a `group_id` at most 128, because the key of the clustered index has a limit of 900 bytes. Neo4j has no limit. The condition of the exact-term form holds at most 4,000 characters, and a word that does not fit is left out.
9. The container. Microsoft supports the image only on x86-64. On an arm64 machine it runs under emulation.
10. `InvariantGlobalization`. `Microsoft.Data.SqlClient` 8.0.0 throws in the invariant mode. A host of the driver must set the property to false. Each project of this repository sets it to true.
11. Not stored: `episode_metadata` of an episode. The Neo4j read does not return it either.
12. The memory of the word-form search. One `FREETEXTTABLE` query used 123 MB of server memory for a query of 100 words. An ingestion with that form ended with error 701 on a server with a memory target of 3.43 GB. The exact-term form does not have this cost, and it is the default after `0.1.0-preview.2`.

## The argument against the recommendation

The second review gave the strongest argument against a build decision now. Its points, with the state after the fixes:

| Point | State |
| --- | --- |
| The full-text design decides the time and the availability of an ingestion. One caller that writes with no pause stopped each search. | Measured and changed. The second wait rule passed the test. Its assumption has no document of Microsoft behind it, and nobody ran it for hours or on Azure. |
| Each episode pays a wait of seconds | True, and not changed. The whole Act was not ingested on SQL Server, so the total time of a large ingestion is not measured. |
| Azure SQL Database is not tested | True |
| The tests of the driver are outside the gate | True (debt T37) |
| The comparison with the golden files can hide a wrong result | Reduced by the anchors and the two checks. The limit that is left is in "Evidence". |

A maintainer who gives these points more weight has a second path: decide the build after two more measurements, the ingestion of the whole Act on SQL Server and the tests on Azure SQL Database. Both need approved spend.
The recommendation stays, because no finding blocks the driver, and because each open point is also a task of the build.

## PostgreSQL

Nobody ran PostgreSQL for this report. The right column comes from the PostgreSQL facts of [the exploration](azure-driver-exploration.md) and from plan 0006.

| SQL Server feature in the driver | PostgreSQL equivalent | Difference that matters |
| --- | --- | --- |
| `vector(n)` and `VECTOR_DISTANCE('cosine', a, b)`, exact | The `vector(n)` type of pgvector and the operator `<=>`, exact with no index | None for the score. Both give a cosine distance from 0 to 2. |
| A full-text index for each table, `FREETEXTTABLE` with a BM25 rank | A generated `tsvector` column with a GIN index, and `ts_rank_cd` | The index is part of the write, so PostgreSQL needs no wait. The rank is not BM25. Plan 0006 measures the order. |
| `CONTAINSTABLE` with the exact terms | The text search configuration `simple`, which adds no word forms | The configuration decides the word forms, not the function. |
| The neutral word breaker | The parser of the text search configuration | Each has its own tokens. Neither splits Japanese text into words. |
| `MERGE ... WITH (HOLDLOCK)` from one JSON parameter through `OPENJSON` | `INSERT ... ON CONFLICT (uuid) DO UPDATE` from one JSON parameter through `jsonb_to_recordset` | The same shape: one statement and one parameter for a bulk save. |
| JSON text in `nvarchar(max)` with an `ISJSON` check | `jsonb`, or `json` to keep the text as written | `jsonb` changes the key order and the form of a number. The order of custom attributes differs from Neo4j already (3 steps). |
| `datetimeoffset(7)` | `timestamptz` and a column for the offset | `timestamptz` keeps no offset. The driver must store the offset to return a time as written. |
| The collation `Latin1_General_100_BIN2` for exact compare | The collation `C` on a `text` column | SQL Server ignores the spaces at the end of a text, also with this collation. PostgreSQL compares each character of a `text` value, as Neo4j does. |
| A persisted SHA-256 column for the lookup by exact name | An index on `md5(name)` or `sha256(name::bytea)` | An index key of PostgreSQL also has a size limit, so a hash is needed too. |
| The breadth-first search as a loop over table variables | One `WITH RECURSIVE` statement, or a loop in a function | Plan 0006 tests the recursive form. |
| `sp_getapplock` for the schema creation | `pg_advisory_xact_lock` | PostgreSQL can create each object inside one transaction. SQL Server cannot create a full-text index in a transaction. |
| The wait for the full-text index, and error 50010 | Not needed | The largest cost of the SQL Server driver has no PostgreSQL counterpart. |
| A retry after error 1205 (deadlock victim) | A retry after SQLSTATE `40P01` | The same rule with another code. |
| `Microsoft.Data.SqlClient`, which needs `InvariantGlobalization` false | `Npgsql` | Plan 0006 checks the invariant mode. |
| A container for x86-64 only | An arm64 image with pgvector | Tests run natively on the development machine. |

### The part that a shared SQL layer can hold

| Part of the driver | Lines | In a shared layer? |
| --- | --- | --- |
| The two hook classes and the 11 operations classes (`SqlServerGraphOperations`, `SqlServerSearchInterface`, `SqlServerOperations`) | 1,084 | Yes. They hold no SQL text. They call the store. |
| The driver, the session, the transaction, the command runner, the registration (`SqlServerDriver`, `SqlServerDb`, `AddSqlServer`, `SqlServerOptions`) | 622 | Mostly. They can use the base types of ADO.NET (`DbConnection`). The error codes of the retry and of the time limits are per database. |
| The match of the 13 Cypher texts in `CypherShim` | 542 | In part. The match of the text and the parse of the filter text are common. The SQL of each answer is per database. |
| The statements (`SqlServerStore`, three files) | 1,736 | No. Each statement is per database. The method list of the store is the seam: about 60 methods. The row work in C# is common (the last row of each uuid, the label union, the removal of an attribute with no value). |

So about 1,700 lines (43%) move to a shared layer with small changes, and about 2,300 lines hold statements for one database.
Most tests use only the driver contract. The schema test, the lock test, and the transaction tests name types or error numbers of SQL Server. A second driver can run the other tests and the same flow comparison.

## The four options of the gate

| Option | Assessment |
| --- | --- |
| Build the SQL Server driver as M6 | Recommended. The driver exists and has evidence. The work that is left is the list in "Before a package". |
| Build both drivers on a shared SQL layer | Not now. The seam is a guess until PostgreSQL statements exist. Do it as the first task after the PostgreSQL spike. |
| Change the target to PostgreSQL | Not supported by the evidence. PostgreSQL has no index wait and a native arm64 image, and those are real advantages. But its rank is not BM25, and nobody measured it. The SQL Server driver works today. |
| Stop | Not supported. No finding blocks the driver. |

## Before a package

1. Run the tests and the flow comparison on Azure SQL Database (task 8). It needs a subscription, an identity, and approved spend.
2. Done on 2026-12-24 in another form: the CI job `sqlserver` runs the tests of the driver. The gate does not run them, and `docker-compose.yml` has no SQL Server (debt T37).
3. Decide the full-text design: the built-in search with the wait, or a keyword index in plain tables. Measure the wait on a native x86-64 host. The ingestion of the whole Act was measured after the release.
4. Confirm or change the default search form. The lead made the exact-term form the default after the release, because of the memory use of the word-form search. The two forms have about the same count of equal steps. The word-form search finds more, and the exact-term form matches as Lucene does and ranks with another formula.
5. Decide the points of "Open decisions".

## Open decisions for the maintainer

1. The build decision of the gate.
2. The row for `Microsoft.Data.SqlClient` 8.0.0 in `port/DECISIONS.md`. Decided on 2026-11-30 (D58).
3. Whether the driver gets its own `GraphProvider` member. The spike needed no new member. The package name is decided: `Graphiti.Net.SqlServer` (D58).
4. The schema: ten tables, four full-text indexes, the neutral language, and the reduced set of indexes. A sequence column for the Neo4j row order and a column for the kind of a community edge target are changes of it.
5. The three limits that the reviews found: one uuid for two edges, one uuid for nodes of two kinds, and the spaces at the end of a text.
6. The three places where the driver does not copy Neo4j on purpose: a full-text search with two groups searches both (upstream defect U4), the saga read returns each field, and a delete works where Neo4j fails (upstream defect U1).
7. The `InternalsVisibleTo` entries of the core for the driver, its tests, and the validation host.
