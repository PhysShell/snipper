# Snipper

Portable structural expansion engine. Resolves a trigger at the cursor into
expanded candidates by parsing the CST context, matching templates, and
emitting `TextEdit` patches.

## Status

Early scaffold. Engine implementation follows the main Snipper spec.

## Quick start

```text
cargo build --workspace
just verify
```

## Your own snippets

Snipper reads `*.toml` rule packs from `<folder>/csharp` and
`<folder>/typescript`, in the same format as [`snippets/`](snippets). A rule
with the same type and trigger as a built-in one replaces it, and saved
changes apply to the next completion.

- Visual Studio: the folder is set in Tools > Options > Snipper (default
  `%APPDATA%\Snipper\snippets`); Extensions > Snipper > Edit user snippets
  creates `csharp\snippets.toml` with examples and opens it. Completion and
  commands follow a new folder at once; surround actions (Quick Actions) pick it
  up after Visual Studio restarts. Command rules run
  as `Snipper.RunCommand <trigger>` in the Command Window, and Snipper
  commands can be bound to keys in Tools > Options > Keyboard.
- Other editors: pass `userSnippetsDir` in the LSP `initializationOptions`, or
  set the `SNIPPER_USER_SNIPPETS` environment variable.

## Architecture

See [`docs/architecture.md`](docs/architecture.md).

## Agent guide

See [`AGENTS.md`](AGENTS.md).

## License

MIT — see [`LICENSE`](LICENSE).
