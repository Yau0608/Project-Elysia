import asyncio
import base64
from contextlib import asynccontextmanager, contextmanager
import hmac
from http import HTTPStatus
import json
import time
from types import SimpleNamespace
from urllib.parse import parse_qs, urlsplit
import uuid
import websockets

try:
    from websockets.datastructures import Headers as WsHeaders
    from websockets.http11 import Response as WsResponse
except Exception:  # pragma: no cover - fallback when websockets is mocked in unit tests
    WsHeaders = None
    WsResponse = None

from config import (
    ELYSIA_AUTH_TOKEN,
    ELYSIA_HOST,
    ELYSIA_MAX_AUDIO_SECONDS,
    ELYSIA_MAX_CONCURRENT_TURNS,
    ELYSIA_MAX_QUEUE_SIZE,
    ELYSIA_PORT,
    ELYSIA_WS_MAX_SIZE_MB,
)

# Import all tools that I build
from llm_handler import LLMHandler
from speech_recognition import SpeechRecognizer
from tts_handler import TTSHandler

WS_MAX_MESSAGE_SIZE = ELYSIA_WS_MAX_SIZE_MB * 1024 * 1024  # default 16 MiB
AUTH_TOKEN = ELYSIA_AUTH_TOKEN
MAX_AUDIO_SECONDS = ELYSIA_MAX_AUDIO_SECONDS


class ServerBusyError(Exception):
    """Raised when the inference queue is already full."""


class TurnQueueGuard:
    """Bounds concurrent GPU inference turns and caps waiting queue depth."""

    def __init__(self, max_concurrent=1, max_queue=3):
        self.max_concurrent = max(1, int(max_concurrent))
        self.max_queue = max(0, int(max_queue))
        self.active_turns = 0
        self.queued_turns = 0
        self._semaphore = None
        self._semaphore_loop = None

    def _get_semaphore(self):
        loop = asyncio.get_running_loop()
        if self._semaphore is None or self._semaphore_loop is not loop:
            self._semaphore = asyncio.Semaphore(self.max_concurrent)
            self._semaphore_loop = loop
        return self._semaphore

    @asynccontextmanager
    async def slot(self):
        if self.active_turns + self.queued_turns >= self.max_concurrent + self.max_queue:
            raise ServerBusyError("Inference queue is full")

        sem = self._get_semaphore()
        self.queued_turns += 1
        try:
            await sem.acquire()
        except BaseException:
            self.queued_turns = max(0, self.queued_turns - 1)
            raise

        self.queued_turns = max(0, self.queued_turns - 1)
        self.active_turns += 1
        try:
            yield
        finally:
            self.active_turns = max(0, self.active_turns - 1)
            sem.release()


# Initialize our components ONCE when the server starts
print("Initializing AI components...")
llm_handler = LLMHandler()
speech_recognizer = SpeechRecognizer()
tts_handler = TTSHandler()
background_tasks = set()
turn_queue = TurnQueueGuard(
    max_concurrent=ELYSIA_MAX_CONCURRENT_TURNS,
    max_queue=ELYSIA_MAX_QUEUE_SIZE,
)
active_connections = 0
print("AI components ready!")


def _new_request_id():
    return f"req_{uuid.uuid4().hex[:8]}"


def _make_json_http_response(status, payload):
    status_enum = HTTPStatus(status)
    body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    header_pairs = [
        ("Content-Type", "application/json; charset=utf-8"),
        ("Content-Length", str(len(body))),
        ("Cache-Control", "no-store"),
    ]
    if WsResponse is not None and WsHeaders is not None:
        return WsResponse(status_enum.value, status_enum.phrase, WsHeaders(header_pairs), body)
    return SimpleNamespace(
        status_code=status_enum.value,
        reason_phrase=status_enum.phrase,
        headers=dict(header_pairs),
        body=body,
    )


def _extract_request_token(request):
    headers = getattr(request, "headers", None) or {}
    auth_header = ""
    if hasattr(headers, "get"):
        auth_header = headers.get("Authorization") or headers.get("authorization") or ""
    if auth_header:
        parts = auth_header.strip().split(" ", 1)
        if len(parts) == 2 and parts[0].lower() == "bearer":
            return parts[1].strip()

    parsed = urlsplit(getattr(request, "path", "") or "")
    query_tokens = parse_qs(parsed.query).get("token")
    if query_tokens:
        return str(query_tokens[0]).strip()
    return ""


def process_request(connection, request):
    """
    HTTP pre-handshake hook for websockets 14+/16+:
    - Serves GET /health and GET /ready for Docker / Nginx / Cloudflare probes.
    - Enforces AUTH_TOKEN (Bearer header or ?token=) before upgrading WebSocket connections.
    """
    parsed = urlsplit(getattr(request, "path", "") or "")
    route = parsed.path.rstrip("/") or "/"

    if route == "/health":
        return _make_json_http_response(
            HTTPStatus.OK,
            {
                "status": "ok",
                "active_connections": active_connections,
                "active_turns": turn_queue.active_turns,
                "queued_turns": turn_queue.queued_turns,
                "auth_enabled": bool(AUTH_TOKEN),
            },
        )

    if route == "/ready":
        ready = (
            llm_handler is not None
            and speech_recognizer is not None
            and tts_handler is not None
        )
        return _make_json_http_response(
            HTTPStatus.OK if ready else HTTPStatus.SERVICE_UNAVAILABLE,
            {"status": "ready" if ready else "not_ready"},
        )

    if AUTH_TOKEN:
        provided = _extract_request_token(request)
        if not provided or not hmac.compare_digest(provided, AUTH_TOKEN):
            print(f"[AUTH] Rejected unauthorized WebSocket handshake on {route}")
            return _make_json_http_response(
                HTTPStatus.UNAUTHORIZED,
                {"error": "unauthorized", "message": "Missing or invalid auth token"},
            )

    return None


async def _send_server_error(websocket, code, message, request_id=None):
    payload = {
        "event": "server_error",
        "code": code,
        "message": message,
    }
    if request_id:
        payload["request_id"] = request_id
    await websocket.send(json.dumps(payload, ensure_ascii=False))


async def _run_background_distill(user_id, character_id):
    try:
        await asyncio.to_thread(
            llm_handler.distill_memory_if_needed,
            user_id=user_id,
            character_id=character_id,
        )
    except Exception as exc:
        print(f"[MEMORY] Background distillation error: {exc}")


def _schedule_background_distill(user_id, character_id):
    task = asyncio.create_task(_run_background_distill(user_id, character_id))
    background_tasks.add(task)
    task.add_done_callback(background_tasks.discard)

class TurnTimer:
    """
    Collects the duration of each stage of a single request so latency can be attributed.

    Every mark is opened and closed in sequence, never nested, so the sum of all
    stages plus `unaccounted` equals the end-to-end time of the turn.
    """

    def __init__(self):
        self._turn_started_at = time.perf_counter()
        self._marks = []
        self._open_marks = {}

    def begin(self, name):
        self._open_marks[name] = time.perf_counter()

    def end(self, name):
        started_at = self._open_marks.pop(name, None)
        if started_at is not None:
            self._marks.append((name, time.perf_counter() - started_at))

    @contextmanager
    def stage(self, name):
        self.begin(name)
        try:
            yield
        finally:
            self.end(name)

    def report(self, request_id=None):
        total = time.perf_counter() - self._turn_started_at
        measured = sum(duration for _, duration in self._marks)
        stages = "  ".join(f"{name}={duration:.2f}s" for name, duration in self._marks)
        prefix = f"[{request_id}] " if request_id else ""
        return f"{prefix}[LATENCY] {stages}  |  unaccounted={total - measured:.2f}s  |  end_to_end={total:.2f}s"

async def send_streaming_tts(
    websocket,
    dialogue,
    expression,
    gesture,
    internal_thought_in_character,
    timer
):
    # Isolates the config reload / weight check that happens before any audio is produced.
    timer.begin("tts_prep")
    sample_rate = tts_handler.get_expected_output_sample_rate()
    timer.end("tts_prep")

    await websocket.send(json.dumps({
        "event": "tts_stream_start",
        "dialogue": dialogue,
        "expression": expression,
        "gesture": gesture,
        "internal_thought_in_character": internal_thought_in_character,
        "sample_rate": sample_rate,
        "channels": 1,
        "sample_width": 2,
        "audio_format": "pcm_s16le",
    }))

    chunk_count = 0
    # tts_ttfb covers "request sent -> first audio chunk produced", which includes the
    # lazy config reload inside text_to_speech_stream. tts_stream covers the rest of the audio.
    timer.begin("tts_ttfb")
    for chunk in tts_handler.text_to_speech_stream(
        dialogue,
        media_type="raw"
    ):
        if chunk_count == 0:
            timer.end("tts_ttfb")
            timer.begin("tts_stream")
        await websocket.send(json.dumps({
            "event": "tts_stream_chunk",
            "seq": chunk_count,
            "audio_chunk_base64": base64.b64encode(chunk).decode('utf-8'),
        }))
        chunk_count += 1

    # Safe no-ops if the stream already closed these marks, or never produced a chunk.
    timer.end("tts_ttfb")
    timer.end("tts_stream")

    await websocket.send(json.dumps({
        "event": "tts_stream_end",
        "dialogue": dialogue,
        "expression": expression,
        "gesture": gesture,
        "internal_thought_in_character": internal_thought_in_character,
        "chunk_count": chunk_count,
    }))

async def process_user_turn(
    websocket,
    user_text,
    stream_tts,
    timer,
    user_id=None,
    character_id=None,
    tts_enabled=True,
    request_id=None,
):
    tag = f"[{request_id}] " if request_id else ""
    print(f"{tag}Sending text to LLM...")
    with timer.stage("llm"):
        responses_json_string = await asyncio.to_thread(
            llm_handler.send_prompt_and_wait_for_response,
            user_text,
            user_id=user_id,
            character_id=character_id,
        )
    with timer.stage("parse"):
        dialogue, expression, gesture, internal_thought_in_character, is_valid = llm_handler.parse_response(
            responses_json_string
        )

    if not tts_enabled:
        with timer.stage("reply"):
            await websocket.send(json.dumps({
                "dialogue": dialogue,
                "expression": expression,
                "gesture": gesture,
                "internal_thought_in_character": internal_thought_in_character,
                "audio_base64": "",
            }))
    elif stream_tts:
        print(f"{tag}Generating streaming audio...")
        await send_streaming_tts(
            websocket,
            dialogue,
            expression,
            gesture,
            internal_thought_in_character,
            timer,
        )
    else:
        print(f"{tag}Generating audio...")
        with timer.stage("tts"):
            audio_data = await asyncio.to_thread(
                tts_handler.text_to_speech,
                dialogue,
                play_audio=False,
                return_audio_data=True,
            )

        if audio_data is None:
            print(f"{tag}TTS failed. Sending response to Unity without audio.")
            audio_data_base64 = ""
        else:
            audio_data_base64 = base64.b64encode(audio_data).decode('utf-8')

        with timer.stage("reply"):
            response_for_unity = {
                "dialogue": dialogue,
                "expression": expression,
                "gesture": gesture,
                "internal_thought_in_character": internal_thought_in_character,
                "audio_base64": audio_data_base64,
            }
            await websocket.send(json.dumps(response_for_unity))

    print(f"{tag}Sent complete response to client.")
    print(timer.report(request_id=request_id))

    if is_valid and user_text.strip():
        llm_handler.record_turn(
            user_prompt=user_text,
            dialogue=dialogue,
            expression=expression,
            gesture=gesture,
            internal_thought=internal_thought_in_character,
            user_id=user_id,
            character_id=character_id,
        )
        _schedule_background_distill(user_id, character_id)


async def handler(websocket):
    global active_connections
    active_connections += 1
    print(f"A client connected! (active_connections={active_connections})")
    try:
        async for message in websocket:
            try:
                data = json.loads(message)
            except (json.JSONDecodeError, TypeError):
                await _send_server_error(websocket, "invalid_json", "Invalid JSON payload.")
                continue

            if not isinstance(data, dict):
                await _send_server_error(websocket, "invalid_json", "Message must be a JSON object.")
                continue

            event_type = data.get("event")
            user_id = data.get("user_id")
            character_id = data.get("character_id")

            if event_type == "audio_data":
                request_id = _new_request_id()
                timer = TurnTimer()
                stream_tts = data.get("stream_tts", False)
                tts_enabled = data.get("tts_enabled", True)
                full_audio_data = data.get("data", "") or ""
                sample_rate = data.get("sample_rate", 44100)
                channels = data.get("channels", 1)

                print(
                    f"[{request_id}] Received audio_data "
                    f"(base64_len={len(full_audio_data)}, sample_rate={sample_rate}, "
                    f"channels={channels}, tts_enabled={tts_enabled})"
                )
                try:
                    with timer.stage("decode"):
                        audio_bytes = base64.b64decode(full_audio_data) if full_audio_data else b""
                except (ValueError, TypeError):
                    await _send_server_error(websocket, "invalid_audio", "音訊格式錯誤", request_id=request_id)
                    continue

                if not audio_bytes:
                    print(f"[{request_id}] [STT] Received empty audio payload; skipping LLM turn.")
                    await websocket.send(json.dumps({
                        "event": "empty_transcript",
                        "reason": "empty_audio",
                    }))
                    continue

                try:
                    async with turn_queue.slot():
                        with timer.stage("stt"):
                            transcribed_text = await asyncio.to_thread(
                                speech_recognizer.transcribe_audio_data,
                                audio_bytes,
                                sample_rate=sample_rate,
                                channels=channels,
                                max_duration_seconds=MAX_AUDIO_SECONDS,
                            )
                        print(f"[{request_id}] Transcription: {transcribed_text}")

                        if not (transcribed_text or "").strip():
                            print(f"[{request_id}] [STT] Empty transcription (no speech detected); skipping LLM turn.")
                            print(timer.report(request_id=request_id))
                            await websocket.send(json.dumps({
                                "event": "empty_transcript",
                                "reason": "no_speech",
                            }))
                            continue

                        await websocket.send(json.dumps({
                            "event": "user_transcript",
                            "text": transcribed_text,
                        }))

                        await process_user_turn(
                            websocket=websocket,
                            user_text=transcribed_text,
                            stream_tts=stream_tts,
                            timer=timer,
                            user_id=user_id,
                            character_id=character_id,
                            tts_enabled=tts_enabled,
                            request_id=request_id,
                        )
                except ServerBusyError:
                    print(f"[{request_id}] Rejected audio_data: server busy (active={turn_queue.active_turns}, queued={turn_queue.queued_turns})")
                    await _send_server_error(
                        websocket,
                        "server_busy",
                        "目前忙碌中，請稍候再試",
                        request_id=request_id,
                    )
                except ValueError as exc:
                    print(f"[{request_id}] Rejected audio_data: {exc}")
                    await _send_server_error(
                        websocket,
                        "audio_too_long",
                        "錄音超過長度上限，請縮短後再試",
                        request_id=request_id,
                    )
                except Exception as exc:
                    print(f"[{request_id}] Unexpected error handling audio_data: {exc}")
                    await _send_server_error(
                        websocket,
                        "internal_error",
                        "伺服器處理語音時發生錯誤，請稍後再試",
                        request_id=request_id,
                    )

            elif event_type == "text_data":
                request_id = _new_request_id()
                timer = TurnTimer()
                user_text = str(data.get("text", "")).strip()
                if not user_text:
                    continue
                stream_tts = data.get("stream_tts", False)
                tts_enabled = data.get("tts_enabled", True)
                print(f"[{request_id}] Received text_data: {user_text}")

                try:
                    async with turn_queue.slot():
                        await process_user_turn(
                            websocket=websocket,
                            user_text=user_text,
                            stream_tts=stream_tts,
                            timer=timer,
                            user_id=user_id,
                            character_id=character_id,
                            tts_enabled=tts_enabled,
                            request_id=request_id,
                        )
                except ServerBusyError:
                    print(f"[{request_id}] Rejected text_data: server busy (active={turn_queue.active_turns}, queued={turn_queue.queued_turns})")
                    await _send_server_error(
                        websocket,
                        "server_busy",
                        "目前忙碌中，請稍候再試",
                        request_id=request_id,
                    )
                except Exception as exc:
                    print(f"[{request_id}] Unexpected error handling text_data: {exc}")
                    await _send_server_error(
                        websocket,
                        "internal_error",
                        "伺服器處理訊息時發生錯誤，請稍後再試",
                        request_id=request_id,
                    )

            elif event_type == "get_history":
                raw_limit = data.get("limit", 20)
                try:
                    limit = max(1, min(100, int(raw_limit)))
                except (TypeError, ValueError):
                    limit = 20
                messages = llm_handler.get_recent_history(
                    user_id=user_id,
                    character_id=character_id,
                    limit=limit,
                )
                await websocket.send(json.dumps({
                    "event": "chat_history",
                    "messages": messages,
                }))

    except websockets.exceptions.ConnectionClosed as exc:
        print(
            "Client disconnected "
            f"(code={getattr(exc, 'code', 'unknown')}, reason={getattr(exc, 'reason', '')!r})"
        )
    finally:
        active_connections = max(0, active_connections - 1)


async def main():
    auth_mode = "ENABLED" if AUTH_TOKEN else "DISABLED (local dev)"
    async with websockets.serve(
        handler,
        ELYSIA_HOST,
        ELYSIA_PORT,
        max_size=WS_MAX_MESSAGE_SIZE,
        process_request=process_request,
    ):
        print(
            f"Project Elysia WebSocket server started at ws://{ELYSIA_HOST}:{ELYSIA_PORT} "
            f"(max_size={WS_MAX_MESSAGE_SIZE} bytes, auth={auth_mode}, "
            f"max_concurrent={turn_queue.max_concurrent}, max_queue={turn_queue.max_queue})"
        )
        await asyncio.Future()

if __name__ == "__main__":
    asyncio.run(main())
