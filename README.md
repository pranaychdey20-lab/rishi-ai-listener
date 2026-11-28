<div align="center">
  <img src="assets/waveform.svg" alt="Rishi waveform" width="240" />
  <h1>R I S H I</h1>
  <p><em>Intelligence that listens.</em></p>
  <p>Listen. Understand. Respond.</p>
  <img src="https://img.shields.io/badge/Artificial_Intelligence-333333?style=flat-square" alt="Artificial Intelligence" />
  <img src="https://img.shields.io/badge/Voice_Assistant-333333?style=flat-square" alt="Voice Assistant" />
  <img src="https://img.shields.io/badge/Real--time-333333?style=flat-square" alt="Real-time" />
  <br />
  <img src="https://img.shields.io/badge/LLM_API-333333?style=flat-square" alt="LLM API" />
  <img src="https://img.shields.io/badge/LLM_CLI-333333?style=flat-square" alt="LLM CLI" />
  <img src="https://img.shields.io/badge/Multi--LLM-333333?style=flat-square" alt="Multi-LLM" />
</div>

---

## About Rishi

Rishi is a voice-first AI assistant designed to provide instant, intelligent responses to spontaneous questions and everyday doubts without interrupting your workflow.

Powered by existing large language models through API and CLI integrations, Rishi brings AI assistance closer to everyday conversations through a modern, minimalistic listening interface.

## Key Features

- Real-time voice listening and intelligent responses.
- LLM API and CLI integrations: OpenAI API, Claude API, Codex CLI and Claude Code.
- Paste an API key and Rishi fetches every model your account can use into a dropdown.
- Sign in to ChatGPT or Claude from Settings; Rishi connects the CLI for you.
- Live transcription with Sherpa-ONNX Nemotron, accurate transcription with Whisper Large v3 Turbo.
- Minimalistic, distraction-free interface for Windows and macOS.

## Install

| Platform | Run |
| --- | --- |
| Windows 10/11 x64 | Double-click `Install Rishi.cmd` |
| macOS (Apple silicon or Intel) | Run `Install Rishi.command` |

The installer downloads the Codex and Claude Code CLIs, Whisper and Sherpa with checksum verification, then opens Rishi. API keys are encrypted with Windows DPAPI or the macOS Keychain and never leave your device except to call the provider you chose.

## Build from source

```powershell
.\Setup-AnswerView.ps1
.\Build.ps1 -Verify
```

On macOS, run `python platforms/macos/build.py`.

## Development Roadmap

- [ ] Local LLM integration
- [ ] Offline AI assistance
- [ ] Computer control
- [ ] Desktop automation

Rishi currently focuses on voice-based assistance. Computer control and local model support are planned for future development.
