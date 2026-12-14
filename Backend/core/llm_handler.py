import sys
from pathlib import Path
import colorsys
import time
from config import (
    LLM_DEBUG_PROMPT,
    MEMORY_DEBUG_LOG,
    MEMORY_DEFAULT_CHARACTER_ID,
    MEMORY_DEFAULT_USER_ID,
    MEMORY_ENABLED,
    OPENAI_COMPAT_API_KEY,
    OPENAI_COMPAT_BASE_URL,
    OPENAI_COMPAT_MODEL,
)

# Add the task directory to the path
task_dir = Path(__file__).parent.parent / 'task'
sys.path.append(str(task_dir))

import requests
import json
from memory_manager import MemoryManager
from unity_control import UnityControl

class LLMHandler:
    def __init__(self, debug_mode=False, memory_manager=None):
        self.base_dir = Path(__file__).parent
        self.debug_mode = debug_mode
        self.system_instruction = """
            You are a world-class AI actor. Your job is to fully embody the character defined in the prompt.
            - You must always stay in character.
            - Your entire response must be a single, valid JSON object that conforms to the instructions below.
            - Do not add any text, markdown, or explanations before or after the JSON object.
            """
        self.base_url = self._normalize_base_url(OPENAI_COMPAT_BASE_URL)
        self.api_key = OPENAI_COMPAT_API_KEY
        self.model = OPENAI_COMPAT_MODEL
        self.memory_enabled = MEMORY_ENABLED
        self.default_user_id = MEMORY_DEFAULT_USER_ID
        self.default_character_id = MEMORY_DEFAULT_CHARACTER_ID

        character_card_path = self.base_dir / 'cyrene_character_card.json'
        with open(character_card_path, 'r', encoding='utf-8') as f:
            self.character_card = json.load(f)

        if memory_manager is not None:
            self.memory_manager = memory_manager
        elif self.memory_enabled:
            self.memory_manager = MemoryManager(
                llm_call_fn=self._request_for_memory,
                debug_log=MEMORY_DEBUG_LOG,
            )
        else:
            self.memory_manager = None


        
    def log(self, message):
        """Print debug messages only if debug mode is enabled"""
        if self.debug_mode:
            print(f"DEBUG: {message}")

    def _normalize_base_url(self, base_url):
        normalized = (base_url or "").strip()
        if normalized.endswith("/"):
            normalized = normalized[:-1]
        if normalized.endswith("/v1"):
            return normalized
        return f"{normalized}/v1"

    def _request_chat_completion(self, messages, label="LLM", timeout=90):
        url = f"{self.base_url}/chat/completions"
        headers = {"Content-Type": "application/json"}
        if self.api_key:
            headers["Authorization"] = f"Bearer {self.api_key}"

        payload = {
            "model": self.model,
            "messages": messages,
            "response_format": {"type": "json_object"},
        }

        request_started_at = time.perf_counter()
        response = requests.post(url, headers=headers, json=payload, timeout=timeout)
        print(f"{label} attempt 1 -> {response.status_code} in {time.perf_counter() - request_started_at:.2f}s")

        if response.status_code >= 400:
            # This retry silently doubles the LLM stage, so make it visible.
            print(f"{label} rejected response_format; retrying without it.")
            payload.pop("response_format", None)
            request_started_at = time.perf_counter()
            response = requests.post(url, headers=headers, json=payload, timeout=timeout)
            print(f"{label} attempt 2 -> {response.status_code} in {time.perf_counter() - request_started_at:.2f}s")

        if response.status_code >= 400:
            try:
                print(f"Error in {label}: {response.status_code} - {response.json()}")
            except Exception:
                print(f"Error in {label}: {response.status_code} - {response.text}")
            return None

        data = response.json()
        choice = (data.get("choices") or [{}])[0]
        message = choice.get("message") or {}
        return message.get("content") or choice.get("text")

    def _request_for_memory(self, messages):
        try:
            return self._request_chat_completion(messages, label="MemoryDistill", timeout=60)
        except Exception as exc:
            print(f"[MEMORY] Extractor request failed: {exc}")
            return None

    def _build_messages(self, user_prompt, user_id=None, character_id=None):
        character_card_string = json.dumps(self.character_card, ensure_ascii=False, indent=2)
        system_sections = [
            self.system_instruction.strip(),
            f"# CHARACTER DOSSIER\n{character_card_string}",
            """# INSTRUCTIONS
1. Your `expression` MUST be one of: `happy`, `playful`, `surprised`, `worried`, `sad`, `angry`, or `neutral`.
2. Your `dialogue` must be 1 to 2 short, natural spoken sentences written in plain text using only standard punctuation (commas, periods, question marks, exclamation marks, and ellipses).
3. Your `gesture` MUST be one of: `Idle`, `None`, `Waving`, `Thinking`, or `SlightNod`. Most of the time use `Idle` or `None`, and only use a specific gesture when it naturally fits.
4. Your `internal_thought_in_character` should be a brief inner monologue as the character.""",
        ]

        history_messages = []
        if self.memory_enabled and self.memory_manager is not None:
            uid = user_id or self.default_user_id
            cid = character_id or self.default_character_id
            ctx = self.memory_manager.build_prompt_context(uid, cid)
            system_sections.append(ctx["memory_section"])
            history_messages = ctx["history_messages"]
            if MEMORY_DEBUG_LOG:
                print(f"[MEMORY] Context -> {ctx['summary_for_log']}")

        messages = [
            {"role": "system", "content": "\n\n".join(system_sections)},
            *history_messages,
            {"role": "user", "content": user_prompt},
        ]
        return messages

    def send_prompt_and_wait_for_response(self, user_prompt, user_id=None, character_id=None):
        try:
            messages = self._build_messages(user_prompt, user_id=user_id, character_id=character_id)
            if self.debug_mode or LLM_DEBUG_PROMPT:
                print("\n--- [LLM PROMPT PAYLOAD] ---")
                for idx, msg in enumerate(messages):
                    print(f"[{idx}] role={msg['role']}:\n{msg['content']}\n")
                print("--- [END LLM PROMPT PAYLOAD] ---\n")

            return self._request_chat_completion(messages, label="LLM", timeout=90)

        except Exception as e:
            print(f"Error in send_prompt: {e}")
            return None

    def record_turn(
        self,
        user_prompt,
        dialogue,
        expression="neutral",
        gesture="Idle",
        internal_thought="",
        user_id=None,
        character_id=None,
    ):
        """Record a completed valid turn into short-term memory."""
        if not (self.memory_enabled and self.memory_manager is not None):
            return
        uid = user_id or self.default_user_id
        cid = character_id or self.default_character_id
        self.memory_manager.record_turn(
            user_id=uid,
            character_id=cid,
            user_text=user_prompt,
            dialogue=dialogue,
            expression=expression,
            gesture=gesture,
            internal_thought=internal_thought,
        )

    def distill_memory_if_needed(self, user_id=None, character_id=None, force=False):
        """Run memory distillation (intended to run asynchronously after replying)."""
        if not (self.memory_enabled and self.memory_manager is not None):
            return False
        uid = user_id or self.default_user_id
        cid = character_id or self.default_character_id
        return self.memory_manager.distill_if_needed(
            user_id=uid,
            character_id=cid,
            character_card=self.character_card,
            force=force,
        )

    def analyze_llm_response(self, responses_json):
        try:
            # item["response"] will select the dictionary which have the key name "response" 
            # Which inside the response that turned from json object to dictionary already
            """
            the content inside 'responses_dict' variable is a list that can contain multiple dictionary, but now only have one dictionary since API return one object
            {
            "model": "llama3.1:8b",
            "created_at": "2024-05-16T12:00:00.123Z",
            "response": "Of course! I can certainly do that for you.\n\nEXPRESSION:happy",
            "done": true,
            "total_duration": 1500123456,
            "load_duration": 123456,
            "prompt_eval_count": 25,
            "eval_count": 50,
            "eval_duration": 800123456
            }

            Then the response_text will be
            'Of course! I can certainly do that for you.\n\nEXPRESSION:happy' without the "" btw '' is just for me to separate the list returned item and my english word, that line didn't return ''
            Since "" is nothing and we only have one item in the responses_dict (API return one json object only for Ollama)
            But later we might use AI studio so remember if the API return more than one object
            """


            # Extract commands from response
            commands = []
            for line in responses_json.splitlines(): 
                """
                response_text.splitlines() will return
                [
                    "Of course! I can certainly do that for you.",
                    "",  # An empty line
                    "EXPRESSION:happy"
                ]
                """
                if line.startswith("LIGHT:"):
                    commands.append(("light", line))
                elif line.startswith("TV:"):
                    commands.append(("tv", line))
                elif line.startswith("STATUS:"):
                    commands.append(("status", line))
                elif line.startswith("EXPRESSION:"):
                    commands.append(("expression", line))

                """
                'commands' content
                [("expression","EXPRESSION:happy")] a tuple
                if one more command like 'LIGHT:wiz:OFF' are there, it will return one more item
                [('expression','EXPRESSION:happy'),('light','LIGHT:wiz:OFF')]
                two tuple inside a list instead of one tuple
                """
            return commands if commands else None

        except Exception as e:
            print(f"Error in analyze_llm_response: {e}")
            return None
            
    def rgb_to_hsl(self, r, g, b):
        """Convert RGB color values to HSL format expected by Home Assistant"""
        # Normalize RGB values to 0-1 range
        r = r / 255
        g = g / 255
        b = b / 255
        
        # Convert to HSL
        h, l, s = colorsys.rgb_to_hls(r, g, b)
        
        # Convert to degrees and percentage
        h = round(h * 360)  # 0-360 degrees
        s = round(s * 100)  # 0-100%
        
        self.log(f"Converted RGB({r*255},{g*255},{b*255}) to HSL({h},{s})")
        return h, s

    def execute_command(self, command): #Contain old code in this method, remove when needed
        try:
            command_type, command_text = command
            
            if command_type == "light":
                # Extract the command portion (everything starting with LIGHT:)
                if "LIGHT:" not in command_text:
                    return "Command format incorrect"
                
                # Clean up the command - should be cleaner now that it's on its own line
                command_pattern = command_text.strip()
                
                parts = command_pattern.split(":")
                self.log(f"Cleaned command parts: {parts}")
                
                # Check if "wiz" or "rgb" is in the parts (the light names we care about)
                if "wiz" in parts or "rgb" in parts:
                    # Find the light name
                    if "wiz" in parts:
                        light_name = "wiz"
                    else:
                        light_name = "rgb"
                    
                    # Check if it's ON or OFF command
                    if "OFF" in parts or "off" in parts:
                        return self.home_control.control_light(light_name, "off")
                    elif "ON" in parts or "on" in parts:
                        brightness = None
                        color = None
                        
                        # Parse brightness and color
                        for part in parts:
                            if part.lower().startswith("brightness="):
                                try:
                                    brightness_str = part.split("=")[1].strip('"')
                                    brightness = int(brightness_str)
                                except (ValueError, IndexError) as e:
                                    self.log(f"Error parsing brightness: {e}")
                                    brightness = 50  # Default to 50% brightness
                            elif part.lower().startswith("color="):
                                try:
                                    color_str = part.split("=")[1].strip('"')
                                    color_values = [int(x) for x in color_str.split(",")]
                                    
                                    # Handle different color formats
                                    if len(color_values) == 2:
                                        # Already in HSL (hue, saturation) format
                                        hue, sat = color_values
                                        color = (hue, sat)
                                        self.log(f"Using HSL color: {color}")
                                    elif len(color_values) == 3:
                                        # RGB format, convert to HSL
                                        r, g, b = color_values
                                        hue, sat = self.rgb_to_hsl(r, g, b)
                                        color = (hue, sat)
                                        self.log(f"Converted RGB to HSL color: {color}")
                                    else:
                                        self.log(f"Unrecognized color format: {color_values}")
                                        # Default to white if format is unrecognized
                                        color = (0, 0)
                                except (ValueError, IndexError) as e:
                                    self.log(f"Error parsing color: {e}")
                                    # If we can't parse the color, default to white
                                    color = (0, 0)
                        
                        return self.home_control.control_light(light_name, "on", brightness, color)
                    else:
                        # Default to turning on if neither ON nor OFF is specified
                        self.log("Neither ON nor OFF found in command, defaulting to ON")
                        return self.home_control.control_light(light_name, "on")
                else:
                    # Default to wiz if no light name is found
                    return self.home_control.control_light("wiz", "on")
            
            elif command_type == "tv":
                return self.home_control.control_tv(command_text)
            
            elif command_type == "status":
                return self.home_control.get_status()
            
            elif command_type == "expression":

                parts = command_text.split(":")
                if len(parts) >= 2:
                    emotion_to_send = parts[1].strip()
                    return self.unity_control.set_expression(emotion_to_send)
                else:
                    return f"Error:Invalid EXPRESSION command format: {command_text}"
            
            return "Command not recognized"

        except Exception as e:
            print(f"Error in execute_command: {e}")
            return f"Error executing command: {str(e)}"
        
# In llm_handler.py, replace the old method with this new, clean version.

    def _build_fallback_response(self, issue_type, detail):
        if issue_type == "api":
            return (
                "唔……我這邊好像突然卡住了一下，腦袋也跟著空白了一瞬。可以再和我說一次嗎？",
                "worried",
                "thinking",
                f"API error: {detail}",
            )

        return (
            "嗯……我剛剛好像一不小心把話說亂了。讓我整理一下思緒，你願意再說一次嗎？",
            "pouting",
            "idle",
            f"LLM parse error: {detail}",
        )

    def parse_response(self, responses_json_string):
        """Parse LLM JSON output and return (dialogue, expression, gesture, thought, is_valid)."""
        if responses_json_string is None:
            dialogue, expression, gesture, thought = self._build_fallback_response("api", "No response from API.")
            return dialogue, expression, gesture, thought, False
        try:
            cleaned = responses_json_string.strip()
            if cleaned.startswith("```"):
                lines = cleaned.splitlines()
                if len(lines) >= 2:
                    cleaned = "\n".join(lines[1:-1] if lines[-1].strip().startswith("```") else lines[1:]).strip()
            response_data = json.loads(cleaned)
            dialogue = response_data.get("dialogue", "Error: Missing dialogue.")
            expression = response_data.get("expression", "neutral")
            gesture = response_data.get("gesture", "idle")
            internal_thought_in_character = response_data.get("internal_thought_in_character", "Error: Missing thought.")

            return dialogue, expression, gesture, internal_thought_in_character, True

        except Exception as e:
            print(f"Error in process_command_from_responses: {e}")
            dialogue, expression, gesture, thought = self._build_fallback_response("parse", str(e))
            return dialogue, expression, gesture, thought, False

    def process_command_from_responses(self, responses_json_string):
        dialogue, expression, gesture, internal_thought_in_character, _ = self.parse_response(responses_json_string)
        return dialogue, expression, gesture, internal_thought_in_character

def self_test():
    handler = LLMHandler(debug_mode=True)
    result = handler.send_prompt_and_wait_for_response("Say hello in one short sentence.")
    print(result)

if __name__ == "__main__":
    self_test()

