# 0007 LongMemEval validation tier

A new test tier that measures answer quality. It is independent of the port phases.
The maintainer asked for it on 2026-11-29, after a read of another .NET port that has such a run.

## Goal

Measure how well Graphiti.Net answers questions about long conversations, and compare the number with Python Graphiti on the same questions.

The judge proves that each step of the port behaves like Python. It does not measure whether a user gets a right answer.
The judge also cannot test a path that has no golden files. Two such paths come soon: the native structured output of plan 0005 task 11, and the PostgreSQL driver of plan 0006.
This tier gives one number for each of them.

## What the tier is

LongMemEval is a benchmark for the long-term memory of chat assistants. Each question comes with the conversations that hold its answer.
Upstream ships the file `longmemeval_oracle.json` in `tests/evals/data/longmemeval_data/`. The file has 500 questions in 6 types:

| Type | Questions |
| --- | --- |
| `temporal-reasoning` | 133 |
| `multi-session` | 133 |
| `knowledge-update` | 78 |
| `single-session-user` | 70 |
| `single-session-assistant` | 56 |
| `single-session-preference` | 30 |

The conversations of the 500 questions hold 10,960 messages. One question has 2 to 72 messages, and the median is 24.

One run does four steps for each selected question:

1. Ingest. Add each message of the conversations as one episode of type `message`, in the order of the file, with the date of its session as the reference time. Each question has a group id of its own.
2. Search. Search the group with the question text and the recipe `COMBINED_HYBRID_SEARCH_RRF`, with 20 facts and 20 entities.
3. Answer. Build the context with upstream's `search_results_to_context_string`. Answer with upstream's `qa_prompt` from `graphiti_core/prompts/eval.py`.
4. Grade. A judge model decides with upstream's `eval_prompt` whether the answer agrees with the gold answer.

The score is the count of correct answers, in total and for each type.

## Design decisions

| # | Decision | Reason |
| --- | --- | --- |
| 1 | The .NET tool does only steps 1 and 2, through the public members `IGraphiti.AddEpisodeAsync` and `IGraphiti.SearchAsync`. It writes the search result of each question to a JSON file. | The tool is then a real user of the two packages. It needs no access to internal types. |
| 2 | One Python script does steps 3 and 4 for each implementation. It imports the three functions from the upstream clone. | The answer prompt and the grading prompt are then the same by construction. A difference in the score comes only from the graph and the search. |
| 3 | The baseline is Python Graphiti at the pinned commit on Neo4j, with two runs. | Two runs of the same pipeline differ. The second run shows how large that noise is. |
| 4 | Each run also grades one control: the same questions with an empty context. | A judge model that accepts answers from no facts cannot separate a good graph from a bad one. |
| 5 | The questions come from a script with a fixed seed, with the same count for each type. The selected ids are a committed file. | Each implementation and each later run answers the same questions. |
| 6 | The tier is not part of the gate or of CI. | Each run calls paid models and takes a long time. |
| 7 | The runs use the shared Neo4j on port 7687, and group ids with the prefix `lme-`. A run deletes only the groups of its own run id. | The judge database on port 7688 stays for the gate (debt T34). |
| 8 | The tool lives in `tools/Graphiti.Net.Eval`, and the scripts live in `tools/lme/`. Neither is packed. Raw run files go to the git-ignored folder `artifacts/lme/`. | The benchmark file belongs to upstream's repository, so this repository does not commit it or its conversations. |

This repository keeps each plan in one file in `docs/exec-plans/active/`. This plan thus has no `tasks/plan.md` and no `tasks/todo.md`.

## Sample size

A score from a small sample has a large error. For a true rate of 0.8, the standard error of the score is:

| Questions | Standard error | Messages to ingest, for the median question |
| --- | --- | --- |
| 6 | 0.16 | about 150 |
| 24 | 0.08 | about 580 |
| 60 | 0.05 | about 1,440 |
| 120 | 0.04 | about 2,880 |

The plan uses 6 questions for the trial and 60 questions for the full run. The maintainer can change the second number at the checkpoint.
The selection is random in each type. It does not prefer short conversations, because short conversations make the benchmark easier.

## Ask-first items

Each of these stops for the maintainer before work continues.

| Item | Step |
| --- | --- |
| The new project `tools/Graphiti.Net.Eval` and its package references, which are a library choice | 3 |
| The chat model, the embedding model, and the judge model. The same build models serve both implementations. | Checkpoint A |
| Each paid run, with its estimated cost | Checkpoint A, 6, 8 |
| The rule that decides a pass (see "Expected values") | Checkpoint B |

## Dependencies

```text
1 select questions ──┬── 2 upstream runner ──┐
                     ├── 3 .NET tool ────────┼── A trial ── 6 full run ── 7 records and review ── B
                     └── 4 answer and grade ─┘        (5 report script)
0005 task 11 (structured output) ── 8 run in JsonSchema mode
```

Tasks 2, 3, and 4 can run at the same time after task 1, because the JSON shape of task 1 is their contract.

## Tasks

| # | Task | Owner, model, effort | Acceptance evidence |
| --- | --- | --- | --- |
| 1 | Write `tools/lme/select.py`. It reads the benchmark file and a seed, and it writes the selected question ids with their types. Write the two selections: 1 question for each type, and 10 for each type. Write `tools/lme/README.md` with the JSON shape of a run file: for each question the id, the type, the facts with their validity dates, the entities with their summaries, the token counts, and the times. | Workhorse, Sonnet 5.5, medium | Two runs with the same seed write the same bytes. The files have 6 and 60 ids, with the same count for each type. The script fails with one clear sentence if the benchmark file is missing. |
| 2 | Write `tools/lme/run_upstream.py`. It does steps 1 and 2 with Python Graphiti from `.upstream/` on Neo4j, and it writes a run file. It has a `--resume` option that skips each question with a result, and a `--delete` option that removes the groups of one run id. | Workhorse, Sonnet 5.5, medium | The run file of one question passes the shape check of task 1. `--delete` leaves no node of the run id, and the node count of another group does not change. |
| 3 | Write `tools/Graphiti.Net.Eval`. It does steps 1 and 2 through the public surface of the two packages, with the same options, the same group ids, and the same run file shape as task 2. | Workhorse, Opus 5.5, medium | The project builds with no warning and references no internal type. The run file of one question passes the shape check. The episode count in Neo4j equals the message count of the question. |
| 4 | Write `tools/lme/answer_and_grade.py`. It reads a run file, builds the context with upstream's function, answers with `qa_prompt`, and grades with `eval_prompt`. It also grades the empty-context control. It stores each prompt and each reply. | Workhorse, Sonnet 5.5, medium | A test with a scripted model client shows that the answer prompt is equal to the output of upstream's `qa_prompt` for the stored context. The graded file has one verdict for each question and for each control. |
| 5 | Write `tools/lme/report.py`. It reads graded files and writes one Markdown table: correct answers in total and for each type, the facts and entities, the token counts, the median search time, and the standard error. | Workhorse, Sonnet 5.5, medium | The table of a fixture with known verdicts has the expected counts. |
| A | Checkpoint: the trial. With approval, run the 6 questions on Python and on .NET, then answer, grade, and report. | Lead, Fable 5.2, medium | The report of both runs. The cost and the time for each message, from the token counts. The estimated cost of the full run. The maintainer approved the models, the question count, and the budget of the full run. |
| 6 | With approval, do the full run: Python two times and .NET one time on the 60 questions, with the packages of `0.1.0-preview.1` behaviour (`JsonObject` mode). Answer, grade, and report. | Lead, Fable 5.2, medium | The report with three runs and three controls. Each control scores under one third of its run. Each failed question has its error text in the report. |
| 7 | Record the tier: a row in the layer table of [TESTING.md](../../TESTING.md), a row in [QUALITY_SCORE.md](../../QUALITY_SCORE.md), the commands in [RELIABILITY.md](../../RELIABILITY.md), and the results in this plan. Run one adversarial review of the tool and the scripts. | Lead, Fable 5.2, medium. Reviewer of the maintainer's choice. | `scripts/check.sh` passes. No open `important` finding. |
| B | Checkpoint: the maintainer reads the report and decides whether the result passes, and whether the tier is evidence for gate 4. | Maintainer | The decision, with its date, in "Results". |
| 8 | After plan 0005 task 11: with approval, run .NET again in `JsonSchema` mode on the same questions. | Lead, Fable 5.2, medium | The report with the new run beside the runs of task 6, and the count of validation retries. |

## Expected values

- The benchmark file has 500 questions and 10,960 messages.
- The trial selection has 6 ids, and the full selection has 60 ids.
- The search asks for 20 facts and 20 entities for each question.
- The date of a session has the format `%Y/%m/%d (%a) %H:%M`, in UTC, as upstream's `eval_e2e_graph_building.py` reads it.
- The proposed pass rule: the .NET score is not lower than the lower Python score by more than two standard errors. For 60 questions and a rate of 0.8, two standard errors are 0.10, which is 6 questions.
- For reference only: the other port reported 21 of 24 for itself and 18 and 19 of 24 for two Python runs, with other models and upstream 0.31.2. Those numbers are its claims.

## Risks

| Risk | Effect | Answer |
| --- | --- | --- |
| The cost of the full run is not known | A run that costs more than its value | The trial measures the cost for each message before the full run. The other port used about 18,000 input tokens for each message. |
| A rate limit or a provider error ends an ingestion | A question with half a graph | `--resume` starts the question again in a new group. The report counts each retry. |
| The judge model accepts wrong answers | A score that means nothing | The empty-context control of decision 4, and a judge model that is stronger than the build model |
| The sample is too small to show a real difference | A wrong conclusion in either direction | The report gives the standard error. The claim is "not worse than Python", never "better". |
| The Python side needs its own environment | The baseline does not run | Task 2 uses the Python environment that recorded the golden files, and it changes no file in `.upstream/`. |
| The runs fill the shared Neo4j | Slow searches for the quickstart demo | Each run deletes its groups after the report, with the `--delete` option. |

## Later

- A run on the PostgreSQL driver, if plan 0006 ends with a build.
- A larger sample, if the result of 60 questions is near the pass limit.

## Results

None yet.
