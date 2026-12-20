using System;
using System.Collections.Generic;

using NUnit.Framework;

namespace AweDev.PackageHub.Editor.Tests
{
	internal sealed class PackageHubConsumerChangePlannerTests
	{
		[Test]
		public void GetSuggestion_HubUpgradeWorksWithoutCatalogEntry()
		{
			const string id = "com.awedev.package-hub";
			const string url = "https://github.com/AweGuider/AweDev-Package-Hub.git";
			const string manifest = "Packages/manifest.json";
			const string lockFile = "Packages/packages-lock.json";
			string before = $"{{\"dependencies\":{{\"{id}\":\"{url}#v0.2.0\"}}}}";
			string after = $"{{\"dependencies\":{{\"{id}\":\"{url}#v0.3.0\"}}}}";
			string locked = $"{{\"dependencies\":{{\"{id}\":{{\"source\":\"git\",\"version\":\"{url}#v0.3.0\",\"hash\":\"29a2738\"}}}}}}";
			var changes = PackageHubConsumerChangePlanner.DescribeTaggedChanges(
				before, after, "{\"dependencies\":{}}", locked, new[] { id }, Array.Empty<string>());
			var staged = new Dictionary<string, string> { [manifest] = after, [lockFile] = locked };
			var plan = new PackageHubConsumerChangePlan("", staged, staged, Array.Empty<string>(), new[] { id },
				Array.Empty<string>(), null, changes);

			var suggestion = plan.GetSuggestion(new[] { manifest, lockFile }, _ => null);
			Assert.That(suggestion.Message, Is.EqualTo("[Update : Package Hub] Upgraded Package Hub to v0.3.0"));
			Assert.That(suggestion.Reason, Is.Null);
		}

		[Test]
		public void GetSuggestion_UnrecognizedDependencyExplainsMissingMessage()
		{
			var files = new Dictionary<string, string> { ["manifest.json"] = "{}", ["packages-lock.json"] = "{}" };
			var plan = new PackageHubConsumerChangePlan("", files, files, Array.Empty<string>(), Array.Empty<string>(),
				Array.Empty<string>(), null, Array.Empty<(string, string, bool)>());

			var suggestion = plan.GetSuggestion(files.Keys, _ => null);
			Assert.That(suggestion.Message, Is.Null);
			Assert.That(suggestion.Reason, Does.Contain("tagged"));
		}

		[TestCase(null, false)]
		[TestCase("v0.1.0", true)]
		public void DescribeTaggedChange_RecognizesInstallAndUpgrade(string previousTag, bool upgrade)
		{
			const string id = "com.awedev.audio";
			const string url = "https://example.test/audio.git";
			const string current = "{\"dependencies\":{\"com.awedev.audio\":\"https://example.test/audio.git#v0.1.1\"}}";
			const string recorded = "{\"dependencies\":{\"com.awedev.audio\":{\"source\":\"git\"," +
				"\"version\":\"https://example.test/audio.git#v0.1.1\",\"hash\":\"e568728\"}}}";
			string baseline = previousTag == null
				? "{\"dependencies\":{}}"
				: $"{{\"dependencies\":{{\"{id}\":\"{url}#{previousTag}\"}}}}";

			var changes = PackageHubConsumerChangePlanner.DescribeTaggedChanges(
				baseline, current, "{\"dependencies\":{}}", recorded, new[] { id }, new[] { id });

			Assert.That(changes, Is.EqualTo(new[] { (id, "v0.1.1", upgrade) }));
		}

		[TestCase("v0.1.0", "v0.1.0")]
		[TestCase("v0.1.1", "v0.1.1")]
		[TestCase("v0.1.2", "v0.1.1")]
		public void DescribeTaggedChange_RejectsAmbiguousOrUnchangedTags(string previousTag, string lockedTag)
		{
			const string id = "com.awedev.audio";
			const string url = "https://example.test/audio.git";
			string before = $"{{\"dependencies\":{{\"{id}\":\"{url}#{previousTag}\"}}}}";
			string after = $"{{\"dependencies\":{{\"{id}\":\"{url}#v0.1.1\"}}}}";
			string locked = $"{{\"dependencies\":{{\"{id}\":{{\"source\":\"git\",\"version\":\"{url}#{lockedTag}\",\"hash\":\"e568728\"}}}}}}";

			Assert.That(PackageHubConsumerChangePlanner.DescribeTaggedChanges(
				before, after, "{\"dependencies\":{}}", locked, new[] { id }, new[] { id }), Is.Empty);
		}

		[Test]
		public void SuggestCommitMessage_RequiresBothReviewedFiles()
		{
			const string manifest = "Packages/manifest.json";
			const string lockFile = "Packages/packages-lock.json";
			var staged = new Dictionary<string, string> { [manifest] = "{}", [lockFile] = "{}" };
			var plan = new PackageHubConsumerChangePlan("", staged, staged, Array.Empty<string>(), new[] { "com.awedev.audio" },
				Array.Empty<string>(), null, new[] { ("com.awedev.audio", "v0.1.1", true) });

			var partial = plan.GetSuggestion(new[] { manifest }, _ => "Audio");
			Assert.That(partial.Message, Is.Null);
			Assert.That(partial.Reason, Does.Contain("Select both"));
			Assert.That(plan.GetSuggestion(new[] { manifest, lockFile }, _ => "Audio").Message,
				Is.EqualTo("[Update : Project Dependencies] Upgraded Audio to v0.1.1"));
		}

		[TestCase(1, true, true, true)]
		[TestCase(0, true, true, false)]
		[TestCase(1, false, true, false)]
		[TestCase(1, true, false, false)]
		public void DescribeTaggedChanges_RequiresAnUnambiguousUpdateForEveryDirectChange(
			int extraLockDepth, bool bothManaged, bool secondTagMatches, bool expectedSuggestion)
		{
			const string audio = "com.awedev.audio";
			const string sequence = "com.awedev.level-sequence";
			const string extra = "com.vendor.indirect";
			const string oldManifest = "{\"dependencies\":{\"com.awedev.audio\":\"https://example.test/audio.git#v0.1.0\"}}";
			const string newManifest = "{\"dependencies\":{\"com.awedev.audio\":\"https://example.test/audio.git#v0.1.1\"," +
				"\"com.awedev.level-sequence\":\"https://example.test/level.git#v0.1.3\"}}";
			string newLock = "{\"dependencies\":{\"com.awedev.audio\":{\"source\":\"git\",\"hash\":\"aaa\"," +
				"\"version\":\"https://example.test/audio.git#v0.1.1\"},\"com.awedev.level-sequence\":{\"source\":\"git\",\"hash\":\"bbb\"," +
				$"\"version\":\"https://example.test/level.git#{(secondTagMatches ? "v0.1.3" : "v0.1.2")}\"}}," +
				$"\"com.vendor.indirect\":{{\"depth\":{extraLockDepth},\"version\":\"1.0.0\"}}}}}}";
			string[] managed = bothManaged ? new[] { audio, sequence } : new[] { audio };

			var changes = PackageHubConsumerChangePlanner.DescribeTaggedChanges(oldManifest, newManifest,
				"{\"dependencies\":{}}", newLock, new[] { audio, sequence, extra }, managed);

			Assert.That(changes, Is.EqualTo(expectedSuggestion
				? new[] { (audio, "v0.1.1", true), (sequence, "v0.1.3", false) }
				: Array.Empty<(string, string, bool)>()));
		}

		[TestCase(true, true, "[Update : Project Dependencies] Upgraded Audio to v0.1.1 and upgraded Level Sequence to v0.1.3")]
		[TestCase(true, false, "[Update : Project Dependencies] Upgraded Audio to v0.1.1 and installed Level Sequence v0.1.3")]
		[TestCase(false, false, "[Add : Project Dependencies] Installed Audio v0.1.1 and installed Level Sequence v0.1.3")]
		public void SuggestCommitMessage_ListsBothPackages(bool upgradeAudio, bool upgradeSequence, string expectedMessage)
		{
			const string manifest = "Packages/manifest.json";
			const string lockFile = "Packages/packages-lock.json";
			var staged = new Dictionary<string, string> { [manifest] = "{}", [lockFile] = "{}" };
			var plan = new PackageHubConsumerChangePlan("", staged, staged, Array.Empty<string>(), Array.Empty<string>(),
				Array.Empty<string>(), null, new[] { ("audio", "v0.1.1", upgradeAudio), ("sequence", "v0.1.3", upgradeSequence) });

			Assert.That(plan.GetSuggestion(new[] { manifest, lockFile }, id => id == "audio" ? "Audio" : "Level Sequence").Message,
				Is.EqualTo(expectedMessage));
		}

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
