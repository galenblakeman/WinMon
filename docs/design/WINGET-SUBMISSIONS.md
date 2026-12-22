# WinGet submissions

The tag build signs installers and validates manifests before creating a draft. Microsoft needs public installer URLs, so publication starts a separate job. It selects the successful tag build by tag and commit, checks the archived manifests against published asset digests and submits each package from its own versioned fork branch.

A failed package leaves the other submissions independent. Reruns find existing PRs by head branch, retry transient API and rate-limit failures, and recover interrupted branch or PR creation without overwriting changes. The job has read-only repository permissions. It checks out submission code from the trusted default branch with persisted credentials disabled; cross-repository credentials are confined to the submission step.

## Outcome

The release workflow and `.github/scripts/submit-winget.mjs` implement all three submissions. Validation tracking stops after ten minutes to bound runner usage. Later validation and moderator decisions remain on the linked PRs and can be refreshed by rerunning the publication job.
