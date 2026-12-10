using TMPro;
using UnityEngine;

namespace PeakDangoMusic;

internal static class LyricLayout
{
    internal static float Progress(long position, long start, long end) =>
        Mathf.InverseLerp(0.08f, 0.94f, (position - start) / (float)System.Math.Max(1L, end - start));

    internal static float ScreenTop(float height, float content, float progress)
    {
        float first = Mathf.Max(height * 0.05f, Mathf.Min(height * 0.61f, height * 0.95f - content));
        return first - Mathf.Max(0f, content - height * 0.9f) * progress;
    }

    internal static float MeasureText(TMP_Text text, float width)
    {
        text.rectTransform.sizeDelta = new Vector2(width, 0f);
        float height = text.GetPreferredValues(width, float.PositiveInfinity).y;
        text.rectTransform.sizeDelta = new Vector2(width, height + text.fontSize * 0.1f);
        return height;
    }

    internal static Vector3 KeepInFrame(Camera camera, Transform root, Bounds bounds, float scale, float progress)
    {
        const float margin = 0.045f;
        Vector3 anchor = camera.WorldToViewportPoint(root.position);
        if (anchor.z <= camera.nearClipPlane || anchor.x < -0.25f || anchor.x > 1.25f ||
            anchor.y < -0.25f || anchor.y > 1.25f)
            return root.position;

        Vector2 min = Vector2.one * float.PositiveInfinity, max = Vector2.one * float.NegativeInfinity;
        for (int corner = 0; corner < 4; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                (corner & 2) == 0 ? bounds.min.y : bounds.max.y, 0f);
            var projected = camera.WorldToViewportPoint(root.position + root.rotation * (point * scale));
            if (projected.z <= camera.nearClipPlane) return root.position;
            min = Vector2.Min(min, projected);
            max = Vector2.Max(max, projected);
        }
        float left = margin - min.x, right = 1f - margin - max.x;
        float bottom = margin - min.y, top = 1f - margin - max.y;
        float x = left <= right ? Mathf.Clamp(0f, left, right) : Mathf.Lerp(left, right, progress);
        float y = bottom <= top ? Mathf.Clamp(0f, bottom, top) : Mathf.Lerp(top, bottom, progress);
        return x == 0f && y == 0f ? root.position : camera.ViewportToWorldPoint(anchor + new Vector3(x, y));
    }
}
