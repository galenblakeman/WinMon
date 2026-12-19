# Dialog title-bar dividers

Use the Settings divider beneath the native title bar of each WinMon dialog, including Hardware Info and Performance Tests. The line spans the client area and uses the active theme's divider color.

## Implementation

The shared `DialogWindow` style draws a one-DIP top border through WPF's existing window template. `WindowTheme.Attach` applies the style to WinMon's secondary windows. Settings now gets its divider from that style. Windows supplies the chrome for system dialogs such as file pickers.
