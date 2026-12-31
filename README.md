<p align="center"><img src="assets/logo.png" width="112" alt="Touchdown logo"></p>
<h1 align="center">Touchdown</h1>
<p align="center"><b>Give your Windows PC a task and it keeps working until the task is proven finished.</b></p>
<p align="center">
  <a href="https://github.com/halilogia/touchdown/actions/workflows/build.yml"><img src="https://github.com/halilogia/touchdown/actions/workflows/build.yml/badge.svg" alt="Build"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-blue" alt="License: GPL-3.0"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/.NET-9-512BD4" alt=".NET 9">
</p>
<p align="center">English · <a href="README.tr.md">Türkçe</a></p>

<p align="center"><img src="screenshots/v0.9.0/bar-en.png" width="620" alt="The Touchdown bar: ready for a task, asking for approval, and working"></p>

Touchdown is a small bar at the top of your screen. Type or say a task; it looks at the screen, clicks and types, and shows every step with its time and cost. It uses inexpensive cloud models through your own [OpenRouter](https://openrouter.ai) key.

> **Early version.** It works on real tasks but has been tried on only a few. Watch it while it works.

## Why another desktop agent?

Agents tend to stop halfway through long tasks and call them done. Touchdown is built around that problem:

- **A claim is not proof.** When the model says it is finished, a separate check looks at a fresh screen. No proof, no end.
- **Thinks only when needed.** After a step that worked, Haiku decides the next easy one without thinking. Moves in a game and steps after a surprise still get thought. You can turn this off in Settings → Model.
- **A stronger model for games.** Haiku 5.5 is the default. GPT-6.1 Terra is one click away in Settings → Model: in one run each of five strategy games from skydive-game-bench, Terra passed 4 ($0.34) and Haiku 1 ($0.18).
- **Keeps its plan up to date.** In a long task a second request looks at the work from a distance every 10 steps and renews the strategy, while the steps go on. This costs a little extra.
- **Remembers what buttons do.** It writes down what each click is meant to do and keeps a list of what the buttons turned out to do, to avoid repeating the same wrong click.
- **Stays in the same session and remembers across restarts.** When a task finishes, Touchdown keeps the session open and keeps listening for your next request until you close the program or mute the microphone. Learned facts and preferences, the last session's notes, the last 12 tasks and learned buttons are stored locally in `memory.json` and remembered even after closing. You can turn this off or delete it in Settings → Personal.
- **Follows your standing wishes.** Write them once in Settings → Personal, such as "Use Gmail for email".
- **Remembers what it reads.** In a long page or chat it writes down what each screen says before scrolling on, and answers from all of it.
- **Waiting is free.** While a page loads or an opponent thinks, the program watches the screen itself without asking the model.
- **No steps for an old screen.** If the other side acted while the model was thinking, the outdated step is dropped and decided again.
- **Own cursor, optional mouse pause.** Touchdown shows its own amber cursor while working and returns your mouse cursor where you left it after clicks, drags and scrolls. Moving the mouse or pressing keys does not pause a running task by default; you can turn pause-on-touch on in Settings → General. Stop or Esc twice ends the running task without closing the session.
- **A fixed limit.** At your dollar limit, daily spending limit (`spend.json`), 300 steps or 60 minutes every task pauses and asks whether to go on for the same amount.
- **Faster & sharper execution.** Uses native COM UI Automation (`IUIAutomation2` / `CUIAutomation8`) instead of slow managed UIA, executes safe streamed actions as they arrive, repairs minor tool-call JSON slips, supports 2× `closeup` crops for tiny targets, and checks newly appeared confirmation buttons via `DoneGate`.
- **Local privacy shield.** Masks API keys, JWTs, PEM blocks, SSNs, Luhn-valid card numbers, and password fields locally before sending data, and replaces password-manager or banking windows with a blank placeholder image.
- **Borrowed pointer & background web tasks.** Returns your mouse cursor where you left it when you haven't moved it. Prefix a task with `in the background ` to run it inside an isolated corner WebView2 browser without touching your mouse or foreground window.
- **Background window watcher.** Prefix a task with `watch: ` (or use the menu) to monitor an open window with zero-cost pixel-diff checks and get notified when the condition is met.
- **OpenRouter or ChatGPT Plus/Pro.** Use your OpenRouter key (with zero-data-retention routing for DeepSeek models) or sign in with your ChatGPT Plus/Pro plan via PKCE OAuth in Settings → Model.

In one real run it took over a chess game against Stockfish level 1 on Lichess and won it by checkmate: 24 steps, 3 min 53 s, $0.031 with Claude Haiku 5.5. The play itself was weak; that run is where the outdated-step problem was found.

## Getting started

You need Windows 10 (2004 or later) or 11, 64-bit, and an OpenRouter key.

1. Download and run `Touchdown-Setup.exe` from the [latest release](https://github.com/halilogia/touchdown/releases/latest) (a portable zip is also there). The program is not signed, so Windows may warn that the publisher is unknown. Releases are built by [GitHub Actions](.github/workflows/release.yml) from the source shown here.
2. Touchdown appears in the system tray (hidden icons) and checks for new releases automatically so you can update in one click.
3. Open the menu (…) → Settings → Model, paste your key, choose the language, and give it a task.

Or build it yourself with the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0):

```powershell
git clone https://github.com/halilogia/touchdown.git
cd touchdown
dotnet run --project src/Touchdown -c Release
```

| | |
|---|---|
| **Ctrl+Alt+Space** | Open the bar and start listening. Press again to start at once. |
| **Enter** | Start the typed task, or send a direction typed while it works |
| **Tab** | Allow the step it asks about (from one second after the question appears). Saying "yes" works too. |
| **Esc** | Cancel listening, remove drawings |
| **Esc twice** | Stop a running task |

The shortcut can be changed to Ctrl+Shift+Space in settings, and the mouse can be made slower or faster there.

## Answers on the screen

Ask about what you see, such as "where do I change the size?", and it answers on the screen itself with bubbles, arrows, frames and circles instead of clicking for you. You can keep working under the drawings. Drag a bubble to move it, or close it with its ×; one you moved stays until you close it. **Esc** removes everything, and you can ask for it too; otherwise the drawings go away by themselves once there was time to read them.

<p align="center"><img src="screenshots/v0.8.0/drawing-en.png" width="680" alt="Example on a chess game: asked why the knight was lost, an arrow and a bubble show the square that was guarded"></p>

## Speech

Speak **Turkish or English**; the TR/EN button on the bar switches. Speech recognition runs on your PC: sound is not saved and not sent anywhere, only the resulting text goes to the model as your task. The speech model of a language (68 MB) is downloaded the first time you use it.

Turkish: **Powered by mihu** ([turkish-stt-66m-v2](https://huggingface.co/mihuai/turkish-stt-66m-v2), mihu Community License). English: [Kroko ASR](https://huggingface.co/Banafo/Kroko-ASR) community model by Banafo (CC BY-SA). The models are not part of this repository.

**While it works and after a task finishes, it keeps listening**, also when you typed the task, as long as the speech model of your language is installed. Just talk, there is nothing to press. Say "play d4 this time" and the model stops thinking, reads your words and changes course. When a task ends, the session stays open and Touchdown waits for your next spoken or typed request until you close the program. Say only "stop" and it stops the current task at once, without asking a model. You can also type a direction into the field on the bar; it rests while you write. Listening costs nothing. What the PC itself says, such as a video or a game coach, is written down on your PC too and taken out of what it hears; nothing of it is saved or sent. It can still pick up other people; the microphone button turns it off or on.

## Privacy and safety

- While a task runs, **pictures of the active or selected screen go to the model through OpenRouter**. Close private windows first.
- It asks before clicking buttons that send, delete, publish, buy or pay. This is a safety net, not a guarantee: a button without a readable name is caught only if the model marks it as risky.
- It does not type into terminals or password fields, does not touch password managers, and it cannot press its own approval button.
- A spoken "yes" allows a step, and it cannot tell whose voice it was. Turn the microphone off if other people are in the room.
- Your key is encrypted for your Windows account. Logs stay in `%LOCALAPPDATA%\Touchdown\logs` and contain your tasks and what the model saw. The memory is in `memory.json` next to them.

## How it works

```mermaid
flowchart LR
    A[Look at the screen] --> B[Model decides the next steps]
    B --> C{Screen changed meanwhile?}
    C -- yes --> A
    C -- no --> D[Click and type]
    D --> E[Watch the screen, free of charge]
    E --> A
    B -- says finished --> F[Separate check]
    F -- no proof --> A
    F -- proven --> G[Done]
```

The code is small on purpose. `TaskRunner` holds the flow, `SafetyRules` the approvals, `ScreenWatch` the waiting, `OpenRouterModel` the prompts, `ChatGPT/` optional ChatGPT plan auth, `Errands/` isolated WebView2 tasks, `Watching/` background window watching, `Speech/` the microphone and `UI/` the bar. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for MIT credits to `kenveroworks/benson` and speech model attributions.

```powershell
dotnet test
```

## Benchmarks (`Touchdown.Bench`)

`tools/Touchdown.Bench` evaluates Touchdown independently with reproducible commands and zero desktop interference for visual grounding.

### ScreenSpot-Pro — 50-Task Stratified Subset (`v0.11.67` → `v0.11.69`)

Measured on `2026-12-31` with `anthropic/claude-haiku-5.5` via OpenRouter, `low` effort, and fixed `seed=2026050` across 10 desktop apps (Windows OS, Photoshop, Blender, PowerPoint, Premiere, Unreal Engine, AutoCAD, VS Code, Word, Excel; **25 text / 25 icon**).

| Version & Mode | View Width | Overall | Text | Icon | Avg Time | Avg Turns | CloseUp Rate | No-Click Timeouts | Total Cost |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `v0.11.67` `standard` (baseline) | 1280 px | 38/50 (76.0%) | 22/25 (88.0%) | 16/25 (64.0%) | 4.09 s | 1.30 | 12.0% | 2 | $0.0562 |
| `v0.11.67` `cascade` (baseline) | 1280 px | 38/50 (76.0%) | 22/25 (88.0%) | 16/25 (64.0%) | 7.80 s | 2.38 | 76.0% | 4 | $0.1072 |
| `v0.11.69` `cascade` (ruler + anchor fix) | 1280 px | 41/50 (82.0%) | 23/25 (92.0%) | 18/25 (72.0%) | 7.90 s | 2.12 | 98.0% | **0** | $0.1017 |
| **`v0.11.69` `standard` (new default)** | **1568 px** | **42/50 (84.0%)** | **24/25 (96.0%)** | **18/25 (72.0%)** | **3.69 s** | **1.14** | 12.0% | **0** | **$0.0524** |
| `v0.11.69` `cascade` | 1568 px | 41/50 (82.0%) | 24/25 (96.0%) | 17/25 (68.0%) | 7.80 s | 2.24 | 98.0% | 1 | $0.1111 |
| **`v0.11.69` `standard` (`openai/gpt-6.1-terra`)** | **1568 px** | **47/50 (94.0%)** | **25/25 (100.0%)** | **22/25 (88.0%)** | 5.46 s | 1.80 | 80.0% | **0** | $0.2455 |

**Model comparison (`standard@1568`, `v0.11.69`):** Switching from `anthropic/claude-haiku-5.5` to `openai/gpt-6.1-terra` lifts accuracy from **42/50 (84.0%)** to **47/50 (94.0%)** (`+10.0 pts`; text `25/25`, icon `22/25`, Windows Common `8/8`, AutoCAD `4/5`, Premiere `4/5`), as Terra chooses `CloseUp` on `80.0%` of tasks vs Haiku's `12.0%`, at `~1.5×` average latency (`5.46 s` vs `3.69 s`) and `~4.7×` cost (`$0.2455` vs `$0.0524`).

**Per-app breakdown (`v0.11.67` `standard@1280` → `v0.11.69` `standard@1568`):** Photoshop `5/5 → 5/5`, Unreal Engine `5/5 → 5/5`, PowerPoint `5/5 → 5/5`, Blender `4/5 → 5/5`, Excel `2/4 → 4/4`, VS Code `2/4 → 4/4`, Word `3/4 → 3/4`, Premiere `3/5 → 3/5`, Windows Common `7/8 → 6/8`, AutoCAD `2/5 → 2/5` (`3/5` in `cascade`).

**What changed in `v0.11.69`:**
- **External coordinate ruler & subtle dashed gridlines on `CloseUp`:** eliminates mental coordinate interpolation from zoomed crops without occluding any UI pixels.
- **Native crop sizing & anchor/goal fixes in `Touchdown.Bench`:** removed 280px view-space inflation on 4K/ultrawide screens, clarified `closeup` vs drawing instructions, and added final-turn fallback scoring — raising `cascade@1280` from `76.0%` to **`82.0%`** (`+6.0 pts`, 0 no-click timeouts).
- **Promoted `DefaultPictureWidth` from `1280 px` to `1568 px`:** raised adaptive `standard` from `38/50 (76.0%)` to **`42/50 (84.0%)`** (`+8.0 pts`), while cutting average latency (`4.09 s → 3.69 s`), turns (`1.30 → 1.14`), and cost (`$0.0562 → $0.0524`).

> **Scope & external context:** Published full-dataset `ScreenSpot-Pro` (1,581 tasks) scores are roughly **55–70%** for direct frontier vision models and **80–85%** for specialized cascaded-zoom systems. Those figures are for the full dataset and are not directly interchangeable with this fixed 50-task subset — they are provided for context alongside the exact command to reproduce or run more tasks below.

### Suites & Reproduction

- **`screenspot`**: Downloads and caches the deterministic stratified subset (up to 50 tasks, 25 text / 25 icon) from [`likaixin/ScreenSpot-Pro`](https://huggingface.co/datasets/likaixin/ScreenSpot-Pro) (MIT), comparing `standard` vs two-stage `cascade` (`CloseUp` 2× crop) grounding.
- **`windows`**: Runs 15 WAA-compatible local sandboxed Windows tasks defined in `benchmarks/windows-suite.json` with deterministic file evaluators.
- **`compare`**: Computes accuracy, speed, cost, newly passed, and regressed task diffs between two JSON benchmark reports.

```powershell
dotnet run --project tools/Touchdown.Bench -c Release -- list
dotnet run --project tools/Touchdown.Bench -c Release -- screenspot --limit 50 --mode standard --tag base
dotnet run --project tools/Touchdown.Bench -c Release -- screenspot --limit 50 --mode cascade --tag cascade
dotnet run --project tools/Touchdown.Bench -c Release -- compare benchmarks/results/base.json benchmarks/results/cascade.json
```

## Limits

Works across multiple monitors (follows the active screen by default, or pick a specific monitor in Settings). It does not speak. Windows that run as administrator cannot be controlled.

## License

[GPL-3.0](LICENSE). Uses [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) (Apache-2.0) and [NAudio](https://github.com/naudio/NAudio) (MIT).
