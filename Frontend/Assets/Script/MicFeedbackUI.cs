using TMPro;
using UnityEngine;

/// <summary>
/// Provides live microphone input feedback and themeable mic button styling:
/// - Smooth concentric sonar pulse ring behind the steady mic button
/// - Live 7-bar audio sound-wave visualizer driven by ConnectionManager.CurrentMicInputLevel
/// - Recording timer and transient notice when the server reports an empty transcript
/// </summary>
public class MicFeedbackUI : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private ConnectionManager connectionManager;
    [SerializeField] private ChatUITheme activeTheme;
    [SerializeField] private RectTransform micButtonTransform;
    [SerializeField] private UnityEngine.UI.Image micButtonBackground;
    [SerializeField] private UnityEngine.UI.Image micButtonIcon;
    [SerializeField] private RectTransform pulseRingTransform;
    [SerializeField] private UnityEngine.UI.Image pulseRingImage;
    [SerializeField] private GameObject statusPill;
    [SerializeField] private GameObject waveBarsContainer;
    [SerializeField] private RectTransform[] waveBars;
    [SerializeField] private UnityEngine.UI.Image[] waveBarImages;
    [SerializeField] private TMP_Text statusText;
    [SerializeField] private UnityEngine.UI.Image statusBackground;

    [Header("Sound Wave Tuning")]
    [SerializeField] private float levelGain = 6.0f;
    [SerializeField] private float voiceDetectedThreshold = 0.08f;
    [SerializeField] private float maxRingScale = 1.55f;
    [SerializeField] private float minWaveBarHeight = 5f;
    [SerializeField] private float maxWaveBarHeight = 24f;
    [SerializeField] private float emptyNoticeDurationSeconds = 3.0f;

    private float smoothedLevel = 0f;
    private float recordingElapsed = 0f;
    private float voiceHoldTimer = 0f;
    private bool isWaitingProcessing = false;
    private float noticeTimer = 0f;

    // Symmetrical center-weighted envelope + distinct motion speeds so the 7 bars dance naturally.
    private static readonly float[] BarWeights = { 0.48f, 0.74f, 0.92f, 1.0f, 0.92f, 0.74f, 0.48f };
    private static readonly float[] BarSpeeds = { 9.5f, 12.2f, 14.8f, 11.4f, 15.6f, 13.0f, 10.1f };
    private static readonly float[] BarPhases = { 0.0f, 1.1f, 2.3f, 0.6f, 3.1f, 1.9f, 4.2f };

    private static readonly Color DefaultIdleRingColor = new Color(0.95f, 0.35f, 0.45f, 0.32f);
    private static readonly Color DefaultActiveRingColor = new Color(1.0f, 0.56f, 0.78f, 0.85f);
    private static readonly Color RecordingBadgeColor = new Color(0.11f, 0.12f, 0.18f, 0.90f);
    private static readonly Color VoiceActiveBadgeColor = new Color(0.24f, 0.14f, 0.28f, 0.94f);
    private static readonly Color WarningBadgeColor = new Color(0.45f, 0.25f, 0.10f, 0.92f);

    private void Awake()
    {
        if (connectionManager == null)
        {
            connectionManager = FindObjectOfType<ConnectionManager>();
        }
    }

    private void OnEnable()
    {
        if (connectionManager != null)
        {
            connectionManager.OnRecordingStateChanged += HandleRecordingStateChanged;
            connectionManager.OnTurnSubmitted += HandleTurnSubmitted;
            connectionManager.OnAssistantMessageAdded += HandleAssistantMessageAdded;
            connectionManager.OnEmptyTranscript += HandleEmptyTranscript;
            connectionManager.OnServerError += HandleServerError;
        }

        ApplyTheme(activeTheme);
        ResetVisuals();
    }

    private void OnDisable()
    {
        if (connectionManager != null)
        {
            connectionManager.OnRecordingStateChanged -= HandleRecordingStateChanged;
            connectionManager.OnTurnSubmitted -= HandleTurnSubmitted;
            connectionManager.OnAssistantMessageAdded -= HandleAssistantMessageAdded;
            connectionManager.OnEmptyTranscript -= HandleEmptyTranscript;
            connectionManager.OnServerError -= HandleServerError;
        }
    }

    public void ApplyTheme(ChatUITheme theme)
    {
        activeTheme = theme;
        UpdateMicButtonAppearance(connectionManager != null && connectionManager.IsRecording);
    }

    private void Update()
    {
        bool recording = connectionManager != null && connectionManager.IsRecording;

        if (recording)
        {
            recordingElapsed += Time.unscaledDeltaTime;
            float rawLevel = Mathf.Clamp01(connectionManager.CurrentMicInputLevel * levelGain);
            smoothedLevel = Mathf.Lerp(smoothedLevel, rawLevel, Time.unscaledDeltaTime * 16f);

            if (rawLevel >= voiceDetectedThreshold)
            {
                voiceHoldTimer = 0.35f;
            }
            else if (voiceHoldTimer > 0f)
            {
                voiceHoldTimer = Mathf.Max(0f, voiceHoldTimer - Time.unscaledDeltaTime);
            }

            bool voiceHeard = voiceHoldTimer > 0f;
            UpdateRecordingVisuals(smoothedLevel, voiceHeard);
            return;
        }

        smoothedLevel = Mathf.Lerp(smoothedLevel, 0f, Time.unscaledDeltaTime * 12f);
        if (pulseRingTransform != null && pulseRingTransform.gameObject.activeSelf)
        {
            pulseRingTransform.gameObject.SetActive(false);
        }

        if (noticeTimer > 0f)
        {
            noticeTimer -= Time.unscaledDeltaTime;
            if (noticeTimer <= 0f && !isWaitingProcessing)
            {
                SetStatusPill(false, showWaveBars: false, string.Empty, RecordingBadgeColor);
            }
        }
    }

    private void HandleRecordingStateChanged(bool recording)
    {
        UpdateMicButtonAppearance(recording);

        if (recording)
        {
            recordingElapsed = 0f;
            smoothedLevel = 0f;
            voiceHoldTimer = 0f;
            noticeTimer = 0f;
            isWaitingProcessing = false;
            if (pulseRingTransform != null)
            {
                pulseRingTransform.gameObject.SetActive(true);
            }
            SetStatusPill(true, showWaveBars: true, "00:00", RecordingBadgeColor);
        }
        else
        {
            if (pulseRingTransform != null)
            {
                pulseRingTransform.gameObject.SetActive(false);
            }
        }
    }

    private void HandleTurnSubmitted()
    {
        if (connectionManager != null && connectionManager.IsRecording) return;
        isWaitingProcessing = true;
        noticeTimer = 0f;
        SetStatusPill(true, showWaveBars: false, "辨識與思考中...", RecordingBadgeColor);
    }

    private void HandleAssistantMessageAdded(string _)
    {
        isWaitingProcessing = false;
        if (noticeTimer <= 0f && (connectionManager == null || !connectionManager.IsRecording))
        {
            SetStatusPill(false, showWaveBars: false, string.Empty, RecordingBadgeColor);
        }
    }

    private void HandleEmptyTranscript(string reason)
    {
        isWaitingProcessing = false;
        noticeTimer = emptyNoticeDurationSeconds;
        string msg = reason == "empty_audio"
            ? "錄音太短，請再按一次"
            : "沒聽到聲音，請再說一次";
        SetStatusPill(true, showWaveBars: false, msg, WarningBadgeColor);
    }

    private void HandleServerError(string code, string message)
    {
        isWaitingProcessing = false;
        noticeTimer = emptyNoticeDurationSeconds;
        string msg = string.IsNullOrWhiteSpace(message) ? "伺服器暫時忙碌，請稍候" : message;
        SetStatusPill(true, showWaveBars: false, msg, WarningBadgeColor);
    }

    private void UpdateMicButtonAppearance(bool recording)
    {
        if (activeTheme == null || micButtonBackground == null || micButtonIcon == null) return;

        micButtonIcon.sprite = activeTheme.micIcon;
        if (activeTheme.useFullArtButtons)
        {
            micButtonBackground.color = new Color(1f, 1f, 1f, 0f);
            micButtonIcon.color = recording ? new Color(1f, 0.86f, 0.93f, 1f) : Color.white;
            SetIconInset(micButtonIcon.rectTransform, 0f);
        }
        else
        {
            if (activeTheme.circleButtonBackground != null)
            {
                micButtonBackground.sprite = activeTheme.circleButtonBackground;
            }
            micButtonBackground.color = recording ? activeTheme.micRecordingBgColor : activeTheme.micIdleBgColor;
            micButtonIcon.color = Color.white;
            SetIconInset(micButtonIcon.rectTransform, 11f);
        }
    }

    private static void SetIconInset(RectTransform rt, float pad)
    {
        if (rt == null) return;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(pad, pad);
        rt.offsetMax = new Vector2(-pad, -pad);
    }

    private void UpdateRecordingVisuals(float level, bool voiceHeard)
    {
        float t = Time.unscaledTime;
        float idleBreath = 0.035f * Mathf.Sin(t * 4.5f);
        Color idleRing = activeTheme != null ? activeTheme.pulseIdleColor : DefaultIdleRingColor;
        Color activeRing = activeTheme != null ? activeTheme.pulseActiveColor : DefaultActiveRingColor;

        // Smooth sonar pulse ring behind the steady mic button (no button shaking).
        if (pulseRingTransform != null)
        {
            if (!pulseRingTransform.gameObject.activeSelf)
            {
                pulseRingTransform.gameObject.SetActive(true);
            }
            float ringScale = Mathf.Lerp(1.06f, maxRingScale, level) + idleBreath;
            pulseRingTransform.localScale = new Vector3(ringScale, ringScale, 1f);
        }

        if (pulseRingImage != null)
        {
            pulseRingImage.color = Color.Lerp(idleRing, activeRing, voiceHeard ? Mathf.Max(0.45f, level) : level);
        }

        // Animate the 7 live sound-wave equalizer bars.
        if (waveBars != null)
        {
            Color barIdleColor = new Color(idleRing.r, idleRing.g, idleRing.b, 0.72f);
            Color barActiveColor = new Color(activeRing.r, activeRing.g, activeRing.b, 1.0f);

            for (int i = 0; i < waveBars.Length; i++)
            {
                RectTransform bar = waveBars[i];
                if (bar == null) continue;

                float weight = BarWeights[i % BarWeights.Length];
                float speed = BarSpeeds[i % BarSpeeds.Length];
                float phase = BarPhases[i % BarPhases.Length];

                // Gentle idle ripple when silent; dynamic voice-driven waveform when speaking.
                float waveOsc = 0.5f + 0.5f * Mathf.Sin(t * speed + phase);
                float idleFactor = 0.08f * waveOsc * weight;
                float voiceFactor = Mathf.Clamp01(level * (0.45f + 0.75f * waveOsc) * weight);
                float combined = Mathf.Clamp01(Mathf.Max(idleFactor, voiceFactor));

                float targetHeight = Mathf.Lerp(minWaveBarHeight, maxWaveBarHeight, combined);
                Vector2 sz = bar.sizeDelta;
                bar.sizeDelta = new Vector2(sz.x, Mathf.Lerp(sz.y, targetHeight, Time.unscaledDeltaTime * 20f));

                if (waveBarImages != null && i < waveBarImages.Length && waveBarImages[i] != null)
                {
                    waveBarImages[i].color = Color.Lerp(barIdleColor, barActiveColor, voiceHeard ? Mathf.Max(0.35f, combined) : combined);
                }
            }
        }

        int totalSec = Mathf.FloorToInt(recordingElapsed);
        int mins = totalSec / 60;
        int secs = totalSec % 60;
        SetStatusPill(
            true,
            showWaveBars: true,
            $"{mins:00}:{secs:00}",
            voiceHeard ? VoiceActiveBadgeColor : RecordingBadgeColor
        );
    }

    private void SetStatusPill(bool visible, bool showWaveBars, string message, Color bgColor)
    {
        if (statusPill != null)
        {
            statusPill.SetActive(visible);
        }
        if (waveBarsContainer != null)
        {
            waveBarsContainer.SetActive(visible && showWaveBars);
        }
        if (visible && statusText != null)
        {
            statusText.text = message;
        }
        if (visible && statusBackground != null)
        {
            statusBackground.color = bgColor;
        }
    }

    private void ResetVisuals()
    {
        UpdateMicButtonAppearance(false);
        if (pulseRingTransform != null)
        {
            pulseRingTransform.gameObject.SetActive(false);
            pulseRingTransform.localScale = Vector3.one;
        }
        SetStatusPill(false, showWaveBars: false, string.Empty, RecordingBadgeColor);
    }
}
