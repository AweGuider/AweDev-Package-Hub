using NUnit.Framework;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor.Tests
{
	internal sealed class PackageHubReleaseVersionTests
	{
		[Test]
		public void ReleaseSuggestion_UsesPreparedTagAndPackageName()
		{
			var suggestion = PackageHubReviewView.SuggestPackageChanges("AweDev Level Sequence",
				new[] { "README.md", "package.json", "CHANGELOG.md" }, "v0.2.0");
			Assert.That(suggestion.Message, Is.EqualTo("[Update : Level Sequence] Prepared v0.2.0"));
			Assert.That(suggestion.Reason, Is.Null);
		}

		[Test]
		public void PackageSuggestion_RecognizesDocumentationOnly()
		{
			var suggestion = PackageHubReviewView.SuggestPackageChanges("Example", new[] { "README.md", "Documentation~/image.png" });
			Assert.That(suggestion.Message, Is.EqualTo("[Update : Example] Updated package documentation"));
			Assert.That(suggestion.Reason, Is.Null);
		}

		[TestCase("README.md", "v0.2.0", "package.json")]
		[TestCase("Editor/Example.cs", null, "documentation")]
		[TestCase(null, null, "Select files")]
		public void PackageSuggestion_ExplainsMissingMessage(string file, string tag, string expected)
		{
			string[] files = file == null ? System.Array.Empty<string>() : new[] { file };
			var suggestion = PackageHubReviewView.SuggestPackageChanges("Example", files, tag);
			Assert.That(suggestion.Message, Is.Null);
			Assert.That(suggestion.Reason, Does.Contain(expected));
		}

		[Test]
		public void Review_KeepsSuggestionSectionVisibleOnRepositoryError()
		{
			var view = new PackageHubReviewView("", "Review", null, () => { }, _ => { }, initialMessage: "My draft");
			var row = view.Q(className: "package-hub-review-suggestion-row");
			Assert.That(row.style.display.value, Is.EqualTo(DisplayStyle.Flex));
			var reason = row.Q<Label>(className: "package-hub-review-suggestion");
			Assert.That(reason.text, Does.Contain("repository"));
			Assert.That(reason.style.display.value, Is.EqualTo(DisplayStyle.Flex));
			Assert.That(view.CommitMessage, Is.EqualTo("My draft"));
		}

		[TestCase("README.md")]
		[TestCase("CHANGELOG.md")]
		[TestCase("Documentation~/level-sequence.md")]
		[TestCase("Documentation~/images/Group preview.png")]
		public void ReleaseReviewAndValidation_AllowDocumentation(string path)
		{
			Assert.That(PackageHubGitClient.IsReleasePath(path), Is.True);
			Assert.That(PackageHubGitClient.AreReleaseChangesAllowed(new[] { "package.json", path }), Is.True);
		}

		[TestCase("Editor/README.md")]
		[TestCase("README.md.meta")]
		[TestCase("Documentation~Other/guide.md")]
		[TestCase("Documentation~/../Runtime/Level.cs")]
		[TestCase("Runtime/Level.cs")]
		public void ReleaseReviewAndValidation_RejectUnrelatedFiles(string path)
		{
			Assert.That(PackageHubGitClient.IsReleasePath(path), Is.False);
			Assert.That(PackageHubGitClient.AreReleaseChangesAllowed(new[] { "package.json", "README.md", path }), Is.False);
		}

		[Test]
		public void ReleaseValidation_RequiresPackageManifest()
		{
			Assert.That(PackageHubGitClient.AreReleaseChangesAllowed(new[] { "README.md", "CHANGELOG.md" }), Is.False);
			Assert.That(PackageHubGitClient.AreReleaseChangesAllowed(new[] { "package.json" }), Is.True);
		}

		[TestCase("0.1.0", PackageHubVersionIncrement.Patch, "0.1.1")]
		[TestCase("0.1.9", PackageHubVersionIncrement.Minor, "0.2.0")]
		[TestCase("1.9.9", PackageHubVersionIncrement.Major, "2.0.0")]
		[TestCase("1.2.3-beta.1", PackageHubVersionIncrement.Patch, "1.2.4")]
		public void TryIncrement_ValidVersionReturnsRequestedIncrement(
			string currentVersion,
			PackageHubVersionIncrement increment,
			string expectedVersion)
		{
			bool succeeded = PackageHubReleaseVersion.TryIncrement(
				currentVersion,
				increment,
				out string nextVersion,
				out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(nextVersion, Is.EqualTo(expectedVersion));
		}

		[TestCase("v1.2.3", "1.2.3")]
		[TestCase("1.2.3-beta.1+build.5", "1.2.3-beta.1+build.5")]
		public void TryNormalize_SemanticVersionReturnsNormalizedValue(string value, string expectedVersion)
		{
			bool succeeded = PackageHubReleaseVersion.TryNormalize(value, out string version, out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(version, Is.EqualTo(expectedVersion));
		}

		[TestCase("")]
		[TestCase("1.2")]
		[TestCase("01.2.3")]
		[TestCase("vv1.2.3")]
		[TestCase("next")]
		public void TryNormalize_InvalidVersionReturnsReason(string value)
		{
			bool succeeded = PackageHubReleaseVersion.TryNormalize(value, out _, out string failureReason);

			Assert.That(succeeded, Is.False);
			Assert.That(failureReason, Is.Not.Empty);
		}

		[TestCase("1.2.3", "1.2.4", true)]
		[TestCase("1.2.3", "1.3.0-beta.1", true)]
		[TestCase("1.2.3-beta.1", "1.2.3", true)]
		[TestCase("1.2.3", "1.2.3-beta.1", false)]
		[TestCase("2.0.0", "1.9.9", false)]
		public void TryIsNewerThan_ValidVersionsReturnsSemanticOrder(
			string currentVersion,
			string requestedVersion,
			bool expectedIsNewer)
		{
			bool succeeded = PackageHubReleaseVersion.TryIsNewerThan(
				currentVersion,
				requestedVersion,
				out bool isNewer,
				out string failureReason);

			Assert.That(succeeded, Is.True, failureReason);
			Assert.That(isNewer, Is.EqualTo(expectedIsNewer));
		}
	}
}
