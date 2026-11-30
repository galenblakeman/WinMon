# Standalone Guide

Put a book icon and a localized **Guide** label beside **Info** in the full title bar. F1 opens Guide in both full and Compact views. Info contains the Hardware and About tabs.

Open a resizable dialog centered over WinMon with a scrolling topic list and a fixed Close button. Open Charts and history on the first visit. Remember expanded topics and scroll position for the session. Close and Esc return focus to the launch point. Show me closes the dialog and uses the existing dashboard reveal and highlight.

## What landed

`GuideWindow` hosts the nine existing topics and the chart diagram, and shares the expander style with Info. The main window opens Guide independently of the hardware reader and update checker. The dialog title supplies the heading, and the contents start at the first topic.

When translated labels exceed the available title-bar width, WinMon switches secondary actions to icons as needed. Guide keeps its label, and the icon-only actions keep their tooltips and accessible names.

## Task-first follow-up

The topic list starts with spike investigation, busy-app investigation and incident sharing. The nine feature topics follow. Larger, bold section headings and indented topic rows distinguish the two groups. One topic is shown at a time, with the list to the left or stacked above the article in a narrow window. The session remembers the selected topic and article scroll offset.

Open History reuses WinMon's existing History window. Dashboard actions name the control they point out. Capture and CSV export link to their respective controls, and automatic capture setup points to Settings.
