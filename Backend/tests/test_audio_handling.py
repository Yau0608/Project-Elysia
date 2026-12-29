import asyncio
import base64
import importlib
import json
import os
from pathlib import Path
import sys
import tempfile
import types
import unittest
from unittest.mock import AsyncMock, MagicMock, patch
import wave


CORE_DIR = Path(__file__).resolve().parents[1] / "core"
if str(CORE_DIR) not in sys.path:
    sys.path.insert(0, str(CORE_DIR))


def _load_speech_recognition_module():
    """Import speech_recognition with optional heavy deps mocked if needed."""
    stub_modules = {}
    for mod_name in ("faster_whisper", "pyaudio", "keyboard", "pyperclip"):
        if mod_name not in sys.modules:
            stub = types.ModuleType(mod_name)
            if mod_name == "faster_whisper":
                stub.WhisperModel = MagicMock()
            stub_modules[mod_name] = stub

    with patch.dict(sys.modules, stub_modules):
        if "speech_recognition" in sys.modules:
            return importlib.reload(sys.modules["speech_recognition"])
        return importlib.import_module("speech_recognition")


class TestSpeechRecognizerAudioData(unittest.TestCase):
    def test_empty_audio_returns_empty_without_transcribing(self):
        sr_mod = _load_speech_recognition_module()
        recognizer = sr_mod.SpeechRecognizer.__new__(sr_mod.SpeechRecognizer)
        recognizer.transcribe_file = MagicMock(return_value="should not run")

        result = recognizer.transcribe_audio_data(b"", sample_rate=16000, channels=1)

        self.assertEqual(result, "")
        recognizer.transcribe_file.assert_not_called()

    def test_dynamic_sample_rate_and_channels_written_to_wav(self):
        sr_mod = _load_speech_recognition_module()
        recognizer = sr_mod.SpeechRecognizer.__new__(sr_mod.SpeechRecognizer)
        captured = {}

        def fake_transcribe(path, write_latest_file=True):
            with wave.open(path, "rb") as wf:
                captured["framerate"] = wf.getframerate()
                captured["channels"] = wf.getnchannels()
                captured["sampwidth"] = wf.getsampwidth()
                captured["nframes"] = wf.getnframes()
            captured["write_latest_file"] = write_latest_file
            return "你好"

        recognizer.transcribe_file = fake_transcribe

        # 0.5 seconds of 16kHz mono 16-bit PCM = 8000 samples * 2 bytes = 16000 bytes
        pcm_bytes = b"\x00\x00" * 8000
        old_cwd = os.getcwd()
        with tempfile.TemporaryDirectory() as tmpdir:
            os.chdir(tmpdir)
            try:
                text = recognizer.transcribe_audio_data(pcm_bytes, sample_rate=16000, channels=1)
            finally:
                os.chdir(old_cwd)

        self.assertEqual(text, "你好")
        self.assertEqual(captured, {
            "framerate": 16000,
            "channels": 1,
            "sampwidth": 2,
            "nframes": 8000,
            "write_latest_file": False,
        })

    def test_invalid_sample_rate_falls_back_to_44100(self):
        sr_mod = _load_speech_recognition_module()
        recognizer = sr_mod.SpeechRecognizer.__new__(sr_mod.SpeechRecognizer)
        captured = {}

        def fake_transcribe(path, write_latest_file=True):
            with wave.open(path, "rb") as wf:
                captured["framerate"] = wf.getframerate()
                captured["channels"] = wf.getnchannels()
            return "ok"

        recognizer.transcribe_file = fake_transcribe
        old_cwd = os.getcwd()
        with tempfile.TemporaryDirectory() as tmpdir:
            os.chdir(tmpdir)
            try:
                recognizer.transcribe_audio_data(b"\x01\x02" * 100, sample_rate=-1, channels=0)
            finally:
                os.chdir(old_cwd)

        self.assertEqual(captured["framerate"], 44100)
        self.assertEqual(captured["channels"], 1)


class _FakeWebSocket:
    def __init__(self, messages):
        self._messages = list(messages)
        self.sent = []

    def __aiter__(self):
        return self

    async def __anext__(self):
        if not self._messages:
            raise StopAsyncIteration
        return self._messages.pop(0)

    async def send(self, payload):
        self.sent.append(json.loads(payload))


class TestElysiaServerAudioHandling(unittest.TestCase):
    def _import_server_with_mocks(self):
        fake_llm_mod = types.ModuleType("llm_handler")
        fake_llm_mod.LLMHandler = MagicMock(return_value=MagicMock())

        fake_sr_mod = types.ModuleType("speech_recognition")
        fake_sr_instance = MagicMock()
        fake_sr_mod.SpeechRecognizer = MagicMock(return_value=fake_sr_instance)

        fake_tts_mod = types.ModuleType("tts_handler")
        fake_tts_mod.TTSHandler = MagicMock(return_value=MagicMock())

        fake_ws_mod = types.ModuleType("websockets")
        fake_ws_mod.exceptions = types.SimpleNamespace(ConnectionClosed=Exception)
        fake_ws_mod.serve = MagicMock()

        patched = {
            "llm_handler": fake_llm_mod,
            "speech_recognition": fake_sr_mod,
            "tts_handler": fake_tts_mod,
            "websockets": fake_ws_mod,
        }
        with patch.dict(sys.modules, patched):
            sys.modules.pop("elysia_server", None)
            server = importlib.import_module("elysia_server")
        return server, fake_sr_instance

    def test_ws_max_message_size_is_at_least_16_mib(self):
        server, _ = self._import_server_with_mocks()
        self.assertGreaterEqual(server.WS_MAX_MESSAGE_SIZE, 16 * 1024 * 1024)

    def test_empty_audio_payload_sends_empty_transcript_and_skips_llm(self):
        server, fake_sr = self._import_server_with_mocks()
        ws = _FakeWebSocket([
            json.dumps({"event": "audio_data", "data": "", "sample_rate": 16000, "channels": 1})
        ])
        with patch.object(server, "process_user_turn", new=AsyncMock()) as mock_turn:
            asyncio.run(server.handler(ws))

        mock_turn.assert_not_awaited()
        fake_sr.transcribe_audio_data.assert_not_called()
        self.assertEqual(ws.sent, [{"event": "empty_transcript", "reason": "empty_audio"}])

    def test_empty_transcription_skips_llm_and_sends_empty_transcript(self):
        server, fake_sr = self._import_server_with_mocks()
        fake_sr.transcribe_audio_data.return_value = "   "
        pcm_b64 = base64.b64encode(b"\x00\x00" * 320).decode("ascii")
        ws = _FakeWebSocket([
            json.dumps({
                "event": "audio_data",
                "data": pcm_b64,
                "sample_rate": 16000,
                "channels": 1,
                "stream_tts": True,
            })
        ])
        with patch.object(server, "process_user_turn", new=AsyncMock()) as mock_turn:
            asyncio.run(server.handler(ws))

        fake_sr.transcribe_audio_data.assert_called_once_with(
            b"\x00\x00" * 320,
            sample_rate=16000,
            channels=1,
            max_duration_seconds=server.MAX_AUDIO_SECONDS,
        )
        mock_turn.assert_not_awaited()
        self.assertEqual(ws.sent, [{"event": "empty_transcript", "reason": "no_speech"}])

    def test_valid_transcription_forwards_to_process_user_turn(self):
        server, fake_sr = self._import_server_with_mocks()
        fake_sr.transcribe_audio_data.return_value = "哈囉昔漣"
        pcm_b64 = base64.b64encode(b"\x01\x02" * 160).decode("ascii")
        ws = _FakeWebSocket([
            json.dumps({
                "event": "audio_data",
                "data": pcm_b64,
                "sample_rate": 16000,
                "channels": 1,
                "stream_tts": True,
            })
        ])
        with patch.object(server, "process_user_turn", new=AsyncMock()) as mock_turn:
            asyncio.run(server.handler(ws))

        mock_turn.assert_awaited_once()
        kwargs = mock_turn.call_args.kwargs
        self.assertEqual(kwargs["user_text"], "哈囉昔漣")
        self.assertTrue(kwargs["stream_tts"])
        self.assertEqual(ws.sent, [{"event": "user_transcript", "text": "哈囉昔漣"}])

    def test_get_history_returns_recent_messages(self):
        server, _ = self._import_server_with_mocks()
        server.llm_handler.get_recent_history.return_value = [
            {"role": "user", "text": "嗨", "timestamp": "2026-12-16T15:00:00+08:00"},
            {"role": "assistant", "text": "嗨呀♪", "timestamp": "2026-12-16T15:00:02+08:00"},
        ]
        ws = _FakeWebSocket([
            json.dumps({"event": "get_history", "limit": 10, "user_id": "u1", "character_id": "cyrene"})
        ])
        asyncio.run(server.handler(ws))

        server.llm_handler.get_recent_history.assert_called_once_with(
            user_id="u1",
            character_id="cyrene",
            limit=10,
        )
        self.assertEqual(len(ws.sent), 1)
        self.assertEqual(ws.sent[0]["event"], "chat_history")
        self.assertEqual(len(ws.sent[0]["messages"]), 2)
        self.assertEqual(ws.sent[0]["messages"][1]["text"], "嗨呀♪")

    def test_audio_data_respects_global_tts_enabled_flag(self):
        server, fake_sr = self._import_server_with_mocks()
        fake_sr.transcribe_audio_data.return_value = "小聲一點"
        pcm_b64 = base64.b64encode(b"\x01\x02" * 160).decode("ascii")
        ws = _FakeWebSocket([
            json.dumps({
                "event": "audio_data",
                "data": pcm_b64,
                "sample_rate": 16000,
                "channels": 1,
                "stream_tts": False,
                "tts_enabled": False,
            })
        ])
        with patch.object(server, "process_user_turn", new=AsyncMock()) as mock_turn:
            asyncio.run(server.handler(ws))

        mock_turn.assert_awaited_once()
        self.assertFalse(mock_turn.call_args.kwargs["tts_enabled"])
        self.assertFalse(mock_turn.call_args.kwargs["stream_tts"])


if __name__ == "__main__":
    unittest.main()
