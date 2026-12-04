using NUnit.Framework;

namespace AweDev.PackageHub.Editor.Tests
{
	internal sealed class PackageHubActionPolicyTests
	{
		[Test]
		public void Resolve_EmbeddedCopyWithValidRepositoryOffersConversion()
		{
			PackageHubActionDecision decision = PackageHubActionPolicy.Resolve(
				new PackageHubPackageState { Mode = PackageHubMode.EmbeddedCopy },
				null,
				false,
				true);

			Assert.That(decision.Action, Is.EqualTo(PackageHubPrimaryAction.ConvertEmbedded));
			Assert.That(decision.Label, Is.EqualTo("Review Conversion"));
		}

		[Test]
		public void Resolve_StableHasNoPrimaryAction()
		{
			PackageHubActionDecision decision = PackageHubActionPolicy.Resolve(
				new PackageHubPackageState { Mode = PackageHubMode.Stable },
				null,
				true,
				true);

			Assert.That(decision.Action, Is.EqualTo(PackageHubPrimaryAction.None));
		}

		[Test]
		public void Resolve_DirtyLocalDevelopmentOffersReview()
		{
			PackageHubGitStatus gitStatus = new PackageHubGitStatus();
			gitStatus.Files.Add(new PackageHubGitFile { Path = "Editor/Changed.cs" });

			PackageHubActionDecision decision = PackageHubActionPolicy.Resolve(
				new PackageHubPackageState { Mode = PackageHubMode.LocalDevelopment },
				gitStatus,
				true,
				true);

			Assert.That(decision.Action, Is.EqualTo(PackageHubPrimaryAction.ReviewChanges));
		}
	}
}
