using TMPro;
using UnityEngine;

/// <summary>
/// Adapts Project Elysia's Canvas UI smoothly between Portrait (mobile-first) and Landscape (desktop/tablet),
/// while respecting mobile Screen.safeArea cutouts (camera notch / home indicator bar).
/// </summary>
public class ResponsiveUILayout : MonoBehaviour
{
    [Header("Canvas & Controllers")]
    [SerializeField] private RectTransform canvasRect;
    [SerializeField] private ChatHistoryUI chatHistoryUI;

    [Header("Chat UI Elements")]
    [SerializeField] private RectTransform historyToggleButton;
    [SerializeField] private RectTransform historyPanel;
    [SerializeField] private RectTransform chatInputBar;

    [Header("Existing HUD Elements")]
    [SerializeField] private RectTransform dialoguePanel;
    [SerializeField] private TMP_Text dialogueText;
    [SerializeField] private RectTransform internalThoughtPanel;
    [SerializeField] private TMP_Text internalThoughtText;
    [SerializeField] private RectTransform talkButton;
    [SerializeField] private RectTransform micPulseRing;
    [SerializeField] private RectTransform micStatusPill;
    [SerializeField] private RectTransform toggleThoughtButton;

    [Header("Behavior")]
    [Tooltip("Automatically collapse the chat history drawer when starting or rotating into Portrait mode so the character remains visible.")]
    [SerializeField] private bool collapseHistoryInPortrait = true;

    private Vector2 lastCanvasSize = new Vector2(-1f, -1f);
    private Rect lastSafeArea = new Rect(-1f, -1f, -1f, -1f);
    private bool? lastIsPortrait = null;

    private void Awake()
    {
        if (canvasRect == null)
        {
            Canvas canvas = GetComponentInParent<Canvas>();
            if (canvas != null) canvasRect = canvas.GetComponent<RectTransform>();
        }
        if (chatHistoryUI == null)
        {
            chatHistoryUI = GetComponent<ChatHistoryUI>();
        }
    }

    private void Start()
    {
        RefreshLayout(force: true, allowVisibilityToggle: true);
    }

    private void Update()
    {
        RefreshLayout(force: false, allowVisibilityToggle: true);
    }

    public void RefreshLayout(bool force, bool allowVisibilityToggle)
    {
        if (canvasRect == null) return;

        Vector2 canvasSize = canvasRect.rect.size;
        if (canvasSize.x <= 1f || canvasSize.y <= 1f) return;

        Rect safePixels = Screen.safeArea;
        if (!force &&
            Vector2.SqrMagnitude(canvasSize - lastCanvasSize) < 0.25f &&
            safePixels == lastSafeArea)
        {
            return;
        }

        lastCanvasSize = canvasSize;
        lastSafeArea = safePixels;

        float screenW = Mathf.Max(1f, Screen.width);
        float screenH = Mathf.Max(1f, Screen.height);
        float pxToCanvasX = canvasSize.x / screenW;
        float pxToCanvasY = canvasSize.y / screenH;

        float safeLeft = Mathf.Max(0f, safePixels.xMin * pxToCanvasX);
        float safeRight = Mathf.Max(0f, (screenW - safePixels.xMax) * pxToCanvasX);
        float safeBottom = Mathf.Max(0f, safePixels.yMin * pxToCanvasY);
        float safeTop = Mathf.Max(0f, (screenH - safePixels.yMax) * pxToCanvasY);

        bool isPortrait = canvasSize.y > canvasSize.x;
        bool orientationChanged = !lastIsPortrait.HasValue || lastIsPortrait.Value != isPortrait;
        lastIsPortrait = isPortrait;

        if (isPortrait)
        {
            ApplyPortraitLayout(canvasSize, safeLeft, safeRight, safeBottom, safeTop);
        }
        else
        {
            ApplyLandscapeLayout(canvasSize, safeLeft, safeRight, safeBottom, safeTop);
        }

        if (allowVisibilityToggle && orientationChanged && collapseHistoryInPortrait && chatHistoryUI != null)
        {
            chatHistoryUI.SetHistoryPanelVisible(!isPortrait);
        }
    }

    private void ApplyPortraitLayout(Vector2 canvasSize, float safeLeft, float safeRight, float safeBottom, float safeTop)
    {
        // 1. Top bar: History toggle (top-left) & Thought toggle (top-right) below status bar / camera cutout
        if (historyToggleButton != null)
        {
            SetCornerRect(
                historyToggleButton,
                anchor: new Vector2(0f, 1f),
                pivot: new Vector2(0f, 1f),
                pos: new Vector2(safeLeft + 14f, -safeTop - 12f),
                size: new Vector2(112f, 42f)
            );
        }

        if (toggleThoughtButton != null)
        {
            SetCornerRect(
                toggleThoughtButton,
                anchor: new Vector2(1f, 1f),
                pivot: new Vector2(1f, 1f),
                pos: new Vector2(-safeRight - 14f, -safeTop - 12f),
                size: new Vector2(54f, 54f)
            );
        }

        // 2. Internal Thought Panel: horizontal stretch cleanly below top buttons
        if (internalThoughtPanel != null)
        {
            internalThoughtPanel.anchorMin = new Vector2(0f, 1f);
            internalThoughtPanel.anchorMax = new Vector2(1f, 1f);
            internalThoughtPanel.pivot = new Vector2(0.5f, 1f);
            internalThoughtPanel.offsetMin = new Vector2(safeLeft + 18f, -safeTop - 74f - 88f);
            internalThoughtPanel.offsetMax = new Vector2(-safeRight - 18f, -safeTop - 74f);
        }
        if (internalThoughtText != null)
        {
            internalThoughtText.fontSize = 16f;
            internalThoughtText.enableWordWrapping = true;
        }

        // 3. Bottom row: [ ChatInputBar (stretches left) ] + [ TalkButton (bottom-right) ]
        const float micSize = 56f;
        if (talkButton != null)
        {
            SetCornerRect(
                talkButton,
                anchor: new Vector2(1f, 0f),
                pivot: new Vector2(1f, 0f),
                pos: new Vector2(-safeRight - 14f, safeBottom + 12f),
                size: new Vector2(micSize, micSize)
            );
        }

        if (micPulseRing != null)
        {
            SetCornerRect(
                micPulseRing,
                anchor: new Vector2(1f, 0f),
                pivot: new Vector2(0.5f, 0.5f),
                pos: new Vector2(-safeRight - 14f - (micSize * 0.5f), safeBottom + 12f + (micSize * 0.5f)),
                size: new Vector2(micSize, micSize)
            );
        }

        if (chatInputBar != null)
        {
            chatInputBar.anchorMin = new Vector2(0f, 0f);
            chatInputBar.anchorMax = new Vector2(1f, 0f);
            chatInputBar.pivot = new Vector2(0f, 0f);
            chatInputBar.offsetMin = new Vector2(safeLeft + 14f, safeBottom + 14f);
            chatInputBar.offsetMax = new Vector2(-safeRight - 80f, safeBottom + 14f + 52f);
        }

        // 4. Character Dialogue Subtitle Panel: stretches cleanly above the bottom input row
        if (dialoguePanel != null)
        {
            dialoguePanel.anchorMin = new Vector2(0f, 0f);
            dialoguePanel.anchorMax = new Vector2(1f, 0f);
            dialoguePanel.pivot = new Vector2(0.5f, 0f);
            dialoguePanel.offsetMin = new Vector2(safeLeft + 14f, safeBottom + 76f);
            dialoguePanel.offsetMax = new Vector2(-safeRight - 14f, safeBottom + 76f + 94f);
        }
        if (dialogueText != null)
        {
            dialogueText.fontSize = 17f;
            dialogueText.enableWordWrapping = true;
        }

        // 5. Mic Status Pill (7-bar sound wave + timer): floats right above DialoguePanel on the right
        if (micStatusPill != null)
        {
            SetCornerRect(
                micStatusPill,
                anchor: new Vector2(1f, 0f),
                pivot: new Vector2(1f, 0f),
                pos: new Vector2(-safeRight - 14f, safeBottom + 178f),
                size: new Vector2(166f, 40f)
            );
        }

        // 6. Collapsible Chat History Drawer: fills cleanly between top buttons and DialoguePanel
        if (historyPanel != null)
        {
            historyPanel.anchorMin = new Vector2(0f, 0f);
            historyPanel.anchorMax = new Vector2(1f, 1f);
            historyPanel.pivot = new Vector2(0.5f, 0.5f);
            historyPanel.offsetMin = new Vector2(safeLeft + 14f, safeBottom + 180f);
            historyPanel.offsetMax = new Vector2(-safeRight - 14f, -safeTop - 64f);
        }
    }

    private void ApplyLandscapeLayout(Vector2 canvasSize, float safeLeft, float safeRight, float safeBottom, float safeTop)
    {
        const float sidebarWidth = 316f;

        if (historyToggleButton != null)
        {
            SetCornerRect(
                historyToggleButton,
                anchor: new Vector2(0f, 1f),
                pivot: new Vector2(0f, 1f),
                pos: new Vector2(safeLeft + 16f, -safeTop - 16f),
                size: new Vector2(104f, 36f)
            );
        }

        if (toggleThoughtButton != null)
        {
            SetCornerRect(
                toggleThoughtButton,
                anchor: new Vector2(1f, 1f),
                pivot: new Vector2(1f, 1f),
                pos: new Vector2(-safeRight - 16f, -safeTop - 16f),
                size: new Vector2(56f, 56f)
            );
        }

        if (internalThoughtPanel != null)
        {
            float thoughtWidth = Mathf.Clamp(canvasSize.x - 360f, 300f, 500f);
            SetCornerRect(
                internalThoughtPanel,
                anchor: new Vector2(0.5f, 1f),
                pivot: new Vector2(0.5f, 1f),
                pos: new Vector2(0f, -safeTop - 12f),
                size: new Vector2(thoughtWidth, 82f)
            );
        }
        if (internalThoughtText != null)
        {
            internalThoughtText.fontSize = 16f;
            internalThoughtText.enableWordWrapping = true;
        }

        if (historyPanel != null)
        {
            historyPanel.anchorMin = new Vector2(0f, 0f);
            historyPanel.anchorMax = new Vector2(0f, 1f);
            historyPanel.pivot = new Vector2(0f, 0.5f);
            historyPanel.offsetMin = new Vector2(safeLeft + 16f, safeBottom + 72f);
            historyPanel.offsetMax = new Vector2(safeLeft + 16f + sidebarWidth, -safeTop - 60f);
        }

        if (chatInputBar != null)
        {
            SetCornerRect(
                chatInputBar,
                anchor: new Vector2(0f, 0f),
                pivot: new Vector2(0f, 0f),
                pos: new Vector2(safeLeft + 16f, safeBottom + 16f),
                size: new Vector2(sidebarWidth, 48f)
            );
        }

        const float micSize = 56f;
        if (talkButton != null)
        {
            SetCornerRect(
                talkButton,
                anchor: new Vector2(1f, 0f),
                pivot: new Vector2(1f, 0f),
                pos: new Vector2(-safeRight - 16f, safeBottom + 24f),
                size: new Vector2(micSize, micSize)
            );
        }

        if (micPulseRing != null)
        {
            SetCornerRect(
                micPulseRing,
                anchor: new Vector2(1f, 0f),
                pivot: new Vector2(0.5f, 0.5f),
                pos: new Vector2(-safeRight - 16f - (micSize * 0.5f), safeBottom + 24f + (micSize * 0.5f)),
                size: new Vector2(micSize, micSize)
            );
        }

        if (micStatusPill != null)
        {
            SetCornerRect(
                micStatusPill,
                anchor: new Vector2(1f, 0f),
                pivot: new Vector2(1f, 0.5f),
                pos: new Vector2(-safeRight - 16f - micSize - 14f, safeBottom + 24f + (micSize * 0.5f)),
                size: new Vector2(162f, 38f)
            );
        }

        if (dialoguePanel != null)
        {
            float availableCenter = canvasSize.x - (safeLeft + sidebarWidth + 48f) - (safeRight + micSize + 48f);
            float dialogueWidth = Mathf.Clamp(availableCenter, 320f, 620f);
            SetCornerRect(
                dialoguePanel,
                anchor: new Vector2(0.5f, 0f),
                pivot: new Vector2(0.5f, 0f),
                pos: new Vector2(20f, safeBottom + 12f),
                size: new Vector2(dialogueWidth, 82f)
            );
        }
        if (dialogueText != null)
        {
            dialogueText.fontSize = 17f;
            dialogueText.enableWordWrapping = true;
        }
    }

    private static void SetCornerRect(RectTransform rt, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
    {
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = pivot;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
    }
}
