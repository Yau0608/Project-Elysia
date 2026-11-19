# Latency Notes

Record of the latency investigation, what was measured, what was found, and what changed.
Date: 2026-11-14

---

## 1. Why this exists

End-to-end replies felt like 5-7 seconds, but there was no per-component measurement, so
it was impossible to tell which part was actually slow. The goal was observability first:
isolate the cost of each stage before changing any behaviour.

Constraints: no new hardware, no paid cloud API.

---

## 2. Where the numbers come from

Two different logs, in two different windows:

| Source | Line | File |
| --- | --- | --- |
| Python terminal | `[LATENCY] first_audio=... speech=... total=...` | `Backend/core/elysia_server.py` (`TurnTimer`) |
| Unity Console | `[LATENCY] mic_release->upload_sent=...` | `Frontend/Assets/Script/ConnectionManager.cs` |
| Unity Console | `[LATENCY] mic_release->stream_start=...` | `Frontend/Assets/Script/StreamingAudioPlayer.cs` |
| Unity Console | `[LATENCY] mic_release->first_sound=...` | `Frontend/Assets/Script/StreamingAudioPlayer.cs` |

The Python line does **not** include microphone recording, the upload, or playback start.
Only the Unity lines cover those.

---

## 3. What each number means

### Python line

```text
[LATENCY] first_audio=5.20s (stt=1.12 llm=2.44 tts_prep=0.01 tts_ttfb=1.64)  speech=5.45s  total=10.65s
```

| Field | Meaning |
| --- | --- |
| `stt` | Speech-to-text (faster-whisper) |
| `llm` | The blocking HTTP request to the LLM endpoint, start to full body received |
| `tts_prep` | Config reload + GPT-SoVITS weight setup, before any audio exists |
| `tts_ttfb` | First audio chunk requested to first audio chunk produced |
| `first_audio` | **The response delay.** Cumulative time from receiving the audio to the first words being ready |
| `speech` | Time to produce the remaining audio |
| `total` | Receiving the audio until the final chunk was sent |

### Unity lines

| Field | Meaning |
| --- | --- |
| `upload_sent` | Mic release to the audio message being sent (includes sample copy + encode) |
| `stream_start` | Mic release to the reply notification. This is when the **text** appears |
| `first_sound` | Mic release to the first audio sample reaching the output. This is when she is **audible** |

### The main trap

`speech` and `total` are **not latency**. They mostly describe how long she keeps talking.
A reply whose audio is 6 seconds long will report `speech=~6s` no matter how fast the system
is. Only `first_audio` (backend) and `first_sound` (Unity) describe waiting.

Also note the ordering in `send_streaming_tts()`: `tts_stream_start` is sent **before** any
audio is generated. So text, expression, and gesture all appear roughly one `tts_ttfb` earlier
than the voice.

---

## 4. Measured results

Real runs, warm and cold. `tts_prep` was not printed in the first two rows.

| Run | Turn | stt | llm | tts_prep | tts_ttfb | first_audio | Notes |
| --- | --- | --- | --- | --- | --- | --- | --- |
| A | 1 | 0.84 | 2.40 | - | 1.15 | 4.42 | warm |
| A | 2 | 1.02 | 1.73 | - | 1.02 | 5.42 | warm |
| B | 1 | 1.57 | 2.53 | **1.94** | 1.12 | 7.17 | backend just restarted, weights switched |
| B | 2 | 1.12 | 2.44 | 0.01 | 1.64 | 5.20 | warm |
| B | 3 | 1.07 | 2.28 | 0.01 | **6.02** | 9.37 | GPT-SoVITS restarted |
| C | 1 | 1.76 | 2.46 | **1.95** | 1.27 | 7.43 | backend just restarted, weights switched |

The four components now add up to `first_audio` exactly, which confirms the instrumentation
is complete.

---

## 5. What was found

### Finding 1: `tts_prep` spends ~2s on the first turn after a backend restart

`tts_prep` is around `1.94s` on the first turn and `0.01s` on every turn after. The evidence
is the log line that appears in exactly those turns:

```text
TTS INFO: switching_gpt=昔涟-e10.ckpt
TTS INFO: switching_sovits=昔涟_e10_s330.pth
```

Cause: on a fresh start, `TTSHandler.active_gpt_url` is `None`, so `_ensure_weights_loaded()`
fires HTTP requests to GPT-SoVITS to set the weights. This is a **one-time** cost per backend
restart, not a per-turn cost.

### Finding 2: `tts_ttfb` can spike to ~6s when GPT-SoVITS restarts

Turn 3 above shows `tts_ttfb=6.02s` with no `switching_*` lines, so the delay was on the
GPT-SoVITS side (model load / GPU warm-up), not in our code.

### Finding 3: `llm` is the largest steady component

`llm` sits at 1.7-2.5s consistently, and it is a single blocking request to a **remote relay**
(`OPENAI_COMPAT_BASE_URL` in `.env`). It cannot be improved by local engineering without
changing the endpoint. This is now the dominant per-turn cost.

### Finding 4: `stt` is 0.8-1.8s and acceptable

Not the bottleneck.

---

## 6. Expected steady state

After warm-up, a normal turn should look like:

```text
stt 1.1  +  llm 2.4  +  tts_prep 0.01  +  tts_ttfb 1.3   =   ~4.8s first_audio
```

Anything above that is a warm-up artefact or a slow LLM response.

---

## 7. Change applied

**Startup TTS pre-warm** in `Backend/core/elysia_server.py`.

`prewarm_tts()` calls `get_expected_output_sample_rate()` once at boot, so the weight switch
happens before the user speaks. Turn 1 should now show `tts_prep≈0.01s` instead of `~1.94s`.
The call is wrapped in `try/except` so a stopped GPT-SoVITS server cannot prevent startup.

Measured effect: not yet verified. Expected to remove ~1.9s from the first reply only.

---

## 8. Known gaps (not fixed)

- **The Unity numbers have never been captured.** `first_sound` is the metric that matches
  what a user feels, and it is still unverified. Until then, whether upload/playback adds
  meaningful time on top of the backend `first_audio` is unknown.
- **The LLM response is not streamed.** `send_prompt_and_wait_for_response()` is one blocking
  request, so the text cannot appear before the whole reply is finished. The earliest possible
  `stream_start` is therefore `stt + llm`.
- **A GPT-SoVITS-only restart can silently mismatch weights.** Our handler still thinks
  `active_gpt_url` matches, so it will not re-send weights, and GPT-SoVITS may serve a
  different voice than intended.
- **The ~6s `tts_ttfb` spike has no fix applied.** A warm-up synthesis request after the
  weight switch would help, but it is not implemented.
- **`sample_steps=16` and 44.1kHz mic capture** remain unchanged. Both are potential
  optimisations, neither has been measured as a problem.

---

## 9. How to reproduce

1. Start GPT-SoVITS (`api_v2`), then start `python Backend/core/elysia_server.py`.
2. Confirm `TTS pre-warm done in ...s` appears before `AI components ready!`.
3. Do one turn from Unity. Read `[LATENCY]` in the Python terminal and the three
   `mic_release->*` lines in the Unity Console.
4. Verify `stt + llm + tts_prep + tts_ttfb == first_audio`.
