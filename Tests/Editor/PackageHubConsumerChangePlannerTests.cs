using System;
using System.Collections.Generic;

using NUnit.Framework;

namespace AweDev.PackageHub.Editor.Tests
{
	internal sealed class PackageHubConsumerChangePlannerTests
	{
		[Test]
		public void Sanitize_RemovesIgnoredLocalEntryAndKeepsStableUpgrade()
		{
			const string baseline = "{\n  \"dependencies\": {\n    \"com.awedev.audio\": \"https://example.test/audio.git#v0.1.0\"\n  }\n}\n";
			const string current = "{\n  \"dependencies\": {\n    \"com.awedev.package-hub\": \"file:../../../com.awedev.package-hub\",\n    \"com.awedev.audio\": \"https://example.test/audio.git#v0.1.1\"\n  }\n}\n";

			bool succeeded = PackageHubConsumerChangePlanner.TrySanitizeDependencyFile(
				current,
				baseline,
				new[] { "com.awedev.package-hub" },
				out string sanitized,
				out IReadOnlyList<string> changedIds,
				out IReadOnlyList<string> ignoredIds,
				out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(sanitized, Does.Not.Contain("com.awedev.package-hub"));
			Assert.That(sanitized, Does.Contain("#v0.1.1"));
			Assert.That(changedIds, Is.EqualTo(new[] { "com.awedev.audio" }));
			Assert.That(ignoredIds, Is.EqualTo(new[] { "com.awedev.package-hub" }));
		}

		[Test]
		public void Sanitize_RestoresManagedLocalDependencyToBaselineTag()
		{
			const string baseline = "{\n  \"dependencies\": {\n    \"com.awedev.audio\": \"https://example.test/audio.git#v0.1.0\"\n  }\n}\n";
			const string current = "{\n  \"dependencies\": {\n    \"com.awedev.audio\": \"file:C:/GameDev/com.awedev.audio\"\n  }\n}\n";

			bool succeeded = PackageHubConsumerChangePlanner.TrySanitizeDependencyFile(
				current,
				baseline,
				new[] { "com.awedev.audio" },
				out string sanitized,
				out IReadOnlyList<string> changedIds,
				out IReadOnlyList<string> ignoredIds,
				out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(sanitized, Does.Contain("#v0.1.0"));
			Assert.That(sanitized, Does.Not.Contain("file:C:/GameDev"));
			Assert.That(changedIds, Is.Empty);
			Assert.That(ignoredIds, Is.EqualTo(new[] { "com.awedev.audio" }));
		}

		[Test]
		public void Sanitize_RemovesIgnoredLockObjectWithoutDroppingOtherChanges()
		{
			const string baseline = "{\n  \"dependencies\": {\n    \"com.awedev.audio\": {\n      \"version\": \"v0.1.0\"\n    }\n  }\n}\n";
			const string current = "{\n  \"dependencies\": {\n    \"com.awedev.package-hub\": {\n      \"version\": \"file:../../../com.awedev.package-hub\"\n    },\n    \"com.awedev.audio\": {\n      \"version\": \"v0.1.1\"\n    }\n  }\n}\n";

			bool succeeded = PackageHubConsumerChangePlanner.TrySanitizeDependencyFile(
				current,
				baseline,
				new[] { "com.awedev.package-hub" },
				out string sanitized,
				out IReadOnlyList<string> changedIds,
				out IReadOnlyList<string> ignoredIds,
				out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(sanitized, Does.Not.Contain("com.awedev.package-hub"));
			Assert.That(sanitized, Does.Contain("v0.1.1"));
			Assert.That(changedIds, Is.EqualTo(new[] { "com.awedev.audio" }));
			Assert.That(ignoredIds, Is.EqualTo(new[] { "com.awedev.package-hub" }));
		}

		[Test]
		public void Sanitize_ReportsConfigurationOutsideDependencies()
		{
			const string baseline = "{\n  \"dependencies\": {\n    \"com.awedev.audio\": \"v0.1.0\"\n  }\n}\n";
			const string current = "{\n  \"dependencies\": {\n    \"com.awedev.audio\": \"v0.1.0\"\n  },\n  \"scopedRegistries\": []\n}\n";

			bool succeeded = PackageHubConsumerChangePlanner.TrySanitizeDependencyFile(
				current,
				baseline,
				Array.Empty<string>(),
				out _,
				out IReadOnlyList<string> changedIds,
				out _,
				out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(changedIds, Does.Contain("Project package configuration"));
		}

		[Test]
		public void GetManagedPackageDeletionPaths_IncludesOnlyRegisteredPackageFiles()
		{
			PackageHubGitFile[] files =
			{
				new PackageHubGitFile
				{
					IndexStatus = " ",
					WorkTreeStatus = "D",
					Path = "GMTK2024/Packages/com.awedev.audio/Runtime/AudioCue.cs"
				},
				new PackageHubGitFile
				{
					IndexStatus = " ",
					WorkTreeStatus = "D",
					Path = "GMTK2024/Packages/com.example.unmanaged/Runtime/Other.cs"
				},
				new PackageHubGitFile
				{
					IndexStatus = " ",
					WorkTreeStatus = "M",
					Path = "GMTK2024/Packages/com.awedev.audio/package.json"
				}
			};

			IReadOnlyDictionary<string, string> deletions =
				PackageHubConsumerChangePlanner.GetManagedPackageDeletionPaths(
					files,
					"GMTK2024",
					new[] { "com.awedev.audio" });

			Assert.That(deletions.Count, Is.EqualTo(1));
			Assert.That(
				deletions["GMTK2024/Packages/com.awedev.audio/Runtime/AudioCue.cs"],
				Is.EqualTo("com.awedev.audio"));
		}

		[Test]
		public void GetManagedPackageDeletionPaths_IncludesPackageRootMetaFile()
		{
			PackageHubGitFile[] files =
			{
				new PackageHubGitFile
				{
					IndexStatus = "D",
					WorkTreeStatus = " ",
					Path = "Packages/com.awedev.audio.meta"
				}
			};

			IReadOnlyDictionary<string, string> deletions =
				PackageHubConsumerChangePlanner.GetManagedPackageDeletionPaths(
					files,
					string.Empty,
					new[] { "com.awedev.audio" });

			Assert.That(deletions.Keys, Is.EqualTo(new[] { "Packages/com.awedev.audio.meta" }));
		}

		[Test]
		public void GetManagedPackageDeletionBlockReason_LocalConversionRequiresStableMode()
		{
			string reason = PackageHubConsumerChangePlanner.GetManagedPackageDeletionBlockReason(
				new[] { "com.awedev.audio" },
				new[] { "com.awedev.audio" },
				Array.Empty<string>());

			Assert.That(reason, Does.Contain("Return converted packages to Stable"));
			Assert.That(reason, Does.Contain("com.awedev.audio"));
		}

		[Test]
		public void GetManagedPackageDeletionBlockReason_TaggedDependencyAllowsRemoval()
		{
			string reason = PackageHubConsumerChangePlanner.GetManagedPackageDeletionBlockReason(
				new[] { "com.awedev.audio" },
				Array.Empty<string>(),
				new[] { "com.awedev.audio" });

			Assert.That(reason, Is.Null);
		}
	}
}
