# Reliability

How each environment starts, how to diagnose it, and what was verified.

## Environments

All four environments run `scripts/setup-env.sh` and use `docker-compose.yml` for Neo4j at `bolt://localhost:7687`.

| Environment | How setup runs | Verified |
| --- | --- | --- |
| Local machine | Run `scripts/setup-env.sh` by hand. | Yes, macOS arm64, 2026-11-24. The SDK install step was skipped because SDK 10.0.203 was present. |
| Devcontainer | `postCreateCommand` runs `scripts/setup-env.sh --python`. The `dev` container shares the network namespace of the `neo4j` service. | No. Debt T1. |
| Claude cloud session | The SessionStart hook in `.claude/settings.json` runs `scripts/session-start.sh`. | No. Debt T2. |
| CI | The job `check` of `.github/workflows/ci.yml` runs `scripts/setup-env.sh`, then `scripts/check.sh --test`. | Yes, 2026-11-25, on a push to `main`. |

The job `sqlserver` of `.github/workflows/ci.yml` runs next to the job `check`. It builds the image of `spikes/sqlserver/`, starts SQL Server and Neo4j, and runs `tests/Graphiti.Net.SqlServer.Tests`. A skipped test fails the job. Its first run passed on 2026-12-25 in 9 minutes, and the tests took 6 of them.

A second workflow, `.github/workflows/upstream-release.yml`, is not one of the four environments. It runs `port/tools/upstream_diff.py --list` one time each week, with no setup script and no database.
[port/UPSTREAM.md](../port/UPSTREAM.md) gives its purpose. It did not run on GitHub: its shell steps ran on a local machine on 2026-11-28.

## Claude cloud sessions

Facts from the [cloud environment documentation](https://code.claude.com/docs/en/cloud-environments), read 2026-11-24:

- A cloud session runs in an Ubuntu 24.04 x86_64 VM. The base image cannot be replaced, so a cloud session cannot run from the devcontainer image.
- The .NET SDK is not pre-installed. Docker and `docker compose` are.
- A cloud session with one repository runs the hooks in the repository's `.claude/settings.json`. A cloud thread inside a project does not.
- A setup script in the cloud environment dialog runs before Claude starts. If the script ends within about five minutes, its result is cached.

What this repository does:

- If `CLAUDE_CODE_REMOTE` is not `true`, `scripts/session-start.sh` exits at once. In a cloud session it installs the SDK into `~/.dotnet`, writes `PATH` to `CLAUDE_ENV_FILE`, and starts Neo4j in the background.
- The devcontainer uses the Ubuntu 24.04 base image to stay close to the cloud VM. A local Apple silicon machine builds an arm64 container. The cloud VM is x86_64.

To make cloud sessions start faster, paste this line into the environment's setup script. The SDK and the Neo4j image then come from the environment cache.

```bash
scripts/setup-env.sh && docker compose pull neo4j
```

For a project's cloud threads, that setup script is required, because threads do not run repository hooks.
If the network level blocks `dot.net`, `scripts/setup-env.sh` falls back to the Ubuntu package `dotnet-sdk-10.0`. That path is not verified (debt T6).

## Release

The workflow `.github/workflows/publish.yml` packs the three packages and pushes them to nuget.org with NuGet trusted publishing. The repository holds no API key.
A push of a tag that starts with `v` starts it. A run from `workflow_dispatch` packs and stops before the push.
`scripts/pack.sh --test --smoke` does the same work on a local machine. It builds Release, runs the tests and the judge on that build, and packs the same files. It checks the packages with `scripts/check_packages.py` and installs them into a scratch copy of the quickstart server. No step of it runs the SQL Server driver, because the gate has no SQL Server. The CI job `sqlserver` runs the tests of that driver for each pull request and each push to `main`.

The maintainer does these steps once, before the first tag. If the environment `nuget` does not exist, GitHub creates it with no reviewer, and then no approval stops the push.

1. In the GitHub repository, create the environment `nuget`. Add a required reviewer. Limit the deployment tags to `v*`.
2. Add the repository variable `NUGET_USER`. Its value is the nuget.org user name.
3. On nuget.org, add a trusted publishing policy. Set the owner to `justinbarias`, the repository to `Graphiti.Net`, the workflow file to `publish.yml`, and the environment to `nuget`.

For each release:

1. Set `Version` in `Directory.Build.props`, and merge the change into `main`.
2. Push the tag `v` plus that version, for example `v0.1.0-preview.1`. The tag must point at a commit on `main`. Make sure that both CI jobs, `check` and `sqlserver`, passed on that commit, because the publish workflow does not run the tests of the SQL Server driver.
3. Wait for the job `pack`. It runs the gate on the Debug build, the tests and the judge on the Release build, the packing, and the smoke test.
4. Approve the job `publish` in the GitHub run. It pushes `Graphiti.Net` first, then `Graphiti.Net.Neo4j` and `Graphiti.Net.SqlServer`. Then it pushes the symbols of each.
5. If a push stops half way, run the job again. The option `--skip-duplicate` skips each package that nuget.org already holds.

## Diagnostics

| Symptom | Check |
| --- | --- |
| A test fails with "Neo4j is not usable at ..." | Run `docker compose up -d --wait neo4j`, then `docker compose logs neo4j`. |
| `dotnet` is not found in a cloud session | Run `bash scripts/setup-env.sh`, then `export PATH="$HOME/.dotnet:$PATH"`. Read `/tmp/neo4j-up.log` for the sidecar. |
| The SDK version is refused | `global.json` needs SDK 10.0.x. Run `dotnet --list-sdks`. |
| The CI job `sqlserver` fails before the tests | Read the step "Start SQL Server". If the server is not healthy after 3 minutes, the step prints the last 50 lines of its log. If `apt-get` does not find a package, change the three pinned values of `spikes/sqlserver/Dockerfile` together. |
| A commit is refused | The pre-commit hook runs `scripts/check.sh`. Read its output. |

## Runtime behavior of the library

Not applicable yet. After the port, this section records retry policy, concurrency limits (`SEMAPHORE_LIMIT` upstream), and LLM rate-limit behavior.
