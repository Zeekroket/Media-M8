# Contributing

Contributions to Media M8 are welcome.

## Ground rules

- Keep changes focused and limited to one clear purpose.
- Use English for code comments, documentation, issues and pull requests.
- Do not include unrelated refactoring in a bug fix or small feature.
- Do not commit generated binaries or downloaded third-party tools unless the change specifically requires them.
- Do not commit credentials, signing material or other secrets.

## Choose the simplest viable solution

Follow the [shared M8 decision standard](https://github.com/Zeekroket/M8/blob/main/docs/STANDARDS.md#choose-the-simplest-viable-solution) (adoption: [M8 #14](https://github.com/Zeekroket/M8/pull/14)). The central standard is authoritative for solution selection. This local mandatory decision checkpoint applies to non-trivial work, even if the central private repository is unavailable, and is not an extra ceremony for routine fixes.

Before implementation or extensive investigation:

1. State the actual user goal and required outcome in plain language. Separate explicit requirements and approved decisions from assumptions and current implementation choices.
2. Consider the simplest viable alternative, including removing the cause of the problem, replacing a dependency, using an existing supported mechanism, or avoiding the feature or complexity entirely. Do not assume the current architecture must be preserved unless the maintainer made that an explicit requirement.
3. Compare viable options briefly on user impact, implementation effort, maintenance, security, licensing/distribution, data preservation and verification. Recommend the least complex option that meets the actual requirements and quality gates. Record the decision and reasons in the issue or PR before proceeding.
4. Obtain maintainer approval before changing approved scope, architecture or explicit requirements. Do not silently relax safety, correctness or release gates in the name of simplicity.

### Mandatory reassessment

If investigation reveals significant new complexity, legal/security/distribution obligations, a material change in expected effort, or a proposed solution fails twice, stop pursuing that approach and reassess the goal and alternatives **before** adding further workarounds, research, tests or implementation. Reassess sooner whenever a simpler viable route becomes apparent; two failures are an upper trigger, not permission to repeat a known mistake.

Explain the blocker, simpler options, trade-offs and recommendation concisely. Prior investment is not a reason to continue. If the simplest route changes an agreed constraint, present it to the maintainer for decision rather than treating that constraint as immutable or changing it without approval. Resume after the decision is recorded. Do not repeat an already answered question or restart an investigation without a concrete reason.

Example: during v0.5.0 validation (#118, PR #132), the self-contained .NET runtime introduced redistribution and consent complexity. Separately installing the official Microsoft runtime achieved the application goal with much less distribution complexity. Compare that architectural alternative early, rather than designing a complex acceptance flow first.

### PR review checkpoint

For non-trivial changes, the PR must identify the goal, chosen solution, simplest viable alternative considered, reason for the choice, and any reassessment triggered during development. Reviewers must check this evidence and resolve missing decisions before approving. For routine localized fixes, a short statement of why the direct fix is sufficient is enough.

## Development changes

For non-trivial changes, open an issue first so the scope can be agreed before implementation.

When submitting a pull request:

- Describe what changed and why.
- Explain how the change was tested.
- Update documentation when behavior changes.
- Add an entry under `Unreleased` in [CHANGELOG.md](CHANGELOG.md) when the change is user-visible.

Version numbers are assigned by the maintainer as part of the release process.

## Third-party code

Media M8 relies on external projects such as yt-dlp, FFmpeg and Deno. Do not copy third-party source code into this repository without first confirming the applicable license and attribution requirements.

## Security issues

Do not disclose security vulnerabilities in a public issue. See [SECURITY.md](SECURITY.md).
