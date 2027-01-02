# Project Elysia

<div align="center">
  <video src="https://github.com/user-attachments/assets/98d98c72-10f7-4f97-b188-faf507eff20f" width="80%" autoplay loop muted playsinline>
  </video>
</div>

A real-time AI character engine for Unity: speak into your microphone and a rendered persona answers in a cloned voice, with lip-sync and expressions, streaming end to end.

---

## What It Is

Project Elysia builds the core "brain", "voice", and "body" of an AI persona:

- **Brain:** an OpenAI-compatible LLM endpoint driven by a structured character card and JSON-mode responses.
- **Voice:** a local **GPT-SoVITS** server that clones a custom-trained voice and streams PCM audio back in real time.
- **Body:** a Unity client that records microphone input, drives lip-sync, facial expressions, and gestures, and plays the streamed audio.

The system is modular. The current version uses a cloud LLM endpoint for conversational quality, but the architecture can be adapted to local models for fully offline use. Multiple TTS voice presets (including `elysia` and several `cyrene_*` profiles) can be switched at runtime through shared project config.

## Tech Stack

| Layer | Technology |
| --- | --- |
| Frontend / Rendering | Unity (C#), UniVRM (VRM avatar), uLipSync, TextMesh Pro |
| Backend / Orchestration | Python 3.9+, `asyncio`, `websockets` |
| LLM | OpenAI-compatible endpoint (configurable base URL / model) |
| Speech-to-Text | `faster-whisper` (GPU-accelerated via CUDA) |
| Text-to-Speech | GPT-SoVITS (`api_v2.py` HTTP server), streaming PCM |
| Config / Secrets | `.env` + `Backend/core/config.py` |
| Deployment (planned) | Docker Compose, Nginx/Caddy, Cloudflare Tunnel, systemd |

## Engineering Highlights

- **Real-time streaming protocol:** the backend emits `tts_stream_start` / `tts_stream_chunk` / `tts_stream_end` events with audio metadata, so Unity can start playback and lip-sync before the full response is generated.
- **Latency attribution:** a `TurnTimer` tracks each pipeline stage (STT, LLM, TTS prep, TTS time-to-first-byte, TTS stream) and emits a per-turn latency report, making end-to-end performance measurable rather than guessed.
- **Persona engineering:** a structured JSON character card plus JSON-mode responses keep dialogue, expressions, and gestures consistent and in-character.
- **Config-driven voice presets:** voice selection, reference audio, prompt text, language, and GPT/SoVITS weight paths all live in `Backend/core/config.py`, supporting runtime switching without restarting the backend.
- **Clean separation of concerns:** dedicated Python handlers for STT, LLM, and TTS behind one WebSocket relay, and a component-based Unity client (separate controllers for expressions, gestures, blinking, movement, and audio).
- **GPU-accelerated local inference:** STT and TTS run locally on the GPU, keeping per-turn cost low and the heavy models off any public surface.

## How It Works

1.  The Unity client records audio from the user's microphone.
2.  The raw audio data is Base64 encoded and sent via a WebSocket connection to the Python backend.
3.  The `elysia_server.py` receives the data. The `SpeechRecognizer` class uses `faster-whisper` to transcribe the audio to text.
4.  The `LLMHandler` injects a detailed character card (`.json`) into a prompt and sends it to the configured OpenAI-compatible LLM endpoint, requesting a structured JSON response.
5.  The JSON response, containing dialogue, expression, and gesture, is received and parsed.
6.  The `TTSHandler` reloads the active voice preset from `Backend/core/config.py`, applies the configured GPT/SoVITS weights if needed, and sends the dialogue text to the local `GPT-SoVITS` server.
7.  In streaming mode, the backend forwards `tts_stream_start`, `tts_stream_chunk`, and `tts_stream_end` events to Unity, including audio metadata such as sample rate.
8.  Unity's `ConnectionManager` receives the events, displays the text, triggers the animations, and streams or plays back the returned audio.

## Getting Started

To get a local copy up and running, follow these steps.

### Prerequisites

*   **Python 3.9+** (a virtual environment is recommended).
*   **Unity Editor** (2022.x or newer).
*   **Git** and **Git LFS** (for handling large model files).
*   An **NVIDIA GPU** with CUDA Toolkit & cuDNN installed for STT/TTS acceleration.
*   An API key and base URL for your OpenAI-compatible LLM provider.
*   A running instance of the project-local **GPT-SoVITS `api_v2.py`** server with trained voice models available.

### Installation & Configuration

1.  Clone the repo:
    ```sh
    git clone https://github.com/Yau0608/Project-Elysia.git
    ```
2.  Set up the Python environment using the provided `requirements.txt`:
    ```sh
    python -m venv .venv
    .\.venv\Scripts\activate
    pip install -r requirements.txt
    ```
3.  Copy `.env.example` to `.env` and fill in your local LLM settings such as `OPENAI_COMPAT_API_KEY`, `OPENAI_COMPAT_BASE_URL`, and `OPENAI_COMPAT_MODEL`.
4.  Review `Backend/core/config.py` for shared TTS settings such as `TTS_ACTIVE_VOICE` and `TTS_VOICE_PRESETS`. This file is tracked in git and owns the shared voice/model configuration.
5.  Open the `Frontend/` Unity project folder and load **`Assets/Scenes/DemoVRMScene.unity`** — this scene comes pre-wired with the included copyright-safe `DemoAvatar.vrm` and the full chat/voice UI so you can run it out of the box.

> **Avatar & Voice Assets Notice (Bring Your Own Avatar):**
> Third-party copyrighted 3D models (e.g. HoYoverse / Honkai: Star Rail assets) and trained GPT-SoVITS voice weights are **not** distributed in this repository. Use `DemoVRMScene.unity` (`DemoAvatar.vrm`) to test right away, or import your own `.vrm` avatar and local GPT-SoVITS reference audio/weights in `Backend/core/config.py`. (`CyreneScene.unity` is a local development scene placeholder.)

### Running the Application

1.  Start the project-local GPT-SoVITS server.
2.  Start the Elysia server:
    ```sh
    python core/elysia_server.py
    ```
3.  Press "Play" in the Unity Editor.
4.  To switch TTS voice/model settings, update `Backend/core/config.py`. Changes to the active preset are picked up on the next TTS request without restarting the Elysia backend.
5.  For best GPT-SoVITS results, use reference audio clips in the 3-10 second range. The helper script `Backend/task/audit_reference_audio.py` can be used to rank and shortlist good candidates.

## Deployment Blueprint

If you want to move this project toward a public, production-minded self-hosted setup, see [docs/deployment-blueprint.md](docs/deployment-blueprint.md).

> **Status:** this section describes the target architecture and is a plan, not the current setup. The main project is not containerized yet; the blueprint is being implemented in phases.

The recommended low-cost deployment shape is:

- Raspberry Pi as the public edge and website host
- GPU PC as the private inference worker for `faster-whisper` and `GPT-SoVITS`
- Cloudflare Tunnel for free external access
- Nginx or Caddy on the Pi as the reverse proxy layer

The blueprint separates the system into a **public gateway** (auth, rate limiting, static hosting, relay) and a **private GPU worker** (inference), so the heavy models are never directly exposed. It also outlines the security, reliability, and observability minimums expected of a production-shaped deployment, and the phased rollout plan to get there.

## Vision

Project Elysia is a personal long-term project: to build a digital companion that feels genuinely alive to talk to. The engineering behind it - real-time streaming, low-latency orchestration, GPU inference, and clean service boundaries - is what makes that conversation feel natural rather than mechanical.

## Roadmap

The current version is a successful Minimum Viable Product. The next phase splits into two tracks.

**Product & Character**

-   [ ] **Expand Expression & Gesture Library:** Create a wider range of facial expressions and body gestures in Unity and map them in the controllers.
-   [ ] **Animation Intensity:** Refactor the animation controllers to use `float` parameters instead of `triggers`, allowing the LLM to control the *intensity* of expressions and gestures for more nuanced performances.
-   [ ] **Long-term:** Grow Elysia toward a genuinely believable, persistent companion character.

**Platform & Deployment**

-   [ ] **Configurable endpoint:** Replace the hardcoded `ws://localhost:8765` in the Unity client with a configurable, environment-aware WebSocket URL (supporting `wss://`).
-   [ ] **Containerization:** Package the backend with Docker / Docker Compose for reproducible setup (replacing the current Conda-style local environment).
-   [ ] **Service split:** Separate the public gateway from the private GPU inference worker, per the deployment blueprint.
-   [ ] **Public beta:** Expose the system through Cloudflare Tunnel with auth, rate limiting, and health checks.
-   [ ] **Observability:** Structured request logs, request IDs, and latency dashboards.
-   [ ] **(Experimental) MCP Integration:** Investigate migrating the communication layer to the Model Context Protocol (MCP) for deeper, stateful integration with the Unity client.

## License

Released under the [MIT License](LICENSE).
