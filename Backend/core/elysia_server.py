import asyncio
import websockets
import json
import base64 #We will use this for sending audio to unity
import time
from contextlib import contextmanager

# Import all tools that I build
from llm_handler import LLMHandler
from speech_recognition import SpeechRecognizer
from tts_handler import TTSHandler

# Initialize our components ONCE when the server starts
print("Initializing AI components...")
llm_handler = LLMHandler()
speech_recognizer = SpeechRecognizer()
tts_handler = TTSHandler()
print("AI components ready!")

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

    def report(self):
        total = time.perf_counter() - self._turn_started_at
        measured = sum(duration for _, duration in self._marks)
        stages = "  ".join(f"{name}={duration:.2f}s" for name, duration in self._marks)
        return f"[LATENCY] {stages}  |  unaccounted={total - measured:.2f}s  |  end_to_end={total:.2f}s"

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
        clean_commands=False,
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

async def handler(websocket):
    print("A client connected! (Unity)")
    try:
        # The server will not loop forever, waiting for messages from Unity
        async for message in websocket:
            # The message from Unity will now be a JSON string.
            data = json.loads(message)
            event_type = data.get("event")
            if event_type == "audio_data":
                timer = TurnTimer()
                stream_tts = data.get("stream_tts", False)
                full_audio_data = data.get("data", "")
                truncated_audio_data = full_audio_data[:80]

                print(f"Received audio_data event from Unity. Data begins with: {truncated_audio_data}...")
                with timer.stage("decode"):
                    audio_bytes = base64.b64decode(full_audio_data)

                # 1. Speech-to_Text (using our new recipe)
                with timer.stage("stt"):
                    transcribed_text = speech_recognizer.transcribe_audio_data(audio_bytes)
                print(f"Transcription: {transcribed_text}")
                # 2. LLM processing
                print("Sending text to LLM...")
                with timer.stage("llm"):
                    responses_json_string = llm_handler.send_prompt_and_wait_for_response(transcribed_text)
                with timer.stage("parse"):
                    dialogue, expression, gesture, internal_thought_in_character = llm_handler.process_command_from_responses(responses_json_string)

                if stream_tts:
                    print("Generating streaming audio...")
                    await send_streaming_tts(
                        websocket,
                        dialogue,
                        expression,
                        gesture,
                        internal_thought_in_character,
                        timer
                    )
                else:
                    print("Generating audio...")
                    with timer.stage("tts"):
                        audio_data = tts_handler.text_to_speech(
                            dialogue,
                            play_audio=False,
                            clean_commands=False,
                            return_audio_data=True
                        )

                    if audio_data is None:
                        print("TTS failed. Sending response to Unity without audio.")
                        audio_data_base64 = ""
                    else:
                        audio_data_base64 = base64.b64encode(audio_data).decode('utf-8')

                    with timer.stage("reply"):
                        response_for_unity = {
                            "dialogue": dialogue,
                            "expression": expression,
                            "gesture": gesture,
                            "internal_thought_in_character": internal_thought_in_character,
                            "audio_base64": audio_data_base64
                        }
                        await websocket.send(json.dumps(response_for_unity))

                print("Sent complete response to Unity.")
                print(timer.report())
    
    except websockets.exceptions.ConnectionClosed as exc:
        print(
            "Client disconnected "
            f"(code={getattr(exc, 'code', 'unknown')}, reason={getattr(exc, 'reason', '')!r})"
        )

async def main():
    async with websockets.serve(handler, "0.0.0.0", 8765):
        print("Project Elysia WebSocket server started at ws://0.0.0.0:8765")
        await asyncio.Future()

if __name__ == "__main__":
    asyncio.run(main())
