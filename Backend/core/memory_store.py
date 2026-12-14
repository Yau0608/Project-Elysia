from abc import ABC, abstractmethod
from copy import deepcopy
import json
import os
from pathlib import Path
import re
import tempfile
import threading

from config import MEMORY_DIR


_SAFE_ID_RE = re.compile(r"[^A-Za-z0-9_.-]+")


def sanitize_identifier(value, fallback="default"):
    """Normalize user/character identifiers into safe single-segment filenames."""
    raw = str(value or "").strip()
    cleaned = _SAFE_ID_RE.sub("_", raw).strip("._")
    if not cleaned or cleaned in {".", ".."}:
        return fallback
    return cleaned


def default_memory_record(user_id, character_id):
    """Return a fresh, human-readable memory structure for one (user, character) pair."""
    return {
        "schema_version": 1,
        "user_id": user_id,
        "character_id": character_id,
        "state": {
            "interaction_count": 0,
            "familiarity": "stranger",
            "last_interaction_at": None,
            "last_mood_note": "",
            "next_turn_seq": 1,
        },
        "user_facts": [],
        "character_memories": [],
        "recent_turns": [],
    }


def _normalize_record(data, user_id, character_id):
    """Ensure loaded records always contain expected top-level and state keys."""
    normalized = default_memory_record(user_id, character_id)
    if not isinstance(data, dict):
        return normalized

    normalized["schema_version"] = data.get("schema_version", 1)
    normalized["user_id"] = data.get("user_id", user_id)
    normalized["character_id"] = data.get("character_id", character_id)

    state = data.get("state")
    if isinstance(state, dict):
        for key in normalized["state"]:
            if key in state:
                normalized["state"][key] = state[key]

    if isinstance(data.get("user_facts"), list):
        normalized["user_facts"] = [str(item) for item in data["user_facts"] if str(item).strip()]

    if isinstance(data.get("character_memories"), list):
        normalized["character_memories"] = [
            item for item in data["character_memories"] if isinstance(item, dict) and str(item.get("memory", "")).strip()
        ]

    if isinstance(data.get("recent_turns"), list):
        normalized["recent_turns"] = [
            item for item in data["recent_turns"] if isinstance(item, dict) and item.get("role") in {"user", "assistant"}
        ]

    return normalized


class MemoryStore(ABC):
    """Storage interface for per-(user, character) memory. Replaceable by SQLite later."""

    @abstractmethod
    def key_lock(self, user_id, character_id):
        """Return a re-entrant lock scoping reads/writes for one (user, character) pair."""

    @abstractmethod
    def load(self, user_id, character_id):
        """Load the memory record for (user_id, character_id)."""

    @abstractmethod
    def save(self, user_id, character_id, record):
        """Persist the memory record for (user_id, character_id)."""

    @abstractmethod
    def reset(self, user_id, character_id):
        """Delete/clear the memory record for (user_id, character_id)."""


class JsonMemoryStore(MemoryStore):
    """Human-readable JSON file store organized as <base_dir>/<user_id>/<character_id>.json."""

    def __init__(self, base_dir=MEMORY_DIR):
        self.base_dir = Path(base_dir).resolve()
        self._locks_guard = threading.Lock()
        self._locks = {}

    def _canonical_pair(self, user_id, character_id):
        return (
            sanitize_identifier(user_id, fallback="default_user"),
            sanitize_identifier(character_id, fallback="cyrene"),
        )

    def get_file_path(self, user_id, character_id):
        safe_user, safe_char = self._canonical_pair(user_id, character_id)
        return self.base_dir / safe_user / f"{safe_char}.json"

    def key_lock(self, user_id, character_id):
        pair = self._canonical_pair(user_id, character_id)
        with self._locks_guard:
            lock = self._locks.get(pair)
            if lock is None:
                lock = threading.RLock()
                self._locks[pair] = lock
            return lock

    def load(self, user_id, character_id):
        safe_user, safe_char = self._canonical_pair(user_id, character_id)
        path = self.get_file_path(safe_user, safe_char)
        with self.key_lock(safe_user, safe_char):
            if not path.exists():
                return default_memory_record(safe_user, safe_char)
            try:
                raw = json.loads(path.read_text(encoding="utf-8"))
                return _normalize_record(raw, safe_user, safe_char)
            except (OSError, json.JSONDecodeError) as exc:
                print(f"[MEMORY] Warning: failed to read {path}: {exc}. Using empty record.")
                return default_memory_record(safe_user, safe_char)

    def save(self, user_id, character_id, record):
        safe_user, safe_char = self._canonical_pair(user_id, character_id)
        path = self.get_file_path(safe_user, safe_char)
        payload = _normalize_record(deepcopy(record), safe_user, safe_char)

        with self.key_lock(safe_user, safe_char):
            path.parent.mkdir(parents=True, exist_ok=True)
            serialized = json.dumps(payload, ensure_ascii=False, indent=2)
            fd, temp_name = tempfile.mkstemp(prefix=f".{safe_char}_", suffix=".tmp", dir=str(path.parent))
            try:
                with os.fdopen(fd, "w", encoding="utf-8") as tmp_file:
                    tmp_file.write(serialized)
                    tmp_file.write("\n")
                os.replace(temp_name, path)
            except Exception:
                if os.path.exists(temp_name):
                    os.unlink(temp_name)
                raise

    def reset(self, user_id, character_id):
        safe_user, safe_char = self._canonical_pair(user_id, character_id)
        path = self.get_file_path(safe_user, safe_char)
        with self.key_lock(safe_user, safe_char):
            if path.exists():
                path.unlink()
