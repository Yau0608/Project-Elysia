import asyncio
import base64
import importlib
import json
import os
from pathlib import Path
import sys
import types
import unittest
from unittest.mock import AsyncMock, MagicMock, patch


CORE_DIR = Path(__file__).resolve().parents[1] / "core"
if str(CORE_DIR) not in sys.path:
    sys.path.insert(0, str(CORE_DIR))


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


def _import_server_with_mocks():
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


def _load_speech_recognition_module():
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


class TestProductionHealthAndAuth(unittest.TestCase):
    def test_health_and_ready_endpoints(self):
        server, _ = _import_server_with_mocks()
        server.AUTH_TOKEN = "super-secret-token"

        health_req = types.SimpleNamespace(path="/health", headers={})
        health_resp = server.process_request(None, health_req)
        self.assertIsNotNone(health_resp)
        self.assertEqual(health_resp.status_code, 200)
        body = json.loads(health_resp.body.decode("utf-8"))
        self.assertEqual(body["status"], "ok")
        self.assertTrue(body["auth_enabled"])

        ready_req = types.SimpleNamespace(path="/ready", headers={})
        ready_resp = server.process_request(None, ready_req)
        self.assertEqual(ready_resp.status_code, 200)

        server.tts_handler = None
        not_ready_resp = server.process_request(None, ready_req)
        self.assertEqual(not_ready_resp.status_code, 503)

    def test_auth_token_enforced_when_configured(self):
        server, _ = _import_server_with_mocks()
        server.AUTH_TOKEN = "elysia-door-key-123"

        # Missing token -> 401
        resp_missing = server.process_request(None, types.SimpleNamespace(path="/ws", headers={}))
        self.assertEqual(resp_missing.status_code, 401)

        # Wrong token -> 401
        resp_wrong = server.process_request(
            None,
            types.SimpleNamespace(path="/ws", headers={"Authorization": "Bearer wrong"}),
        )
        self.assertEqual(resp_wrong.status_code, 401)

        # Valid Bearer header -> None (allow upgrade)
        resp_header_ok = server.process_request(
            None,
            types.SimpleNamespace(path="/ws", headers={"Authorization": "Bearer elysia-door-key-123"}),
        )
        self.assertIsNone(resp_header_ok)

        # Valid query token (for browser WebSocket) -> None (allow upgrade)
        resp_query_ok = server.process_request(
            None,
            types.SimpleNamespace(path="/ws?token=elysia-door-key-123", headers={}),
        )
        self.assertIsNone(resp_query_ok)

    def test_auth_disabled_in_local_dev_allows_upgrade(self):
        server, _ = _import_server_with_mocks()
        server.AUTH_TOKEN = ""
        resp = server.process_request(None, types.SimpleNamespace(path="/", headers={}))
        self.assertIsNone(resp)


class TestProductionSafetyAndQueue(unittest.TestCase):
    def test_invalid_json_returns_server_error_without_closing_connection(self):
        server, _ = _import_server_with_mocks()
        server.llm_handler.get_recent_history.return_value = []
        ws = _FakeWebSocket([
            "{not valid json",
            json.dumps({"event": "get_history", "limit": 5}),
        ])
        asyncio.run(server.handler(ws))

        self.assertEqual(len(ws.sent), 2)
        self.assertEqual(ws.sent[0]["event"], "server_error")
        self.assertEqual(ws.sent[0]["code"], "invalid_json")
        self.assertEqual(ws.sent[1]["event"], "chat_history")

    def test_server_busy_when_queue_is_full(self):
        server, _ = _import_server_with_mocks()
        server.turn_queue = server.TurnQueueGuard(max_concurrent=1, max_queue=0)

        started = asyncio.Event()
        release = asyncio.Event()

        async def slow_turn(**kwargs):
            started.set()
            await release.wait()

        async def scenario():
            ws1 = _FakeWebSocket([json.dumps({"event": "text_data", "text": "first"})])
            ws2 = _FakeWebSocket([json.dumps({"event": "text_data", "text": "second"})])

            with patch.object(server, "process_user_turn", side_effect=slow_turn):
                t1 = asyncio.create_task(server.handler(ws1))
                await started.wait()
                await server.handler(ws2)
                release.set()
                await t1

            return ws2.sent

        ws2_sent = asyncio.run(scenario())
        self.assertEqual(len(ws2_sent), 1)
        self.assertEqual(ws2_sent[0]["event"], "server_error")
        self.assertEqual(ws2_sent[0]["code"], "server_busy")
        self.assertIn("request_id", ws2_sent[0])

    def test_audio_too_long_rejected_cleanly(self):
        sr_mod = _load_speech_recognition_module()
        recognizer = sr_mod.SpeechRecognizer.__new__(sr_mod.SpeechRecognizer)
        recognizer.transcribe_file = MagicMock(return_value="should not run")

        # 2.0 seconds at 16000Hz mono 16-bit PCM = 64000 bytes
        pcm_2s = b"\x00\x00" * 32000
        with self.assertRaises(ValueError):
            recognizer.transcribe_audio_data(pcm_2s, sample_rate=16000, channels=1, max_duration_seconds=1.0)
        recognizer.transcribe_file.assert_not_called()

    def test_isolated_temp_wav_files_created_and_cleaned_up(self):
        sr_mod = _load_speech_recognition_module()
        recognizer = sr_mod.SpeechRecognizer.__new__(sr_mod.SpeechRecognizer)
        seen_paths = []

        def fake_transcribe(path, write_latest_file=True):
            self.assertTrue(os.path.exists(path))
            seen_paths.append(path)
            return "ok"

        recognizer.transcribe_file = fake_transcribe
        pcm = b"\x01\x02" * 1600

        recognizer.transcribe_audio_data(pcm, sample_rate=16000, channels=1)
        recognizer.transcribe_audio_data(pcm, sample_rate=16000, channels=1)

        self.assertEqual(len(seen_paths), 2)
        self.assertNotEqual(seen_paths[0], seen_paths[1])
        for p in seen_paths:
            self.assertFalse(os.path.exists(p), f"Temp WAV was not cleaned up: {p}")


if __name__ == "__main__":
    unittest.main()
