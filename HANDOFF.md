# Touchdown Handoff

## Current State
- Version: `v0.11.69` on `origin/main` (default view width promoted from `1280 px` to `1568 px`).
- Completed in `v0.11.69`:
  - `CloseUp.cs`: added external non-occluding dark coordinate ruler (`RulerLeftPx=36`, `RulerTopPx=22`) and subtle dual-contrast dashed gridlines mapped to full-screen view coordinates.
  - `OpenRouterModel.cs` & `ChatGPTPlanModel.cs`: updated `closeup` guidance and caption to read exact ruler coordinates and avoid repeated `closeup` loops.
  - `GroundingRunner.cs`: removed `280px` view-space inflation on 4K/ultrawide screens, reworded goals to avoid drawing mode confusion, added drawing midpoint anchors and final-turn fallback scoring.
  - `WindowsDesktop.cs`: promoted `DefaultPictureWidth` from `1280` to `1568` (backed by 50-task A/B win on accuracy, speed, and cost).
  - Updated `README.md`, `README.tr.md`, and unit tests (`CloseUp_ChooseTickStep`, ruler bounds, cascade fallback, `1568px` profile).

## Measured `ScreenSpot-Pro` Results (`anthropic/claude-haiku-5.5`, 50 tasks, `seed=2026050`, 2026-12-31)
- `v0.11.67` `standard@1280`: 38/50 (76.0%) — text 22/25, icon 16/25, 4.09s, 1.30 turns, CU 12%, 2 no-click, $0.0562.
- `v0.11.67` `cascade@1280`: 38/50 (76.0%) — text 22/25, icon 16/25, 7.80s, 2.38 turns, CU 76%, 4 no-click, $0.1072.
- `v0.11.69` `cascade@1280`: **41/50 (82.0%)** — text 23/25, icon 18/25, 7.90s, 2.12 turns, CU 98%, **0 no-click**, $0.1017.
- **`v0.11.69` `standard@1568`**: **42/50 (84.0%)** — text 24/25, icon 18/25, **3.69s**, **1.14 turns**, CU 12%, **0 no-click**, **$0.0524**.
- `v0.11.69` `cascade@1568`: 41/50 (82.0%) — text 24/25, icon 17/25, 7.80s, 2.24 turns, CU 98%, 1 no-click, $0.1111.
- Per-app (`v0.11.67 std@1280` -> `v0.11.69 std@1568`): Excel `2/4 -> 4/4`, VS Code `2/4 -> 4/4`, Blender `4/5 -> 5/5`, Photoshop `5/5`, PowerPoint `5/5`, Unreal `5/5`, Word `3/4`, Premiere `3/5`, Windows `7/8 -> 6/8`, AutoCAD `2/5` (`3/5` cascade).
- Local gitignored reports under `benchmarks/results/`: `*-cascade-1280-v0-11-69.json`, `*-standard-1568-v0-11-69.json`, `*-cascade-1568-v0-11-69.json`.

## Remaining 8 Misses (`standard@1568`) & Next Priorities
1. Remaining misses: AutoCAD Chinese/CAD icons (`autocad_windows_17`, `19`, `21`), Premiere icons/crop (`premiere_windows_13`, `23`), `windows_common_windows_33` (Outlook accounts, 51.7px), `windows_common_windows_62` (Explorer back), `word_macos_34` (circle shape).
2. Test `standard@1568` on a stronger model (e.g. `GPT-6.1 Terra`) or expand `ScreenSpot-Pro` to 100+ tasks to reduce single-task variance.
3. Run the 15-task live sandboxed `windows` suite (`benchmarks/windows-suite.json`) and live-verify `NativeUiaReader`, ChatGPT OAuth, WebView2, and `WatchDesk`.

## Constraints & Not Yet Live-Tested
- Excluded by user choice: browser extension and Skills.
- Preserve bilingual TR/EN UI/READMEs and `THIRD_PARTY_NOTICES.md` credits.
- Never commit keys, logs, `benchmarks/cache/`, or `benchmarks/results/`. Always push completed Touchdown commits to `origin/main` without AI signatures.
