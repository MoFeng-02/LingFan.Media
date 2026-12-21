# LingFan.Media Writing Rules

This file governs source comments, public documentation and commit messages written to the repository. See `Maintenance-Rules.md` for code structure and verification. Rule changes require the lead maintainer's explicit approval.

## 1. Source comments

- Comments describe current facts: responsibilities, invariants, parameters and return values, ownership, thread affinity, cancellation, exceptions, preconditions and non-obvious choices. Do not restate code line by line.
- `///` comments on public types in `LingFan.Media.Abstractions` and `LingFan.Media.Extensions` feed the generated API reference. Update them with signature or behavior changes, then run `pnpm docs:gen` followed by `pnpm docs:check` from the `docs/` directory.
- Ordinary `//` comments explain non-obvious implementation constraints. State “X is required here; otherwise Y,” not task numbers, investigation stories, change history, temporary measurements, temporary diagnostic data such as crash addresses, internal codenames, references to internal material or emoji.
- `Targets/Quality/CommentSymbolGate.targets` checks comment symbols and reports LFM0001. Its whitelist is the source for allowed characters. Refer to “Section X,” not `§X`. The check runs with normal builds.
- Examples use replaceable placeholders, not local paths, accounts, credentials or real service addresses.

## 2. Public documentation

- `docs/api/`, `docs/zh/api/`, `docs/api/manifest.json` and `docs/.vitepress/api-sidebar.json` are generated; never hand-edit them. Change source signatures or `///` comments, then regenerate.
- Pages under `docs/guide/` and `docs/zh/guide/` are handwritten and cover one topic each. Keep English and Chinese structure and facts aligned.
- Guide pages declare real `sources` and `symbols` frontmatter and update navigation for both languages. Run `pnpm docs:check` from the `docs/` directory after changing paths, types or symbols.
- Generated pages own signatures and enum values; `guide/platforms.md` and its Chinese counterpart own platform support status. Other pages link to those sources instead of copying their lists.
- Documentation covers usage, current behavior, constraints and examples. It does not contain decision narratives, internal discussions, temporary status, local paths, internal codenames, credentials or emoji.

## 3. Commit messages

Use this title format:

```text
type(scope): summary
```

Pull request titles use the same format.

Use “Added / 新增,” “Changed / 改动,” “Removed / 移除” and “Other changes / 其他变更” body sections as needed, keeping one language within each commit. Describe the actual change and affected scope. Keep one topic per commit and separate structural changes from behavioral changes.

Do not include task numbers, investigation stories, test-count or duration statistics, references to internal material, local absolute paths, credentials or emoji. GitHub Releases are generated from commits, so the title and body must explain the change on their own.
