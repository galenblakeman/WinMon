# WinGet submissions

The tag build signs installers and validates manifests before creating a draft. Microsoft needs public installer URLs, so publication starts a separate job. It selects the successful tag build by tag and commit, checks the archived manifests against published asset digests and submits the desktop package from a versioned fork branch.

Reruns find an existing PR by head branch, retry transient API and rate-limit failures, and recover interrupted branch or PR creation without overwriting changes. The job has read-only repository permissions. It checks out submission code from the trusted default branch with persisted credentials disabled; cross-repository credentials are confined to the submission step.

## Outcome

The release workflow and `.github/scripts/submit-winget.mjs` implement the desktop submission. They also submitted the CLI and MCP packages until December 2026. Those were never accepted into the catalog, and their submissions stopped because ResourceMon is replacing WinMon. Their manifests are still built and validated with each release. Validation tracking stops after ten minutes to bound runner usage. Later validation and moderator decisions remain on the linked PR and can be refreshed by rerunning the publication job.
