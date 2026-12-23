using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace PeakDangoMusic;

[HarmonyPatch]
internal static class MusicHotbarGate
{
	private static IEnumerable<MethodBase> TargetMethods()
	{
		yield return AccessTools.Method(typeof(CharacterInput), nameof(CharacterInput.HotbarKeyWasPressed), new[] { typeof(int) });
		yield return AccessTools.Method(typeof(CharacterInput), nameof(CharacterInput.HotbarKeyIsPressed), new[] { typeof(int) });
		// PEAK 3.2 can select the backpack directly through SelectSlotWasPressed.
		yield return AccessTools.Method(typeof(CharacterInput), nameof(CharacterInput.SelectSlotWasPressed), new[] { typeof(int) });
		yield return AccessTools.Method(typeof(CharacterInput), nameof(CharacterInput.SelectSlotIsPressed), new[] { typeof(int) });
	}

	[HarmonyPrefix]
	private static bool Prefix(ref bool __result)
	{
		Plugin? instance = Plugin.Instance;
		if (instance == null || !instance.BlocksPlayerInput)
		{
			return true;
		}
		__result = false;
		return false;
	}
}
