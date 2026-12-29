using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TextCore.LowLevel;

/// <summary>
/// Manages the collapsible conversation history ScrollView, text input bar, global TTS toggle,
/// runtime OS CJK font fallback, and ChatUITheme styling.
/// </summary>
public class ChatHistoryUI : MonoBehaviour
{
    [Header("Core Reference")]
    [SerializeField] private ConnectionManager connectionManager;
    [SerializeField] private ChatUITheme activeTheme;

    [Header("History Panel")]
    [SerializeField] private GameObject historyPanel;
    [SerializeField] private UnityEngine.UI.Image historyPanelBg;
    [SerializeField] private UnityEngine.UI.Image headerBg;
    [SerializeField] private UnityEngine.UI.Image scrollbarHandle;
    [SerializeField] private UnityEngine.UI.Button historyToggleButton;
    [SerializeField] private UnityEngine.UI.Image historyToggleBg;
    [SerializeField] private TMP_Text historyToggleLabel;
    [SerializeField] private UnityEngine.UI.ScrollRect scrollRect;
    [SerializeField] private RectTransform messageContentRoot;
    [SerializeField] private TMP_Text statusText;

    [Header("Input Bar")]
    [SerializeField] private UnityEngine.UI.Image inputBarBg;
    [SerializeField] private UnityEngine.UI.Image inputFieldBg;
    [SerializeField] private TMP_InputField messageInputField;
    [SerializeField] private UnityEngine.UI.Button sendButton;
    [SerializeField] private UnityEngine.UI.Image sendButtonBg;
    [SerializeField] private UnityEngine.UI.Button ttsToggleButton;
    [SerializeField] private TMP_Text ttsToggleLabel;
    [SerializeField] private UnityEngine.UI.Image ttsToggleBackground;
    [SerializeField] private UnityEngine.UI.Image ttsToggleIconImage;

    [Header("External Themed Buttons")]
    [SerializeField] private UnityEngine.UI.Image thoughtButtonBg;
    [SerializeField] private UnityEngine.UI.Image thoughtButtonIcon;

    [Header("Display Settings")]
    [SerializeField] private TMP_FontAsset messageFont;
    [SerializeField] private string userDisplayName = "你";
    [SerializeField] private string assistantDisplayName = "昔漣";
    [SerializeField] private int maxVisibleMessages = 100;
    [SerializeField] private float bodyFontSize = 15f;
    [SerializeField] private float senderFontSize = 13f;

    private readonly List<GameObject> spawnedMessages = new List<GameObject>();
    private bool isWaitingReply = false;
    private Coroutine scrollToBottomCoroutine;
    private TMP_FontAsset runtimeOsFallbackFont;

    private static readonly Color FallbackUserBubbleColor = new Color(0.15f, 0.27f, 0.44f, 0.92f);
    private static readonly Color FallbackAssistantBubbleColor = new Color(0.28f, 0.16f, 0.31f, 0.92f);
    private static readonly Color FallbackUserNameColor = new Color(0.56f, 0.84f, 1.0f, 1f);
    private static readonly Color FallbackAssistantNameColor = new Color(1.0f, 0.72f, 0.86f, 1f);
    private static readonly Color FallbackBodyTextColor = new Color(0.96f, 0.97f, 0.99f, 1f);
    private static readonly Color FallbackTtsOnColor = new Color(0.76f, 0.36f, 0.56f, 0.95f);
    private static readonly Color FallbackTtsOffColor = new Color(0.22f, 0.25f, 0.32f, 0.92f);

    /// <summary>
    /// Returns true whenever any TMP_InputField or legacy InputField currently has keyboard focus.
    /// Used by keyboard test/movement scripts to avoid triggering hotkeys while typing.
    /// </summary>
    public static bool IsTextInputFocused()
    {
        EventSystem current = EventSystem.current;
        if (current == null) return false;

        GameObject selected = current.currentSelectedGameObject;
        if (selected == null) return false;

        TMP_InputField tmpField = selected.GetComponent<TMP_InputField>();
        if (tmpField != null && tmpField.isFocused) return true;

        UnityEngine.UI.InputField legacyField = selected.GetComponent<UnityEngine.UI.InputField>();
        return legacyField != null && legacyField.isFocused;
    }

    private void Awake()
    {
        if (connectionManager == null)
        {
            connectionManager = FindObjectOfType<ConnectionManager>();
        }

        EnsureRuntimeOsCjkFallback();
    }

    private void OnEnable()
    {
        if (connectionManager != null)
        {
            connectionManager.OnConnectionStateChanged += HandleConnectionStateChanged;
            connectionManager.OnChatHistoryLoaded += HandleChatHistoryLoaded;
            connectionManager.OnUserMessageAdded += HandleUserMessageAdded;
            connectionManager.OnAssistantMessageAdded += HandleAssistantMessageAdded;
            connectionManager.OnTurnSubmitted += HandleTurnSubmitted;
            connectionManager.OnEmptyTranscript += HandleEmptyTranscript;
            connectionManager.OnServerError += HandleServerError;
            connectionManager.OnTtsEnabledChanged += HandleTtsEnabledChanged;
        }

        if (sendButton != null)
        {
            sendButton.onClick.AddListener(SubmitCurrentInput);
        }
        if (historyToggleButton != null)
        {
            historyToggleButton.onClick.AddListener(ToggleHistoryPanel);
        }
        if (ttsToggleButton != null)
        {
            ttsToggleButton.onClick.AddListener(ToggleTtsEnabled);
        }
        if (messageInputField != null)
        {
            messageInputField.onSubmit.AddListener(HandleInputSubmitted);
        }

        ApplyTheme(activeTheme);
        RefreshHistoryToggleVisual();
        RefreshTtsToggleVisual();
        UpdateStatusLabel(connectionManager != null && connectionManager.IsConnected ? "已連線" : "連線中...");
    }

    private void OnDisable()
    {
        if (connectionManager != null)
        {
            connectionManager.OnConnectionStateChanged -= HandleConnectionStateChanged;
            connectionManager.OnChatHistoryLoaded -= HandleChatHistoryLoaded;
            connectionManager.OnUserMessageAdded -= HandleUserMessageAdded;
            connectionManager.OnAssistantMessageAdded -= HandleAssistantMessageAdded;
            connectionManager.OnTurnSubmitted -= HandleTurnSubmitted;
            connectionManager.OnEmptyTranscript -= HandleEmptyTranscript;
            connectionManager.OnServerError -= HandleServerError;
            connectionManager.OnTtsEnabledChanged -= HandleTtsEnabledChanged;
        }

        if (sendButton != null)
        {
            sendButton.onClick.RemoveListener(SubmitCurrentInput);
        }
        if (historyToggleButton != null)
        {
            historyToggleButton.onClick.RemoveListener(ToggleHistoryPanel);
        }
        if (ttsToggleButton != null)
        {
            ttsToggleButton.onClick.RemoveListener(ToggleTtsEnabled);
        }
        if (messageInputField != null)
        {
            messageInputField.onSubmit.RemoveListener(HandleInputSubmitted);
        }
    }

    private void OnDestroy()
    {
        CleanupRuntimeOsCjkFallback();
    }

    private void Update()
    {
        // Support pressing Enter / KeypadEnter directly in single-line mode even when IME commits.
        if (messageInputField != null && messageInputField.isFocused)
        {
            bool enterPressed = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (enterPressed && !shiftHeld)
            {
                SubmitCurrentInput();
            }
        }
    }

    public void ApplyTheme(ChatUITheme theme)
    {
        activeTheme = theme;
        if (theme == null) return;

        userDisplayName = string.IsNullOrEmpty(theme.userDisplayName) ? "你" : theme.userDisplayName;
        assistantDisplayName = string.IsNullOrEmpty(theme.assistantDisplayName) ? "昔漣" : theme.assistantDisplayName;

        if (historyPanelBg != null) historyPanelBg.color = theme.panelBgColor;
        if (headerBg != null) headerBg.color = theme.headerBgColor;
        if (inputBarBg != null) inputBarBg.color = theme.panelBgColor;
        if (inputFieldBg != null) inputFieldBg.color = theme.inputBgColor;
        if (sendButtonBg != null) sendButtonBg.color = theme.primaryButtonColor;
        if (historyToggleBg != null) historyToggleBg.color = theme.secondaryButtonColor;
        if (scrollbarHandle != null) scrollbarHandle.color = theme.scrollbarHandleColor;

        if (thoughtButtonBg != null && thoughtButtonIcon != null)
        {
            if (theme.useFullArtButtons)
            {
                thoughtButtonBg.color = new Color(1f, 1f, 1f, 0f);
                thoughtButtonIcon.sprite = theme.thoughtIcon;
                thoughtButtonIcon.color = Color.white;
                SetIconInset(thoughtButtonIcon.rectTransform, 0f);
            }
            else
            {
                if (theme.circleButtonBackground != null) thoughtButtonBg.sprite = theme.circleButtonBackground;
                thoughtButtonBg.color = theme.thoughtBgColor;
                thoughtButtonIcon.sprite = theme.thoughtIcon;
                thoughtButtonIcon.color = Color.white;
                SetIconInset(thoughtButtonIcon.rectTransform, 11f);
            }
        }

        RefreshTtsToggleVisual();
    }

    public void ToggleHistoryPanel()
    {
        if (historyPanel == null) return;
        SetHistoryPanelVisible(!historyPanel.activeSelf);
    }

    public void SetHistoryPanelVisible(bool visible)
    {
        if (historyPanel == null) return;
        historyPanel.SetActive(visible);
        RefreshHistoryToggleVisual();
        if (visible)
        {
            RequestScrollToBottom();
        }
    }

    public void ToggleTtsEnabled()
    {
        if (connectionManager != null)
        {
            connectionManager.ToggleTtsEnabled();
        }
        RefreshTtsToggleVisual();
    }

    public void SubmitCurrentInput()
    {
        if (messageInputField == null || connectionManager == null) return;

        string text = messageInputField.text;
        if (string.IsNullOrWhiteSpace(text)) return;

        if (!connectionManager.IsConnected)
        {
            UpdateStatusLabel("尚未連線");
            return;
        }

        connectionManager.SendTextMessage(text);
        messageInputField.text = string.Empty;

        if (Application.isMobilePlatform)
        {
            messageInputField.DeactivateInputField();
            if (EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }
        }
        else
        {
            messageInputField.ActivateInputField();
        }
    }

    private void HandleInputSubmitted(string _)
    {
        SubmitCurrentInput();
    }

    private void HandleConnectionStateChanged(bool connected)
    {
        isWaitingReply = false;
        UpdateStatusLabel(connected ? "已連線" : "已斷線");
    }

    private void HandleTtsEnabledChanged(bool _)
    {
        RefreshTtsToggleVisual();
    }

    private void HandleTurnSubmitted()
    {
        isWaitingReply = true;
        UpdateStatusLabel("思考中...");
    }

    private void HandleEmptyTranscript(string _)
    {
        isWaitingReply = false;
        UpdateStatusLabel(connectionManager != null && connectionManager.IsConnected ? "已連線" : "已斷線");
    }

    private void HandleServerError(string code, string message)
    {
        isWaitingReply = false;
        UpdateStatusLabel(string.IsNullOrWhiteSpace(message) ? "伺服器忙碌中" : message);
    }

    private void HandleChatHistoryLoaded(ChatHistoryItem[] items)
    {
        ClearMessages();
        if (items == null) return;

        for (int i = 0; i < items.Length; i++)
        {
            ChatHistoryItem item = items[i];
            if (item == null || string.IsNullOrWhiteSpace(item.text)) continue;

            bool isUser = string.Equals(item.role, "user", System.StringComparison.OrdinalIgnoreCase);
            AppendMessageBubble(isUser, item.text);
        }

        RequestScrollToBottom();
    }

    private void HandleUserMessageAdded(string text)
    {
        AppendMessageBubble(isUser: true, text: text);
        RequestScrollToBottom();
    }

    private void HandleAssistantMessageAdded(string dialogue)
    {
        isWaitingReply = false;
        UpdateStatusLabel(connectionManager != null && connectionManager.IsConnected ? "已連線" : "已斷線");
        AppendMessageBubble(isUser: false, text: dialogue);
        RequestScrollToBottom();
    }

    private void ClearMessages()
    {
        for (int i = 0; i < spawnedMessages.Count; i++)
        {
            if (spawnedMessages[i] != null)
            {
                Destroy(spawnedMessages[i]);
            }
        }
        spawnedMessages.Clear();

        if (messageContentRoot != null)
        {
            for (int i = messageContentRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(messageContentRoot.GetChild(i).gameObject);
            }
        }
    }

    private void AppendMessageBubble(bool isUser, string text)
    {
        if (messageContentRoot == null || string.IsNullOrWhiteSpace(text)) return;

        int cap = Mathf.Max(10, maxVisibleMessages);
        while (spawnedMessages.Count >= cap)
        {
            GameObject oldest = spawnedMessages[0];
            spawnedMessages.RemoveAt(0);
            if (oldest != null) Destroy(oldest);
        }

        Color bubbleColor = activeTheme != null
            ? (isUser ? activeTheme.userBubbleColor : activeTheme.assistantBubbleColor)
            : (isUser ? FallbackUserBubbleColor : FallbackAssistantBubbleColor);
        Color nameColor = activeTheme != null
            ? (isUser ? activeTheme.userNameColor : activeTheme.assistantNameColor)
            : (isUser ? FallbackUserNameColor : FallbackAssistantNameColor);
        Color bodyColor = activeTheme != null ? activeTheme.bodyTextColor : FallbackBodyTextColor;

        GameObject bubbleObj = new GameObject(isUser ? "UserMessage" : "AssistantMessage", typeof(RectTransform));
        bubbleObj.transform.SetParent(messageContentRoot, false);

        UnityEngine.UI.Image bg = bubbleObj.AddComponent<UnityEngine.UI.Image>();
        bg.color = bubbleColor;
        bg.raycastTarget = false;

        UnityEngine.UI.VerticalLayoutGroup layout = bubbleObj.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
        layout.padding = new RectOffset(10, 10, 7, 8);
        layout.spacing = 3f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        // Sender label
        GameObject senderObj = new GameObject("Sender", typeof(RectTransform));
        senderObj.transform.SetParent(bubbleObj.transform, false);
        TextMeshProUGUI senderTmp = senderObj.AddComponent<TextMeshProUGUI>();
        ApplyFont(senderTmp);
        senderTmp.text = isUser ? userDisplayName : assistantDisplayName;
        senderTmp.fontSize = senderFontSize;
        senderTmp.fontStyle = FontStyles.Bold;
        senderTmp.color = nameColor;
        senderTmp.alignment = isUser ? TextAlignmentOptions.Right : TextAlignmentOptions.Left;
        senderTmp.raycastTarget = false;

        // Message body
        GameObject bodyObj = new GameObject("Body", typeof(RectTransform));
        bodyObj.transform.SetParent(bubbleObj.transform, false);
        TextMeshProUGUI bodyTmp = bodyObj.AddComponent<TextMeshProUGUI>();
        ApplyFont(bodyTmp);
        bodyTmp.text = text.Trim();
        bodyTmp.fontSize = bodyFontSize;
        bodyTmp.color = bodyColor;
        bodyTmp.enableWordWrapping = true;
        bodyTmp.alignment = TextAlignmentOptions.Left;
        bodyTmp.raycastTarget = false;

        spawnedMessages.Add(bubbleObj);
    }

    private void ApplyFont(TMP_Text label)
    {
        if (label != null && messageFont != null)
        {
            label.font = messageFont;
        }
    }

    private void RefreshHistoryToggleVisual()
    {
        if (historyToggleLabel == null || historyPanel == null) return;
        historyToggleLabel.text = historyPanel.activeSelf ? "隱藏紀錄" : "對話紀錄";
    }

    private void RefreshTtsToggleVisual()
    {
        bool ttsOn = connectionManager == null || connectionManager.TtsEnabled;

        if (ttsToggleIconImage != null && activeTheme != null && activeTheme.ttsOnIcon != null)
        {
            ttsToggleIconImage.gameObject.SetActive(true);
            ttsToggleIconImage.sprite = ttsOn ? activeTheme.ttsOnIcon : (activeTheme.ttsOffIcon ?? activeTheme.ttsOnIcon);
            ttsToggleIconImage.color = Color.white;
            if (ttsToggleLabel != null) ttsToggleLabel.gameObject.SetActive(false);

            if (ttsToggleBackground != null)
            {
                if (activeTheme.useFullArtButtons)
                {
                    ttsToggleBackground.color = new Color(1f, 1f, 1f, 0f);
                    SetIconInset(ttsToggleIconImage.rectTransform, 0f);
                }
                else
                {
                    ttsToggleBackground.color = ttsOn ? activeTheme.ttsOnBgColor : activeTheme.ttsOffBgColor;
                    SetIconInset(ttsToggleIconImage.rectTransform, 7f);
                }
            }
            return;
        }

        if (ttsToggleIconImage != null) ttsToggleIconImage.gameObject.SetActive(false);
        if (ttsToggleLabel != null)
        {
            ttsToggleLabel.gameObject.SetActive(true);
            ttsToggleLabel.text = ttsOn ? "播音" : "純字";
        }
        if (ttsToggleBackground != null)
        {
            Color onCol = activeTheme != null ? activeTheme.ttsOnBgColor : FallbackTtsOnColor;
            Color offCol = activeTheme != null ? activeTheme.ttsOffBgColor : FallbackTtsOffColor;
            ttsToggleBackground.color = ttsOn ? onCol : offCol;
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

    private void UpdateStatusLabel(string status)
    {
        if (statusText == null) return;
        statusText.text = isWaitingReply ? "思考中..." : status;
    }

    /// <summary>
    /// Adds a runtime OS CJK dynamic fallback font so any Traditional Chinese, Cantonese,
    /// or special symbol missing from NotoSansSC renders cleanly instead of showing a square box.
    /// Cleaned up on OnDestroy so the primary font asset on disk is never modified.
    /// </summary>
    private void EnsureRuntimeOsCjkFallback()
    {
        if (messageFont == null || runtimeOsFallbackFont != null) return;

        string[] preferredOsFonts =
        {
            "Noto Sans CJK TC",
            "Noto Sans CJK SC",
            "Noto Sans CJK",
            "Microsoft JhengHei",
            "Microsoft YaHei",
            "PingFang TC",
            "Droid Sans Fallback",
            "sans-serif",
            "Segoe UI",
            "Arial",
        };

        Font osFont = Font.CreateDynamicFontFromOSFont(preferredOsFonts, 42);
        if (osFont == null) return;

        runtimeOsFallbackFont = TMP_FontAsset.CreateFontAsset(
            osFont,
            42,
            4,
            GlyphRenderMode.SDFAA,
            1024,
            1024,
            AtlasPopulationMode.Dynamic,
            true
        );

        if (runtimeOsFallbackFont == null) return;

        if (messageFont.fallbackFontAssetTable == null)
        {
            messageFont.fallbackFontAssetTable = new List<TMP_FontAsset>();
        }
        if (!messageFont.fallbackFontAssetTable.Contains(runtimeOsFallbackFont))
        {
            messageFont.fallbackFontAssetTable.Add(runtimeOsFallbackFont);
        }
    }

    private void CleanupRuntimeOsCjkFallback()
    {
        if (runtimeOsFallbackFont == null) return;
        if (messageFont != null && messageFont.fallbackFontAssetTable != null)
        {
            messageFont.fallbackFontAssetTable.Remove(runtimeOsFallbackFont);
        }
        Destroy(runtimeOsFallbackFont);
        runtimeOsFallbackFont = null;
    }

    private void RequestScrollToBottom()
    {
        if (!isActiveAndEnabled || scrollRect == null) return;
        if (scrollToBottomCoroutine != null)
        {
            StopCoroutine(scrollToBottomCoroutine);
        }
        scrollToBottomCoroutine = StartCoroutine(ScrollToBottomNextFrame());
    }

    private IEnumerator ScrollToBottomNextFrame()
    {
        yield return null;
        Canvas.ForceUpdateCanvases();
        if (messageContentRoot != null)
        {
            UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(messageContentRoot);
        }
        if (scrollRect != null)
        {
            scrollRect.verticalNormalizedPosition = 0f;
        }
        scrollToBottomCoroutine = null;
    }
}
