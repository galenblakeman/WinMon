# Ranked process row layout

Process rows follow process lifetimes or executable groups. A changed ranking used to detach and reattach some rows, which required WPF to walk their descendants and resolve inherited resources again. It also required the view to restore keyboard focus after moving a focused row.

The ranked rows now stay in the same panel. Their rank sets the panel's visual child order, and the panel arranges children in that same order inside the pixel-scrolling viewport. WPF uses that order for keyboard traversal and accessibility. The pinned rows and divider stay at the top, and the remainder stays below the rankings. Row identity, accessible names, roles, and help text use the existing process row peer.

The implementation uses the panel's visual order for ranking changes. The focus regression checks the new positions, Tab order, and focus retention. An external UI Automation client checks the ordered rows and their accessible properties, and paired Release runs compare the rendered pixels. See [the performance results](../PERFORMANCE-HISTORY.md#wpf-process-ranking-layout-and-automation-november-28-2026).
