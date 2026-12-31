# Touchdown Handoff

## Current State
- Version: `v0.11.71` on `origin/main` (default view width `1568 px`).
- Completed in `v0.11.71`:
  - `OpenRouterModel.cs`: added `ResolveMaxTokens` helper and capped `VerifyAsync` `max_tokens` at `4000` (preventing `16000`-token upfront credit reservations on verification turns).
  - `WindowsSuite.cs` & `Program.cs`: gated `QuickSteps` via `ShouldUseQuickSteps` (Haiku on OpenRouter only, matching `BarWindow`), captured `failed` log details + `RunResult.Message` in task notes, and added early stop on fatal `401/402/403` account errors.
  - `BenchTests.cs`: added unit tests for `ShouldUseQuickSteps`, `FormatTaskNote`, `IsFatalAccountError`, and `ResolveMaxTokens`.
- Completed earlier in `v0.11.69`: external `CloseUp` coordinate ruler, dual-contrast dashed gridlines, `CloseUp` prompt guidance, `GroundingRunner` 4K/ultrawide fixes, and `1568 px` default view width.

## Measured `ScreenSpot-Pro` Results (50 tasks, `seed=2026050`, 2026-12-31)
- Haiku 5.5 `v0.11.67` `standard@1280`: 38/50 (76.0%) — 4.09s, 1.30 turns, CU 12%, 2 no-click, $0.0562.
- Haiku 5.5 `v0.11.69` `cascade@1280`: 41/50 (82.0%) — 7.90s, 2.12 turns, CU 98%, 0 no-click, $0.1017.
- **Haiku 5.5 `v0.11.69` `standard@1568`**: **42/50 (84.0%)** — text 24/25, icon 18/25, **3.69s**, **1.14 turns**, CU 12%, **0 no-click**, **$0.0524**.
- Haiku 5.5 `v0.11.69` `cascade@1568`: 41/50 (82.0%) — 7.80s, 2.24 turns, CU 98%, 1 no-click, $0.1111.
- **GPT-6.1 Terra `v0.11.69` `standard@1568`**: **47/50 (94.0%)** — text **25/25**, icon **22/25**, 5.46s, 1.80 turns, CU 80%, **0 no-click**, $0.2455.
- Terra per-app: Windows `8/8`, Blender `5/5`, Photoshop `5/5`, PowerPoint `5/5`, Unreal `5/5`, Excel `4/4`, VS Code `4/4`, AutoCAD `4/5`, Premiere `4/5`, Word `3/4`.

## Partial Live Windows Suite (`v0.11.69`, 2026-12-31 — NOT in README)
- Report: `benchmarks/results/windows-20261231-121138-terra-windows-v0-11-69.json` (`openai/gpt-6.1-terra`, `$0.2574`, 313.4s).
- **9/9 completed tasks passed on disk** (`win-01..06`, `win-08..10`: Notepad, Turkish UTF-8, Find/Replace, JSON/CSV, Explorer rename/organize, 2-file merge).
- `win-03/04/08/09/10` passed evaluator but ended `Ending.Failed` during `VerifyAsync` (`16000`-token reservation); `win-07` & `win-11/12` cut off mid-task; `win-13..15` died in `0.26s`/`$0.000` (OpenRouter credit exhaustion / HTTP 402). Exact error text was dropped before `v0.11.71`.
- Not published to `README.md` / `README.tr.md` pending a clean re-run after topping up OpenRouter (or using ChatGPT OAuth).

## Next Priorities
1. Re-run the 15-task live `windows` suite (`benchmarks/windows-suite.json`) cleanly on `v0.11.71` once OpenRouter credit is topped up (or via `--provider chatgpt`).
2. Expand `ScreenSpot-Pro` to 100+ tasks if tighter confidence intervals are needed.
3. Live-verify `NativeUiaReader`, ChatGPT OAuth, WebView2, and `WatchDesk`.

## Constraints & Not Yet Live-Tested
- Excluded by user choice: browser extension and Skills.
- Preserve bilingual TR/EN UI/READMEs and `THIRD_PARTY_NOTICES.md` credits.
- Never commit keys, logs, `benchmarks/cache/`, or `benchmarks/results/`. Always push completed Touchdown commits to `origin/main` without AI signatures.
