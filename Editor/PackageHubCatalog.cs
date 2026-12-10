using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubCatalog
	{
		private static readonly Regex PackageIdPattern = new Regex(@"\A[a-z0-9][a-z0-9_-]*(?:\.[a-z0-9][a-z0-9_-]*)+\z",
			RegexOptions.CultureInvariant);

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

		internal static bool TrySaveCustomPackage(PackageHubPackageDefinition candidate, bool edit, out string failure)
		{
			if (!PackageHubSettingsStore.TryLoad(out PackageHubSettingsData settings, out failure))
			{
				return false;
			}

			int existingIndex = settings.CustomPackages.FindIndex(item => item?.Id == candidate.Id);
			if (edit && existingIndex < 0)
			{
				failure = $"Custom package '{candidate.Id}' was removed. Reopen the catalog.";
				return false;
			}

			HashSet<string> ids = new HashSet<string>(BuiltInPackages.Select(item => item.Id), StringComparer.Ordinal);
			for (int index = 0; index < settings.CustomPackages.Count; index++)
			{
				PackageHubPackageDefinition item = settings.CustomPackages[index];
				if (item != null && (!edit || index != existingIndex))
				{
					ids.Add(item.Id);
				}
			}

			if (!TryValidateCustomPackage(candidate, ids, out failure) ||
				!PackageHubConsumerProject.TryValidateInstallTag(candidate.InstallTag, out failure))
			{
				return false;
			}

			candidate.IsBuiltIn = false;
			if (edit)
			{
				PackageHubPackageDefinition existing = settings.CustomPackages[existingIndex];
				if (existing.GitUrl != candidate.GitUrl && !CanChangeRegistration(existing, out failure))
				{
					return false;
				}

				settings.CustomPackages[existingIndex] = candidate;
			}
			else
			{
				settings.CustomPackages.Add(candidate);
			}

			PackageHubSettingsStore.GetOrCreateRepositorySetting(settings, candidate.Id).InstallTag = candidate.InstallTag;
			return PackageHubSettingsStore.TrySave(settings, out failure);
		}

		internal static bool TryRemoveCustomPackage(string id, out string failure)
		{
			if (!PackageHubSettingsStore.TryLoad(out PackageHubSettingsData settings, out failure))
			{
				return false;
			}

			PackageHubPackageDefinition entry = settings.CustomPackages.FirstOrDefault(item => item?.Id == id);
			if (entry == null || BuiltInPackages.Any(item => item.Id == id))
			{
				failure = $"Custom package '{id}' is unavailable.";
				return false;
			}

			if (!CanChangeRegistration(entry, out failure))
			{
				return false;
			}

			settings.CustomPackages.Remove(entry);
			return PackageHubSettingsStore.TrySave(settings, out failure);
		}

		private static bool CanChangeRegistration(PackageHubPackageDefinition package, out string failure)
		{
			if (!PackageHubReleaseStateStore.TryLoad(package.Id, null, package.SupportedUnityVersions ?? Array.Empty<string>(), out var state, out failure))
			{
				return false;
			}

			if (state.Execution?.IsActive == true)
			{
				failure = $"Finish the active release for '{package.Id}' before changing its repository registration.";
				return false;
			}

			return true;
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

			if (string.IsNullOrEmpty(package.Id) || !PackageIdPattern.IsMatch(package.Id) || package.Id == "com.awedev.package-hub")
			{
				failureReason = "Enter a package ID other than the Hub itself, such as 'com.example.tool'.";
				return false;
			}

			if (existingIds.Contains(package.Id))
			{
				failureReason = $"Package ID '{package.Id}' already exists.";
				return false;
			}

			if (!Uri.TryCreate(package.GitUrl, UriKind.Absolute, out Uri gitUri) ||
				(gitUri.Scheme != Uri.UriSchemeHttps && gitUri.Scheme != Uri.UriSchemeHttp && gitUri.Scheme != "ssh") ||
				string.IsNullOrEmpty(gitUri.Host) || !string.IsNullOrEmpty(gitUri.Fragment) || !string.IsNullOrEmpty(gitUri.Query) ||
				(gitUri.Scheme != "ssh" && !string.IsNullOrEmpty(gitUri.UserInfo)) || gitUri.UserInfo.Contains(":"))
			{
				failureReason = "Enter a repository HTTP, HTTPS, or SSH URL without credentials, a query, or a revision.";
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
