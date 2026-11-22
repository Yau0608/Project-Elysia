using System.Collections;
using UnityEngine;
using VRM;

public class BlinkingController : MonoBehaviour
{
    [Header("Legacy Mesh Mode (Leave empty for VRM Auto-Detect)")]
    public SkinnedMeshRenderer faceMesh;
    public float animationDuration = 0.08f; // Blinks are fast!

    [Header("Blink Timing")]
    public float minBlinkInterval = 2.0f;
    public float maxBlinkInterval = 7.0f;
    public float doubleBlinkChance = 0.2f;

    public static bool isBlinkingEnabled = true;

    private VRMBlendShapeProxy vrmProxy;
    private readonly BlendShapeKey blinkKey = BlendShapeKey.CreateFromPreset(BlendShapePreset.Blink);

    void Start()
    {
        vrmProxy = GetComponent<VRMBlendShapeProxy>();
        StartCoroutine(BlinkRoutine());
    }

    IEnumerator BlinkRoutine()
    {
        while (true)
        {
            float delay = Random.Range(minBlinkInterval, maxBlinkInterval);
            yield return new WaitForSeconds(delay);

            if (isBlinkingEnabled)
            {
                if (Random.value < doubleBlinkChance)
                {
                    StartCoroutine(SmoothDoubleBlink());
                }
                else
                {
                    StartCoroutine(SmoothSingleBlink());
                }
            }
        }
    }

    private void SetBlinkWeight(float weight0To100)
    {
        if (faceMesh != null)
        {
            faceMesh.SetBlendShapeWeight(10, weight0To100);
        }
        else if (vrmProxy != null)
        {
            vrmProxy.ImmediatelySetValue(blinkKey, weight0To100 / 100f);
        }
    }

    IEnumerator SmoothSingleBlink()
    {
        float elapsedTime = 0f;
        while (elapsedTime < animationDuration)
        {
            SetBlinkWeight(Mathf.Lerp(0, 100, elapsedTime / animationDuration));
            elapsedTime += Time.deltaTime;
            yield return null;
        }
        SetBlinkWeight(100);

        elapsedTime = 0f;
        while (elapsedTime < animationDuration)
        {
            SetBlinkWeight(Mathf.Lerp(100, 0, elapsedTime / animationDuration));
            elapsedTime += Time.deltaTime;
            yield return null;
        }
        SetBlinkWeight(0);
    }

    IEnumerator SmoothDoubleBlink()
    {
        yield return StartCoroutine(SmoothSingleBlink());
        yield return new WaitForSeconds(0.1f);
        yield return StartCoroutine(SmoothSingleBlink());
    }
}