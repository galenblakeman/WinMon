# Connections monitoring setup strip

Replace the small footer hyperlink with a setup strip directly below the filters and above the table header. Use the existing theme surfaces, a thin accent at the left, “Traffic monitoring is off”, a short explanation of app download/upload rates, and an “Enable monitoring” button in the standard theme colors. The button opens Settings → Process traffic through the existing event.

Keep the existing visibility rules: show only in supported desktop builds while monitoring is disabled and the view is live. Enabled monitoring, Capture history and Store builds reclaim the space. Collection recovery and setup progress continue to use the existing Network settings flow.

The strip is 24 DIPs tall when the status and benefit fit on one line. The text wraps on narrower layouts and grows the strip while the 20-DIP button stays centered on the right. The button has a localized accessible name and help text and an inset keyboard focus outline.

The strip landed in ConnectionsView, with localized labels and the user's theme accent. Connections smoke checks the compact layout and wrapping. Setup progress appears in Process traffic settings.
