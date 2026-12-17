from datetime import datetime
import json
import threading

from config import (
    MEMORY_DEBUG_LOG,
    MEMORY_DISTILL_EVERY_N_TURNS,
    MEMORY_MAX_CHARACTER_MEMORIES,
    MEMORY_MAX_USER_FACTS,
    MEMORY_WINDOW_TURNS,
)
from memory_store import JsonMemoryStore


_WEEKDAYS_ZH = ("週一", "週二", "週三", "週四", "週五", "週六", "週日")


def compute_familiarity(interaction_count):
    """Map total turn count to (code, prompt_guidance)."""
    if interaction_count <= 3:
        return (
            "stranger",
            "初識階段（才剛認識不久，請保持溫柔自然的距離感，不要裝作認識很久，也不要刻意翻舊帳）",
        )
    if interaction_count <= 12:
        return (
            "acquaintance",
            "漸漸熟悉（已經聊過幾次了，可以帶著一點輕鬆熟絡感與輕度關心，不過度黏膩）",
        )
    if interaction_count <= 30:
        return (
            "close",
            "熟悉的夥伴（比較了解彼此了，可以自然流露偏心、記住對方習慣與共同回憶，偶爾輕輕調皮）",
        )
    return (
        "intimate_companion",
        "親近信賴的夥伴（很有默契，可以自然延續過往小約定與偏愛感，但仍保持輕盈不沉重）",
    )


def _time_period_label(hour):
    if 5 <= hour <= 7:
        return "清晨"
    if 8 <= hour <= 11:
        return "上午"
    if 12 <= hour <= 13:
        return "中午"
    if 14 <= hour <= 17:
        return "下午"
    if 18 <= hour <= 22:
        return "晚上"
    return "深夜"


def _format_time_gap(now_dt, last_iso):
    if not last_iso:
        return "首次對話"
    try:
        last_dt = datetime.fromisoformat(last_iso)
        if last_dt.tzinfo is None:
            last_dt = last_dt.replace(tzinfo=now_dt.tzinfo)
        seconds = max(0, int((now_dt - last_dt).total_seconds()))
    except (TypeError, ValueError):
        return "未知"

    if seconds < 60:
        return "剛剛（不到1分鐘前）"
    if seconds < 3600:
        return f"約 {seconds // 60} 分鐘前"
    if seconds < 86400:
        return f"約 {seconds // 3600} 小時前"
    return f"約 {seconds // 86400} 天前"


def summarize_character_persona(character_card):
    """Extract compact persona cues from a character card so memory reflects the character's voice."""
    if not isinstance(character_card, dict):
        return "溫柔、有陪伴感的對話角色"

    name = character_card.get("角色名") or character_card.get("name") or "Cyrene"
    form = character_card.get("當前使用形態") or character_card.get("当前使用形态") or ""
    personality = character_card.get("性格") or {}
    traits = personality.get("核心特質") or personality.get("核心特质") or []
    style = (character_card.get("對話風格") or character_card.get("对话风格") or {}).get("總基調") or ""

    parts = [f"角色：{name}" + (f"（{form}）" if form else "")]
    if traits:
        parts.append("核心性格：" + "；".join(str(t) for t in traits[:4]))
    if style:
        parts.append(f"說話與思考基調：{style}")
    return "\n".join(parts)


class MemoryManager:
    """Orchestrates short-term sliding window, time/state awareness, and persona-filtered long-term memory."""

    def __init__(
        self,
        store=None,
        llm_call_fn=None,
        window_turns=MEMORY_WINDOW_TURNS,
        distill_every_n_turns=MEMORY_DISTILL_EVERY_N_TURNS,
        max_user_facts=MEMORY_MAX_USER_FACTS,
        max_character_memories=MEMORY_MAX_CHARACTER_MEMORIES,
        debug_log=MEMORY_DEBUG_LOG,
        now_fn=None,
    ):
        self.store = store or JsonMemoryStore()
        self.llm_call_fn = llm_call_fn
        self.window_turns = max(1, int(window_turns))
        self.distill_every_n_turns = max(1, int(distill_every_n_turns))
        self.max_user_facts = max(1, int(max_user_facts))
        self.max_character_memories = max(1, int(max_character_memories))
        self.debug_log = debug_log
        self.now_fn = now_fn or (lambda: datetime.now().astimezone())

        self._distill_locks_guard = threading.Lock()
        self._distill_locks = {}

    def _log(self, message):
        if self.debug_log:
            print(f"[MEMORY] {message}")

    def _get_distill_lock(self, user_id, character_id):
        key = (str(user_id), str(character_id))
        with self._distill_locks_guard:
            lock = self._distill_locks.get(key)
            if lock is None:
                lock = threading.Lock()
                self._distill_locks[key] = lock
            return lock

    @staticmethod
    def _extract_turn_text(turn):
        """Read spoken/written text uniformly from either current ('content') or legacy ('dialogue') records."""
        if turn.get("content") is not None:
            return str(turn.get("content", ""))
        return str(turn.get("dialogue", ""))

    def get_recent_history(self, user_id, character_id, limit=20):
        """Return recent user/assistant turns in display-ready format for frontend chat history."""
        record = self.store.load(user_id, character_id)
        turns = record.get("recent_turns") or []
        if limit is not None and limit > 0:
            turns = turns[-int(limit):]

        items = []
        for turn in turns:
            role = turn.get("role")
            if role not in ("user", "assistant"):
                continue
            text = self._extract_turn_text(turn).strip()
            if not text:
                continue
            items.append({
                "role": role,
                "text": text,
                "timestamp": str(turn.get("timestamp") or ""),
            })
        return items

    def build_prompt_context(self, user_id, character_id):
        """
        Build clean, plain-prose context and chat history messages for the LLM.

        Notice that raw storage fields (user_id, importance, JSON braces) are stripped
        so the model stays focused on character acting rather than metadata noise.
        """
        record = self.store.load(user_id, character_id)
        state = record["state"]
        now_dt = self.now_fn()

        interaction_count = int(state.get("interaction_count", 0))
        _, familiarity_desc = compute_familiarity(interaction_count)
        weekday = _WEEKDAYS_ZH[now_dt.weekday()]
        period = _time_period_label(now_dt.hour)
        now_text = f"{now_dt.strftime('%Y-%m-%d %H:%M')}（{weekday} {period}）"
        gap_text = _format_time_gap(now_dt, state.get("last_interaction_at"))
        mood_note = str(state.get("last_mood_note") or "").strip()

        lines = [
            "# CURRENT CONTEXT & MEMORY",
            f"- 目前現實時間：{now_text}",
            f"- 距離上次對話：{gap_text}",
            f"- 你們的熟悉度（累計 {interaction_count} 輪）：{familiarity_desc}",
        ]
        if mood_note:
            lines.append(f"- 上次互動後的情緒餘韻：{mood_note}")

        user_facts = record.get("user_facts") or []
        if user_facts:
            lines.append("")
            lines.append("## 你對眼前這個人的了解")
            lines.extend(f"- {fact}" for fact in user_facts)

        char_memories = record.get("character_memories") or []
        if char_memories:
            lines.append("")
            lines.append("## 你自己記下的回憶與感受（你的視角）")
            lines.extend(f"- {entry['memory']}" for entry in char_memories)

        lines.extend(
            [
                "",
                "## 記憶使用邊界",
                "- 以上時間與過往記憶僅作為自然背景；只有在話題相關、或深夜／久別等合適時機才順帶提起。",
                "- 絕對不要每句話都報時或刻意複讀記憶；熟悉度較低時不要裝作認識很久。",
            ]
        )

        max_messages = self.window_turns * 2
        recent_slice = record["recent_turns"][-max_messages:]
        history_messages = []
        for turn in recent_slice:
            role = turn.get("role")
            text = self._extract_turn_text(turn)
            if role == "user":
                history_messages.append({"role": "user", "content": text})
            elif role == "assistant":
                thought = str(turn.get("internal_thought") or "").strip()
                if not thought or thought.startswith("Error:"):
                    thought = "想認真陪著對方聊下去。"
                compact_assistant = json.dumps(
                    {
                        "expression": turn.get("expression", "neutral"),
                        "dialogue": text,
                        "gesture": turn.get("gesture", "Idle"),
                        "internal_thought_in_character": thought,
                    },
                    ensure_ascii=False,
                )
                history_messages.append({"role": "assistant", "content": compact_assistant})

        summary = (
            f"user={record['user_id']} char={record['character_id']} "
            f"turns={interaction_count} window={len(history_messages) // 2} "
            f"facts={len(user_facts)} memories={len(char_memories)}"
        )
        return {
            "memory_section": "\n".join(lines),
            "history_messages": history_messages,
            "summary_for_log": summary,
        }

    def record_turn(
        self,
        user_id,
        character_id,
        user_text,
        dialogue,
        expression="neutral",
        gesture="Idle",
        internal_thought="",
    ):
        """Synchronously append the latest turn to the short-term window (<2ms local write)."""
        now_iso = self.now_fn().isoformat()
        with self.store.key_lock(user_id, character_id):
            record = self.store.load(user_id, character_id)
            state = record["state"]

            turn_seq = int(state.get("next_turn_seq", 1))
            state["next_turn_seq"] = turn_seq + 1
            state["interaction_count"] = int(state.get("interaction_count", 0)) + 1
            state["familiarity"] = compute_familiarity(state["interaction_count"])[0]
            state["last_interaction_at"] = now_iso

            record["recent_turns"].extend(
                [
                    {
                        "turn_seq": turn_seq,
                        "role": "user",
                        "content": user_text,
                        "timestamp": now_iso,
                        "distilled": False,
                    },
                    {
                        "turn_seq": turn_seq,
                        "role": "assistant",
                        "content": dialogue,
                        "expression": expression,
                        "gesture": gesture,
                        "internal_thought": internal_thought,
                        "timestamp": now_iso,
                        "distilled": False,
                    },
                ]
            )

            # Trim only already-distilled oldest messages beyond the window;
            # apply a generous emergency cap (3x window) in case background LLM calls fail offline.
            max_messages = self.window_turns * 2
            hard_cap = max_messages * 3
            turns = record["recent_turns"]
            while len(turns) > max_messages and turns[0].get("distilled", False):
                turns.pop(0)
            if len(turns) > hard_cap:
                del turns[: len(turns) - hard_cap]

            self.store.save(user_id, character_id, record)
            self._log(
                f"Saved turn #{turn_seq} (window_msgs={len(turns)}, total_turns={state['interaction_count']})"
            )

    def _build_distill_messages(self, character_card, existing_facts, existing_memories, turns_to_distill):
        persona_summary = summarize_character_persona(character_card)
        dialogue_lines = []
        for msg in turns_to_distill:
            speaker = "用戶" if msg.get("role") == "user" else "角色"
            text = self._extract_turn_text(msg)
            dialogue_lines.append(f"{speaker}: {text}")

        existing_facts_block = "\n".join(f"- {f}" for f in existing_facts) or "（暫無）"
        existing_memories_block = "\n".join(f"- {m['memory']}" for m in existing_memories[-10:]) or "（暫無）"

        system_prompt = (
            "你是一個角色記憶整理助手。請根據角色人設與剛剛發生的對話，"
            "嚴格篩選是否有值得長期記住的【客觀用戶事實】以及【角色第一人稱重要回憶】。\n"
            "你必須只輸出一個合法 JSON 物件，不要附加 markdown 程式碼區塊或額外解釋。"
        )

        user_prompt = f"""# 角色人設參考
{persona_summary}

# 已知的用戶事實（請勿重複輸出已存在的內容）
{existing_facts_block}

# 角色已有的近期回憶（請勿重複輸出相同意思）
{existing_memories_block}

# 本次待整理的對話片段
{chr(10).join(dialogue_lines)}

# 輸出要求（嚴格 JSON）
{{
  "new_user_facts": ["僅記錄用戶明確提到的、長期有效的客觀事實（如名字、稱呼、喜好、厭惡、寵物、工作／專案、重要計畫）。閒聊廢話不要記；沒有就回傳 []"],
  "new_character_memories": [
    {{
      "memory": "嚴格用角色自己的第一人稱口吻和性格視角寫一句簡短回憶（必須是有記憶點的事件、情緒轉折、對方分享的心事或小約定）。普通打招呼或『感覺如何』這類日常寒暄請回傳 []，只更新下方 mood_note 即可。",
      "importance": 3
    }}
  ],
  "mood_note": "用角色視角簡述此刻對話後的情緒餘韻（15字以內，可為空字串）"
}}

注意：
1. 絕對不要腦補或編造對話裡沒出現過的事實。
2. 寧缺勿濫：日常打招呼、簡短附和、普通問候（例如「你好」「在嗎」「感覺如何」）只需要更新 `mood_note`，`new_user_facts` 和 `new_character_memories` 都回傳 [] 即可。
3. importance 為 1 到 5 的整數，5 表示非常重要的回憶或約定。"""

        return [
            {"role": "system", "content": system_prompt},
            {"role": "user", "content": user_prompt},
        ]

    @staticmethod
    def _parse_json_object(raw_text):
        if not raw_text:
            return None
        cleaned = raw_text.strip()
        if cleaned.startswith("```"):
            lines = cleaned.splitlines()
            if len(lines) >= 2:
                cleaned = "\n".join(lines[1:-1] if lines[-1].strip().startswith("```") else lines[1:]).strip()
        try:
            parsed = json.loads(cleaned)
            return parsed if isinstance(parsed, dict) else None
        except json.JSONDecodeError:
            start = cleaned.find("{")
            end = cleaned.rfind("}")
            if start != -1 and end > start:
                try:
                    parsed = json.loads(cleaned[start : end + 1])
                    return parsed if isinstance(parsed, dict) else None
                except json.JSONDecodeError:
                    return None
            return None

    def _merge_distilled_result(self, user_id, character_id, distilled_seqs, result_data):
        now_iso = self.now_fn().isoformat()
        new_facts_raw = result_data.get("new_user_facts") or []
        new_memories_raw = result_data.get("new_character_memories") or []
        mood_note = str(result_data.get("mood_note") or "").strip()

        added_facts = []
        added_memories = []

        with self.store.key_lock(user_id, character_id):
            record = self.store.load(user_id, character_id)

            existing_fact_keys = {f.strip().lower() for f in record["user_facts"]}
            for fact in new_facts_raw:
                text = str(fact).strip()
                if text and text.lower() not in existing_fact_keys:
                    record["user_facts"].append(text)
                    existing_fact_keys.add(text.lower())
                    added_facts.append(text)
            if len(record["user_facts"]) > self.max_user_facts:
                record["user_facts"] = record["user_facts"][-self.max_user_facts :]

            existing_mem_keys = {m["memory"].strip().lower() for m in record["character_memories"]}
            for item in new_memories_raw:
                if not isinstance(item, dict):
                    continue
                mem_text = str(item.get("memory") or "").strip()
                if not mem_text or mem_text.lower() in existing_mem_keys:
                    continue
                try:
                    importance = max(1, min(5, int(item.get("importance", 3))))
                except (TypeError, ValueError):
                    importance = 3
                entry = {
                    "created_at": now_iso,
                    "memory": mem_text,
                    "importance": importance,
                }
                record["character_memories"].append(entry)
                existing_mem_keys.add(mem_text.lower())
                added_memories.append(mem_text)

            if len(record["character_memories"]) > self.max_character_memories:
                # Keep top importance + newest entries while preserving chronological order
                indexed = list(enumerate(record["character_memories"]))
                keep_indices = {
                    idx
                    for idx, _ in sorted(
                        indexed,
                        key=lambda pair: (pair[1].get("importance", 3), pair[0]),
                        reverse=True,
                    )[: self.max_character_memories]
                }
                record["character_memories"] = [
                    entry for idx, entry in indexed if idx in keep_indices
                ]

            if mood_note:
                record["state"]["last_mood_note"] = mood_note

            seq_set = set(distilled_seqs)
            for msg in record["recent_turns"]:
                if msg.get("turn_seq") in seq_set:
                    msg["distilled"] = True

            max_messages = self.window_turns * 2
            while len(record["recent_turns"]) > max_messages and record["recent_turns"][0].get("distilled", False):
                record["recent_turns"].pop(0)

            self.store.save(user_id, character_id, record)

        self._log(
            f"Background distill done (seqs={len(distilled_seqs)}): "
            f"+{len(added_facts)} facts, +{len(added_memories)} memories"
            + (f", mood='{mood_note}'" if mood_note else "")
        )
        for f in added_facts:
            self._log(f"  + Fact: {f}")
        for m in added_memories:
            self._log(f"  + Memory: {m}")

    def distill_if_needed(self, user_id, character_id, character_card, force=False):
        """
        Distill undistilled turns into long-term facts and character memories.
        Safe to run on a background thread/task after the voice reply has been sent.
        """
        if self.llm_call_fn is None:
            return False

        distill_lock = self._get_distill_lock(user_id, character_id)
        with distill_lock:
            with self.store.key_lock(user_id, character_id):
                record = self.store.load(user_id, character_id)
                undistilled = [msg for msg in record["recent_turns"] if not msg.get("distilled", False)]
                max_messages = self.window_turns * 2
                should_run = (
                    (force and len(undistilled) > 0)
                    or len(undistilled) >= self.distill_every_n_turns * 2
                    or len(record["recent_turns"]) > max_messages
                )
                if not should_run or not undistilled:
                    return False

                distill_seqs = sorted({msg.get("turn_seq") for msg in undistilled if msg.get("turn_seq") is not None})
                messages = self._build_distill_messages(
                    character_card=character_card,
                    existing_facts=list(record["user_facts"]),
                    existing_memories=list(record["character_memories"]),
                    turns_to_distill=list(undistilled),
                )

            raw_response = self.llm_call_fn(messages)
            parsed = self._parse_json_object(raw_response)
            if parsed is None:
                self._log("Background distill skipped: invalid or empty JSON from extractor.")
                return False

            self._merge_distilled_result(user_id, character_id, distill_seqs, parsed)
            return True
