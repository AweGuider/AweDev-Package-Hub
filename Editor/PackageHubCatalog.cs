using System;
using System.Collections.Generic;
using System.Linq;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubCatalog
	{
		private static readonly PackageHubPackageDefinition[] BuiltInPackages =
		{
			new PackageHubPackageDefinition
			{
				Id = "com.awedev.audio",
				DisplayName = "AweDev Audio",
				GitUrl = "https://github.com/AweGuider/AweDev-Audio.git",
				DevelopmentBranch = "dev",
				ReleaseBranch = "main",
				InstallTag = "v0.1.0",
				SupportedUnityVersions = new[] { "2022.3", "6000" },
				IsBuiltIn = true
			},
			new PackageHubPackageDefinition
			{
				Id = "com.awedev.level-sequence",
				DisplayName = "AweDev Level Sequence",
				GitUrl = "https://github.com/AweGuider/AweDev-Level-Sequence.git",
				DevelopmentBranch = "dev",
				ReleaseBranch = "main",
				InstallTag = "v0.1.3",
				SupportedUnityVersions = new[] { "2022.3", "6000" },
				IsBuiltIn = true
			}
		};

		public static IReadOnlyList<PackageHubPackageDefinition> GetPackages(PackageHubSettingsData settings)
		{
			List<PackageHubPackageDefinition> packages = new List<PackageHubPackageDefinition>(BuiltInPackages);
			HashSet<string> ids = new HashSet<string>(BuiltInPackages.Select(package => package.Id), StringComparer.Ordinal);

			foreach (PackageHubPackageDefinition customPackage in settings.CustomPackages)
			{
				if (!TryValidateCustomPackage(customPackage, ids, out _))
				{
					continue;
				}

				customPackage.IsBuiltIn = false;
				packages.Add(customPackage);
				ids.Add(customPackage.Id);
			}

			return packages;
		}

		public static bool TryValidateCustomPackage(
			PackageHubPackageDefinition package,
			ISet<string> existingIds,
			out string failureReason)
		{
			if (package == null)
			{
				failureReason = "Package entry is missing.";
				return false;
			}

			if (string.IsNullOrWhiteSpace(package.Id) || !package.Id.Contains("."))
			{
				failureReason = "Package ID must be a reverse-domain identifier such as 'com.example.tool'.";
				return false;
			}

			if (existingIds.Contains(package.Id))
			{
				failureReason = $"Package ID '{package.Id}' already exists.";
				return false;
			}

			if (!Uri.TryCreate(package.GitUrl, UriKind.Absolute, out Uri gitUri) ||
				(gitUri.Scheme != Uri.UriSchemeHttps && gitUri.Scheme != Uri.UriSchemeHttp && gitUri.Scheme != "ssh"))
			{
				failureReason = "Git URL must be an absolute HTTP, HTTPS, or SSH URL.";
				return false;
			}

			if (string.IsNullOrWhiteSpace(package.DisplayName))
			{
				failureReason = "Display name is required.";
				return false;
			}

			failureReason = null;
			return true;
		}
	}
}
