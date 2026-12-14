# One approval for service updates

December 14, 2026.

## Goal

Use one UAC approval for all service updates requested by a restart after an in-app update. Keep WinMon running as the original user, preserve signed package validation, and retain each service's existing health check, commit and rollback.

## Design

`MainWindow.ServiceUpdates.cs` wraps network, sensor and background collection restoration in `ServiceSetupBatch` only on an expected update restart. Normal startup creates no coordinator. The first required setup starts one signed NativeAOT helper in `--batch` mode with `runas`. The other setup requests share that session, including its failure or declined approval. No required update means no elevation.

The desktop creates a private, ACL-protected pipe and authenticates the coordinator's exact process. The coordinator holds the original pipe server's process identity and validates a random 256-bit token on every request. It accepts at most one launch for each of three fixed service identifiers. Requests cannot choose executable names, arguments, shell commands or package versions. Child staging must be a local sibling of the coordinator staging directory with the fixed service prefix and a random suffix; reparse directories/assets are rejected. Every child package must pass the existing RSA manifest, exact release version, bounded hash/size and Authenticode publisher checks while its executable is locked. The coordinator starts the fixed helper directly using its elevated token.

Each child connects directly to its original desktop broker's private pipe, so existing requester SID authorization (including alternate administrator credentials), service readiness, commit and rollback remain per service. The coordinator reports child PID and creation time; the Windows adapter opens and holds a query-only process handle for the desktop and checks both before authenticating the child pipe. The coordinator retains child handles, bounds its session to six minutes, and exits when the batch finishes. It exposes no persistent privileged endpoint.

Network/sensor minimum-version policy and the background collector's installed/enabled/version checks are preserved. Individual Settings enable/repair/remove and installer task operations keep their existing approval boundaries. Cancelling the group never starts a second coordinator. A failed service's existing fallback remains independent of other services' successful commits; this is not an atomic all-services transaction.

## Verification and remaining acceptance

Focused desktop verification passed 45 approval, sensor broker/handshake and monitoring architecture tests, plus 14 helper argument/protocol/staging tests. These exercise shared approval, declining once across three services, idle batches, child identity mismatch, cancellation, invocation grammar, wrong session tokens, duplicate launches, and fixed service/pipe/token/staging validation. The same 45 focused app tests passed in the Store variant. The native Windows process lease lives in MonCore.Windows. NativeAOT publication of the modified network helper and the simulated release-signing/package gates passed. Broader desktop/Store runs were stopped at the user's request; they are not reported as passing. Existing setup and service transaction tests continue to cover health/commit/rollback. Native process tests inspect only the current test process; they install no service.

A freshly signed release on Windows must still verify one UAC prompt with two/three pending services, alternate-account approval, denial, a failing child, PawnIO restart/pending behavior and protected directory replacement. Unsigned unit builds cannot establish that result. The helper changes must be packaged and signed together with the desktop; old signed helper bundles do not implement batch mode.

## What landed

The existing three helpers share a bounded batch launcher; the desktop brokers share it only during update restart. No new permanent service or signing asset is needed. Settings and initial installer tasks remain independent rather than being combined. Native signed UAC/SCM acceptance remains outstanding.

References: [.NET 10 direct process launch](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.processstartinfo.useshellexecute?view=net-10.0) and [.NET 10 Windows Process implementation](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Diagnostics.Process/src/System/Diagnostics/Process.Windows.cs). Query-only child handles avoid the all-access reopening performed by `Process.Handle` and asynchronous exit watching for an externally created process.
