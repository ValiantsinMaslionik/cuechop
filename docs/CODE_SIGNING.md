# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What is signed

Only `cuechop-gui.exe` inside the official release archive published on the GitHub Releases page is code-signed. The command-line binaries (`cuechop.exe`, `cuechop`) ship unsigned. Every release archive lists its SHA-256 checksum in the release notes.

## Build and signing process

- `cuechop-gui.exe` is built from this repository by the `Publish` GitHub Actions workflow on a GitHub-hosted runner.
- The unsigned executable is uploaded as a workflow artifact and submitted to SignPath with the `default` artifact configuration (`.signpath/artifact-configurations/default.xml`).
- SignPath signs it with the SignPath Foundation certificate; the signed executable is downloaded, verified with `Get-AuthenticodeSignature`, and packed into the release zip.
- The private signing key is held in SignPath's HSM and is never stored in this repository.

## Team roles

- **Committers and reviewers:** [Valiantsin Maslionik](https://github.com/ValiantsinMaslionik) — all changes go through reviewed pull requests.
- **Approvers:** [Valiantsin Maslionik](https://github.com/ValiantsinMaslionik) — every signing request is approved manually by the maintainer.

## Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

## Setup checklist

The workflow signs releases automatically once these one-time external steps are complete; until then, releases are published unsigned with an explicit note in the release notes.

1. Apply to [SignPath Foundation](https://signpath.org/apply) with the repository URL and this policy.
2. In SignPath, create a project for `ValiantsinMaslionik/cuechop` linked to the GitHub.com trusted build system (install the SignPath GitHub App on the repository if SignPath requires it). Add the `default` artifact configuration from `.signpath/artifact-configurations/default.xml` and a release signing policy (for example `release-signing`, restricted to `main` with manual approval).
3. Add the repository variable `SIGNPATH_ORGANIZATION_ID` and the `SIGNPATH_PROJECT_SLUG` / `SIGNPATH_SIGNING_POLICY_SLUG` variables (for example `CueChop` / `release-signing`) under **Settings → Secrets and variables → Actions**.
4. Add the repository secret `SIGNPATH_API_TOKEN` with a SignPath API token that has submitter permission for the signing policy.
5. Enable multi-factor authentication on the GitHub and SignPath accounts of every maintainer.
6. Dispatch the `Publish` workflow from `main` and confirm the release exe's signature with `Get-AuthenticodeSignature cuechop-gui.exe`.
