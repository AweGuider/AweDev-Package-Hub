using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AweDev.PackageHub.Editor
{
	internal enum PackageHubDiffLineKind
	{
		Message,
		Metadata,
		Hunk,
		Context,
		Added,
		Removed
	}

	internal sealed class PackageHubDiffLine
	{
		public PackageHubDiffLine(
			PackageHubDiffLineKind kind,
			string text,
			string marker,
			int? oldLineNumber,
			int? newLineNumber)
		{
			Kind = kind;
			Text = text;
			Marker = marker;
			OldLineNumber = oldLineNumber;
			NewLineNumber = newLineNumber;
		}

		public PackageHubDiffLineKind Kind { get; }
		public string Text { get; }
		public string Marker { get; }
		public int? OldLineNumber { get; }
		public int? NewLineNumber { get; }
	}

	internal static class PackageHubUnifiedDiff
	{
		private static readonly Regex HunkPattern = new Regex(
			@"^@@ -(?<old>\d+)(?:,\d+)? \+(?<new>\d+)(?:,\d+)? @@",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);

		public static IReadOnlyList<PackageHubDiffLine> Parse(string content)
		{
			if (string.IsNullOrWhiteSpace(content))
			{
				return Array.Empty<PackageHubDiffLine>();
			}

			List<PackageHubDiffLine> lines = new List<PackageHubDiffLine>();
			string[] sourceLines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
			int oldLineNumber = 0;
			int newLineNumber = 0;
			bool isInsideHunk = false;
			foreach (string sourceLine in sourceLines)
			{
				Match hunkMatch = HunkPattern.Match(sourceLine);
				if (hunkMatch.Success)
				{
					oldLineNumber = int.Parse(hunkMatch.Groups["old"].Value);
					newLineNumber = int.Parse(hunkMatch.Groups["new"].Value);
					isInsideHunk = true;
					lines.Add(new PackageHubDiffLine(PackageHubDiffLineKind.Hunk, sourceLine, string.Empty, null, null));
					continue;
				}

				if (!isInsideHunk)
				{
					PackageHubDiffLineKind kind = IsMetadata(sourceLine)
						? PackageHubDiffLineKind.Metadata
						: PackageHubDiffLineKind.Message;
					lines.Add(new PackageHubDiffLine(kind, sourceLine, string.Empty, null, null));
					continue;
				}

				if (sourceLine.StartsWith("+", StringComparison.Ordinal))
				{
					lines.Add(new PackageHubDiffLine(
						PackageHubDiffLineKind.Added,
						sourceLine.Substring(1),
						"+",
						null,
						newLineNumber));
					newLineNumber++;
					continue;
				}

				if (sourceLine.StartsWith("-", StringComparison.Ordinal))
				{
					lines.Add(new PackageHubDiffLine(
						PackageHubDiffLineKind.Removed,
						sourceLine.Substring(1),
						"−",
						oldLineNumber,
						null));
					oldLineNumber++;
					continue;
				}

				if (sourceLine.StartsWith(" ", StringComparison.Ordinal))
				{
					lines.Add(new PackageHubDiffLine(
						PackageHubDiffLineKind.Context,
						sourceLine.Substring(1),
						string.Empty,
						oldLineNumber,
						newLineNumber));
					oldLineNumber++;
					newLineNumber++;
					continue;
				}

				lines.Add(new PackageHubDiffLine(PackageHubDiffLineKind.Metadata, sourceLine, string.Empty, null, null));
			}

			return lines;
		}

		private static bool IsMetadata(string line)
		{
			return line.StartsWith("diff --git ", StringComparison.Ordinal) ||
				line.StartsWith("index ", StringComparison.Ordinal) ||
				line.StartsWith("--- ", StringComparison.Ordinal) ||
				line.StartsWith("+++ ", StringComparison.Ordinal);
		}
	}
}
