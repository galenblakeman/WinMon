# Ponytail audit fixes

Automatic capture discovery and writing use the same metric names. The desktop recognition path and MCP report reader also share the fixed report header parser.

Ask AI keeps the last provider contacted when it answers locally, so switching providers still prompts for review before a prior conversation is sent. Legacy chats whose last reply has no provider origin require review before reuse with a cloud provider. Each saved chat has its own file, and older history migrates on first use.

The 24-hour Ask AI summary uses desktop readings where available and fills missing metrics from background collection in matching UTC minutes. Daily and rolling usage archives keep the shared writer lock for the session and tolerate load or checkpoint failure independently.

The six changes landed in the desktop app and the shared capture reader. Regression tests cover provider review, chat migration and isolated saves, complementary trend readings, usage archive failures, and discovery and pruning for each affected capture metric.

## December 21, 2026 audit follow-up

- Bound streamed AI response bytes and line size before decoding JSON. Keep the existing reply limit and cancellation semantics.
- Persist a small summary before every chat transcript. Load only summaries for the history list, read a full chat on selection, and upgrade old individual files on first listing. Reject files over 8 MiB without replacing the last successful save. Preserve invalid legacy history under a separate name and let new chats save. A temporarily locked chat or legacy file is retryable and does not block other chats. Clearing history includes the preserved legacy files.
- Count each wall-clock interval at most once when building historical usage and mark a clock overlap partial. Retain the leading CPU, I/O and GPU consumers when the 512-app minute limit is exceeded.
- Reuse the same Windows process handle implementation for priority and other controls without changing the public priority interface or requested rights. Use an identity-free headless collection overload while retaining the old shared-package signature for compatibility.

The changes keep the existing file-per-conversation JSON representation readable by older builds; the summary is an additional first property. The legacy migration now deliberately preserves damaged files separately instead of failing every later save. No provider, service or settings schema changed. Each affected boundary has focused regression coverage.
