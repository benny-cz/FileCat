# Unreleased changes

## Terminal theme

Choose **View → Theme… → Terminal** or select **Terminal** under **Settings →
Appearance**. Terminal uses the Lean ANSI palette with charcoal panels,
muted blue for directory names and the prompt, a gray reverse-video file
cursor, and square F1–F12 keycaps.
It works with the existing FileCat layouts, commands, and viewers. System high
contrast takes priority.

FileCat saves `Terminal` as the theme ID in the existing schema 1 settings file.
Older builds open that file using their System light, dark, or high-contrast
appearance. Their theme picker and Settings show System for that saved ID.
Confirming the selection can save the displayed choice in its place.

Appearance and combined appearance-and-workspace transfers keep their V1
formats. An older build rejects either packet if it contains the `Terminal`
theme ID, before applying any settings or workspace changes.
