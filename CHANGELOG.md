# Changelog

## 0.9.1 — 2026-12-05

- Added a Chinese / English UI language switch, persisted as `app.language`,
  with selectors in the main window and the configuration editor. Static
  labels, cards, floating ball, tray menu, dialogs, status text, and log lines
  update without restarting.
- GPU `nvidia-smi`/NVML failures are now classified as specific Error types
  (`DriverMismatch`, `DeviceUnavailable`, `CommandFailed`, `ParseError`,
  `NoOutput`) and are never replaced by demo data. Agent and SSH channels
  propagate the error to every GPU instance on the server.
- Consolidated alerts into one in-app Toast with a close button and fixed
  bottom-right placement; removed the concurrent native tray notification that
  produced duplicate warning popups. Successful GPU availability alerts are
  green.
- Added English and Chinese READMEs with cross-links (`README.md`,
  `README.zh.md`).

## 0.9.0 — Windows x64 first release

- WPF monitor for local Windows and remote Linux servers over SSH, with
  Agent-assisted high-frequency collection.
- Grouped GPU/disk line and bar charts, per-server card ordering, logical CPU
  core display, and dark/light themes.
- Rectangular floating ball with adaptive sub-items, per-server GPU line
  merging, disk bar merging, and theme-aware context menus.
- GPU idle detection based on utilization plus VRAM (20 MiB tolerance for
  system/gdm allocations).
- Per-GPU-metric `trackGroups` availability reminders at 5 min, 15 min, 1 h,
  2 h, 6 h, then every 6 h while a group remains idle.
- Windows x64 self-contained single-file, framework-dependent, and
  self-contained folder release assets.
