using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TextCore.LowLevel;

/// <summary>
/// Editor utility that generates and wires:
/// - Standardized Chat History UI (with sleek vertical Scrollbar), Text Input Bar, and Global TTS button
/// - Microphone Feedback visuals (concentric pulse ring + 7-bar live sound wave + status pill)
/// - Dynamic CJK Font Fallback on NotoSansSC-Regular SDF to eliminate missing-glyph boxes
/// - Standard DefaultTheme (Modern Minimal) ChatUITheme ScriptableObject asset
/// </summary>
public static class ChatUISetupTool
{
    private const string ChatRootName = "ChatUIRoot";
    private const string MicPulseRingName = "MicPulseRing";
    private const string MicStatusPillName = "MicStatusPill";
    private const string ButtonIconChildName = "ThemedIcon";

    private const string ChineseFontAssetPath = "Assets/NotoSansSC-Regular SDF.asset";
    private const string ChineseTtfPath = "Assets/NotoSansSC-Regular.ttf";
    private const string DynamicFallbackFontPath = "Assets/NotoSansSC-DynamicFallback.asset";

    private const string ThemesFolderPath = "Assets/UI/Themes";
    private const string DefaultThemePath = "Assets/UI/Themes/DefaultTheme.asset";

    private const string DefaultIconsFolder = "Assets/UI/Icons/Default";

    private static readonly Color TextPrimaryColor = new Color(0.96f, 0.97f, 0.99f, 1f);
    private static readonly Color TextMutedColor = new Color(0.72f, 0.76f, 0.84f, 0.9f);

    [MenuItem("Tools/Elysia/Setup Chat UI")]
    public static void SetupChatUI()
    {
        Canvas canvas = Object.FindObjectOfType<Canvas>();
        if (canvas == null)
        {
            EditorUtility.DisplayDialog("Setup Chat UI", "找不到 Canvas，請先開啟 SampleScene.unity。", "確定");
            return;
        }

        ConnectionManager connectionManager = Object.FindObjectOfType<ConnectionManager>();
        if (connectionManager == null)
        {
            EditorUtility.DisplayDialog("Setup Chat UI", "找不到 ConnectionManager，請先確認場景中有 SystemManagers。", "確定");
            return;
        }

        EnsureIconImportSettings();
        EnsureDynamicFontFallback();
        ConfigureMobileCanvasScaler(canvas);
        ConfigureAndroidPortraitOrientation();
        ChatUITheme activeTheme = EnsureDefaultThemeAsset();

        TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(ChineseFontAssetPath);
        if (font == null)
        {
            font = TMP_Settings.defaultFontAsset;
            Debug.LogWarning($"[ChatUISetup] 未在 {ChineseFontAssetPath} 找到中文字型，改用 TMP 預設字型。");
        }

        Sprite roundedSprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
        Sprite circleSprite = AssetDatabase.LoadAssetAtPath<Sprite>($"{DefaultIconsFolder}/circle_bg.png")
            ?? AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd");

        // Clean up any previous generated objects so re-running is idempotent.
        RemoveGeneratedObjects(canvas.transform);

        // --- 1. Root container stretching across Canvas ---
        GameObject chatRoot = CreateUIObject(ChatRootName, canvas.transform);
        RectTransform rootRt = chatRoot.GetComponent<RectTransform>();
        StretchFull(rootRt);

        // --- 2. Top-left Toggle Button ---
        GameObject toggleBtnObj = CreateButton(
            "HistoryToggleButton",
            chatRoot.transform,
            roundedSprite,
            activeTheme.secondaryButtonColor,
            font,
            "隱藏紀錄",
            14f,
            out UnityEngine.UI.Button historyToggleBtn,
            out TextMeshProUGUI historyToggleLabel,
            out UnityEngine.UI.Image historyToggleBg
        );
        RectTransform toggleRt = toggleBtnObj.GetComponent<RectTransform>();
        toggleRt.anchorMin = new Vector2(0f, 1f);
        toggleRt.anchorMax = new Vector2(0f, 1f);
        toggleRt.pivot = new Vector2(0f, 1f);
        toggleRt.anchoredPosition = new Vector2(16f, -16f);
        toggleRt.sizeDelta = new Vector2(104f, 36f);

        // --- 3. Left-side Collapsible Chat History Panel ---
        GameObject historyPanel = CreateUIObject("ChatHistoryPanel", chatRoot.transform);
        RectTransform panelRt = historyPanel.GetComponent<RectTransform>();
        panelRt.anchorMin = new Vector2(0f, 0f);
        panelRt.anchorMax = new Vector2(0f, 1f);
        panelRt.pivot = new Vector2(0f, 0.5f);
        panelRt.offsetMin = new Vector2(16f, 72f);   // Left=16, Bottom=72 (above ChatInputBar)
        panelRt.offsetMax = new Vector2(332f, -60f); // Width=316, Top=60 (below ToggleButton)

        UnityEngine.UI.Image panelBg = historyPanel.AddComponent<UnityEngine.UI.Image>();
        panelBg.sprite = roundedSprite;
        panelBg.type = UnityEngine.UI.Image.Type.Sliced;
        panelBg.color = activeTheme.panelBgColor;

        // Panel Header
        GameObject headerObj = CreateUIObject("Header", historyPanel.transform);
        RectTransform headerRt = headerObj.GetComponent<RectTransform>();
        headerRt.anchorMin = new Vector2(0f, 1f);
        headerRt.anchorMax = new Vector2(1f, 1f);
        headerRt.pivot = new Vector2(0.5f, 1f);
        headerRt.anchoredPosition = Vector2.zero;
        headerRt.sizeDelta = new Vector2(0f, 36f);
        UnityEngine.UI.Image headerBg = headerObj.AddComponent<UnityEngine.UI.Image>();
        headerBg.sprite = roundedSprite;
        headerBg.type = UnityEngine.UI.Image.Type.Sliced;
        headerBg.color = activeTheme.headerBgColor;
        headerBg.raycastTarget = false;

        GameObject titleObj = CreateUIObject("TitleText", headerObj.transform);
        RectTransform titleRt = titleObj.GetComponent<RectTransform>();
        titleRt.anchorMin = new Vector2(0f, 0f);
        titleRt.anchorMax = new Vector2(0.55f, 1f);
        titleRt.offsetMin = new Vector2(12f, 0f);
        titleRt.offsetMax = Vector2.zero;
        TextMeshProUGUI titleTmp = CreateText(titleObj, font, "對話紀錄", 15f, TextPrimaryColor, TextAlignmentOptions.MidlineLeft);
        titleTmp.fontStyle = FontStyles.Bold;

        GameObject statusObj = CreateUIObject("StatusText", headerObj.transform);
        RectTransform statusRt = statusObj.GetComponent<RectTransform>();
        statusRt.anchorMin = new Vector2(0.55f, 0f);
        statusRt.anchorMax = new Vector2(1f, 1f);
        statusRt.offsetMin = Vector2.zero;
        statusRt.offsetMax = new Vector2(-12f, 0f);
        TextMeshProUGUI statusTmp = CreateText(statusObj, font, "連線中...", 12f, TextMutedColor, TextAlignmentOptions.MidlineRight);

        // ScrollView + Vertical Scrollbar
        GameObject scrollViewObj = CreateUIObject("HistoryScrollView", historyPanel.transform);
        RectTransform scrollRt = scrollViewObj.GetComponent<RectTransform>();
        scrollRt.anchorMin = Vector2.zero;
        scrollRt.anchorMax = Vector2.one;
        scrollRt.offsetMin = new Vector2(8f, 8f);
        scrollRt.offsetMax = new Vector2(-8f, -42f);

        UnityEngine.UI.ScrollRect scrollRect = scrollViewObj.AddComponent<UnityEngine.UI.ScrollRect>();
        scrollRect.horizontal = false;
        scrollRect.vertical = true;
        scrollRect.movementType = UnityEngine.UI.ScrollRect.MovementType.Clamped;
        scrollRect.scrollSensitivity = 35f;

        GameObject viewportObj = CreateUIObject("Viewport", scrollViewObj.transform);
        RectTransform viewportRt = viewportObj.GetComponent<RectTransform>();
        StretchFull(viewportRt, left: 0f, right: 10f, bottom: 0f, top: 0f);
        UnityEngine.UI.Image viewportImage = viewportObj.AddComponent<UnityEngine.UI.Image>();
        viewportImage.color = new Color(0f, 0f, 0f, 0f); // Transparent raycast target so dragging empty space scrolls
        viewportObj.AddComponent<UnityEngine.UI.RectMask2D>();

        GameObject contentObj = CreateUIObject("Content", viewportObj.transform);
        RectTransform contentRt = contentObj.GetComponent<RectTransform>();
        contentRt.anchorMin = new Vector2(0f, 1f);
        contentRt.anchorMax = new Vector2(1f, 1f);
        contentRt.pivot = new Vector2(0.5f, 1f);
        contentRt.anchoredPosition = Vector2.zero;
        contentRt.sizeDelta = new Vector2(0f, 0f);

        UnityEngine.UI.VerticalLayoutGroup contentLayout = contentObj.AddComponent<UnityEngine.UI.VerticalLayoutGroup>();
        contentLayout.padding = new RectOffset(2, 2, 4, 8);
        contentLayout.spacing = 8f;
        contentLayout.childAlignment = TextAnchor.UpperCenter;
        contentLayout.childControlWidth = true;
        contentLayout.childControlHeight = true;
        contentLayout.childForceExpandWidth = true;
        contentLayout.childForceExpandHeight = false;

        UnityEngine.UI.ContentSizeFitter contentFitter = contentObj.AddComponent<UnityEngine.UI.ContentSizeFitter>();
        contentFitter.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.Unconstrained;
        contentFitter.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;

        // Sleek 6px Vertical Scrollbar on right side of HistoryScrollView
        UnityEngine.UI.Scrollbar scrollbar = CreateVerticalScrollbar(
            scrollViewObj.transform,
            roundedSprite,
            activeTheme.scrollbarHandleColor,
            out UnityEngine.UI.Image scrollbarHandleImg
        );

        scrollRect.viewport = viewportRt;
        scrollRect.content = contentRt;
        scrollRect.verticalScrollbar = scrollbar;
        scrollRect.verticalScrollbarVisibility = UnityEngine.UI.ScrollRect.ScrollbarVisibility.AutoHide;
        scrollRect.verticalScrollbarSpacing = 2f;

        // --- 4. Bottom-left Chat Input Bar (InputField + Global TTS Toggle Icon + Send Button) ---
        GameObject inputBar = CreateUIObject("ChatInputBar", chatRoot.transform);
        RectTransform inputBarRt = inputBar.GetComponent<RectTransform>();
        inputBarRt.anchorMin = new Vector2(0f, 0f);
        inputBarRt.anchorMax = new Vector2(0f, 0f);
        inputBarRt.pivot = new Vector2(0f, 0f);
        inputBarRt.anchoredPosition = new Vector2(16f, 16f);
        inputBarRt.sizeDelta = new Vector2(316f, 48f);

        UnityEngine.UI.Image inputBarBg = inputBar.AddComponent<UnityEngine.UI.Image>();
        inputBarBg.sprite = roundedSprite;
        inputBarBg.type = UnityEngine.UI.Image.Type.Sliced;
        inputBarBg.color = activeTheme.panelBgColor;

        UnityEngine.UI.HorizontalLayoutGroup barLayout = inputBar.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
        barLayout.padding = new RectOffset(6, 6, 5, 5);
        barLayout.spacing = 6f;
        barLayout.childAlignment = TextAnchor.MiddleLeft;
        barLayout.childControlWidth = true;
        barLayout.childControlHeight = true;
        barLayout.childForceExpandWidth = false;
        barLayout.childForceExpandHeight = true;

        // TMP_InputField
        TMP_InputField inputField = CreateTmpInputField(
            inputBar.transform,
            roundedSprite,
            activeTheme.inputBgColor,
            font,
            out UnityEngine.UI.Image inputFieldBg
        );
        UnityEngine.UI.LayoutElement inputLe = inputField.gameObject.AddComponent<UnityEngine.UI.LayoutElement>();
        inputLe.flexibleWidth = 1f;
        inputLe.minWidth = 120f;

        // Global TTS Toggle Button (circular icon button)
        GameObject ttsBtnObj = CreateButton(
            "TtsToggleButton",
            inputBar.transform,
            circleSprite,
            activeTheme.ttsOnBgColor,
            font,
            "播音",
            12f,
            out UnityEngine.UI.Button ttsToggleBtn,
            out TextMeshProUGUI ttsToggleLabel,
            out UnityEngine.UI.Image ttsToggleBg
        );
        ttsToggleBg.type = UnityEngine.UI.Image.Type.Simple;
        UnityEngine.UI.LayoutElement ttsLe = ttsBtnObj.AddComponent<UnityEngine.UI.LayoutElement>();
        ttsLe.preferredWidth = 38f;
        ttsLe.minWidth = 38f;
        UnityEngine.UI.Image ttsIconImg = EnsureButtonIconChild(ttsBtnObj.transform);

        // Send Button
        GameObject sendBtnObj = CreateButton(
            "SendButton",
            inputBar.transform,
            roundedSprite,
            activeTheme.primaryButtonColor,
            font,
            "送出",
            14f,
            out UnityEngine.UI.Button sendBtn,
            out _,
            out UnityEngine.UI.Image sendButtonBg
        );
        UnityEngine.UI.LayoutElement sendLe = sendBtnObj.AddComponent<UnityEngine.UI.LayoutElement>();
        sendLe.preferredWidth = 54f;
        sendLe.minWidth = 54f;

        // --- 5. Restyle TalkButton & ToggleThoughtButton with Theme Icons + Live Sound Wave Visuals ---
        RectTransform talkButtonRt = FindTalkButtonRect(canvas.transform, connectionManager);
        UnityEngine.UI.Image talkBgImg = null;
        UnityEngine.UI.Image talkIconImg = null;
        RectTransform pulseRingRt = null;
        UnityEngine.UI.Image pulseRingImage = null;
        GameObject statusPillObj = null;
        GameObject waveContainerObj = null;
        RectTransform[] waveBarRects = null;
        UnityEngine.UI.Image[] waveBarImgs = null;
        TextMeshProUGUI micStatusTmp = null;
        UnityEngine.UI.Image micStatusBg = null;

        if (talkButtonRt != null)
        {
            talkButtonRt.sizeDelta = new Vector2(56f, 56f);
            talkBgImg = talkButtonRt.GetComponent<UnityEngine.UI.Image>();
            if (talkBgImg != null)
            {
                talkBgImg.sprite = circleSprite;
                talkBgImg.type = UnityEngine.UI.Image.Type.Simple;
            }
            talkIconImg = EnsureButtonIconChild(talkButtonRt);

            Vector2 talkCenterOffset = new Vector2(
                (0.5f - talkButtonRt.pivot.x) * talkButtonRt.sizeDelta.x,
                (0.5f - talkButtonRt.pivot.y) * talkButtonRt.sizeDelta.y
            );

            GameObject pulseObj = CreateUIObject(MicPulseRingName, talkButtonRt.parent);
            pulseRingRt = pulseObj.GetComponent<RectTransform>();
            pulseRingRt.anchorMin = talkButtonRt.anchorMin;
            pulseRingRt.anchorMax = talkButtonRt.anchorMax;
            pulseRingRt.pivot = new Vector2(0.5f, 0.5f);
            pulseRingRt.anchoredPosition = talkButtonRt.anchoredPosition + talkCenterOffset;
            pulseRingRt.sizeDelta = talkButtonRt.sizeDelta;
            pulseObj.transform.SetSiblingIndex(talkButtonRt.GetSiblingIndex());

            pulseRingImage = pulseObj.AddComponent<UnityEngine.UI.Image>();
            pulseRingImage.sprite = circleSprite;
            pulseRingImage.color = activeTheme.pulseIdleColor;
            pulseRingImage.raycastTarget = false;
            pulseObj.SetActive(false);

            statusPillObj = CreateUIObject(MicStatusPillName, talkButtonRt.parent);
            RectTransform pillRt = statusPillObj.GetComponent<RectTransform>();
            pillRt.anchorMin = talkButtonRt.anchorMin;
            pillRt.anchorMax = talkButtonRt.anchorMax;
            pillRt.pivot = new Vector2(1f, 0.5f);
            pillRt.anchoredPosition = new Vector2(
                talkButtonRt.anchoredPosition.x - talkButtonRt.sizeDelta.x - 14f,
                talkButtonRt.anchoredPosition.y + (talkButtonRt.sizeDelta.y * 0.5f)
            );
            pillRt.sizeDelta = new Vector2(162f, 38f);

            micStatusBg = statusPillObj.AddComponent<UnityEngine.UI.Image>();
            micStatusBg.sprite = roundedSprite;
            micStatusBg.type = UnityEngine.UI.Image.Type.Sliced;
            micStatusBg.color = new Color(0.11f, 0.12f, 0.18f, 0.90f);
            micStatusBg.raycastTarget = false;

            UnityEngine.UI.HorizontalLayoutGroup pillLayout = statusPillObj.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            pillLayout.padding = new RectOffset(12, 12, 5, 5);
            pillLayout.spacing = 10f;
            pillLayout.childAlignment = TextAnchor.MiddleCenter;
            pillLayout.childControlWidth = true;
            pillLayout.childControlHeight = false;
            pillLayout.childForceExpandWidth = false;
            pillLayout.childForceExpandHeight = false;

            // 7-Bar Live Sound Wave Equalizer container
            waveContainerObj = CreateUIObject("WaveBars", statusPillObj.transform);
            RectTransform waveRt = waveContainerObj.GetComponent<RectTransform>();
            waveRt.sizeDelta = new Vector2(56f, 26f);
            UnityEngine.UI.LayoutElement waveLe = waveContainerObj.AddComponent<UnityEngine.UI.LayoutElement>();
            waveLe.preferredWidth = 56f;
            waveLe.minWidth = 56f;
            waveLe.preferredHeight = 26f;

            UnityEngine.UI.HorizontalLayoutGroup waveLayout = waveContainerObj.AddComponent<UnityEngine.UI.HorizontalLayoutGroup>();
            waveLayout.spacing = 4f;
            waveLayout.childAlignment = TextAnchor.MiddleCenter;
            waveLayout.childControlWidth = false;
            waveLayout.childControlHeight = false;
            waveLayout.childForceExpandWidth = false;
            waveLayout.childForceExpandHeight = false;

            const int barCount = 7;
            waveBarRects = new RectTransform[barCount];
            waveBarImgs = new UnityEngine.UI.Image[barCount];
            for (int b = 0; b < barCount; b++)
            {
                GameObject barObj = CreateUIObject($"Bar_{b}", waveContainerObj.transform);
                RectTransform bRt = barObj.GetComponent<RectTransform>();
                bRt.sizeDelta = new Vector2(4f, 6f);
                UnityEngine.UI.Image bImg = barObj.AddComponent<UnityEngine.UI.Image>();
                bImg.sprite = roundedSprite;
                bImg.type = UnityEngine.UI.Image.Type.Sliced;
                bImg.color = activeTheme.pulseActiveColor;
                bImg.raycastTarget = false;
                waveBarRects[b] = bRt;
                waveBarImgs[b] = bImg;
            }

            GameObject pillTextObj = CreateUIObject("Text", statusPillObj.transform);
            RectTransform pillTextRt = pillTextObj.GetComponent<RectTransform>();
            pillTextRt.sizeDelta = new Vector2(72f, 24f);
            UnityEngine.UI.LayoutElement textLe = pillTextObj.AddComponent<UnityEngine.UI.LayoutElement>();
            textLe.flexibleWidth = 1f;
            textLe.preferredHeight = 24f;
            micStatusTmp = CreateText(pillTextObj, font, "00:00", 13f, TextPrimaryColor, TextAlignmentOptions.Center);
            statusPillObj.SetActive(false);
        }
        else
        {
            Debug.LogWarning("[ChatUISetup] 找不到 TalkButton，已略過麥克風音波配置。");
        }

        // Restyle ToggleThoughtButton cleanly
        RectTransform thoughtButtonRt = null;
        UnityEngine.UI.Image thoughtBgImg = null;
        UnityEngine.UI.Image thoughtIconImg = null;
        Transform thoughtTrans = canvas.transform.Find("ToggleThoughtButton");
        if (thoughtTrans != null)
        {
            thoughtButtonRt = thoughtTrans.GetComponent<RectTransform>();
            if (thoughtButtonRt != null) thoughtButtonRt.sizeDelta = new Vector2(56f, 56f);
            thoughtBgImg = thoughtTrans.GetComponent<UnityEngine.UI.Image>();
            if (thoughtBgImg != null)
            {
                thoughtBgImg.sprite = circleSprite;
                thoughtBgImg.type = UnityEngine.UI.Image.Type.Simple;
            }
            thoughtIconImg = EnsureButtonIconChild(thoughtTrans);
        }

        // Convert DialoguePanel & InternalThoughtPanel inner background/text to stretch anchors
        // so resizing the panels on Portrait mobile screens wraps text cleanly instead of overflowing.
        RectTransform dialoguePanelRt = MakePanelChildrenResponsive(connectionManager.dialoguePanel, connectionManager.dialogueTextUI);
        RectTransform internalThoughtPanelRt = MakePanelChildrenResponsive(connectionManager.internalThoughtPanel, connectionManager.internalThoughtTextUI);

        // --- 6. Attach & Wire ChatHistoryUI + MicFeedbackUI ---
        ChatHistoryUI chatUi = chatRoot.AddComponent<ChatHistoryUI>();
        SerializedObject chatSo = new SerializedObject(chatUi);
        chatSo.FindProperty("connectionManager").objectReferenceValue = connectionManager;
        chatSo.FindProperty("activeTheme").objectReferenceValue = activeTheme;
        chatSo.FindProperty("historyPanel").objectReferenceValue = historyPanel;
        chatSo.FindProperty("historyPanelBg").objectReferenceValue = panelBg;
        chatSo.FindProperty("headerBg").objectReferenceValue = headerBg;
        chatSo.FindProperty("scrollbarHandle").objectReferenceValue = scrollbarHandleImg;
        chatSo.FindProperty("historyToggleButton").objectReferenceValue = historyToggleBtn;
        chatSo.FindProperty("historyToggleBg").objectReferenceValue = historyToggleBg;
        chatSo.FindProperty("historyToggleLabel").objectReferenceValue = historyToggleLabel;
        chatSo.FindProperty("scrollRect").objectReferenceValue = scrollRect;
        chatSo.FindProperty("messageContentRoot").objectReferenceValue = contentRt;
        chatSo.FindProperty("statusText").objectReferenceValue = statusTmp;
        chatSo.FindProperty("inputBarBg").objectReferenceValue = inputBarBg;
        chatSo.FindProperty("inputFieldBg").objectReferenceValue = inputFieldBg;
        chatSo.FindProperty("messageInputField").objectReferenceValue = inputField;
        chatSo.FindProperty("sendButton").objectReferenceValue = sendBtn;
        chatSo.FindProperty("sendButtonBg").objectReferenceValue = sendButtonBg;
        chatSo.FindProperty("ttsToggleButton").objectReferenceValue = ttsToggleBtn;
        chatSo.FindProperty("ttsToggleLabel").objectReferenceValue = ttsToggleLabel;
        chatSo.FindProperty("ttsToggleBackground").objectReferenceValue = ttsToggleBg;
        chatSo.FindProperty("ttsToggleIconImage").objectReferenceValue = ttsIconImg;
        chatSo.FindProperty("thoughtButtonBg").objectReferenceValue = thoughtBgImg;
        chatSo.FindProperty("thoughtButtonIcon").objectReferenceValue = thoughtIconImg;
        chatSo.FindProperty("messageFont").objectReferenceValue = font;
        chatSo.ApplyModifiedPropertiesWithoutUndo();

        MicFeedbackUI micFeedback = chatRoot.AddComponent<MicFeedbackUI>();
        SerializedObject micSo = new SerializedObject(micFeedback);
        micSo.FindProperty("connectionManager").objectReferenceValue = connectionManager;
        micSo.FindProperty("activeTheme").objectReferenceValue = activeTheme;
        micSo.FindProperty("micButtonTransform").objectReferenceValue = talkButtonRt;
        micSo.FindProperty("micButtonBackground").objectReferenceValue = talkBgImg;
        micSo.FindProperty("micButtonIcon").objectReferenceValue = talkIconImg;
        micSo.FindProperty("pulseRingTransform").objectReferenceValue = pulseRingRt;
        micSo.FindProperty("pulseRingImage").objectReferenceValue = pulseRingImage;
        micSo.FindProperty("statusPill").objectReferenceValue = statusPillObj;
        micSo.FindProperty("waveBarsContainer").objectReferenceValue = waveContainerObj;
        if (waveBarRects != null)
        {
            SerializedProperty barsProp = micSo.FindProperty("waveBars");
            barsProp.arraySize = waveBarRects.Length;
            for (int b = 0; b < waveBarRects.Length; b++)
            {
                barsProp.GetArrayElementAtIndex(b).objectReferenceValue = waveBarRects[b];
            }
        }
        if (waveBarImgs != null)
        {
            SerializedProperty imgsProp = micSo.FindProperty("waveBarImages");
            imgsProp.arraySize = waveBarImgs.Length;
            for (int b = 0; b < waveBarImgs.Length; b++)
            {
                imgsProp.GetArrayElementAtIndex(b).objectReferenceValue = waveBarImgs[b];
            }
        }
        micSo.FindProperty("statusText").objectReferenceValue = micStatusTmp;
        micSo.FindProperty("statusBackground").objectReferenceValue = micStatusBg;
        micSo.ApplyModifiedPropertiesWithoutUndo();

        // Apply active theme visually in Edit Mode immediately so Scene/Game View previews it right away!
        chatUi.ApplyTheme(activeTheme);
        micFeedback.ApplyTheme(activeTheme);

        // --- 7. Attach & Wire ResponsiveUILayout (Portrait-first + SafeArea + Landscape support) ---
        ResponsiveUILayout responsive = chatRoot.AddComponent<ResponsiveUILayout>();
        SerializedObject respSo = new SerializedObject(responsive);
        respSo.FindProperty("canvasRect").objectReferenceValue = canvas.GetComponent<RectTransform>();
        respSo.FindProperty("chatHistoryUI").objectReferenceValue = chatUi;
        respSo.FindProperty("historyToggleButton").objectReferenceValue = toggleRt;
        respSo.FindProperty("historyPanel").objectReferenceValue = panelRt;
        respSo.FindProperty("chatInputBar").objectReferenceValue = inputBarRt;
        respSo.FindProperty("dialoguePanel").objectReferenceValue = dialoguePanelRt;
        respSo.FindProperty("dialogueText").objectReferenceValue = connectionManager.dialogueTextUI;
        respSo.FindProperty("internalThoughtPanel").objectReferenceValue = internalThoughtPanelRt;
        respSo.FindProperty("internalThoughtText").objectReferenceValue = connectionManager.internalThoughtTextUI;
        respSo.FindProperty("talkButton").objectReferenceValue = talkButtonRt;
        respSo.FindProperty("micPulseRing").objectReferenceValue = pulseRingRt;
        respSo.FindProperty("micStatusPill").objectReferenceValue = statusPillObj != null ? statusPillObj.GetComponent<RectTransform>() : null;
        respSo.FindProperty("toggleThoughtButton").objectReferenceValue = thoughtButtonRt;
        respSo.ApplyModifiedPropertiesWithoutUndo();

        responsive.RefreshLayout(force: true, allowVisibilityToggle: false);

        SaveActiveScene();
        Selection.activeGameObject = chatRoot;
        Debug.Log($"[ChatUISetup] 已完成建立標準 Chat UI（{activeTheme.themeName}）、Portrait 響應式排版、CanvasScaler、音波顯示器與字型備援，並儲存場景。");
    }

    private static void ConfigureMobileCanvasScaler(Canvas canvas)
    {
        if (canvas == null) return;
        UnityEngine.UI.CanvasScaler scaler = canvas.GetComponent<UnityEngine.UI.CanvasScaler>();
        if (scaler == null)
        {
            scaler = canvas.gameObject.AddComponent<UnityEngine.UI.CanvasScaler>();
        }

        scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(720f, 1280f);
        scaler.screenMatchMode = UnityEngine.UI.CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
        scaler.matchWidthOrHeight = 0.5f;
        EditorUtility.SetDirty(scaler);
    }

    private static void ConfigureAndroidPortraitOrientation()
    {
        if (PlayerSettings.defaultInterfaceOrientation != UIOrientation.Portrait)
        {
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
            Debug.Log("[ChatUISetup] 已將 PlayerSettings 預設螢幕方向設為 Portrait（直向）。");
        }
    }

    private static RectTransform MakePanelChildrenResponsive(GameObject panelObj, TMP_Text textComponent)
    {
        if (panelObj == null) return null;
        RectTransform panelRt = panelObj.GetComponent<RectTransform>();

        for (int i = 0; i < panelObj.transform.childCount; i++)
        {
            RectTransform childRt = panelObj.transform.GetChild(i) as RectTransform;
            if (childRt == null) continue;

            if (textComponent != null && childRt.gameObject == textComponent.gameObject)
            {
                StretchFull(childRt, left: 14f, right: 14f, bottom: 8f, top: 8f);
            }
            else
            {
                StretchFull(childRt);
            }
            EditorUtility.SetDirty(childRt);
        }

        if (textComponent != null)
        {
            textComponent.enableWordWrapping = true;
            EditorUtility.SetDirty(textComponent);
        }

        return panelRt;
    }

    [MenuItem("Tools/Elysia/Remove Generated Chat UI")]
    public static void RemoveChatUI()
    {
        Canvas canvas = Object.FindObjectOfType<Canvas>();
        if (canvas == null) return;

        RemoveGeneratedObjects(canvas.transform);
        Scene activeScene = SceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(activeScene);
        Debug.Log("[ChatUISetup] 已移除自動生成的 Chat UI 物件。");
    }

    private static void SaveActiveScene()
    {
        Scene activeScene = SceneManager.GetActiveScene();
        EditorSceneManager.MarkSceneDirty(activeScene);
        if (!string.IsNullOrEmpty(activeScene.path))
        {
            EditorSceneManager.SaveScene(activeScene);
        }
    }

    private static void EnsureIconImportSettings()
    {
        string[] iconPaths =
        {
            $"{DefaultIconsFolder}/circle_bg.png",
            $"{DefaultIconsFolder}/default_mic.png",
            $"{DefaultIconsFolder}/default_thought.png",
            $"{DefaultIconsFolder}/default_tts_on.png",
            $"{DefaultIconsFolder}/default_tts_off.png",
        };

        for (int i = 0; i < iconPaths.Length; i++)
        {
            TextureImporter importer = AssetImporter.GetAtPath(iconPaths[i]) as TextureImporter;
            if (importer == null) continue;

            bool dirty = false;
            if (importer.textureType != TextureImporterType.Sprite)
            {
                importer.textureType = TextureImporterType.Sprite;
                dirty = true;
            }
            if (importer.spriteImportMode != SpriteImportMode.Single)
            {
                importer.spriteImportMode = SpriteImportMode.Single;
                dirty = true;
            }
            if (!importer.alphaIsTransparency)
            {
                importer.alphaIsTransparency = true;
                dirty = true;
            }
            // Standard lightweight 2D UI Sprite import settings (no mipmap bloat, standard filtering & compression).
            if (importer.mipmapEnabled)
            {
                importer.mipmapEnabled = false;
                dirty = true;
            }
            if (Mathf.Abs(importer.mipMapBias) > 0.01f)
            {
                importer.mipMapBias = 0f;
                dirty = true;
            }
            if (importer.filterMode != FilterMode.Bilinear)
            {
                importer.filterMode = FilterMode.Bilinear;
                dirty = true;
            }
            if (importer.anisoLevel != 1)
            {
                importer.anisoLevel = 1;
                dirty = true;
            }
            if (importer.textureCompression != TextureImporterCompression.CompressedHQ)
            {
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                dirty = true;
            }
            if (importer.maxTextureSize != 256)
            {
                importer.maxTextureSize = 256;
                dirty = true;
            }
            if (dirty)
            {
                importer.SaveAndReimport();
            }
        }
    }

    private static void EnsureDynamicFontFallback()
    {
        TMP_FontAsset primaryFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(ChineseFontAssetPath);
        Font sourceTtf = AssetDatabase.LoadAssetAtPath<Font>(ChineseTtfPath);
        if (primaryFont == null || sourceTtf == null)
        {
            Debug.LogWarning("[ChatUISetup] 找不到 NotoSansSC 字型資產，略過 Dynamic Fallback 建立。");
            return;
        }

        TMP_FontAsset fallbackFont = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(DynamicFallbackFontPath);
        if (fallbackFont == null)
        {
            // Follow Unity optimize-text-mesh-pro best practice: CJK sampling 42, ~10% padding (4), 1024x1024 multi-atlas Dynamic.
            fallbackFont = TMP_FontAsset.CreateFontAsset(
                sourceTtf,
                42,
                4,
                GlyphRenderMode.SDFAA,
                1024,
                1024,
                AtlasPopulationMode.Dynamic,
                true
            );

            if (fallbackFont != null)
            {
                fallbackFont.name = "NotoSansSC-DynamicFallback";
                AssetDatabase.CreateAsset(fallbackFont, DynamicFallbackFontPath);

                if (fallbackFont.material != null)
                {
                    fallbackFont.material.name = "NotoSansSC-DynamicFallback Material";
                    AssetDatabase.AddObjectToAsset(fallbackFont.material, fallbackFont);
                }
                if (fallbackFont.atlasTextures != null)
                {
                    for (int i = 0; i < fallbackFont.atlasTextures.Length; i++)
                    {
                        Texture2D tex = fallbackFont.atlasTextures[i];
                        if (tex != null)
                        {
                            tex.name = $"NotoSansSC-DynamicFallback Atlas {i}";
                            AssetDatabase.AddObjectToAsset(tex, fallbackFont);
                        }
                    }
                }

                SerializedObject fbSo = new SerializedObject(fallbackFont);
                SerializedProperty clearProp = fbSo.FindProperty("m_ClearDynamicDataOnBuild");
                if (clearProp != null) clearProp.boolValue = true;
                fbSo.ApplyModifiedPropertiesWithoutUndo();

                EditorUtility.SetDirty(fallbackFont);
                Debug.Log($"[ChatUISetup] 已建立 Dynamic CJK Fallback 字型：{DynamicFallbackFontPath}");
            }
        }

        if (fallbackFont != null)
        {
            if (primaryFont.fallbackFontAssetTable == null)
            {
                primaryFont.fallbackFontAssetTable = new List<TMP_FontAsset>();
            }
            if (!primaryFont.fallbackFontAssetTable.Contains(fallbackFont))
            {
                primaryFont.fallbackFontAssetTable.Add(fallbackFont);
                EditorUtility.SetDirty(primaryFont);
            }
            AssetDatabase.SaveAssets();
        }
    }

    private static void EnsureThemesFolder()
    {
        if (!AssetDatabase.IsValidFolder("Assets/UI"))
        {
            AssetDatabase.CreateFolder("Assets", "UI");
        }
        if (!AssetDatabase.IsValidFolder(ThemesFolderPath))
        {
            AssetDatabase.CreateFolder("Assets/UI", "Themes");
        }
    }

    private static ChatUITheme EnsureDefaultThemeAsset()
    {
        EnsureThemesFolder();
        ChatUITheme theme = AssetDatabase.LoadAssetAtPath<ChatUITheme>(DefaultThemePath);
        if (theme == null)
        {
            theme = ScriptableObject.CreateInstance<ChatUITheme>();
            AssetDatabase.CreateAsset(theme, DefaultThemePath);
        }

        theme.themeName = "Default (Modern Minimal)";
        theme.assistantDisplayName = "昔漣";
        theme.userDisplayName = "你";
        theme.useFullArtButtons = false;
        theme.circleButtonBackground = AssetDatabase.LoadAssetAtPath<Sprite>($"{DefaultIconsFolder}/circle_bg.png");
        theme.micIcon = AssetDatabase.LoadAssetAtPath<Sprite>($"{DefaultIconsFolder}/default_mic.png");
        theme.thoughtIcon = AssetDatabase.LoadAssetAtPath<Sprite>($"{DefaultIconsFolder}/default_thought.png");
        theme.ttsOnIcon = AssetDatabase.LoadAssetAtPath<Sprite>($"{DefaultIconsFolder}/default_tts_on.png");
        theme.ttsOffIcon = AssetDatabase.LoadAssetAtPath<Sprite>($"{DefaultIconsFolder}/default_tts_off.png");

        theme.panelBgColor = new Color(0.08f, 0.10f, 0.15f, 0.80f);
        theme.headerBgColor = new Color(0.11f, 0.14f, 0.21f, 0.92f);
        theme.inputBgColor = new Color(0.11f, 0.13f, 0.19f, 0.92f);
        theme.primaryButtonColor = new Color(0.26f, 0.56f, 0.86f, 0.95f);
        theme.secondaryButtonColor = new Color(0.16f, 0.20f, 0.28f, 0.92f);
        theme.scrollbarHandleColor = new Color(0.58f, 0.72f, 0.88f, 0.50f);

        theme.userBubbleColor = new Color(0.16f, 0.30f, 0.48f, 0.92f);
        theme.assistantBubbleColor = new Color(0.19f, 0.22f, 0.30f, 0.92f);
        theme.userNameColor = new Color(0.56f, 0.84f, 1.0f, 1f);
        theme.assistantNameColor = new Color(0.84f, 0.88f, 0.96f, 1f);
        theme.bodyTextColor = TextPrimaryColor;

        theme.ttsOnBgColor = new Color(0.26f, 0.56f, 0.86f, 0.95f);
        theme.ttsOffBgColor = new Color(0.22f, 0.25f, 0.32f, 0.92f);
        theme.micIdleBgColor = new Color(0.15f, 0.19f, 0.27f, 0.92f);
        theme.micRecordingBgColor = new Color(0.88f, 0.27f, 0.38f, 0.96f);
        theme.thoughtBgColor = new Color(0.15f, 0.19f, 0.27f, 0.92f);
        theme.pulseIdleColor = new Color(0.88f, 0.32f, 0.42f, 0.34f);
        theme.pulseActiveColor = new Color(0.45f, 0.78f, 1.0f, 0.85f);

        EditorUtility.SetDirty(theme);
        AssetDatabase.SaveAssets();
        return theme;
    }

    private static UnityEngine.UI.Image EnsureButtonIconChild(Transform buttonTransform)
    {
        Transform existing = buttonTransform.Find(ButtonIconChildName);
        GameObject iconObj = existing != null ? existing.gameObject : CreateUIObject(ButtonIconChildName, buttonTransform);
        RectTransform rt = iconObj.GetComponent<RectTransform>();
        StretchFull(rt);

        UnityEngine.UI.Image img = iconObj.GetComponent<UnityEngine.UI.Image>();
        if (img == null) img = iconObj.AddComponent<UnityEngine.UI.Image>();
        img.preserveAspect = true;
        img.raycastTarget = false;
        return img;
    }

    private static UnityEngine.UI.Scrollbar CreateVerticalScrollbar(
        Transform parent,
        Sprite roundedSprite,
        Color handleColor,
        out UnityEngine.UI.Image handleImage)
    {
        GameObject barObj = CreateUIObject("VerticalScrollbar", parent);
        RectTransform barRt = barObj.GetComponent<RectTransform>();
        barRt.anchorMin = new Vector2(1f, 0f);
        barRt.anchorMax = new Vector2(1f, 1f);
        barRt.pivot = new Vector2(1f, 0.5f);
        barRt.anchoredPosition = Vector2.zero;
        barRt.sizeDelta = new Vector2(6f, 0f);

        UnityEngine.UI.Image trackBg = barObj.AddComponent<UnityEngine.UI.Image>();
        trackBg.sprite = roundedSprite;
        trackBg.type = UnityEngine.UI.Image.Type.Sliced;
        trackBg.color = new Color(1f, 1f, 1f, 0.08f);

        GameObject slidingArea = CreateUIObject("Sliding Area", barObj.transform);
        StretchFull(slidingArea.GetComponent<RectTransform>());

        GameObject handleObj = CreateUIObject("Handle", slidingArea.transform);
        RectTransform handleRt = handleObj.GetComponent<RectTransform>();
        StretchFull(handleRt);
        handleImage = handleObj.AddComponent<UnityEngine.UI.Image>();
        handleImage.sprite = roundedSprite;
        handleImage.type = UnityEngine.UI.Image.Type.Sliced;
        handleImage.color = handleColor;

        UnityEngine.UI.Scrollbar scrollbar = barObj.AddComponent<UnityEngine.UI.Scrollbar>();
        scrollbar.direction = UnityEngine.UI.Scrollbar.Direction.BottomToTop;
        scrollbar.handleRect = handleRt;
        scrollbar.targetGraphic = handleImage;
        return scrollbar;
    }

    private static void RemoveGeneratedObjects(Transform canvasTransform)
    {
        string[] names = { ChatRootName, MicPulseRingName, MicStatusPillName };
        for (int i = 0; i < names.Length; i++)
        {
            Transform existing = canvasTransform.Find(names[i]);
            if (existing != null)
            {
                Object.DestroyImmediate(existing.gameObject);
            }
        }
    }

    private static RectTransform FindTalkButtonRect(Transform canvasTransform, ConnectionManager connectionManager)
    {
        if (connectionManager != null && connectionManager.micButtonImage != null)
        {
            return connectionManager.micButtonImage.rectTransform;
        }

        Transform found = canvasTransform.Find("TalkButton");
        return found != null ? found.GetComponent<RectTransform>() : null;
    }

    private static GameObject CreateUIObject(string name, Transform parent)
    {
        GameObject obj = new GameObject(name, typeof(RectTransform));
        obj.transform.SetParent(parent, false);
        return obj;
    }

    private static void StretchFull(RectTransform rt, float left = 0f, float right = 0f, float bottom = 0f, float top = 0f)
    {
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.offsetMin = new Vector2(left, bottom);
        rt.offsetMax = new Vector2(-right, -top);
    }

    private static TextMeshProUGUI CreateText(
        GameObject target,
        TMP_FontAsset font,
        string text,
        float fontSize,
        Color color,
        TextAlignmentOptions alignment)
    {
        TextMeshProUGUI tmp = target.AddComponent<TextMeshProUGUI>();
        if (font != null) tmp.font = font;
        tmp.text = text;
        tmp.fontSize = fontSize;
        tmp.color = color;
        tmp.alignment = alignment;
        tmp.raycastTarget = false;
        return tmp;
    }

    private static GameObject CreateButton(
        string name,
        Transform parent,
        Sprite sprite,
        Color bgColor,
        TMP_FontAsset font,
        string label,
        float fontSize,
        out UnityEngine.UI.Button button,
        out TextMeshProUGUI labelTmp,
        out UnityEngine.UI.Image bgImage)
    {
        GameObject btnObj = CreateUIObject(name, parent);
        bgImage = btnObj.AddComponent<UnityEngine.UI.Image>();
        bgImage.sprite = sprite;
        bgImage.type = UnityEngine.UI.Image.Type.Sliced;
        bgImage.color = bgColor;

        button = btnObj.AddComponent<UnityEngine.UI.Button>();
        button.targetGraphic = bgImage;

        GameObject textObj = CreateUIObject("Label", btnObj.transform);
        StretchFull(textObj.GetComponent<RectTransform>(), 4f, 4f, 2f, 2f);
        labelTmp = CreateText(textObj, font, label, fontSize, TextPrimaryColor, TextAlignmentOptions.Center);
        return btnObj;
    }

    private static TMP_InputField CreateTmpInputField(
        Transform parent,
        Sprite sprite,
        Color bgColor,
        TMP_FontAsset font,
        out UnityEngine.UI.Image bgImage)
    {
        GameObject fieldObj = CreateUIObject("ChatInputField", parent);
        bgImage = fieldObj.AddComponent<UnityEngine.UI.Image>();
        bgImage.sprite = sprite;
        bgImage.type = UnityEngine.UI.Image.Type.Sliced;
        bgImage.color = bgColor;

        TMP_InputField inputField = fieldObj.AddComponent<TMP_InputField>();
        inputField.targetGraphic = bgImage;
        inputField.lineType = TMP_InputField.LineType.SingleLine;
        inputField.caretColor = TextPrimaryColor;
        inputField.customCaretColor = true;
        inputField.selectionColor = new Color(0.45f, 0.72f, 1f, 0.35f);

        GameObject textArea = CreateUIObject("Text Area", fieldObj.transform);
        RectTransform textAreaRt = textArea.GetComponent<RectTransform>();
        StretchFull(textAreaRt, 8f, 8f, 4f, 4f);
        textArea.AddComponent<UnityEngine.UI.RectMask2D>();

        GameObject placeholderObj = CreateUIObject("Placeholder", textArea.transform);
        StretchFull(placeholderObj.GetComponent<RectTransform>());
        TextMeshProUGUI placeholderTmp = CreateText(
            placeholderObj,
            font,
            "輸入訊息... (Enter 送出)",
            14f,
            TextMutedColor,
            TextAlignmentOptions.MidlineLeft
        );

        GameObject textObj = CreateUIObject("Text", textArea.transform);
        StretchFull(textObj.GetComponent<RectTransform>());
        TextMeshProUGUI textTmp = CreateText(
            textObj,
            font,
            string.Empty,
            14f,
            TextPrimaryColor,
            TextAlignmentOptions.MidlineLeft
        );
        textTmp.enableWordWrapping = false;

        inputField.textViewport = textAreaRt;
        inputField.textComponent = textTmp;
        inputField.placeholder = placeholderTmp;
        if (font != null) inputField.fontAsset = font;
        return inputField;
    }
}
