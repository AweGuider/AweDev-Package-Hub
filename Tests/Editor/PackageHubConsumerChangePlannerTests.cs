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
	}
}
