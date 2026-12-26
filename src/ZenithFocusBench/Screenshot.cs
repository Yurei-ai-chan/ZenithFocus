using System;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria.Utilities;

namespace ZenithFocusBench
{
	/// <summary>Saves the finished frame, menus and interface included. The game's own camera only captures the world.</summary>
	internal static class Screenshot
	{
		private static string s_path;
		private static Action<Exception> s_done;

		public static bool Requested { get; private set; }

		public static void Request(string path, Action<Exception> done)
		{
			s_path = path;
			s_done = done;
			Requested = true;
		}

		public static void Capture(Game game)
		{
			string path = s_path;
			Action<Exception> done = s_done;
			Cancel();
			// Cancelled from the unloading thread in this moment.
			if (path == null || done == null)
				return;
			try {
				PresentationParameters parameters = game.GraphicsDevice.PresentationParameters;
				int width = parameters.BackBufferWidth, height = parameters.BackBufferHeight;
				var pixels = new byte[width * height * 4];
				game.GraphicsDevice.GetBackBufferData(pixels);
				// The game leaves arbitrary alpha behind, which image viewers would show as holes.
				for (int i = 3; i < pixels.Length; i += 4)
					pixels[i] = 255;
				using (FileStream stream = File.Create(path))
					PlatformUtilities.SavePng(stream, width, height, width, height, pixels);
				done(null);
			}
			catch (Exception e) {
				done(e);
			}
		}

		public static void Cancel()
		{
			Requested = false;
			s_path = null;
			s_done = null;
		}
	}
}
