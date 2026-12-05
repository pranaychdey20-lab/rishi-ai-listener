<div align="center">
  <img src="assets/waveform.svg" alt="Rishi waveform" width="240" />
  <h1>R I S H I</h1>
  <p><em>Intelligence that listens.</em></p>
  <p>Listen. Understand. Respond.</p>
  <img src="https://img.shields.io/badge/PLATFORM-WINDOWS_%C2%B7_MACOS-555555?style=for-the-badge" alt="Platform" />
  <img src="https://img.shields.io/badge/TRANSCRIBE-RUN_LOCALLY-34a853?style=for-the-badge" alt="Transcribe locally" />
  <br />
  <img src="https://img.shields.io/badge/WHISPER-LARGE_V3_TURBO-4285f4?style=for-the-badge" alt="Whisper" />
  <img src="https://img.shields.io/badge/SHERPA--ONNX-NEMOTRON_LIVE-8e24aa?style=for-the-badge" alt="Sherpa" />
  <img src="https://img.shields.io/badge/LICENSE-MIT-dfb317?style=for-the-badge" alt="MIT" />
  <br />
  <img src="https://img.shields.io/badge/AI-OPENAI_API_%C2%B7_CLAUDE_API_%C2%B7_CODEX_CLI_%C2%B7_CLAUDE_CODE-8e2de2?style=for-the-badge" alt="AI providers" />
  <br /><br />
  <a href="#-what-you-get">✨ What you get</a> ·
  <a href="#-how-it-works">🧠 How it works</a> ·
  <a href="#-install">🚀 Install</a> ·
  <a href="#-using-it">🎙️ Using it</a> ·
  <a href="#-privacy">🔒 Privacy</a> ·
  <a href="#-roadmap">🗺️ Roadmap</a>
</div>

---

## About Rishi

Rishi is a voice-first AI assistant designed to provide instant, intelligent responses to spontaneous questions and everyday doubts without interrupting your workflow.

Powered by existing large language models through API and CLI integrations, Rishi brings AI assistance closer to everyday conversations through a modern, minimalistic listening interface.

## ✨ What you get

- Real-time voice listening and intelligent responses.
- **API or CLI, your choice.** Paste an OpenAI or Claude API key and every model your account can use appears in a dropdown. Or sign in to ChatGPT (Codex CLI) or Claude (Claude Code) from Settings.
- **Live transcript** with Sherpa-ONNX Nemotron, and **accurate transcription** with Whisper Large v3 Turbo (CUDA on NVIDIA, Metal on Apple silicon).
- **Parakeet TDT 0.6B** (Windows, optional): English transcription on any graphics card through ONNX Runtime DirectML, about 55-68x real time on an RTX 5060 and more accurate than Whisper on an Indian-accented lecture test (2.0% vs 2.8% word errors).
- **Voice models in Settings** (Windows): pick the engine (Whisper, or ONNX models: Nemotron for live text through Sherpa-ONNX, or Parakeet through ONNX Runtime), see each model's speed and size, install it, or delete it from the computer completely. Models that are not installed stay grey. With Parakeet, **Show live words while listening** (on by default) re-reads the last seconds every 1.5 s, so the words appear as you speak, like Nemotron; the whole question is read once more when you stop.
- **Sessions in Answers.** Pick a session, start a new one, or delete a session and its saved questions and answers. Rishi uses recent and relevant questions from that session to understand follow-ups. Turn on **Include past answers in context** to send short excerpts from recent answers too.
- Minimalistic, distraction-free interface with a floating listener.

## 🧠 How it works

1. Rishi listens to system audio, your microphone, or both, and transcribes on your device.
2. You stop and ask. The question, plus an optional screenshot and your lecture notes, goes to the provider you picked.
3. The answer appears as a floating card, with worked steps, tables and LaTeX.

## 🚀 Install

Download the one-file installer for your system from the [latest release](https://github.com/pranaychdey20-lab/rishi-ai-listener/releases/latest):

| Platform | Installer |
| --- | --- |
| Windows 10/11 x64 | [Rishi-Setup-Windows.cmd](https://github.com/pranaychdey20-lab/rishi-ai-listener/releases/latest/download/Rishi-Setup-Windows.cmd) |
| macOS (Apple silicon and Intel) | [Rishi-Setup-Mac.command](https://github.com/pranaychdey20-lab/rishi-ai-listener/releases/latest/download/Rishi-Setup-Mac.command) |

The installer fetches the **latest build** and sets up PDF import, Codex, Claude Code, Whisper, and Nemotron during installation. Windows users can add the optional Parakeet model in Settings. Each download stays with the app and is verified before use.

**Already using Rishi?** Open **Settings → Check for updates**. Rishi updates the current folder and reopens when setup finishes. It keeps your notes, answers, settings, saved keys, and downloaded models. When a patch matches the installed version, Rishi downloads just the changed app files. The same release always includes a full installer for a new installation or an older copy. If your version predates the update button, quit Rishi and run the latest installer once. For a portable copy without an installer shortcut, pass its existing folder as the first argument to the Windows or macOS installer.

- **Windows:** double-click the `.cmd`. Rishi installs to `%LOCALAPPDATA%\Rishi` with Start menu and Desktop shortcuts.
- **macOS:** in Terminal run `chmod +x ~/Downloads/Rishi-Setup-Mac.command && ~/Downloads/Rishi-Setup-Mac.command`. Rishi installs to `~/Applications/Rishi`.

Prefer the app files only? `Rishi-Windows.zip`, `Rishi-Apple-Silicon.zip` and `Rishi-Intel.zip` are on the same release page, but they do not include the CLIs or voice models.

## 🎙️ Using it

| What you want | Windows | macOS |
| --- | --- | --- |
| Start listening, then stop and ask | Tap **Left Alt** twice | **Option + Space** twice |
| Ask about a question on screen | Tap **Right Alt** | **Option + Shift + Space** |
| Dismiss the floating answer | Tap **Left Ctrl** | **Control + Option + Space** |

Open **Settings** to choose the provider and model, add an API key, or sign in to ChatGPT or Claude.

On Windows, tap **Left Alt** while Rishi is preparing or writing an answer to start listening for a new question. To correct the last transcript, edit it and press **Enter**. To dictate a correction, select the words, tap **Alt + Shift**, say the replacement, then tap **Alt + Shift** again. Change the shortcuts in **Settings → Keyboard shortcuts**.

In **Settings → Model routing**, add named API accounts, pick the main model, and order the fallback chain. You can save multiple accounts from one provider. With **Multiple replies** enabled, select up to three fallback models to compare alongside the main answer. Saved comparisons are available in **Answers**.

### Build from source

```powershell
.\Setup-AnswerView.ps1
.\Build.ps1 -Verify
```

On macOS bundles: `python platforms/macos/build.py`.

## 🔒 Privacy

Speech transcription happens on your device. The provider you choose receives only the question, the screenshot if you asked for one, and relevant note excerpts. API keys are encrypted with Windows DPAPI or the macOS Keychain and are never stored in this repository.

## 🗺️ Roadmap

- [ ] Local LLM integration
- [ ] Offline AI assistance
- [ ] Computer control
- [ ] Desktop automation

Rishi currently focuses on voice-based assistance. Computer control and local model support are planned for future development.

### Release check-ins

Commit a higher vMAJOR.MINOR.PATCH in VERSION and push it to main. GitHub builds and verifies the installers, then publishes the release. For each platform it includes a patch from the previous release when the change can be applied safely and the patch is smaller. Other check-ins do not publish an app update.
