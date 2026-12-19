# Ponytail audit fixes

Automatic capture discovery and writing use the same metric names. The desktop recognition path and MCP report reader also share the fixed report header parser.

Ask AI keeps the last provider contacted when it answers locally, so switching providers still prompts for review before a prior conversation is sent. Legacy chats whose last reply has no provider origin require review before reuse with a cloud provider. Each saved chat has its own file, and older history migrates on first use.

The 24-hour Ask AI summary uses desktop readings where available and fills missing metrics from background collection in matching UTC minutes. Daily and rolling usage archives keep the shared writer lock for the session and tolerate load or checkpoint failure independently.

The six changes landed in the desktop app and the shared capture reader. Regression tests cover provider review, chat migration and isolated saves, complementary trend readings, usage archive failures, and discovery and pruning for each affected capture metric.
