using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PeakDangoMusic;

/// <summary>按角色所在区域混合环境音效。</summary>
internal static class AmbienceMix
{
	private static readonly FieldInfo? WindDirection = AccessTools.Field(typeof(WindChillZone), "currentWindDirection");
	// A pulse through the released 2.4.5 Unity filter repeats at 1 ms intervals.
	private const float LegacyEchoDelay = 0.001f;
	private static (StormVisual Visual, WindChillZone Zone)[] weatherSources = Array.Empty<(StormVisual, WindChillZone)>();
	private static int weatherScene = -1;
	private static float nextWeatherScan;

	private static float diveDepth;
	private static float wetFor;
	private static float caveFor;
	private static float nextDiag;
	private static float nextSample;
	private static string seenKind = "";
	private static float seenStrength;
	private static Vector3 direction;
	private static string kind = "";
	private static float mix;
	private static float windPhase;
	private static float indoorBlend;
	private static AmbienceRegions.Sample regions;
	private static float nextRegionProbe;
	private static int lastFrame = -1;

	/// <summary>音乐保留的音量比例，1 表示原样。</summary>
	internal static float MusicScale = 1f;

	/// <summary>低通的截止频率，22000 表示不处理。</summary>
	internal static float Cutoff = 22000f;

	/// <summary>左右声道偏移，-1 到 1。</summary>
	internal static float Pan;

	/// <summary>播放速率，1 为原速。</summary>
	internal static float Pitch = 1f;

	/// <summary>回声湿度，0 是干声。</summary>
	internal static float EchoWet;
	internal static float DryGain = 1f;
	internal static float EchoDelay = 0.1f;
	internal static float EchoFeedback = 0.42f;
	internal static float EchoGain { get; private set; }
	internal static bool LegacyEcho => kind is "Wind" or "Snow" or "Rain" or "Cave" or "Water";

	/// <summary>头顶遮挡程度，1 表示完全在洞里。</summary>
	internal static float Indoor;

	internal static float UnderWater => diveDepth;

	internal static string StatusText => weatherSources.Length > 0 ? "已连接场景风雪区域" : "当前场景无风雪区域";

	internal static string KindText => kind switch
	{
		"Rain" => "下雨（耳机进水）",
		"Snow" => "下雪（发闷）",
		"Wind" => "大风（呼啸）",
		"Water" => "水下",
		"Cave" => "洞内／狭窄地形",
		"AntiGravity" => "反重力",
		"Reverb" => "地图混响区",
		"GloomFog" => "雾沼迷雾",
		_ => "正常（不处理）",
	};

	internal static void Tick(MusicSettings settings, float deltaTime)
	{
		if (Time.frameCount == lastFrame)
		{
			return;
		}
		lastFrame = Time.frameCount;

		bool audioEnabled = settings.AmbienceMix.Value;
		float audioDelta = Mathf.Min(deltaTime, 0.05f);
		if (!audioEnabled && (!settings.LyricWeather.Value || !settings.Enabled.Value))
		{
			nextSample = 0f;
			nextRegionProbe = 0f;
			regions = default;
			indoorBlend = 0f;
			ResetAudio(audioDelta);
			LyricWeather.Tick(false, "", 0f, 0f, Vector3.zero, deltaTime);
			return;
		}

		float now = Time.unscaledTime;
		var player = Character.observedCharacter;
		if (player == null) player = Character.localCharacter;
		if (now >= nextRegionProbe)
		{
			nextRegionProbe = now + 0.18f;
			regions = AmbienceRegions.Read(player, now);
		}
		diveDepth = regions.Water;
		indoorBlend = Mathf.Lerp(indoorBlend, regions.Enclosure, 1f - Mathf.Exp(-3f * audioDelta));

		if (now >= nextSample)
		{
			nextSample = now + 0.1f;
			Vector3? position = player != null && player.data != null && !player.data.dead ? player.Center : null;
			(seenKind, seenStrength, direction) = ReadWeather(position, now);
		}
		LyricWeather.Tick(settings.LyricWeather.Value && settings.Enabled.Value, seenKind, seenStrength, indoorBlend, direction, deltaTime);
		if (!audioEnabled)
		{
			ResetAudio(audioDelta);
			return;
		}
		string heardKind = seenKind;
		float strength = seenStrength;
		if (seenKind.Length > 0)
		{
			var stormAudio = player != null ? player.refs?.animations?.stormAudio : null;
			float baseline = stormAudio == null ? 0f : Mathf.Max(stormAudio.stormVolume,
				Mathf.Max(stormAudio.windVolume, stormAudio.rainVolume));
			float storm = Mathf.Max(seenStrength, Mathf.Min(0.95f, 0.5f + baseline));
			strength = Mathf.Lerp(0.5f, 1f, Mathf.InverseLerp(0.3f, 1f, storm));
		}

		// 水里待住才算，趟一下就走开不闷。
		wetFor = ((diveDepth > 0.2f) ? wetFor + audioDelta : 0f);
		caveFor = indoorBlend > 0.35f ? caveFor + audioDelta : 0f;

		if (wetFor > 0.5f && (!regions.GloomFog || diveDepth >= 0.85f))
		{
			heardKind = "Water";
			strength = Mathf.Clamp01(0.35f + 0.65f * diveDepth);
		}
		else if (regions.AntiGravity > 0.01f)
		{
			heardKind = "AntiGravity";
			strength = Mathf.Lerp(0.42f, 1f, regions.AntiGravity);
		}
		else if (regions.GloomFog)
		{
			heardKind = "GloomFog";
			strength = 1f;
		}
		else if (caveFor > 0.9f)
		{
			heardKind = "Cave";
			strength = 1f;
		}
		else if (strength == 0f && regions.Reverb > 0.02f)
		{
			heardKind = "Reverb";
			strength = regions.Reverb;
		}

		kind = heardKind;
		float rise = ((strength > mix) ? 2.6f : 1.1f);
		float blend = 1f - Mathf.Exp(-rise * audioDelta);
		mix = Mathf.Lerp(mix, strength, blend);
		if (kind == "Cave" && mix >= 0.999f) mix = 1f;
		windPhase += audioDelta * (0.6f + 1.4f * mix);

		float depth = Mathf.Clamp(settings.AmbienceFloor.Value, 0.3f, 1.6f);
		bool weather = kind is "Rain" or "Snow" or "Wind";
		bool legacy = LegacyEcho;
		float loud = Mathf.Clamp01((legacy ? mix : strength) * depth);
		bool sheltered = weather || kind == "Water";
		float coverage = sheltered ? Mathf.Lerp(loud, loud * 0.28f, indoorBlend) : loud;

		var effect = EffectFor(kind);
		float keep = Mathf.Clamp(1f - coverage * (1f - effect.Volume), 0.12f, 1f);

		float wobbleAmplitude = kind switch
		{
			"Wind" => 0.07f,
			"Rain" => 0.05f,
			"Snow" => 0.03f,
			"Water" => 0.03f,
			"Cave" => 0.02f,
			_ => 0f,
		};
		float wobbleSpeed = kind switch
		{
			"Rain" => 6.2f,
			"Wind" => 1.1f,
			"Snow" => 0.8f,
			_ => 1f,
		};
		float wobble = (kind.Length == 0) ? 0f : (Mathf.Sin(windPhase * wobbleSpeed) * wobbleAmplitude * coverage);
		float gain = Mathf.Clamp(keep * (1f - Mathf.Clamp(wobble, -0.45f, 0.6f)), 0.1f, 1f);
		MusicScale = legacy ? gain : Mathf.Lerp(MusicScale, gain, blend);

		float cutoff = Mathf.Lerp(Mathf.Log(22000f), Mathf.Log(effect.Cutoff), coverage);
		Cutoff = settings.AmbienceLowPass.Value ?
			legacy && coverage == 1f ? effect.Cutoff :
				Mathf.Exp(legacy ? cutoff : Mathf.Lerp(Mathf.Log(Cutoff), cutoff, blend)) : 22000f;

		float speedWobble = (kind == "Rain") ? 3.1f : 2.2f;
		float amountWobble = (kind == "Rain") ? 0.012f : 0.02f;
		float drifting = ((kind == "Rain" || kind == "Wind") ? (Mathf.Sin(windPhase * speedWobble) * amountWobble) : 0f);
		float pitch = Mathf.Clamp(1f - (1f - effect.Pitch) * (loud * 0.9f) + drifting * coverage, 0.6f, 1.1f);
		Pitch = legacy ? pitch : Mathf.Lerp(Pitch, pitch, blend);

		// 地图的常驻混响只是回声层，原声保持原音量。
		float wet = effect.Wet * loud * (sheltered ? 1f - 0.85f * indoorBlend : 1f);
		EchoWet = legacy ? wet : Mathf.Lerp(EchoWet, wet, blend);
		DryGain = legacy ? 1f : Mathf.Lerp(DryGain, kind == "Reverb" ? 1f : 1f - wet, blend);
		if (legacy)
		{
			EchoDelay = effect.Delay;
			EchoFeedback = effect.Feedback;
		}
		else if (strength > 0f)
		{
			EchoDelay = Mathf.Lerp(EchoDelay, kind == "Reverb" ? regions.ReflectionDelay : effect.Delay, blend);
			EchoFeedback = Mathf.Lerp(EchoFeedback, kind == "Reverb" ? regions.Feedback : effect.Feedback, blend);
		}
		float echoGain = legacy ? wet : wet * (1f - EchoFeedback);
		EchoGain = legacy ? echoGain : Mathf.Lerp(EchoGain, echoGain, blend);

		float sway = kind switch
		{
			"Wind" => 0.34f,
			"Snow" => 0.06f,
			"Rain" => 0.09f,
			"Reverb" => 0f,
			_ => 0.05f,
		};
		float pan = Mathf.Clamp(Mathf.Sin(windPhase * 0.82f) * sway * (1f - 0.6f * indoorBlend) *
			Mathf.Clamp01((legacy ? mix : strength) * 1.2f), -1f, 1f);
		Pan = legacy ? pan : Mathf.Lerp(Pan, pan, blend);
		Indoor = indoorBlend;

		if (Time.unscaledTime >= nextDiag)
		{
			nextDiag = Time.unscaledTime + 15f;
			DiagnosticLog.Write($"[环境音] 天气={seenKind}:{seenStrength:F2} 判定={kind}:{strength:F2} 混合={mix:F3} 保留={(MusicScale * 100f):F0}% 低通={Cutoff:F0} 回声={(EchoWet * 100f):F1}% 遮挡={indoorBlend:F2} 反重={regions.AntiGravity:F2} 混响={regions.Reverb:F2} 水深={diveDepth:F2}");
		}
	}

	private static void ResetAudio(float dt)
	{
		wetFor = caveFor = diveDepth = 0f;
		mix = Mathf.MoveTowards(mix, 0f, dt * 2f);
		MusicScale = DryGain = Pitch = 1f;
		Cutoff = 22000f;
		Pan = EchoWet = EchoGain = Indoor = 0f;
		EchoDelay = 0.1f;
		EchoFeedback = 0.42f;
		windPhase = 0f;
		kind = "";
	}

	private static (float Volume, float Cutoff, float Pitch, float Wet, float Delay, float Feedback) EffectFor(string kindName) =>
		kindName switch
		{
			"Rain" => (0.6f, 380f, 0.97f, 0.05f, LegacyEchoDelay, 0.42f),
			"Snow" => (0.74f, 480f, 0.95f, 0.08f, LegacyEchoDelay, 0.42f),
			"Wind" => (0.55f, 800f, 0.95f, 0.1f, LegacyEchoDelay, 0.42f),
			"Water" => (0.5f, 500f, 0.95f, 0.05f, LegacyEchoDelay, 0.42f),
			"GloomFog" => (0.78f, 1900f, 1f, 0.23f, 0.125f, 0.4f),
			"Cave" => (0.9f, 6000f, 0.99f, 0.3f, LegacyEchoDelay, 0.42f),
			"AntiGravity" => (0.84f, 4600f, 0.96f, 0.46f, 0.165f, 0.48f),
			"Reverb" => (1f, 22000f, 1f, 0.12f, 0.1f, 0.42f),
			_ => (1f, 22000f, 1f, 0f, 0.1f, 0.42f),
		};

	private static (string Kind, float Strength, Vector3 Direction) ReadWeather(Vector3? position, float now)
	{
		int scene = SceneManager.GetActiveScene().handle;
		if (scene != weatherScene)
		{
			weatherScene = scene;
			nextWeatherScan = 0f;
			weatherSources = Array.Empty<(StormVisual, WindChillZone)>();
		}
		if (!position.HasValue) return ("", 0f, Vector3.zero);

		if (now >= nextWeatherScan)
		{
			nextWeatherScan = now + 1.5f;
			var sources = new List<(StormVisual, WindChillZone)>();
			foreach (var visual in UnityEngine.Object.FindObjectsByType<StormVisual>(FindObjectsSortMode.None))
			{
				var zone = visual.GetComponentInParent<WindChillZone>();
				if (zone != null) sources.Add((visual, zone));
			}
			weatherSources = sources.ToArray();
		}

		string bestKind = "";
		float bestStrength = 0f;
		WindChillZone? bestZone = null;
		foreach (var (visual, zone) in weatherSources)
		{
			// 与原版风暴判定一致。粒子可因特效设置减少，风暴音源也可能一直有底噪。
			if (visual == null || !visual.isActiveAndEnabled || zone == null || !zone.isActiveAndEnabled ||
				!zone.windActive || !zone.windZoneBounds.Contains(position.Value))
				continue;

			string kind = visual.stormType switch
			{
				StormVisual.StormType.Rain => "Rain",
				StormVisual.StormType.Snow => "Snow",
				StormVisual.StormType.Wind => "Wind",
				_ => "",
			};
			float intensity = visual.useWindChillZoneIntensity
				? zone.windIntensity * visual.windchillZoneMult : visual.windFactor;
			float threshold = kind == "Wind" ? 0.45f : 0.1f;
			if (kind.Length == 0 || intensity < threshold || intensity < bestStrength ||
				(intensity == bestStrength && kind == "Wind"))
				continue;
			bestKind = kind;
			bestStrength = intensity;
			bestZone = zone;
		}
		Vector3 direction = bestZone != null && WindDirection?.GetValue(bestZone) is Vector3 wind ? wind : Vector3.zero;
		return (bestKind, bestZone != null ? Mathf.Clamp(bestStrength, 0.78f, 1f) : 0f, direction);
	}
}
