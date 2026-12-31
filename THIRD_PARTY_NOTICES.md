# Third-Party Notices

Touchdown is licensed under GPL-3.0 (see [LICENSE](LICENSE)). It incorporates or adapts the following third-party software and models:

## Benson (`kenveroworks/benson`) — MIT License

The following modules in Touchdown were adapted from [kenveroworks/benson](https://github.com/kenveroworks/benson) (Copyright Kenvero Works, MIT License):

- Native COM UI Automation bindings (`src/Touchdown/UiaCom.cs`)
- Streaming action scanner (`src/Touchdown/StreamingActionScanner.cs`)
- Tool-call JSON repair (`src/Touchdown/ToolCallRepair.cs`)
- Close-up screenshot cropping (`src/Touchdown/CloseUp.cs`)
- Post-action completion gate (`src/Touchdown/DoneGate.cs`)
- Local secret redactor, privacy shield, and daily spending guard (`src/Touchdown/PrivacyRedactor.cs`, `src/Touchdown/PrivacyShield.cs`, `src/Touchdown/SpendingGuard.cs`)
- Borrowed pointer cursor restore (`src/Touchdown/BorrowedPointer.cs`)
- Background WebView2 errand runner and DOM agent script (`src/Touchdown/Errands/`)
- ChatGPT Plus/Pro OAuth PKCE flow and Responses API client (`src/Touchdown/ChatGPT/`)
- Background window watcher (`src/Touchdown/Watching/`)

```text
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Libraries

- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) — Apache-2.0
- [NAudio](https://github.com/naudio/NAudio) — MIT
- Microsoft WebView2 SDK (`Microsoft.Web.WebView2`) — Microsoft Software License Terms

## Benchmarks

- [ScreenSpot-Pro](https://huggingface.co/datasets/likaixin/ScreenSpot-Pro) (`likaixin/ScreenSpot-Pro`) — MIT License (downloaded on demand by `tools/Touchdown.Bench`, not bundled in this repository)
- [Windows Agent Arena](https://github.com/microsoft/WindowsAgentArena) (`microsoft/WindowsAgentArena`) — MIT License (task and deterministic evaluator specification format adapted for `benchmarks/windows-suite.json`)

## Local Speech Models (downloaded on demand, not bundled)

- **Turkish:** Powered by **mihu** ([turkish-stt-66m-v2](https://huggingface.co/mihuai/turkish-stt-66m-v2)) — mihu Community License
- **English:** **Kroko ASR** ([Banafo/Kroko-ASR](https://huggingface.co/Banafo/Kroko-ASR)) — CC BY-SA
