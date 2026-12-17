using System;
using System.Collections.Generic;
using DangoMusic.Core;
using UnityEngine;

namespace PeakDangoMusic;

internal sealed class CinematicLyrics : IDisposable
{
    internal readonly record struct WorldPlacement(Vector3 Position, Quaternion Orientation)
    {
        internal bool IsVisible(Camera camera, MusicSettings settings) =>
            settings.AllowWalls.Value || !Physics.Linecast(camera.transform.position, Position,
                PlayerPerspective.TerrainMask, QueryTriggerInteraction.Ignore);
    }

    private readonly record struct Caption(string Original, string Translation);
    private readonly record struct CaptionLayout(GUIContent Original, GUIContent? Translation, int OriginalSize,
        int TranslationSize, float OriginalHeight, float TranslationHeight, float Gap);
    private const float EnterDuration = 0.56f;
    private const float ExitDuration = 0.36f;
    private readonly MusicSettings settings;
    private float openness;
    private bool opening;
    private float transitionFrom;
    private float transitionTime;
    private float transitionDuration;
    private int shotId = -1;
    private Vector3 anchor;
    private Quaternion orientation;
    private float subtitleChanged;
    private Caption caption = new("", "");
    private Caption previous = new("", "");
    private float captionProgress;
    private float previousProgress;
    private LyricsLine? lastLine;
    private Font? font;
    private GUIStyle? primary;
    private GUIStyle? secondary;
    private readonly Dictionary<Caption, CaptionLayout> layouts = new();
    private Vector2 layoutSize;
    private bool layoutTranslation;

    internal CinematicLyrics(MusicSettings settings) => this.settings = settings;

    internal void Tick(bool active, float dt)
    {
        float target = active ? 1f : 0f;
        if (opening != active)
        {
            transitionFrom = openness;
            transitionTime = 0f;
            transitionDuration = (active ? EnterDuration : ExitDuration) *
                Mathf.Max(0.35f, Mathf.Abs(target - openness));
            opening = active;
        }
        if (openness != target)
        {
            transitionTime += Mathf.Max(0f, dt);
            float t = Mathf.Clamp01(transitionTime / transitionDuration);
            // Quintic easing reaches both ends with zero velocity and acceleration.
            float eased = t * t * t * (t * (6f * t - 15f) + 10f);
            openness = t >= 1f ? target : Mathf.Lerp(transitionFrom, target, eased);
        }
        if (!active) shotId = -1;
        if (!active && openness == 0f)
        {
            lastLine = null;
            caption = previous = default;
        }
    }

    internal WorldPlacement Place(Camera camera, int currentShot)
    {
        if (shotId != currentShot)
        {
            shotId = currentShot;
            float side = currentShot % 4 < 2 ? 0.64f : 0.36f;
            float depth = Mathf.Clamp(settings.Distance.Value, 2f, 12f);
            anchor = Position(camera, side, 0.59f, depth) ?? Position(camera, 1f - side, 0.59f, depth) ??
                Position(camera, 0.5f, 0.55f, depth) ?? camera.ViewportToWorldPoint(new Vector3(side, 0.59f, depth));
            orientation = LyricPlacement.Face(anchor, camera);
        }
        else if (settings.LyricEdgeCorrection.Value)
        {
            Vector3 view = camera.WorldToViewportPoint(anchor);
            if (view.z < 1.25f || view.x < 0.22f || view.x > 0.78f || view.y < 0.28f || view.y > 0.75f)
            {
                bool behind = view.z < 1.25f;
                Vector3? safe = Position(camera, behind ? 0.5f : Mathf.Clamp(view.x, 0.24f, 0.76f),
                    behind ? 0.58f : Mathf.Clamp(view.y, 0.30f, 0.73f),
                    behind ? Mathf.Clamp(settings.Distance.Value, 2f, 12f) : Mathf.Clamp(view.z, 2f, 12f));
                if (safe is Vector3 point)
                    anchor = Vector3.Lerp(anchor, point, 1f - Mathf.Exp(-5f * Time.unscaledDeltaTime));
            }
        }
        return new WorldPlacement(anchor, orientation);
    }

    private Vector3? Position(Camera camera, float x, float y, float depth)
    {
        Vector3 origin = camera.transform.position;
        Vector3 point = camera.ViewportToWorldPoint(new Vector3(x, y, depth));
        Vector3 ray = point - origin;
        float distance = ray.magnitude;
        if (!settings.AllowWalls.Value && Physics.SphereCast(origin, 0.12f, ray.normalized, out RaycastHit hit,
                distance, PlayerPerspective.TerrainMask, QueryTriggerInteraction.Ignore))
            return hit.distance > 1.45f ? origin + ray.normalized * (hit.distance - 0.24f) : null;
        return point;
    }

    internal void SetLyrics(MusicState? state, long time)
    {
        if (!opening) return;
        LyricsLine? line = null;
        float progress = 0f;
        if (state?.PositionAt(time) is long timeMs)
        {
            long position = Math.Clamp(timeMs + settings.Offset.Value, 0L, state.DurationMs);
            var timeline = state.Timeline;
            int index = timeline.FindIndex(position);
            if (index >= 0)
            {
                var item = timeline.Lines[index];
                long end = index + 1 < timeline.Lines.Count ? timeline.Lines[index + 1].StartMs :
                    Math.Min(state.DurationMs, item.StartMs + Math.Max(item.DurationMs, 5000L));
                if (position < end)
                {
                    line = item;
                    progress = LyricLayout.Progress(position, item.StartMs, end);
                }
            }
        }
        if (ReferenceEquals(line, lastLine))
        {
            captionProgress = progress;
            return;
        }
        lastLine = line;
        previous = caption;
        previousProgress = captionProgress;
        captionProgress = progress;
        caption = line == null ? new Caption("", "") : new Caption(line.Text, line.Translation);
        layouts.Clear();
        subtitleChanged = Time.unscaledTime;
    }

    internal void Draw(bool playerOpen)
    {
        if (openness <= 0f || Event.current.type != EventType.Repaint) return;

        float height = Screen.height * 0.125f;
        float shown = height * openness;
        Rect bottom = new Rect(0f, Screen.height - shown, Screen.width, shown);
        var previousMatrix = GUI.matrix;
        var previousColor = GUI.color;
        var previousContentColor = GUI.contentColor;
        bool enabled = GUI.enabled;
        int depth = GUI.depth;
        try
        {
            GUI.matrix = Matrix4x4.identity;
            GUI.depth = playerOpen ? -900 : -2200;
            GUI.enabled = true;
            GUI.contentColor = Color.white;
            GUI.color = new Color(0f, 0f, 0f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.45f, openness)));
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, shown), Texture2D.whiteTexture);
            GUI.DrawTexture(bottom, Texture2D.whiteTexture);

            float captionReveal = settings.Translation.Value ? 0.72f : 0.60f;
            float subtitleOpacity = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(captionReveal, 0.96f, openness));
            float lineBlend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((Time.unscaledTime - subtitleChanged) / 0.16f));
            // Clip at the moving bar, with the subtitle anchored to the final screen position.
            float captionOffset = shown - height;
            GUI.BeginGroup(bottom);
            try
            {
                DrawCaption(previous, height, captionOffset, subtitleOpacity * (1f - lineBlend), previousProgress);
                DrawCaption(caption, height, captionOffset, subtitleOpacity * lineBlend, captionProgress);
            }
            finally { GUI.EndGroup(); }
        }
        finally
        {
            GUI.matrix = previousMatrix;
            GUI.color = previousColor;
            GUI.contentColor = previousContentColor;
            GUI.enabled = enabled;
            GUI.depth = depth;
        }
    }

    private void DrawCaption(Caption value, float height, float offset, float alpha, float progress)
    {
        if (alpha <= 0.01f || string.IsNullOrWhiteSpace(value.Original)) return;
        GUI.color = new Color(1f, 1f, 1f, alpha);
        float width = Screen.width * 0.9f;
        var layout = LayoutCaption(value, width, height);
        primary!.fontSize = layout.OriginalSize;
        float x = (Screen.width - width) * 0.5f;
        float spare = height - layout.OriginalHeight - layout.TranslationHeight - layout.Gap;
        float top = offset + (spare >= 0f ? spare * 0.5f : spare * progress);
        GUI.Label(new Rect(x, top, width, layout.OriginalHeight), layout.Original, primary);
        if (layout.Translation != null)
        {
            secondary!.fontSize = layout.TranslationSize;
            GUI.color = new Color(1f, 1f, 1f, alpha * settings.TranslationOpacity.Value);
            GUI.Label(new Rect(x, top + layout.OriginalHeight + layout.Gap, width, layout.TranslationHeight),
                layout.Translation, secondary);
        }
    }

    private CaptionLayout LayoutCaption(Caption value, float width, float height)
    {
        if (font == null) font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Malgun Gothic", "Arial" }, 30);
        if (primary == null)
        {
            primary = new GUIStyle { font = font, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            primary.normal.textColor = Color.white;
            secondary = new GUIStyle(primary);
            secondary.normal.textColor = new Color(0.87f, 0.91f, 0.98f);
        }
        if (layoutSize != new Vector2(width, height) || layoutTranslation != settings.Translation.Value)
        {
            layouts.Clear();
            layoutSize = new Vector2(width, height);
            layoutTranslation = settings.Translation.Value;
        }
        if (layouts.TryGetValue(value, out var cached)) return cached;

        var original = new GUIContent(value.Original);
        var translation = layoutTranslation && !string.IsNullOrWhiteSpace(value.Translation)
            ? new GUIContent(value.Translation) : null;
        float gap = translation != null ? Mathf.Max(2f, height * 0.05f) : 0f;
        int originalSize = Mathf.RoundToInt(Mathf.Clamp(height * 0.216f, 15f, 42f));
        primary.fontSize = originalSize;
        secondary!.fontSize = Mathf.Max(1, Mathf.RoundToInt(originalSize * 0.76f));
        var layout = new CaptionLayout(original, translation, originalSize, secondary.fontSize,
            primary.CalcHeight(original, width), translation == null ? 0f : secondary.CalcHeight(translation, width), gap);
        layouts[value] = layout;
        return layout;
    }

    public void Dispose()
    {
        if (font != null) UnityEngine.Object.Destroy(font);
    }
}
