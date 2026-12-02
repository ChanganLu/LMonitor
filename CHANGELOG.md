# Changelog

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
