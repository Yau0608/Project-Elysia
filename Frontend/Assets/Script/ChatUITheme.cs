using UnityEngine;

/// <summary>
/// Theme asset for Project Elysia's standardized Chat & HUD UI.
/// Allows swapping between a clean default theme for any character and bespoke character themes (e.g. Cyrene).
/// </summary>
[CreateAssetMenu(fileName = "NewChatUITheme", menuName = "Elysia/Chat UI Theme")]
public class ChatUITheme : ScriptableObject
{
    [Header("Identity")]
    public string themeName = "Default";
    public string assistantDisplayName = "昔漣";
    public string userDisplayName = "你";

    [Header("Button Style")]
    [Tooltip("True for full-bleed illustrated medallion icons (e.g. Cyrene); false for clean white glyphs over a circular glass button.")]
    public bool useFullArtButtons = false;
    public Sprite circleButtonBackground;

    [Header("Icons")]
    public Sprite micIcon;
    public Sprite thoughtIcon;
    public Sprite ttsOnIcon;
    public Sprite ttsOffIcon;

    [Header("Panel & Input Colors")]
    public Color panelBgColor = new Color(0.08f, 0.09f, 0.14f, 0.80f);
    public Color headerBgColor = new Color(0.12f, 0.14f, 0.21f, 0.92f);
    public Color inputBgColor = new Color(0.11f, 0.13f, 0.19f, 0.92f);
    public Color primaryButtonColor = new Color(0.76f, 0.36f, 0.56f, 0.95f);
    public Color secondaryButtonColor = new Color(0.16f, 0.19f, 0.27f, 0.92f);
    public Color scrollbarHandleColor = new Color(0.78f, 0.62f, 0.76f, 0.55f);

    [Header("Message Bubble Colors")]
    public Color userBubbleColor = new Color(0.15f, 0.27f, 0.44f, 0.92f);
    public Color assistantBubbleColor = new Color(0.28f, 0.16f, 0.31f, 0.92f);
    public Color userNameColor = new Color(0.56f, 0.84f, 1.0f, 1f);
    public Color assistantNameColor = new Color(1.0f, 0.72f, 0.86f, 1f);
    public Color bodyTextColor = new Color(0.96f, 0.97f, 0.99f, 1f);

    [Header("TTS & Mic Feedback Colors")]
    public Color ttsOnBgColor = new Color(0.76f, 0.36f, 0.56f, 0.95f);
    public Color ttsOffBgColor = new Color(0.22f, 0.25f, 0.32f, 0.92f);
    public Color micIdleBgColor = new Color(0.15f, 0.18f, 0.26f, 0.90f);
    public Color micRecordingBgColor = new Color(0.84f, 0.26f, 0.48f, 0.96f);
    public Color thoughtBgColor = new Color(0.15f, 0.18f, 0.26f, 0.90f);
    public Color pulseIdleColor = new Color(0.95f, 0.35f, 0.45f, 0.32f);
    public Color pulseActiveColor = new Color(1.0f, 0.56f, 0.78f, 0.85f);
}
