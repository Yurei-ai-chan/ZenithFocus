using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using ZenithFocus.Shared;
using Terraria;

namespace ZenithFocusBench
{
	/// <summary>Turns a finished recording into files. Runs on its own thread; nothing else touches the buffers meanwhile.</summary>
	internal sealed class OutputWriter
	{
		public const string FolderName = "ZenithFocusBench";

		private readonly SessionInfo _session;
		private readonly FrameBuffer _frames;
		private readonly SecondsBuffer _seconds;
		private readonly Sampler _sampler;

		public OutputWriter(SessionInfo session, FrameBuffer frames, SecondsBuffer seconds, Sampler sampler)
		{
			_session = session;
			_frames = frames;
			_seconds = seconds;
			_sampler = sampler;
		}

		/// <summary>Returns the folder's own name. The summary is written last, so its presence means the rest is complete.</summary>
		public string Write()
		{
			_sampler.Stop();
			_session.MainThreadSource = _sampler.Source;
			_session.ComputerLoad = _sampler.ComputerLoad;
			double frequency = Stopwatch.Frequency;
			FrameReport report = FrameAnalyzer.Analyze(_frames, _seconds, BenchPhases.All, frequency);

			string name = _session.StartedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + PrivacyFilter.FileNamePart(_session.Scene);
			string label = PrivacyFilter.FileNamePart(_session.Label);
			if (label.Length > 0)
				name += "-" + label;
			string folder = PrivacyFilter.UniqueDirectory(Path.Combine(Main.SavePath, FolderName), name);
			Directory.CreateDirectory(folder);

			using (StreamWriter writer = Text(folder, "frames.csv"))
				CsvOutput.WriteFrames(writer, _frames, BenchPhases.All, frequency);
			using (StreamWriter writer = Text(folder, "seconds.csv"))
				CsvOutput.WriteSeconds(writer, _seconds, frequency);
			using (FileStream stream = File.Create(Path.Combine(folder, "meta.json")))
				MetaJson.Write(stream, _session, report, BenchPhases.All, frequency);
			if (_session.Detail?.Types != null)
				using (StreamWriter writer = Text(folder, "types.csv"))
					CsvOutput.WriteTypes(writer, _session.Detail, frequency);
			using (StreamWriter writer = Text(folder, "summary.md"))
				writer.Write(SummaryText.Write(_session, report, BenchPhases.All, frequency));
			return Path.GetFileName(folder);
		}

		private static StreamWriter Text(string folder, string file) =>
			new(Path.Combine(folder, file), append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1 << 16);
	}
}
