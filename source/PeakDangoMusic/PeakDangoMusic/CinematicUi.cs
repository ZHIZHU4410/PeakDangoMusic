using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace PeakDangoMusic;

internal sealed class CinematicLyricCanvas : MonoBehaviour { }

internal sealed class CinematicUi
{
    private readonly HashSet<Canvas> hiddenCanvases = new();
    private bool overlaysPatched;

    internal bool Hidden { get; private set; }

    internal void Hide(Harmony harmony)
    {
        if (!overlaysPatched)
        {
            PatchOverlays(harmony);
            overlaysPatched = true;
        }

        Hidden = true;
        hiddenCanvases.RemoveWhere(canvas => canvas == null);
        foreach (var canvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
        {
            if (!canvas.enabled || canvas.TryGetComponent<CinematicLyricCanvas>(out _)) continue;
            hiddenCanvases.Add(canvas);
            canvas.enabled = false;
        }
    }

    internal void Restore()
    {
        if (!Hidden) return;
        Hidden = false;
        foreach (var canvas in hiddenCanvases)
        {
            if (canvas != null) canvas.enabled = true;
        }
        hiddenCanvases.Clear();
    }

    private static void PatchOverlays(Harmony harmony)
    {
        var prefix = new HarmonyMethod(typeof(CinematicUi), nameof(ShowOverlay));
        var assemblies = Chainloader.PluginInfos.Values
            .Where(plugin => plugin.Instance != null)
            .Select(plugin => plugin.Instance.GetType().Assembly)
            .Where(assembly => assembly != typeof(Plugin).Assembly)
            .Distinct();

        foreach (var assembly in assemblies)
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>().ToArray(); }

            foreach (var type in types)
            {
                if (!type.IsSubclassOf(typeof(MonoBehaviour))) continue;
                var draw = type.GetMethod("OnGUI", BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (draw == null || draw.ReturnType != typeof(void) || draw.IsAbstract || draw.ContainsGenericParameters)
                    continue;
                try { harmony.Patch(draw, prefix: prefix); }
                catch (Exception error)
                {
                    DiagnosticLog.Write($"[运镜] 无法隐藏 {type.FullName} 的界面：{error.Message}");
                }
            }
        }
    }

    private static bool ShowOverlay() => Plugin.Instance?.CinematicUiHidden != true;
}
