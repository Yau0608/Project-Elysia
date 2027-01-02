<h1 align="center">Project Elysia</h1>

<p align="center">
  <b>English</b> | <a href="./README_zh.md">简体中文</a>
</p>

<div align="center">
  <video src="https://github.com/user-attachments/assets/98d98c72-10f7-4f97-b188-faf507eff20f" width="80%" autoplay loop muted playsinline>
  </video>
</div>

A real-time 3D AI companion engine for Unity: talk by voice or text, and a VRM persona replies in a real-time cloned voice with lip-sync, facial expressions, gestures, long-term memory, and peekable "inner thoughts".

---

## What It Is

Project Elysia connects the **"brain"**, **"voice"**, **"memory"**, and **"body"** of a 3D AI character:

- **Brain:** OpenAI-compatible LLM endpoint driven by a structured JSON character card, returning synchronized `dialogue`, `expression`, `gesture`, and `internal_thought_in_character`.
- **Memory:** Persistent per-user/per-character memory system (`memory_manager.py` + `memory_store.py`) with a sliding conversation window, familiarity progression, mood carryover, and background distillation into user facts & first-person character memories.
- **Voice:** Local **`faster-whisper`** (CUDA STT) + local **`GPT-SoVITS`** (`api_v2.py`) streaming raw PCM audio back in real time.
- **Body & UI:** Unity client (`UniVRM` + `uLipSync` + `TextMesh Pro`) featuring long-duration mic capture (up to 60s via ring buffer), live 7-bar sound-wave feedback, collapsible chat history, text input + global TTS mute mode, peekable inner thought bubble, and Portrait Android responsive layout.

## Key Engineering Highlights

- **Real-time streaming audio pipeline:** The backend emits `tts_stream_start` / `tts_stream_chunk` / `tts_stream_end` with dynamic sample-rate metadata so Unity starts playback and lip-sync before generation finishes.
- **Long-recording ring buffer:** Unity captures microphone input through a 10s circular ring buffer and accumulates 16kHz mono PCM chunks (up to 60s), avoiding fixed-buffer cutoff and empty-transcript stalls.
- **Latency attribution:** `TurnTimer` logs per-stage timings (`decode`, `stt`, `llm`, `parse`, `tts_prep`, `tts_ttfb`, `tts_stream`, `end_to_end`) with per-request IDs (`[req_xxxxxxxx]`).
- **Stage 1 persistent memory:** Automatically saves turns, tracks real-world time elapsed since the last chat, and runs non-blocking background memory distillation after each reply.
- **Production readiness (Phase 0):** Built-in `GET /health` & `GET /ready` HTTP endpoints, optional `ELYSIA_AUTH_TOKEN` WebSocket handshake auth (Bearer header or `?token=`), GPU turn concurrency/queue guard (`server_busy`), isolated temporary STT WAV files, and Unity `wss://` exponential-backoff auto-reconnect (`2s -> 15s`).
- **Config-driven voice presets:** Active voice preset, reference audio, prompt text, language, and GPT/SoVITS weight paths live in `Backend/core/config.py` and reload cleanly without restarting the server.

## Tech Stack

| Layer | Technology |
| --- | --- |
| Frontend / Rendering | Unity 2022.3+ (C#), UniVRM (VRM), uLipSync, TextMesh Pro |
| Backend / Orchestration | Python 3.9+, `asyncio`, `websockets` |
| LLM | OpenAI-compatible endpoint (configurable base URL / model) |
| Speech-to-Text | `faster-whisper` (GPU-accelerated via CUDA) |
| Text-to-Speech | GPT-SoVITS (`api_v2.py` HTTP server), streaming PCM |
| Memory Storage | Local JSON store (`Backend/data/memory/`, gitignored) |
| Config / Secrets | `.env` + `Backend/core/config.py` |
| Deployment (planned) | Three.js + `@pixiv/three-vrm` Web UI, Docker Compose, Nginx, Cloudflare Tunnel |

## How It Works

1. The Unity client captures voice (via ring-buffer 16kHz mono PCM) or text input and sends it over WebSocket (`ws://` or `wss://`) with optional Bearer token auth.
2. `elysia_server.py` enforces concurrency limits (`TurnQueueGuard`) and passes audio to `SpeechRecognizer` (`faster-whisper`) using isolated temp WAV files.
3. `LLMHandler` injects the character dossier (`.json`), current time/familiarity context, and distilled long-term memories into the prompt and parses the structured JSON response.
4. `TTSHandler` streams synthesized PCM chunks from the local `GPT-SoVITS` server back to Unity (`tts_stream_start` / `chunk` / `end`), while Unity drives lip-sync, expressions, gestures, dialogue subtitles, chat history, and the optional inner-thought panel.
5. In the background, `MemoryManager` saves the turn and distills new facts, first-person memories, and mood residue for future conversations.

## Getting Started

### Prerequisites

- **Python 3.9+** (virtual environment recommended)
- **Unity Editor 2022.3+** (with Android Build Support if building APK)
- **NVIDIA GPU** with CUDA / cuDNN for local `faster-whisper` & `GPT-SoVITS`
- An **OpenAI-compatible LLM API key & base URL** (e.g., Gemini OpenAI-compatible endpoint, OpenAI, DeepSeek, or local Ollama/vLLM)
- A local **`GPT-SoVITS`** (`api_v2.py`) instance with your own voice weights & reference clip

### Installation & Configuration

1. Clone the repository:
   ```sh
   git clone https://github.com/Yau0608/Project-Elysia.git
   cd Project-Elysia
   ```
2. Set up the Python environment:
   ```sh
   python -m venv Backend/.venv
   .\Backend\.venv\Scripts\activate
   pip install -r Backend/requirements.txt
   ```
3. Copy `.env.example` to `.env` and fill in `OPENAI_COMPAT_API_KEY`, `OPENAI_COMPAT_BASE_URL`, `OPENAI_COMPAT_MODEL` (and optionally `ELYSIA_AUTH_TOKEN` for remote access).
4. Review `Backend/core/config.py` (`TTS_ACTIVE_VOICE`, `TTS_VOICE_PRESETS`) to point to your local GPT-SoVITS weights and 3–10s reference audio clip.
5. Open the `Frontend/` folder in Unity and load **`Assets/Scenes/DemoVRMScene.unity`** — it comes pre-wired with the included copyright-safe `DemoAvatar.vrm` and the full chat/voice UI so you can test out of the box.

> **Avatar & Voice Assets Notice (Bring Your Own Avatar):**
> Third-party copyrighted 3D models (e.g., HoYoverse / Honkai: Star Rail assets) and trained GPT-SoVITS voice weights are **not** distributed in this repository. Use `DemoVRMScene.unity` (`DemoAvatar.vrm`) to run right away, or import your own `.vrm` avatar and local voice weights. (`CyreneScene.unity` is a local development placeholder.)

### Running Locally

1. Start your local `GPT-SoVITS` (`api_v2.py`) server.
2. Start the Elysia backend:
   ```sh
   python Backend/core/elysia_server.py
   ```
   *(Verify readiness anytime via `GET http://localhost:8765/health` and `/ready`.)*
3. Press **Play** in Unity (`DemoVRMScene.unity`).
4. Click the microphone button to talk (live 7-bar wave), type in the left chat panel, toggle global voice mute, or click the top-right bubble to peek at her inner thoughts!

### Running Tests

```sh
$env:PYTHONPATH = "Backend"
python -m unittest discover -s Backend/tests -v
```

## Deployment Blueprint

For the planned self-hosted production architecture (Raspberry Pi public gateway + home GPU worker via Cloudflare Tunnel), see [docs/deployment-blueprint.md](docs/deployment-blueprint.md).

## Roadmap

**Product & Character**

- [x] **Stage 1 Persistent Memory:** Sliding window, familiarity progression, mood carryover, and background distillation into facts & first-person memories.
- [x] **Chat History, Text Input & Mobile UI:** Collapsible history panel, text + silent mode, 7-bar mic equalizer, CJK dynamic font fallback, and Android Portrait responsive layout.
- [ ] **Latency Optimization (6s -> ~2.5s):** Stream LLM dialogue sentences directly into GPT-SoVITS before full JSON completion.
- [ ] **Expand Expression & Gesture Library:** More nuanced animations and float-driven expression blending.

**Platform & Deployment**

- [x] **Phase 0 Production Hardening:** `GET /health` & `/ready`, `wss://` + Bearer token auth, GPU queue guard (`server_busy`), request IDs, and auto-reconnect.
- [ ] **Lightweight Web Frontend (`Three.js + @pixiv/three-vrm`):** Browser-native 3D client with drag-and-drop local `.vrm` loading — no APK installs needed.
- [ ] **Containerization & Service Split:** Docker Compose + Nginx + Cloudflare Tunnel separating the Raspberry Pi gateway from the private GPU inference worker.

## License

Released under the [MIT License](LICENSE).
