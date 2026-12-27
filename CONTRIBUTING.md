# Contributing

XBDM Bridge is in maintenance mode. Bug reports, regressions and documentation corrections are welcome. Feature ideas can be discussed, but no new functionality is planned.

## Report an issue

Choose a GitHub issue form. Provide the version, repeatable steps and expected and actual behavior. Use synthetic data or the practice recording. Follow the [privacy guide](docs/PRIVACY.md) and [security reporting instructions](SECURITY.md) before sharing anything.

## How work moves through GitHub

1. Issues hold the scope, discussion and acceptance criteria. The maintainer triages reports and can mark accepted work with `approved`. A request alone does not start development.
2. Agree on scope before writing code. Keep each change on a focused branch and link the pull request to the issue.
3. Run [local validation](docs/DEVELOPMENT.md) on Windows. Add a regression test when appropriate. Use synthetic data and loopback only. Update affected guides.
4. Open a pull request with the tested revision, results, limitations and rollback steps. Keep private paths and logs out of the description. The maintainer reviews the acceptance criteria and decides when to merge and close the issue.
5. Group release work with milestones when useful. GitHub Releases hold distribution files, checksums and release notes. Validation runs on pull requests and pushes to `main`; releases are manual.

Suggested triage labels include `bug`, `regression`, `documentation`, `maintenance`, `enhancement`, `needs-information`, `question`, `privacy`, `wontfix` and `approved`.
