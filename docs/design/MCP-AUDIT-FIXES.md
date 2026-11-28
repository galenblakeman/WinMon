# MCP audit fixes

Live process and service rows pass through the response envelope after ranking. Process details applies lifetime status only to a current response, and live Usage requires warm-up to succeed. The sampling owner copies network state and subscription ID when it reads the service observation and carries both into the published frame.

Registration records pending ownership only after inspection confirms the client entry is absent. Repair completes the record for a matching default entry. Uninstall can remove that entry or clear a pending record for an absent entry. Confirmed registrations still use the existing fingerprint comparison, and record updates use temporary files and replacement.

Capture listing and reading share the report name, date, plain-file and header checks. A read opens only the requested report and checks the header again after opening the content stream. MCP derives Usage archive bounds from the retained dates without exporting ledger records.

Focused tests cover expiration during list projection, stale process identities, the first warm-up frame arriving late, a service disconnect before publication, interrupted registration, edited client entries, report validation and retained dates outside the query window. Stdio integration exercises tool discovery and the running server. Performance measurements are recorded in [the performance history](../PERFORMANCE-HISTORY.md).

The implementation landed with the existing response schemas and archive format. It adds a pending state to installer ownership records. Recovery uses the client entry's existing default-launch checks when interruption prevented fingerprint capture.
