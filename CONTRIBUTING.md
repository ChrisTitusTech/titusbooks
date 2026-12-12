# Contributing to TitusBooks

Use [issues](https://github.com/ChrisTitusTech/titusbooks/issues) for bugs and feature requests. For vulnerabilities, follow the [private reporting process](SECURITY.md).

Please follow the [community guidelines](CODE_OF_CONDUCT.md) in issues and reviews.

## Reproduce the problem

Use invented data for examples, fixtures, screenshots, logs, and reports. For a CSV issue, include the headers and a few synthetic rows that reproduce the problem. Preserve the delimiters, quoting, date formats, and signs. Never attach an actual bank export.

## Make and verify a change

Start from `main`. Keep each pull request focused and include a regression test for changed behavior. The [README](README.md#local-development) covers local setup with the .NET 10 SDK.

```bash
dotnet build TitusBooks.slnx -c Release
dotnet test TitusBooks.slnx -c Release --no-build
```

For changes to imports, posting, schema or persistence, also run `./tests/postgres.sh` on Linux with Podman or Docker. The suite creates its own database.

Keep PostgreSQL access behind the API. Stage imports for review before posting. Use decimal amounts and ensure debits equal credits for every posted entry. Add a new migration for schema changes so existing installations can upgrade.

In the pull request, explain the user-visible change, tests run, and any migration or compatibility requirements.
