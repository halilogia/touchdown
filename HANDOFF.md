# Touchdown Handoff

## Current State
- Version: `v0.11.67` (`6ab7470`) on `origin/main` (clean working tree except this note before commit).
- Completed:
  - `v0.11.65`: 5 Benson modules integrated (native COM UIA, streaming action scanner, tool-call repair, 2x `CloseUp`, `DoneGate`, `PrivacyRedactor`/`PrivacyShield`, `SpendingGuard`, `BorrowedPointer`, WebView2 `Errands`, ChatGPT Plus/Pro OAuth PKCE + Responses API, `WatchDesk`).
  - `v0.11.66`: `tools/Touchdown.Bench` harness (`screenspot` 50-task stratified MIT `ScreenSpot-Pro`, `windows` 15-task WAA-compatible sandboxed suite with 6 deterministic evaluators, `compare`).
  - `v0.11.67`: Fixed `cascade` empty-turn retry (`needsCascadeCrop` in `GroundingRunner.cs`, 8/8 `BenchTests`), published verified 50-task A/B results in `README.md` and `README.tr.md`.

## Measured Baseline (`ScreenSpot-Pro`, 50 tasks, `anthropic/claude-haiku-5.5`, 1280px, `seed=2026050`, 2026-12-31)
- `standard` (adaptive `closeup`): **38/50 (76.0%)** — text 22/25 (88.0%), icon 16/25 (64.0%), avg 4.09s, 1.30 turns, CloseUp 12.0%, **$0.0562**.
- `cascade` (forced 2x `closeup`): **38/50 (76.0%)** — text 22/25 (88.0%), icon 16/25 (64.0%), avg 7.80s, 2.38 turns, CloseUp 76.0%, $0.1072.
- Diff: +4 rescued (`autocad_windows_2`, `excel_macos_20`, `vscode_macos_28`, `windows_common_windows_62`), -4 regressed (`excel_macos_62`, `powerpoint_windows_45`, `windows_common_windows_33`, `windows_common_windows_43`).
- Local gitignored reports: `benchmarks/results/screenspot-pro-20261231-034005-standard-50-v0-11-67.json` and `screenspot-pro-20261231-034344-cascade-50-v0-11-67.json`.

## Next Priorities
1. Inspect the 12 remaining misses (weakest apps: AutoCAD 2/5, Excel 2/4, VS Code 2/4, Premiere 3/5) and the 3-turn no-click timeouts in `cascade`.
2. A/B test higher view width (e.g. `1600px`), targeted icon-only close-up, or `GPT-6.1 Terra` on the same fixed 50 tasks (`--seed` is fixed at `2026050`).
3. Run the 15-task sandboxed `windows` suite (`benchmarks/windows-suite.json`) when ready for live desktop testing.

## Constraints & Not Yet Live-Tested
- Excluded by user choice: browser extension and Skills.
- Preserve bilingual TR/EN UI/READMEs and `THIRD_PARTY_NOTICES.md` credits (`mihu`, `Kroko`, `kenveroworks/benson`, `ScreenSpot-Pro`, `WindowsAgentArena`).
- Not live-tested yet: ChatGPT Plus/Pro real browser OAuth login, live `NativeUiaReader` (`kontrol`), live WebView2 rendering, `WatchDesk`, and live `windows` benchmark runs.
- Never commit keys, logs, `benchmarks/cache/`, or `benchmarks/results/`. Always push completed Touchdown commits to `origin/main` without AI signatures.
