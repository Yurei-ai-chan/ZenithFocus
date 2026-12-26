using System;
using System.Text;

namespace BenchAnalyze
{
	internal static class Program
	{
		private static int Main(string[] args)
		{
			Console.OutputEncoding = Encoding.UTF8;
			return Cli.Run(args, Console.Out, Console.Error);
		}
	}
}
