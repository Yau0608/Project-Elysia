import json
from datetime import datetime, timedelta, timezone
from pathlib import Path
import sys
import tempfile
import threading
import time
import unittest
from unittest.mock import patch


CORE_DIR = Path(__file__).resolve().parents[1] / "core"
if str(CORE_DIR) not in sys.path:
    sys.path.insert(0, str(CORE_DIR))

from llm_handler import LLMHandler  # noqa: E402
from memory_manager import MemoryManager, compute_familiarity  # noqa: E402
from memory_store import JsonMemoryStore, sanitize_identifier  # noqa: E402


class TestMemoryStore(unittest.TestCase):
    def test_sanitize_identifier_blocks_traversal(self):
        self.assertEqual(sanitize_identifier("../../etc/passwd"), "etc_passwd")
        self.assertEqual(sanitize_identifier(".."), "default")
        self.assertEqual(sanitize_identifier("yau_01"), "yau_01")

    def test_multi_user_and_character_isolation(self):
        with tempfile.TemporaryDirectory() as tmpdir:
            store = JsonMemoryStore(base_dir=tmpdir)
            rec_a = store.load("alice", "cyrene")
            rec_a["user_facts"].append("Alice likes tea")
            store.save("alice", "cyrene", rec_a)

            rec_b = store.load("bob", "cyrene")
            rec_c = store.load("alice", "sparkle")

            self.assertEqual(rec_b["user_facts"], [])
            self.assertEqual(rec_c["user_facts"], [])
            self.assertEqual(store.load("alice", "cyrene")["user_facts"], ["Alice likes tea"])

            store.reset("alice", "cyrene")
            self.assertEqual(store.load("alice", "cyrene")["user_facts"], [])

    def test_corrupted_json_recovers_safely(self):
        with tempfile.TemporaryDirectory() as tmpdir:
            store = JsonMemoryStore(base_dir=tmpdir)
            path = store.get_file_path("u1", "cyrene")
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text("{not valid json", encoding="utf-8")

            rec = store.load("u1", "cyrene")
            self.assertEqual(rec["state"]["interaction_count"], 0)
            self.assertEqual(rec["recent_turns"], [])


class TestMemoryManager(unittest.TestCase):
    def setUp(self):
        self.tmpdir = tempfile.TemporaryDirectory()
        self.store = JsonMemoryStore(base_dir=self.tmpdir.name)
        self.current_time = datetime(2026, 12, 9, 23, 30, tzinfo=timezone(timedelta(hours=8)))
        self.sample_card = {
            "角色名": "昔漣",
            "當前使用形態": "小昔漣",
            "性格": {"核心特質": ["溫柔", "輕盈可愛"]},
            "對話風格": {"總基調": "甜軟、輕靈、親近"},
        }

    def tearDown(self):
        self.tmpdir.cleanup()

    def test_familiarity_progression(self):
        self.assertEqual(compute_familiarity(1)[0], "stranger")
        self.assertEqual(compute_familiarity(6)[0], "acquaintance")
        self.assertEqual(compute_familiarity(20)[0], "close")
        self.assertEqual(compute_familiarity(35)[0], "intimate_companion")

    def test_prompt_context_strips_raw_json_noise_and_tracks_time(self):
        mgr = MemoryManager(
            store=self.store,
            window_turns=2,
            debug_log=False,
            now_fn=lambda: self.current_time,
        )
        mgr.record_turn(
            user_id="yau",
            character_id="cyrene",
            user_text="我养了一只叫 Mochi 的橘猫",
            dialogue="哇，叫 Mochi 嗎？聽起來軟呼呼的好可愛呀♪",
            expression="happy",
            gesture="SlightNod",
        )

        # Advance 3 hours later
        self.current_time = self.current_time + timedelta(hours=3)
        ctx = mgr.build_prompt_context("yau", "cyrene")
        section = ctx["memory_section"]

        self.assertIn("約 3 小時前", section)
        self.assertIn("初識階段", section)
        self.assertNotIn("schema_version", section)
        self.assertNotIn("user_id", section)
        self.assertEqual(len(ctx["history_messages"]), 2)
        self.assertEqual(ctx["history_messages"][0]["role"], "user")
        self.assertEqual(ctx["history_messages"][1]["role"], "assistant")
        assistant_payload = json.loads(ctx["history_messages"][1]["content"])
        self.assertIn("internal_thought_in_character", assistant_payload)
        self.assertEqual(assistant_payload["dialogue"], "哇，叫 Mochi 嗎？聽起來軟呼呼的好可愛呀♪")

        stored = self.store.load("yau", "cyrene")
        stored_assistant = stored["recent_turns"][1]
        self.assertEqual(stored_assistant["content"], "哇，叫 Mochi 嗎？聽起來軟呼呼的好可愛呀♪")
        self.assertNotIn("dialogue", stored_assistant)

    def test_sliding_window_distills_before_trimming(self):
        extracted_calls = []

        def fake_extractor(messages):
            extracted_calls.append(messages)
            return json.dumps(
                {
                    "new_user_facts": ["用户喜欢喝冰美式"],
                    "new_character_memories": [
                        {"memory": "他工作再忙也会抽空来跟我聊天，我想多偏心他一点。", "importance": 4}
                    ],
                    "mood_note": "被信任着，心情暖暖的",
                },
                ensure_ascii=False,
            )

        mgr = MemoryManager(
            store=self.store,
            llm_call_fn=fake_extractor,
            window_turns=2,
            distill_every_n_turns=2,
            debug_log=False,
            now_fn=lambda: self.current_time,
        )

        for i in range(4):
            self.current_time = self.current_time + timedelta(minutes=5)
            mgr.record_turn(
                user_id="yau",
                character_id="cyrene",
                user_text=f"第 {i + 1} 轮测试对话，我喜欢喝冰美式",
                dialogue=f"收到第 {i + 1} 轮啦♪",
            )
            mgr.distill_if_needed("yau", "cyrene", self.sample_card)

        record = self.store.load("yau", "cyrene")
        self.assertEqual(len(extracted_calls), 2)
        # Window is 2 turns = 4 messages; older turns were distilled then trimmed.
        self.assertEqual(len(record["recent_turns"]), 4)
        self.assertEqual(record["user_facts"], ["用户喜欢喝冰美式"])
        self.assertEqual(len(record["character_memories"]), 1)
        self.assertEqual(record["state"]["last_mood_note"], "被信任着，心情暖暖的")

    def test_concurrent_record_turn_not_lost_during_slow_distill(self):
        started = threading.Event()
        release = threading.Event()

        def slow_extractor(_messages):
            started.set()
            release.wait(timeout=3)
            return json.dumps(
                {
                    "new_user_facts": ["住在香港"],
                    "new_character_memories": [],
                    "mood_note": "轻松",
                },
                ensure_ascii=False,
            )

        mgr = MemoryManager(
            store=self.store,
            llm_call_fn=slow_extractor,
            window_turns=5,
            distill_every_n_turns=1,
            debug_log=False,
            now_fn=lambda: self.current_time,
        )

        mgr.record_turn("yau", "cyrene", "我住在香港", "香港呀，感觉很热闹呢♪")
        t = threading.Thread(target=mgr.distill_if_needed, args=("yau", "cyrene", self.sample_card))
        t.start()
        self.assertTrue(started.wait(timeout=2))

        # Turn 2 arrives while Turn 1 is still being distilled over HTTP
        mgr.record_turn("yau", "cyrene", "对啊，刚下班", "辛苦啦，先歇一口气吧。")
        release.set()
        t.join(timeout=3)

        record = self.store.load("yau", "cyrene")
        self.assertEqual(record["state"]["interaction_count"], 2)
        self.assertEqual(len(record["recent_turns"]), 4)
        self.assertEqual(record["user_facts"], ["住在香港"])


class TestLLMHandlerIntegration(unittest.TestCase):
    def test_llm_handler_injects_memory_and_parses_fenced_json(self):
        with tempfile.TemporaryDirectory() as tmpdir:
            store = JsonMemoryStore(base_dir=tmpdir)
            mgr = MemoryManager(store=store, debug_log=False)
            handler = LLMHandler(debug_mode=False, memory_manager=mgr)

            # Seed turn 1
            handler.record_turn(
                user_prompt="我叫 Yau",
                dialogue="Yau 呀，我记住这个名字啦♪",
                expression="happy",
                gesture="SlightNod",
                internal_thought="记下名字。",
            )

            captured_payloads = []

            class FakeResponse:
                status_code = 200

                def json(self):
                    return {
                        "choices": [
                            {
                                "message": {
                                    "content": '```json\n{"expression":"happy","dialogue":"Yau，今天过得怎么样呀？","gesture":"Idle","internal_thought_in_character":"想再多听他说说。"}\n```'
                                }
                            }
                        ]
                    }

            def fake_post(_url, headers=None, json=None, timeout=None):
                captured_payloads.append(json)
                return FakeResponse()

            with patch("llm_handler.requests.post", side_effect=fake_post):
                raw = handler.send_prompt_and_wait_for_response("你还记得我叫什么吗？")

            dialogue, expr, gesture, thought, is_valid = handler.parse_response(raw)
            self.assertTrue(is_valid)
            self.assertEqual(expr, "happy")
            self.assertIn("Yau", dialogue)
            self.assertEqual(gesture, "Idle")
            self.assertEqual(thought, "想再多听他说说。")

            sent_messages = captured_payloads[0]["messages"]
            self.assertEqual(sent_messages[0]["role"], "system")
            self.assertIn("# CURRENT CONTEXT & MEMORY", sent_messages[0]["content"])
            self.assertEqual(sent_messages[1]["role"], "user")
            self.assertEqual(sent_messages[1]["content"], "我叫 Yau")
            self.assertEqual(sent_messages[2]["role"], "assistant")
            self.assertEqual(sent_messages[3]["role"], "user")
            self.assertEqual(sent_messages[3]["content"], "你还记得我叫什么吗？")

            # Invalid response should return is_valid=False
            _, _, _, _, bad_valid = handler.parse_response(None)
            self.assertFalse(bad_valid)


if __name__ == "__main__":
    unittest.main(verbosity=2)
