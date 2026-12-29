// In ConnectionManager.cs

using JetBrains.Annotations;
using NativeWebSocket;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using TMPro;
using uLipSync;
using UnityEngine;

[System.Serializable]
public class ElysiaResponseForLogging
{
    // This class is identical to ElysiaResponse, but without the audio_base64 field.
    public string dialogue;
    public string expression;
    public string gesture;
    public string internal_thought_in_character;
}

// --- Step 1: Define the NEW JSON structure ---
// This class MUST perfectly match the JSON keys from your Python server.
[System.Serializable]
public class UnityMessage
{ 
    public string @event;
    public string data;
    public bool stream_tts;
    public bool tts_enabled;
    public int sample_rate;
    public int channels;
}
[System.Serializable]
public class ElysiaResponse
{
    public string dialogue;
    public string expression;
    public string gesture;
    public string internal_thought_in_character;
    public string audio_base64;
}

[System.Serializable]
public class ElysiaStreamEvent
{
    public string @event; // "tts_stream_start", "tts_stream_chunk", or "tts_stream_end"

    // Used in 'start' and 'end'
    public string dialogue;
    public string expression;
    public string gesture;
    public string internal_thought_in_character;
    public int sample_rate;
    public int channels;
    public int sample_width;
    public string audio_format;

    // Used in 'chunk'
    public int seq;
    public string audio_chunk_base64;
}

[System.Serializable]
public class SetLlmMessage
{
    public string @event;   // "set_llm"
    public string base_url; // e.g. "http://localhost:11434"
    public string api_key;  // leave empty to keep the server's current key
    public string model;    // e.g. "qwen2.5:7b"
}

[System.Serializable]
public class LlmSwitchedEvent
{
    public string @event;   // "llm_switched"
    public string model;
    public string base_url;
}

[System.Serializable]
public class EmptyTranscriptEvent
{
    public string @event;   // "empty_transcript"
    public string reason;   // "empty_audio" or "no_speech"
}

[System.Serializable]
public class TextDataMessage
{
    public string @event;   // "text_data"
    public string text;
    public bool stream_tts;
    public bool tts_enabled;
}

[System.Serializable]
public class GetHistoryMessage
{
    public string @event;   // "get_history"
    public int limit;
}

[System.Serializable]
public class UserTranscriptEvent
{
    public string @event;   // "user_transcript"
    public string text;
}

[System.Serializable]
public class ChatHistoryItem
{
    public string role;
    public string text;
    public string timestamp;
}

[System.Serializable]
public class ChatHistoryEvent
{
    public string @event;   // "chat_history"
    public ChatHistoryItem[] messages;
}

[System.Serializable]
public class ServerErrorEvent
{
    public string @event;       // "server_error"
    public string code;         // e.g. "server_busy", "audio_too_long", "invalid_json"
    public string message;
    public string request_id;
}

public class ConnectionManager : MonoBehaviour
{
    [Header("Server Connection")]
    [Tooltip("Optional full WebSocket URL (supports ws:// and wss://, e.g. wss://api.example.com/ws). If empty, falls back to ws://{serverIp}:{serverPort}.")]
    [SerializeField] private string serverUrl = "";
    [SerializeField] private string serverIp = "127.0.0.1";
    [SerializeField] private string serverPort = "8765";
    [Tooltip("Optional access token matching ELYSIA_AUTH_TOKEN on the server (never commit real tokens to Git).")]
    [SerializeField] private string authToken = "";
    [SerializeField] private bool autoReconnect = true;
    [SerializeField] private float initialReconnectDelaySeconds = 2f;
    [SerializeField] private float maxReconnectDelaySeconds = 15f;

    WebSocket websocket;
    private bool isShuttingDown = false;
    private bool isConnecting = false;
    private Coroutine reconnectCoroutine;
    private float currentReconnectDelay = 2f;

    // --- Step 2: Add references for our new components ---
    public Animator characterAnimator; // This is the Animator component for the character
    public ExpressionController expressionController; // This is the component that controls facial expressions
    public GestureController gestureController; // This is the component that controls gestures (if you have one)
    public GameObject dialoguePanel; // This is the parent panel for dialogue
    public TextMeshProUGUI dialogueTextUI; // This is the text UI for dialogue
    public GameObject internalThoughtPanel; // Link to the parent panel
    public TextMeshProUGUI internalThoughtTextUI; // This is the text UI for internal thoughts
    public AudioSource characterAudioSource; // A link to the AudioSource component
    public UnityEngine.UI.Image micButtonImage;
    public StreamingAudioPlayer streamPlayer;

    [Header("Microphone Recording")]
    [SerializeField] private int targetSampleRate = 16000;
    [SerializeField] private int ringBufferSeconds = 10;
    [SerializeField] private float maxRecordingSeconds = 60f;

    [Header("Chat History")]
    [SerializeField] private int initialHistoryLimit = 20;

    private readonly Queue<Action> mainThreadActions = new Queue<Action>();
    private readonly MicrophoneRecorder micRecorder = new MicrophoneRecorder();

    public bool IsRecording => micRecorder.IsRecording;
    public float CurrentMicInputLevel => micRecorder.CurrentInputLevel;
    public bool IsConnected => websocket != null && websocket.State == WebSocketState.Open;
    public bool TtsEnabled { get; private set; } = true;

    public event Action<bool> OnConnectionStateChanged;
    public event Action<bool> OnRecordingStateChanged;
    public event Action<bool> OnTtsEnabledChanged;
    public event Action OnTurnSubmitted;
    public event Action<string> OnUserMessageAdded;
    public event Action<string> OnAssistantMessageAdded;
    public event Action<ChatHistoryItem[]> OnChatHistoryLoaded;
    public event Action<string> OnEmptyTranscript;
    public event Action<string, string> OnServerError;

    public void SetTtsEnabled(bool enabled)
    {
        if (TtsEnabled == enabled) return;
        TtsEnabled = enabled;
        OnTtsEnabledChanged?.Invoke(TtsEnabled);
    }

    public bool ToggleTtsEnabled()
    {
        SetTtsEnabled(!TtsEnabled);
        return TtsEnabled;
    }

    public void OnStartRecordingButtonPressed()
    { 
        StartRecording();
    }

    public void OnStopRecordingButtonPressed()
    {
        StopRecordingAndSend();
    }

    public void ToggleInternalThought()
    {
        // This line is a clever way to toggle a GameObject on and off.
        // It sets the panel to be the opposite of whatever its current state is.
        internalThoughtPanel.SetActive(!internalThoughtPanel.activeSelf);
    }
    void Start()
    {
        // It's good practice to check if all components are linked in the Inspector.
        if (characterAnimator == null || expressionController == null || dialogueTextUI == null || internalThoughtTextUI == null || characterAudioSource == null || gestureController == null)
        {
            Debug.LogError("[CRITICAL ERROR] One or more component links are missing on the ConnectionManager in the Inspector!Please link all of them.");
            return;
        }
        Debug.Log("All components successfully linked in the Inspector!");
        if (streamPlayer != null)
        {
            streamPlayer.OnStreamComplete += () => {
                mainThreadActions.Enqueue(() => {
                    expressionController.HandleExpression("neutral");
                    // gestureController.PlayGesture("Idle"); 
                });
            };
        }
        ConnectToServer();
        micRecorder.InitializeDefaultDevice();
    }

    public void StartRecording()
    {
        if (!micRecorder.Start(targetSampleRate, ringBufferSeconds, maxRecordingSeconds))
        {
            return;
        }

        if (micButtonImage != null)
        {
            micButtonImage.color = Color.red;
        }
        OnRecordingStateChanged?.Invoke(true);
    }

    public async void StopRecordingAndSend()
    {
        if (!micRecorder.IsRecording) return;

        Debug.Log("[MIC] Stopping recording and sending data...");

        // This is when the user expects the clock to start: the moment they release the mic.
        double micReleasedAtDspTime = AudioSettings.dspTime;
        if (streamPlayer != null) streamPlayer.MarkTurnStart(micReleasedAtDspTime);

        if (micButtonImage != null)
        {
            micButtonImage.color = Color.white;
        }

        RecordedAudio recorded = micRecorder.Stop();
        OnRecordingStateChanged?.Invoke(false);

        if (recorded.PcmBytes == null || recorded.PcmBytes.Length == 0)
        {
            Debug.LogWarning("[MIC] Recorded 0 bytes of audio; skipping upload.");
            OnEmptyTranscript?.Invoke("empty_audio");
            return;
        }

        UnityMessage messageData = new UnityMessage();
        messageData.@event = "audio_data";
        messageData.data = Convert.ToBase64String(recorded.PcmBytes);
        messageData.stream_tts = TtsEnabled;
        messageData.tts_enabled = TtsEnabled;
        messageData.sample_rate = recorded.SampleRate;
        messageData.channels = recorded.Channels;
        string jsonMessage = JsonUtility.ToJson(messageData);

        Debug.Log(
            $"[MIC] Sending audio_data: {recorded.DurationSeconds:F2}s " +
            $"({recorded.SampleRate}Hz mono, {recorded.PcmBytes.Length} PCM bytes, {jsonMessage.Length} JSON chars)"
        );

        if (websocket != null && websocket.State == WebSocketState.Open)
        {
            OnTurnSubmitted?.Invoke();
            await websocket.SendText(jsonMessage);
            Debug.Log("[MIC] Sent audio data to server.");
            Debug.Log($"[LATENCY] mic_release->upload_sent={AudioSettings.dspTime - micReleasedAtDspTime:F2}s");
        }
        else
        {
            Debug.LogWarning("[MIC] Cannot send audio data: WebSocket is not open.");
        }
    }

    public void SendTextMessage(string text)
    {
        SendTextMessage(text, TtsEnabled);
    }

    public async void SendTextMessage(string text, bool ttsEnabled)
    {
        string trimmed = string.IsNullOrWhiteSpace(text) ? "" : text.Trim();
        if (string.IsNullOrEmpty(trimmed)) return;

        if (websocket == null || websocket.State != WebSocketState.Open)
        {
            Debug.LogWarning("[CHAT] Cannot send text message: WebSocket is not open.");
            return;
        }

        if (streamPlayer != null) streamPlayer.MarkTurnStart(AudioSettings.dspTime);

        TextDataMessage messageData = new TextDataMessage
        {
            @event = "text_data",
            text = trimmed,
            stream_tts = ttsEnabled,
            tts_enabled = ttsEnabled,
        };
        string jsonMessage = JsonUtility.ToJson(messageData);

        OnUserMessageAdded?.Invoke(trimmed);
        OnTurnSubmitted?.Invoke();
        await websocket.SendText(jsonMessage);
        Debug.Log($"[CHAT] Sent text_data (tts_enabled={ttsEnabled}): {trimmed}");
    }

    public async void RequestChatHistory(int limit = 20)
    {
        if (websocket == null || websocket.State != WebSocketState.Open)
        {
            return;
        }

        GetHistoryMessage messageData = new GetHistoryMessage
        {
            @event = "get_history",
            limit = Mathf.Clamp(limit, 1, 100),
        };
        await websocket.SendText(JsonUtility.ToJson(messageData));
    }

    // --- LLM hot-swap (single-user) ---
    // Wire this to your settings UI (InputFields + a Button) in the Inspector.
    // Leave a parameter null/empty to keep the server's current value for that field.
    public async void SetLlmConfig(string baseUrl, string apiKey, string model)
    {
        if (websocket == null || websocket.State != WebSocketState.Open)
        {
            Debug.LogError("[LLM] Cannot set LLM config: WebSocket is not open.");
            return;
        }

        SetLlmMessage messageData = new SetLlmMessage();
        messageData.@event = "set_llm";
        messageData.base_url = baseUrl;
        messageData.api_key = apiKey;
        messageData.model = model;
        string jsonMessage = JsonUtility.ToJson(messageData);

        await websocket.SendText(jsonMessage);
        Debug.Log("[LLM] Sent set_llm: " + jsonMessage);
    }

    private string ResolveWebSocketUrl()
    {
        if (!string.IsNullOrWhiteSpace(serverUrl))
        {
            return serverUrl.Trim();
        }
        return $"ws://{serverIp}:{serverPort}";
    }

    private void ScheduleReconnect()
    {
        if (isShuttingDown || !autoReconnect || !isActiveAndEnabled) return;
        if (reconnectCoroutine != null) return;

        reconnectCoroutine = StartCoroutine(ReconnectAfterDelay());
    }

    private IEnumerator ReconnectAfterDelay()
    {
        float delay = Mathf.Clamp(currentReconnectDelay, 1f, Mathf.Max(1f, maxReconnectDelaySeconds));
        Debug.Log($"[WS] Reconnecting in {delay:F1}s...");
        yield return new WaitForSecondsRealtime(delay);
        reconnectCoroutine = null;

        if (!isShuttingDown && isActiveAndEnabled && !IsConnected && !isConnecting)
        {
            currentReconnectDelay = Mathf.Min(delay * 2f, Mathf.Max(1f, maxReconnectDelaySeconds));
            ConnectToServer();
        }
    }

    async void ConnectToServer()
    {
        if (isShuttingDown || isConnecting) return;
        isConnecting = true;

        string wsUrl = ResolveWebSocketUrl();
        Dictionary<string, string> headers = null;
        if (!string.IsNullOrWhiteSpace(authToken))
        {
            headers = new Dictionary<string, string>
            {
                { "Authorization", "Bearer " + authToken.Trim() }
            };
        }

        Debug.Log($"[WS] Connecting to {wsUrl} (auth={(headers != null ? "Bearer" : "none")})");
        websocket = headers != null ? new WebSocket(wsUrl, headers) : new WebSocket(wsUrl);

        websocket.OnOpen += () =>
        {
            Debug.Log("[1] Connection open!");
            mainThreadActions.Enqueue(() =>
            {
                isConnecting = false;
                currentReconnectDelay = Mathf.Max(1f, initialReconnectDelaySeconds);
                if (reconnectCoroutine != null)
                {
                    StopCoroutine(reconnectCoroutine);
                    reconnectCoroutine = null;
                }
                OnConnectionStateChanged?.Invoke(true);
                if (initialHistoryLimit > 0)
                {
                    RequestChatHistory(initialHistoryLimit);
                }
            });
        };
        websocket.OnError += (e) =>
        {
            Debug.Log("[ERROR] " + e);
            mainThreadActions.Enqueue(() =>
            {
                isConnecting = false;
                if (!IsConnected)
                {
                    ScheduleReconnect();
                }
            });
        };
        websocket.OnClose += (e) =>
        {
            Debug.Log("[X] Connection closed! Code: " + e + " State: " + websocket.State);
            mainThreadActions.Enqueue(() =>
            {
                isConnecting = false;
                OnConnectionStateChanged?.Invoke(false);
                ScheduleReconnect();
            });
        };
        websocket.OnMessage += (bytes) =>
        {
            var jsonString = System.Text.Encoding.UTF8.GetString(bytes);

            // Try to parse the new streaming event
            ElysiaStreamEvent streamEvent = JsonUtility.FromJson<ElysiaStreamEvent>(jsonString);

            if (streamEvent.@event == "tts_stream_start")
            {
                Debug.Log("[STREAM] Started! Dialogue: " + streamEvent.dialogue + " sample_rate=" + streamEvent.sample_rate);
                // Start playback synchronously, in the same dispatch pass as the chunks/end
                // that follow. If it were deferred, a batch containing start+chunk+end would
                // run StartReceiving() (which clears the buffer) AFTER the chunks were
                // appended, wiping the turn's audio.
                if (streamPlayer != null) streamPlayer.StartReceiving(streamEvent.sample_rate);

                mainThreadActions.Enqueue(() => {
                    dialoguePanel.SetActive(true);
                    internalThoughtPanel.SetActive(false);
                    expressionController.HandleExpression(streamEvent.expression);
                    gestureController.PlayGesture(streamEvent.gesture);
                    dialogueTextUI.text = streamEvent.dialogue;
                    internalThoughtTextUI.text = streamEvent.internal_thought_in_character;
                    if (!string.IsNullOrWhiteSpace(streamEvent.dialogue))
                    {
                        OnAssistantMessageAdded?.Invoke(streamEvent.dialogue);
                    }
                });
            }
            else if (streamEvent.@event == "tts_stream_chunk")
            {
                if (streamPlayer != null) streamPlayer.AddChunkBase64(streamEvent.audio_chunk_base64);
                // Step 2 will go here!
            }
            else if (streamEvent.@event == "tts_stream_end")
            {
                Debug.Log("[STREAM] Ended!");
                if (streamPlayer != null) streamPlayer.StopReceiving(); 
            }
            else if (streamEvent.@event == "user_transcript")
            {
                UserTranscriptEvent transcriptEvent = JsonUtility.FromJson<UserTranscriptEvent>(jsonString);
                if (transcriptEvent != null && !string.IsNullOrWhiteSpace(transcriptEvent.text))
                {
                    string spokenText = transcriptEvent.text.Trim();
                    mainThreadActions.Enqueue(() => OnUserMessageAdded?.Invoke(spokenText));
                }
            }
            else if (streamEvent.@event == "chat_history")
            {
                ChatHistoryEvent historyEvent = JsonUtility.FromJson<ChatHistoryEvent>(jsonString);
                ChatHistoryItem[] items = historyEvent?.messages ?? Array.Empty<ChatHistoryItem>();
                mainThreadActions.Enqueue(() => OnChatHistoryLoaded?.Invoke(items));
            }
            else if (streamEvent.@event == "llm_switched")
            {
                LlmSwitchedEvent switched = JsonUtility.FromJson<LlmSwitchedEvent>(jsonString);
                Debug.Log($"[LLM] Server switched -> model={switched.model} base_url={switched.base_url}");
            }
            else if (streamEvent.@event == "empty_transcript")
            {
                EmptyTranscriptEvent emptyEvent = JsonUtility.FromJson<EmptyTranscriptEvent>(jsonString);
                string reason = emptyEvent?.reason ?? "unknown";
                Debug.LogWarning($"[STT] Server returned empty transcript (reason={reason}).");
                mainThreadActions.Enqueue(() => OnEmptyTranscript?.Invoke(reason));
            }
            else if (streamEvent.@event == "server_error")
            {
                ServerErrorEvent errEvent = JsonUtility.FromJson<ServerErrorEvent>(jsonString);
                string code = errEvent?.code ?? "unknown";
                string msg = errEvent?.message ?? "伺服器暫時無法處理請求";
                Debug.LogWarning($"[SERVER_ERROR] code={code} req={errEvent?.request_id} msg={msg}");
                mainThreadActions.Enqueue(() => OnServerError?.Invoke(code, msg));
            }
            else
            {
                // FALLBACK: If it has no event type, it's the old legacy JSON
                Debug.Log("Received legacy JSON fallback...");
                ElysiaResponse response = JsonUtility.FromJson<ElysiaResponse>(jsonString);
                Debug.Log("Legacy response audio length: " + (response?.audio_base64?.Length ?? 0));
                mainThreadActions.Enqueue(() => {
                    StartCoroutine(PlayCharacterTurn(response));
                });
            }
        };

        await websocket.Connect();
    }

    IEnumerator PlayCharacterTurn(ElysiaResponse response)
    {
        // === Step A: Preparation ===
        if (response == null)
        {
            Debug.LogError("Cannot play turn, legacy response could not be parsed.");
            yield break;
        }

        AudioClip clip = null;
        if (!string.IsNullOrEmpty(response.audio_base64))
        {
            byte[] audioBytes = System.Convert.FromBase64String(response.audio_base64);
            clip = WavUtility.ToAudioClip(audioBytes);
            if (clip == null)
            {
                Debug.LogWarning("WAV decode returned null; displaying text without audio.");
            }
        }

        // === Step B: Set the Expression, Dialogue, and History ===
        dialoguePanel.SetActive(true);
        internalThoughtPanel.SetActive(false);

        expressionController.HandleExpression(response.expression);
        gestureController.PlayGesture(response.gesture);

        dialogueTextUI.text = response.dialogue;
        internalThoughtTextUI.text = response.internal_thought_in_character;
        if (!string.IsNullOrWhiteSpace(response.dialogue))
        {
            OnAssistantMessageAdded?.Invoke(response.dialogue);
        }

        // === Step C & D: Play Audio (if available) and Wait ===
        if (clip != null)
        {
            characterAudioSource.PlayOneShot(clip);
            yield return new WaitForSeconds(clip.length + 0.5f);
        }
        else
        {
            yield return new WaitForSeconds(2.5f);
        }

        // === Step E: Reset the State ===
        expressionController.HandleExpression("neutral");
    }


    public void OnTalkButtonPressed()
    {
        if (micRecorder.IsRecording)
        {
            StopRecordingAndSend();
        }
        else
        {
            StartRecording();
        }
    }

    void Update()
    {
        if (micRecorder.Tick())
        {
            Debug.Log($"[MIC] Reached max recording duration ({maxRecordingSeconds:F0}s); stopping and sending automatically.");
            StopRecordingAndSend();
        }

        if (websocket != null)
        {
            websocket.DispatchMessageQueue();
        }

        while (mainThreadActions.Count > 0)
        {
            Action action = mainThreadActions.Dequeue();
            action();
        }
    }

    private async void OnApplicationQuit()
    {
        isShuttingDown = true;
        if (reconnectCoroutine != null)
        {
            StopCoroutine(reconnectCoroutine);
            reconnectCoroutine = null;
        }
        micRecorder.Cancel();
        Debug.Log("[X] OnApplicationQuit closing websocket. Current state: " + (websocket != null ? websocket.State.ToString() : "null"));
        if (websocket != null) { await websocket.Close(); }
    }

    private async void OnDisable()
    {
        isShuttingDown = true;
        if (reconnectCoroutine != null)
        {
            StopCoroutine(reconnectCoroutine);
            reconnectCoroutine = null;
        }
        micRecorder.Cancel();
        if (websocket != null)
        {
            Debug.Log("[X] OnDisable closing websocket. Current state: " + websocket.State);
            await websocket.Close();
        }
    }
}
