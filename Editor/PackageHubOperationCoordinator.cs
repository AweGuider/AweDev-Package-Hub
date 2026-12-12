using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using UnityEditor;
using UnityEditor.PackageManager;
using UnityEditor.PackageManager.Requests;
using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	[InitializeOnLoad]
	internal static class PackageHubOperationCoordinator
	{
		private const string OperationStateRelativePath = "Library/AweDev/PackageHub/operation.json";
		private static AddRequest _addRequest;
		private static ListRequest _recoveryRequest;
		private static PackageHubOperationState _operation;

		public static event Action StateChanged;

		public static bool IsBusy => _addRequest != null || _recoveryRequest != null || PackageHubReleaseWorkflow.IsPublishing;
		public static string LastMessage { get; private set; }

		static PackageHubOperationCoordinator()
		{
			EditorApplication.update += Update;
			TryBeginRecovery();
		}

		public static PackageHubPackageState GetPackageState(string packageId)
		{
			return GetPackageState(packageId, null);
		}

		public static PackageHubPackageState GetPackageState(PackageHubPackageDefinition package)
		{
			return GetPackageState(package.Id, package.GitUrl);
		}

		private static PackageHubPackageState GetPackageState(string packageId, string expectedGitUrl)
		{
			if (_operation != null && _operation.PackageId == packageId && IsBusy)
			{
				return new PackageHubPackageState
				{
					Mode = PackageHubMode.Resolving,
					Message = $"Switching to {_operation.ExpectedMode}."
				};
			}

			UnityEditor.PackageManager.PackageInfo package = UnityEditor.PackageManager.PackageInfo
				.GetAllRegisteredPackages()
				.FirstOrDefault(candidate => candidate.name == packageId);
			if (package == null)
			{
				return new PackageHubPackageState
				{
					Mode = PackageHubMode.NotInstalled,
					Message = "Not installed."
				};
			}

			if (!PackageHubConsumerProject.TryGetDependencyIdentifier(
				packageId,
				out string dependencyIdentifier,
				out string manifestFailure))
			{
				return new PackageHubPackageState
				{
					Mode = PackageHubMode.Unavailable,
					Source = package.source,
					Version = package.version,
					ResolvedPath = package.resolvedPath,
					Message = manifestFailure
				};
			}

			PackageHubMode mode;
			string message;
			switch (package.source)
			{
				case PackageSource.Git:
					bool isTaggedGitDependency = PackageHubConsumerProject.TryParseTaggedGitDependency(
						dependencyIdentifier,
						out string dependencyGitUrl,
						out string installTag);
					bool matchesCatalog = string.IsNullOrWhiteSpace(expectedGitUrl) ||
						string.Equals(
							NormalizeGitUrl(dependencyGitUrl),
							NormalizeGitUrl(expectedGitUrl),
							StringComparison.OrdinalIgnoreCase);
					mode = isTaggedGitDependency && matchesCatalog
						? PackageHubMode.Stable
						: PackageHubMode.AttentionRequired;
					message = mode == PackageHubMode.Stable
						? $"Installed from Git tag {installTag}."
						: "Git dependency must use this package's repository with an explicit semantic version tag.";
					break;
				case PackageSource.Local:
					mode = PackageHubMode.LocalDevelopment;
					message = "Using the configured local development repository.";
					break;
				case PackageSource.Embedded:
					mode = PackageHubMode.EmbeddedCopy;
					message = "This package is copied into the project and is not connected to its shared repository.";
					break;
				default:
					mode = PackageHubMode.AttentionRequired;
					message = $"Package source '{package.source}' is not managed by Package Hub.";
					break;
			}

			return new PackageHubPackageState
			{
				Mode = mode,
				Source = package.source,
				Version = package.version,
				DependencyIdentifier = dependencyIdentifier,
				ResolvedPath = package.resolvedPath,
				Message = message
			};
		}

		public static bool TryUseLocal(
			PackageHubPackageDefinition package,
			string localRepositoryPath,
			out string failureReason)
		{
			if (!TryValidateUseLocal(package, localRepositoryPath, out failureReason))
			{
				return false;
			}

			if (!PackageHubConsumerProject.TryGetDependencyIdentifier(
				package.Id,
				out string previousIdentifier,
				out failureReason))
			{
				return false;
			}

			string identifier = $"file:{Path.GetFullPath(localRepositoryPath).Replace('\\', '/')}";
			return TryStartAdd(
				package.Id,
				identifier,
				PackageHubMode.LocalDevelopment,
				previousIdentifier,
				out failureReason);
		}

		public static bool TryUseStable(
			PackageHubPackageDefinition package,
			string tag,
			out string failureReason)
		{
			return TryUseStable(package, tag, null, out failureReason);
		}

		internal static bool TryUseStable(
			PackageHubPackageDefinition package, string tag, string expectedRevision, out string failureReason)
		{
			if (!TryValidateUseStable(package, tag, out failureReason))
			{
				return false;
			}

			return TryStartAdd(
				package.Id,
				$"{package.GitUrl}#{tag}",
				PackageHubMode.Stable,
				null,
				out failureReason,
				expectedRevision);
		}

		public static bool TryValidateUseLocal(
			PackageHubPackageDefinition package,
			string localRepositoryPath,
			out string failureReason)
		{
			if (IsBusy)
			{
				failureReason = "[Package Hub] Another Package Manager operation is active.";
				return false;
			}

			if (!TryValidateLocalPackage(package, localRepositoryPath, out failureReason))
			{
				return false;
			}

			if (!TryGetBaseIgnoredConsumerIds(out List<string> ignoredIds, out failureReason))
			{
				return false;
			}

			return TryValidateConsumerDependencyFiles(ignoredIds, out failureReason);
		}

		public static bool TryValidateUseStable(
			PackageHubPackageDefinition package,
			string installTag,
			out string failureReason)
		{
			if (IsBusy)
			{
				failureReason = "[Package Hub] Another Package Manager operation is active.";
				return false;
			}

			if (!PackageHubConsumerProject.TryValidateInstallTag(installTag, out failureReason))
			{
				return false;
			}

			if (string.IsNullOrWhiteSpace(package.GitUrl))
			{
				failureReason = $"[Package Hub] Git URL is missing for '{package.Id}'.";
				return false;
			}

			if (!TryGetBaseIgnoredConsumerIds(out List<string> ignoredIds, out failureReason))
			{
				return false;
			}

			if (!PackageHubConsumerStateStore.TryGetManagedLocal(
				package.Id,
				out PackageHubManagedLocalDependency managedLocal,
				out failureReason))
			{
				return false;
			}

			if (managedLocal != null &&
				PackageHubConsumerProject.TryGetDependencyIdentifier(package.Id, out string currentIdentifier, out _) &&
				string.Equals(currentIdentifier, managedLocal.LocalIdentifier, StringComparison.OrdinalIgnoreCase))
			{
				ignoredIds.Add(package.Id);
			}

			return TryValidateConsumerDependencyFiles(ignoredIds, out failureReason);
		}

		private static bool TryStartAdd(
			string packageId,
			string identifier,
			PackageHubMode expectedMode,
			string previousIdentifier,
			out string failureReason,
			string expectedRevision = null)
		{
			try
			{
				_operation = new PackageHubOperationState
				{
					Version = 1,
					PackageId = packageId,
					Identifier = identifier,
					PreviousIdentifier = previousIdentifier,
					ExpectedMode = expectedMode.ToString(),
					ExpectedRevision = expectedRevision,
					StartedUtc = DateTime.UtcNow.ToString("O")
				};
				SaveOperation();
				_addRequest = Client.Add(identifier);
				LastMessage = $"Resolving '{packageId}' as {expectedMode}.";
				PackageHubOperationLog.Append("package switch started", packageId, 0, $"Target mode: {expectedMode}.");
				StateChanged?.Invoke();
				failureReason = null;
				return true;
			}
			catch (Exception exception)
			{
				ClearOperation();
				failureReason = $"[Package Hub] Could not start Package Manager operation for '{packageId}': {exception.Message}";
				return false;
			}
		}

		private static void Update()
		{
			if (_addRequest != null && _addRequest.IsCompleted)
			{
				if (_addRequest.Status == StatusCode.Success && MatchesExpectedRevision(_operation, _addRequest.Result))
				{
					LastMessage = $"Resolved '{_operation.PackageId}' as {_operation.ExpectedMode}.";
					UpdateManagedConsumerState(_operation);
					PackageHubOperationLog.Append("package switch completed", _operation.PackageId, 0, LastMessage);
				}
				else
				{
					LastMessage = $"[Package Hub] Package Manager failed for '{_operation.PackageId}': {_addRequest.Error?.message ?? "The result did not match the requested Git revision."}";
					PackageHubOperationLog.Append("package switch failed", _operation.PackageId, 1, LastMessage);
				}

				_addRequest = null;
				ClearOperation();
				StateChanged?.Invoke();
			}

			if (_recoveryRequest != null && _recoveryRequest.IsCompleted)
			{
				ListRequest completedRequest = _recoveryRequest;
				_recoveryRequest = null;
				if (completedRequest.Status == StatusCode.Success)
				{
					PackageHubPackageState state = GetPackageState(_operation.PackageId);
					bool recovered = state.Mode.ToString() == _operation.ExpectedMode && MatchesExpectedRevision(
						_operation, completedRequest.Result.FirstOrDefault(package => package.name == _operation.PackageId));
					LastMessage = recovered
						? $"Recovered completed operation for '{_operation.PackageId}'."
						: $"[Package Hub] Interrupted operation for '{_operation.PackageId}' requires attention. Current mode: {state.Mode}.";
					if (recovered)
					{
						UpdateManagedConsumerState(_operation);
					}
				}
				else
				{
					LastMessage = $"[Package Hub] Could not recover the interrupted Package Manager operation: {completedRequest.Error?.message}";
				}

				ClearOperation();
				StateChanged?.Invoke();
			}
		}

		private static bool MatchesExpectedRevision(PackageHubOperationState operation, UnityEditor.PackageManager.PackageInfo resolved)
		{
			return string.IsNullOrEmpty(operation.ExpectedRevision) ||
				MatchesResolvedGitRevision(resolved, operation.PackageId, operation.Identifier, operation.ExpectedRevision);
		}

		internal static bool MatchesResolvedGitRevision(
			UnityEditor.PackageManager.PackageInfo resolved,
			string packageId,
			string identifier,
			string revision)
		{
			if (resolved?.source != PackageSource.Git || resolved.name != packageId || string.IsNullOrEmpty(revision) ||
				!PackageHubConsumerProject.TryGetDependencyIdentifier(packageId, out string installedIdentifier, out _) ||
				installedIdentifier != identifier)
			{
				return false;
			}

			string reportedRevision = resolved.git?.hash;
			// Unity 2022.3 can omit the Git hash when it restores registered packages from cache.
			bool matchesRegistration = string.IsNullOrEmpty(reportedRevision)
				? resolved.packageId == $"{packageId}@{identifier}"
				: reportedRevision == revision;
			return matchesRegistration && PackageHubConsumerChangePlanner.MatchesGitLock(packageId, identifier, revision);
		}

		private static bool TryValidateLocalPackage(
			PackageHubPackageDefinition package,
			string localRepositoryPath,
			out string failureReason)
		{
			if (string.IsNullOrWhiteSpace(localRepositoryPath) || !Directory.Exists(localRepositoryPath))
			{
				failureReason = $"[Package Hub] Local repository is unavailable: '{localRepositoryPath}'.";
				return false;
			}

			if (!PackageHubGitClient.TryGetRepositoryRoot(localRepositoryPath, out _, out failureReason))
			{
				return false;
			}

			string manifestPath = Path.Combine(localRepositoryPath, "package.json");
			if (!File.Exists(manifestPath))
			{
				failureReason = $"[Package Hub] Package manifest is missing: '{manifestPath}'.";
				return false;
			}

			try
			{
				PackageManifestData manifest = JsonUtility.FromJson<PackageManifestData>(File.ReadAllText(manifestPath));
				if (manifest == null || manifest.Name != package.Id)
				{
					failureReason = $"[Package Hub] Manifest ID does not match '{package.Id}' in '{manifestPath}'.";
					return false;
				}
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not read package manifest '{manifestPath}': {exception.Message}";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool TryValidateConsumerDependencyFiles(
			IEnumerable<string> ignoredPackageIds,
			out string failureReason)
		{
			if (!PackageHubConsumerChangePlanner.TryBuild(
				ignoredPackageIds,
				out PackageHubConsumerChangePlan plan,
				out failureReason))
			{
				return false;
			}

			if (!string.IsNullOrWhiteSpace(plan.CommitBlockReason))
			{
				failureReason = $"[Package Hub] {plan.CommitBlockReason}";
				return false;
			}

			if (plan.ChangedPaths.Count > 0)
			{
				failureReason = "[Package Hub] Consumer dependency files contain unrelated changes. Review or commit them before switching package modes.";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool TryGetBaseIgnoredConsumerIds(
			out List<string> ignoredIds,
			out string failureReason)
		{
			ignoredIds = new List<string>();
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
			failureReason = null;
			return true;
		}

		private static void UpdateManagedConsumerState(PackageHubOperationState operation)
		{
			bool saved;
			string failureReason;
			if (operation.ExpectedMode == PackageHubMode.LocalDevelopment.ToString())
			{
				saved = PackageHubConsumerStateStore.TryRecordLocal(
					operation.PackageId,
					operation.PreviousIdentifier,
					operation.Identifier,
					out failureReason);
			}
			else if (operation.ExpectedMode == PackageHubMode.Stable.ToString())
			{
				saved = PackageHubConsumerStateStore.TryRemove(operation.PackageId, out failureReason);
			}
			else
			{
				return;
			}

			if (!saved)
			{
				LastMessage = failureReason;
				PackageHubOperationLog.Append("consumer state update failed", operation.PackageId, 1, failureReason);
			}
		}

		private static void TryBeginRecovery()
		{
			string operationPath = GetOperationPath();
			if (!File.Exists(operationPath))
			{
				return;
			}

			try
			{
				_operation = JsonUtility.FromJson<PackageHubOperationState>(File.ReadAllText(operationPath));
				if (_operation == null || string.IsNullOrWhiteSpace(_operation.PackageId))
				{
					ClearOperation();
					return;
				}

				_recoveryRequest = Client.List(true);
				LastMessage = $"Recovering interrupted operation for '{_operation.PackageId}'.";
			}
			catch (Exception exception)
			{
				LastMessage = $"[Package Hub] Could not read operation state '{operationPath}': {exception.Message}";
				ClearOperation();
			}
		}

		private static void SaveOperation()
		{
			string operationPath = GetOperationPath();
			string directory = Path.GetDirectoryName(operationPath);
			if (string.IsNullOrWhiteSpace(directory))
			{
				throw new InvalidOperationException($"Operation directory is invalid for '{operationPath}'.");
			}

			Directory.CreateDirectory(directory);
			PackageHubReleaseStateStore.WriteAtomically(operationPath, JsonUtility.ToJson(_operation, true));
		}

		private static void ClearOperation()
		{
			string operationPath = GetOperationPath();
			if (File.Exists(operationPath))
			{
				File.Delete(operationPath);
			}

			_operation = null;
		}

		private static string GetOperationPath()
		{
			string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
			return Path.GetFullPath(Path.Combine(projectRoot, OperationStateRelativePath));
		}

		private static string NormalizeGitUrl(string gitUrl)
		{
			if (string.IsNullOrWhiteSpace(gitUrl))
			{
				return string.Empty;
			}

			string normalized = gitUrl.Trim().TrimEnd('/');
			return normalized.EndsWith(".git", StringComparison.OrdinalIgnoreCase)
				? normalized.Substring(0, normalized.Length - 4)
				: normalized;
		}

		[Serializable]
		private sealed class PackageManifestData
		{
			[SerializeField] private string name;

			public string Name => name;
		}

		[Serializable]
		private sealed class PackageHubOperationState
		{
			public int Version;
			public string PackageId;
			public string Identifier;
			public string PreviousIdentifier;
			public string ExpectedMode;
			public string ExpectedRevision;
			public string StartedUtc;
		}
	}
}
