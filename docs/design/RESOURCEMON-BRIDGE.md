# Moving to ResourceMon

December 27, 2026.

[ResourceMon](https://github.com/galenblakeman/ResourceMon) replaces WinMon. The updater in released copies accepts only WinMon's own assets, so one more WinMon release has to carry users across.

## Behavior

When an update check finds no newer WinMon, the update footer offers **WinMon is now ResourceMon** with **What's new** and **Update now**. A newer WinMon release comes first. Dismissing the offer hides it until WinMon restarts. A manual check brings it back.

**Update now** then:

1. Downloads the ResourceMon installer from its GitHub release and checks its size and SHA-256 against values compiled into WinMon. It skips this step if ResourceMon is already installed, because an older installer would replace a newer version.
2. Opens the installer and waits. The user chooses its options, including the optional background service.
3. Runs the uninstallers of separately installed WinMon CLI and MCP copies silently, and deletes staged WinMon updates.
4. Exits and opens WinMon's own uninstaller, which asks for confirmation and offers to [remove the services](SERVICE-UNINSTALL.md).

Until ResourceMon is installed, a failed download, a cancelled installer or a closed window leaves WinMon as it was. After that, one failed cleanup step does not stop the others.

A portable copy has no uninstaller and cannot delete its own running executable, and its folder can hold the user's files. WinMon turns off its own startup entry, removes the services with one administrator approval, and asks the user to delete the folder.

## What stays

Settings, history, captures and saved Ask AI chats stay on disk. ResourceMon opens WinMon incident files, but does not import settings or history. PawnIO stays installed because ResourceMon uses it too. MCP clients must be registered again with ResourceMon's server, and scripts must call `resourcemon` instead of `WinMon.Cli`. Portable CLI and MCP folders are not found or removed.

Store builds never show the offer.

## Trust

ResourceMon signs its installers with minisign, which .NET cannot check without another dependency. WinMon pins one installer instead, and WinMon's own signature vouches for the pin. ResourceMon updates itself afterwards.

Before each WinMon release, set `Version`, the SHA-256 and the size in `src/WinMon/Updates/ResourceMonBridge.cs` to the current ResourceMon release.

## What landed

`ResourceMonBridge` holds the pin and the removal steps, and `MainWindow.Updates.cs` runs them through the existing footer. `App.OnExit` starts the uninstaller after it releases the single-instance mutex, because the uninstaller refuses to run while WinMon does.

Automated tests replace the installer, uninstallers, services and startup entry. The whole move on a clean PC, with signed builds and the real installers, has not been run.
