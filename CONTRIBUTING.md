# Contributing to Yardcat

Thanks for wanting to help. Bug fixes, small features, docs and tests are all welcome.

## How changes get in

1. **Fork** this repository and create a branch for your change.
2. Make the change, run the tests (below), and push the branch to your fork.
3. Open a **pull request** against `main` and fill in the template.
4. The maintainer reviews it. Automated checks build the app and run the tests on Windows, Mac and
   Linux.
5. Only the maintainer can merge. A pull request may get change requests, be merged, or be
   closed if it doesn't fit the app's direction. Nothing reaches a release without that review.

For anything bigger than a small fix, please [open an issue](https://github.com/YoMosa2009/Axiom-Harness/issues/new/choose)
first so we can agree on the approach before you spend time on it.

## Building and testing

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

| Folder | What it is |
|---|---|
| `Malx_AI` | The Windows app (WPF), and the logic that all systems share |
| `Axiom.Desktop` | The Mac and Linux app (Avalonia) |
| `Axiom.Core` | The shared logic, linked from `Malx_AI`, and what is special to Mac and Linux |
| `Malx_AI.Tests`, `Axiom.Core.Tests` | The tests |

A change to shared logic reaches all three systems, so please keep it free of Windows-only code.

**Windows app** (Windows 10/11, 64-bit):

```bash
dotnet build Malx_AI/Malx_AI.csproj -c Debug
dotnet test Malx_AI.Tests/Malx_AI.Tests.csproj
```

**Mac and Linux app** (builds on any system):

```bash
dotnet run --project Axiom.Desktop
dotnet run --project Axiom.Core.Tests
```

A Debug build keeps its data in a folder named `Axiom-Dev`, separate from a normal install.
Only one copy of Yardcat can run at a time, so close the installed app before starting yours.

## What makes a pull request easy to accept

- **One change per pull request**, with a clear description of what and why.
- **Tests** for logic changes. Pure logic belongs in dependency-free files that the test
  project links (see `Malx_AI.Tests/Malx_AI.Tests.csproj`).
- **Match the surrounding code**: naming, comment style, and how similar features already work.
- **Don't touch releases**: version numbers, `CHANGELOG.md` release entries, `.github/workflows/`
  and `scripts/` are maintained by the maintainer. Pull requests that change them won't be merged.
- **Never include secrets**: API keys, tokens, passwords, or personal data, even in examples.

## Licensing of contributions

Yardcat is licensed under [PolyForm Noncommercial 1.0.0](LICENSE). By opening a pull request you
confirm that you wrote the contribution (or have the right to submit it), and you agree that it
is licensed to the project under [PolyForm Noncommercial 1.0.0](LICENSE) and that you grant the
maintainer a perpetual, irrevocable, worldwide, non-exclusive license to use, modify, distribute,
and commercially offer the contribution as part of Yardcat, including official Yardcat builds and
optional paid hosted or subscription services.

## Reporting problems

- Bugs and ideas: [GitHub issues](https://github.com/YoMosa2009/Axiom-Harness/issues/new/choose), or
  **Settings → General → Send feedback** in the app.
- Security problems: please report privately, see [SECURITY.md](SECURITY.md).
