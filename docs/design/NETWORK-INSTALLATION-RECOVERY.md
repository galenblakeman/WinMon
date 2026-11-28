# Network service installation recovery

An interrupted file cleanup can leave the service unregistered and only part of its inventory on disk. Previously both Repair and Remove required every inventory-listed file to exist, trapping this state.

Repair accepts a subset of the owned inventory. It requires a valid administrator-protected inventory, protected owners and permissions throughout the remaining tree, and rejects reparse points, unexpected files and unrelated directories. Missing or corrupt inventories and untrusted trees require manual intervention. Repair also requires the existing account policy so it can preserve every provisioned account. If the policy is missing or unreadable, use all-users removal and reinstall, then provision each account again. The service-executable version, or uninstall version when the executable is missing, prevents known downgrades. If both are missing the previous version cannot be established.

During the file swap, setup moves the old tree to the fixed, protected `.NetworkMonitor-pending-swap` directory. If setup is interrupted before it moves the staged tree into place, the next repair validates the pending tree and restores it under the maintenance lock. If both trees exist, repair validates the pending one and keeps it in quarantine before the next swap. Managed failures before commit restore the previous tree and restore the uninstall values only if setup reached the registry write. After commit, setup keeps damaged trees in quarantine and attempts to delete complete backups. A backup cleanup failure is logged and the verified install still succeeds.

Removal validates the same safe subset, removes the owned service, then moves the installation to a unique `.NetworkMonitor-removed-*` sibling. When an interrupted upgrade left only the pending swap, use Remove in WinMon Settings. The helper validates the pending tree before acknowledgement and retires it after acknowledgement. Installed Apps still points to the usual helper location and can launch it again after repair. Removal clears the Installed Apps entry after the move succeeds. A cleanup I/O or access failure emits a warning trace and leaves the remainder in the retired directory. The installed helper can still schedule its relocated image and directory for deletion at reboot.

Revocation publishes the replacement account policy and service permissions before recycling the service. A reconnect can start the service during maintenance, so the recycle stops any process that could have cached the previous policy. Rollback republishes the original policy before recycling again.

No background elevation, automatic quarantine sweeping, or recovery from unknown/untrusted files is added. This does not provide crash journaling across every deployment or SCM operation.

## Landed and departures

Desktop Repair, CLI install, UI removal and installed-helper uninstall share the recovery logic. Tests cover subset validation, protected filesystem checks, interrupted swap recovery, missing-policy rejection, removal retry ordering, cleanup after commit, and revocation and rollback ordering. Signed multi-account, reboot, and power-loss acceptance requires a separate Windows run.
