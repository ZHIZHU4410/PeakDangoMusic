using System.IO;
using UnityEngine;

namespace PeakDangoMusic;

internal static class NumericReadout
{
	internal const string Characters = "0123456789.-+ msHz";

	private static Texture2D? atlas;
	private static GUIStyle? fallbackStyle;

	internal static void Draw(Rect rect, string text)
	{
		if ((int)Event.current.type != 7 || text.Length == 0)
		{
			return;
		}
		Color color = GUI.color;
		try
		{
			if (!GUI.enabled)
			{
				GUI.color = new Color(color.r, color.g, color.b, color.a * 0.5f);
			}
			foreach (char character in text)
			{
				if (Characters.IndexOf(character) >= 0) continue;
				fallbackStyle ??= new GUIStyle { alignment = TextAnchor.MiddleRight };
				fallbackStyle.normal.textColor = Color.white;
				fallbackStyle.fontSize = Mathf.Clamp(Mathf.FloorToInt(rect.width / text.Length * 1.4f), 1, 14);
				GUI.Label(rect, text, fallbackStyle);
				return;
			}
			DrawAtlas(rect, text);
		}
		finally
		{
			GUI.color = color;
		}
	}

	private static void DrawAtlas(Rect rect, string text)
	{
		if (atlas == null)
		{
			using Stream stream = typeof(NumericReadout).Assembly.GetManifestResourceStream("PeakDangoMusic.NumericGlyphs.png") ?? throw new InvalidDataException("Missing numeric glyph atlas");
			using MemoryStream memoryStream = new MemoryStream();
			stream.CopyTo(memoryStream);
			atlas = new Texture2D(2, 2, (TextureFormat)4, false)
			{
				hideFlags = (HideFlags)61,
				filterMode = (FilterMode)1,
				wrapMode = (TextureWrapMode)1
			};
			if (!ImageConversion.LoadImage(atlas, memoryStream.ToArray(), true))
			{
				throw new InvalidDataException("Invalid numeric glyph atlas");
			}
		}
		float num = Mathf.Min(10f, rect.width / (float)text.Length);
		float num2 = num * 1.8f;
		float num3 = rect.xMax - num * (float)text.Length;
		float num4 = rect.center.y - num2 * 0.5f;
		for (int i = 0; i < text.Length; i++)
		{
			if (text[i] == ' ') continue;
			int cell = Characters.IndexOf(text[i]);
			GUI.DrawTextureWithTexCoords(new Rect(num3 + i * num, num4, num, num2), atlas,
				new Rect((float)cell / Characters.Length, 0f, 1f / Characters.Length, 1f), true);
		}
	}

	internal static void Dispose()
	{
		if (atlas != null)
		{
			Object.Destroy(atlas);
		}
		atlas = null;
		fallbackStyle = null;
	}
}
