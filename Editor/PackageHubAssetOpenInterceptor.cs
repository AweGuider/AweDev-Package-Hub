using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditorInternal;
using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	[InitializeOnLoad]
	internal static class PackageHubAssetOpenInterceptor
	{
		private const string PendingPackageIdKey = "AweDev.PackageHub.PendingOpen.PackageId";
		private const string PendingRelativePathKey = "AweDev.PackageHub.PendingOpen.RelativePath";
		private const string PendingLocalPathKey = "AweDev.PackageHub.PendingOpen.LocalPath";
		private const string PendingLineKey = "AweDev.PackageHub.PendingOpen.Line";

		static PackageHubAssetOpenInterceptor()
		{
			EditorApplication.update += TryCompletePendingOpen;
		}

		[OnOpenAsset(0)]
		private static bool HandleOpenAsset(int instanceId, int line)
		{
			string assetPath = AssetDatabase.GetAssetPath(instanceId);
			if (string.IsNullOrWhiteSpace(assetPath) || !assetPath.StartsWith("Packages/", StringComparison.Ordinal))
			{
				return false;
			}

			if (!PackageHubSettingsStore.TryLoad(out PackageHubSettingsData settings, out _))
			{
				return false;
			}

			IReadOnlyList<PackageHubPackageDefinition> packages = PackageHubCatalog.GetPackages(settings);
			PackageHubPackageDefinition package = packages.FirstOrDefault(candidate =>
				assetPath.StartsWith($"Packages/{candidate.Id}/", StringComparison.Ordinal));
			if (package == null)
			{
				return false;
			}

			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package.Id);
			if (state.Mode != PackageHubMode.Stable)
			{
				return false;
			}

			PackageHubRepositorySetting repositorySetting = settings.Repositories.Find(item => item.PackageId == package.Id);
			int choice = EditorUtility.DisplayDialogComplex(
				$"{package.DisplayName} is Stable",
				$"{package.DisplayName} is using stable version {state.Version}.\n\nSwitch to Local Development before editing this package.",
				"Switch And Open",
				"Cancel",
				"Open Read-Only");
			if (choice == 2)
			{
				return false;
			}

			if (choice != 0)
			{
				return true;
			}

			if (repositorySetting == null || string.IsNullOrWhiteSpace(repositorySetting.LocalPath))
			{
				EditorUtility.DisplayDialog(
					"Package Hub",
					$"Configure a local repository for '{package.Id}' in the Package Hub before switching.",
					"OK");
				PackageHubWindow.Open();
				return true;
			}

			string relativePath = assetPath.Substring($"Packages/{package.Id}/".Length);
			if (!PackageHubOperationCoordinator.TryUseLocal(package, repositorySetting.LocalPath, out string failureReason))
			{
				EditorUtility.DisplayDialog("Package Hub", failureReason, "OK");
				return true;
			}

			SessionState.SetString(PendingPackageIdKey, package.Id);
			SessionState.SetString(PendingRelativePathKey, relativePath);
			SessionState.SetString(PendingLocalPathKey, repositorySetting.LocalPath);
			SessionState.SetInt(PendingLineKey, Math.Max(1, line));
			return true;
		}

		private static void TryCompletePendingOpen()
		{
			string packageId = SessionState.GetString(PendingPackageIdKey, string.Empty);
			if (string.IsNullOrWhiteSpace(packageId) || PackageHubOperationCoordinator.IsBusy)
			{
				return;
			}

			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(packageId);
			if (state.Mode != PackageHubMode.LocalDevelopment)
			{
				ClearPendingOpen();
				return;
			}

			string localRepositoryPath = SessionState.GetString(PendingLocalPathKey, string.Empty);
			string relativePath = SessionState.GetString(PendingRelativePathKey, string.Empty);
			string fullPath = Path.GetFullPath(Path.Combine(localRepositoryPath, relativePath));
			string repositoryPrefix = Path.GetFullPath(localRepositoryPath)
				.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			if (!fullPath.StartsWith(repositoryPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
			{
				EditorUtility.DisplayDialog(
					"Package Hub",
					$"Local source file is unavailable after switching: '{fullPath}'.",
					"OK");
				ClearPendingOpen();
				return;
			}

			int line = SessionState.GetInt(PendingLineKey, 1);
			ClearPendingOpen();
			InternalEditorUtility.OpenFileAtLineExternal(fullPath, line, 0);
		}

		private static void ClearPendingOpen()
		{
			SessionState.EraseString(PendingPackageIdKey);
			SessionState.EraseString(PendingRelativePathKey);
			SessionState.EraseString(PendingLocalPathKey);
			SessionState.EraseInt(PendingLineKey);
		}
	}
}
