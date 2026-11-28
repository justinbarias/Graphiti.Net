# Graphiti.Net

A .NET 10 port of [Graphiti](https://github.com/getzep/graphiti), the temporal context graph library by Zep.

Status: preview. The port follows Graphiti 0.32.0, and the whole judge passes with 45 accepted differences. Two packages hold the code: `Graphiti.Net` and `Graphiti.Net.Neo4j`. Nobody has published them yet.
The [product specification](docs/product-specs/spec.md) holds the roadmap and the MVP goal. [port/STATE.md](port/STATE.md) tells where the port stands.
[examples/Quickstart](examples/Quickstart) is an interactive example that you can run from this repository.

## Development

You need Docker. If the .NET SDK version in `global.json` is missing, `scripts/setup-env.sh` installs it.

```bash
scripts/setup-env.sh
```

```bash
scripts/check.sh --test
```

The devcontainer in `.devcontainer/` and Claude cloud sessions run the same scripts.
[AGENTS.md](AGENTS.md) is the map for contributors and coding agents.

## License

Apache-2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE), and [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
Graphiti.Net is an independent project. Zep does not maintain or endorse it.
