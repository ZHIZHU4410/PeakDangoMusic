using TMPro;
using UnityEngine;

namespace PeakDangoMusic;

internal static class LyricLayout
{
    private const float ViewportMargin = 0.045f;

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

    internal static void KeepInFrame(Camera camera, Transform root, Bounds bounds, float scale, float progress,
        MusicSettings settings)
    {
        Vector3 anchor = camera.WorldToViewportPoint(root.position);
        if (anchor.z <= camera.nearClipPlane || anchor.x < -0.25f || anchor.x > 1.25f ||
            anchor.y < -0.25f || anchor.y > 1.25f)
            return;

        Vector2 min = Vector2.one * float.PositiveInfinity, max = Vector2.one * float.NegativeInfinity;
        for (int corner = 0; corner < 4; corner++)
        {
            var point = new Vector3((corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                (corner & 2) == 0 ? bounds.min.y : bounds.max.y, 0f);
            var projected = camera.WorldToViewportPoint(root.position + root.rotation * (point * scale));
            if (projected.z <= camera.nearClipPlane) return;
            min = Vector2.Min(min, projected);
            max = Vector2.Max(max, projected);
        }
        float bottom = ViewportMargin - min.y, top = 1f - ViewportMargin - max.y;
        float x = 0f;
        float y = Mathf.Max(0f, bottom - top) * (progress - 0.5f);
        if (settings.LyricEdgeCorrection.Value)
        {
            var viewer = camera.WorldToViewportPoint(LyricPlacement.Viewer(camera));
            bool viewerVisible = viewer.z > camera.nearClipPlane && viewer.x >= 0f && viewer.x <= 1f &&
                viewer.y >= 0f && viewer.y <= 1f;
            float subject = viewerVisible ? viewer.x : 0.5f;
            x = EdgeShift(anchor.x, min.x, max.x, subject);
            y = bottom <= top ? Mathf.Clamp(0f, bottom, top) : Mathf.Lerp(top, bottom, progress);
        }
        if (x == 0f && y == 0f) return;

        Vector3 fitted = camera.ViewportToWorldPoint(anchor + new Vector3(x, y));
        if (!settings.AllowWalls.Value && Physics.Linecast(camera.transform.position, fitted,
            PlayerPerspective.TerrainMask, QueryTriggerInteraction.Ignore))
            return;
        root.position = fitted;
        if (settings.FacePlayer.Value) root.rotation = LyricPlacement.Face(fitted, camera);
    }

    internal static float EdgeShift(float anchor, float leftEdge, float rightEdge, float subject)
    {
        const float maximumShift = 0.12f;
        const float subjectClearance = 0.08f;
        float left = ViewportMargin - leftEdge, right = 1f - ViewportMargin - rightEdge;
        if (left > right) return 0f;
        float shift = Mathf.Clamp(Mathf.Clamp(0f, left, right), -maximumShift, maximumShift);
        if (anchor <= subject && shift > 0f)
            return Mathf.Min(shift, Mathf.Max(0f, subject - subjectClearance - rightEdge));
        if (anchor >= subject && shift < 0f)
            return Mathf.Max(shift, Mathf.Min(0f, subject + subjectClearance - leftEdge));
        return shift;
    }
}
