using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubPackageInspection
	{
		public PackageHubGitStatus GitStatus;
		public string GitFailure;
		public bool CanUseStable;
		public string StableFailure;
		public bool CanUseLocal;
		public string LocalFailure;
	}

	internal sealed class PackageHubInspectionResult
	{
		public readonly Dictionary<string, PackageHubPackageInspection> Packages =
			new Dictionary<string, PackageHubPackageInspection>(StringComparer.Ordinal);

		public PackageHubConsumerChangePlan ConsumerPlan;
		public string ConsumerFailure;
	}

	internal static class PackageHubInspectionService
	{
		public static Task<PackageHubInspectionResult> InspectAsync(PackageHubSettingsData settings)
		{
			_ = PackageHubConsumerProject.ProjectRoot;
			PackageHubPackageDefinition[] packages = PackageHubCatalog.GetPackages(settings).ToArray();
			Dictionary<string, PackageHubRepositorySetting> repositories = settings.Repositories
				.Where(repository => !string.IsNullOrWhiteSpace(repository.PackageId))
				.ToDictionary(
					repository => repository.PackageId,
					repository => new PackageHubRepositorySetting
					{
						PackageId = repository.PackageId,
						LocalPath = repository.LocalPath,
						InstallTag = repository.InstallTag,
						ReleaseVersion = repository.ReleaseVersion
					},
					StringComparer.Ordinal);

			return Task.Run(() => Inspect(packages, repositories));
		}

		private static PackageHubInspectionResult Inspect(
			IReadOnlyList<PackageHubPackageDefinition> packages,
			IReadOnlyDictionary<string, PackageHubRepositorySetting> repositories)
		{
			PackageHubInspectionResult result = new PackageHubInspectionResult();
			TryBuildConsumerChangePlan(packages, out result.ConsumerPlan, out result.ConsumerFailure);
			foreach (PackageHubPackageDefinition package in packages)
			{
				repositories.TryGetValue(package.Id, out PackageHubRepositorySetting repository);
				string localPath = repository?.LocalPath;
				string installTag = string.IsNullOrWhiteSpace(repository?.InstallTag)
					? package.InstallTag
					: repository.InstallTag;
				PackageHubPackageInspection inspection = new PackageHubPackageInspection();
				if (!string.IsNullOrWhiteSpace(localPath))
				{
					if (PackageHubGitClient.TryGetStatus(localPath, out PackageHubGitStatus gitStatus, out string gitFailure))
					{
						inspection.GitStatus = gitStatus;
					}
					else
					{
						inspection.GitFailure = gitFailure;
					}
				}

				inspection.CanUseStable = PackageHubOperationCoordinator.TryValidateUseStable(
					package,
					installTag,
					out inspection.StableFailure);
				inspection.CanUseLocal = PackageHubOperationCoordinator.TryValidateUseLocal(
					package,
					localPath,
					out inspection.LocalFailure);
				result.Packages[package.Id] = inspection;
			}

			return result;
		}

		private static bool TryBuildConsumerChangePlan(
			IReadOnlyList<PackageHubPackageDefinition> packages,
			out PackageHubConsumerChangePlan plan,
			out string failureReason)
		{
			plan = null;
			List<string> ignoredIds = new List<string>();
			if (PackageHubConsumerProject.TryGetDependencyIdentifier(
				"com.awedev.package-hub",
				out string hubIdentifier,
				out _) &&
				hubIdentifier != null &&
				hubIdentifier.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
			{
				ignoredIds.Add("com.awedev.package-hub");
			}

			if (!PackageHubConsumerStateStore.TryGetManagedLocalIds(
				out IReadOnlyList<string> managedLocalIds,
				out failureReason))
			{
				return false;
			}

			ignoredIds.AddRange(managedLocalIds);
			return PackageHubConsumerChangePlanner.TryBuild(
				ignoredIds,
				packages.Select(package => package.Id),
				out plan,
				out failureReason);
		}
	}
}
