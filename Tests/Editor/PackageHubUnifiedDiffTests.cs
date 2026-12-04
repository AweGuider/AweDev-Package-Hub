using System.Linq;

using NUnit.Framework;

namespace AweDev.PackageHub.Editor.Tests
{
	internal sealed class PackageHubUnifiedDiffTests
	{
		[Test]
		public void Parse_ModifiedFileTracksKindsAndLineNumbers()
		{
			const string diff = "diff --git a/file.cs b/file.cs\n--- a/file.cs\n+++ b/file.cs\n@@ -2,3 +2,3 @@\n context\n-old\n+new";

			PackageHubDiffLine[] lines = PackageHubUnifiedDiff.Parse(diff)
				.Where(line => line.Kind != PackageHubDiffLineKind.Metadata)
				.ToArray();

			Assert.That(lines[0].Kind, Is.EqualTo(PackageHubDiffLineKind.Hunk));
			Assert.That(lines[1].Kind, Is.EqualTo(PackageHubDiffLineKind.Context));
			Assert.That(lines[1].OldLineNumber, Is.EqualTo(2));
			Assert.That(lines[1].NewLineNumber, Is.EqualTo(2));
			Assert.That(lines[2].Kind, Is.EqualTo(PackageHubDiffLineKind.Removed));
			Assert.That(lines[2].OldLineNumber, Is.EqualTo(3));
			Assert.That(lines[2].NewLineNumber, Is.Null);
			Assert.That(lines[3].Kind, Is.EqualTo(PackageHubDiffLineKind.Added));
			Assert.That(lines[3].OldLineNumber, Is.Null);
			Assert.That(lines[3].NewLineNumber, Is.EqualTo(3));
		}

		[Test]
		public void Parse_AddedFileMarksEveryContentLineAsAdded()
		{
			const string diff = "--- /dev/null\n+++ b/new.txt\n@@ -0,0 +1,2 @@\n+first\n+second";

			PackageHubDiffLine[] added = PackageHubUnifiedDiff.Parse(diff)
				.Where(line => line.Kind == PackageHubDiffLineKind.Added)
				.ToArray();

			Assert.That(added.Select(line => line.Text), Is.EqualTo(new[] { "first", "second" }));
			Assert.That(added.Select(line => line.NewLineNumber), Is.EqualTo(new int?[] { 1, 2 }));
		}

		[Test]
		public void Parse_PlainMessageRemainsReadable()
		{
			PackageHubDiffLine[] lines = PackageHubUnifiedDiff.Parse("Binary file. Inline preview is unavailable.").ToArray();

			Assert.That(lines, Has.Length.EqualTo(1));
			Assert.That(lines[0].Kind, Is.EqualTo(PackageHubDiffLineKind.Message));
			Assert.That(lines[0].Text, Is.EqualTo("Binary file. Inline preview is unavailable."));
		}

		[Test]
		public void Parse_EmptyContentReturnsNoLines()
		{
			Assert.That(PackageHubUnifiedDiff.Parse(string.Empty), Is.Empty);
		}
	}
}
