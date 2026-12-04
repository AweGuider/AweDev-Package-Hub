using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using UnityEditor;
using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubWindow : EditorWindow
	{
		private const float MinimumWindowWidth = 720f;
		private const float MinimumWindowHeight = 520f;
		private readonly HashSet<string> _missingValidationOverrides = new HashSet<string>(StringComparer.Ordinal);
		private readonly Dictionary<string, PackageHubGitStatus> _gitStatuses = new Dictionary<string, PackageHubGitStatus>(StringComparer.Ordinal);
		private readonly Dictionary<string, string> _gitFailures = new Dictionary<string, string>(StringComparer.Ordinal);
		private PackageHubSettingsData _settings;
		private string _settingsFailure;
		private string _statusMessage;
		private Vector2 _scrollPosition;
		private bool _showCustomPackages;
		private string _customId;
		private string _customDisplayName;
		private string _customGitUrl;
		private string _customStableTag = "v0.1.0";

		[MenuItem("Window/AweDev/Package Hub")]
		public static void Open()
		{
			PackageHubWindow window = GetWindow<PackageHubWindow>();
			window.titleContent = new GUIContent("Package Hub");
			window.minSize = new Vector2(MinimumWindowWidth, MinimumWindowHeight);
			window.Show();
		}

		private void OnEnable()
		{
			LoadSettings();
			PackageHubOperationCoordinator.StateChanged += HandleStateChanged;
		}

		private void OnDisable()
		{
			PackageHubOperationCoordinator.StateChanged -= HandleStateChanged;
		}

		private void OnGUI()
		{
			DrawToolbar();
			if (!string.IsNullOrWhiteSpace(_settingsFailure))
			{
				EditorGUILayout.HelpBox(_settingsFailure, MessageType.Error);
				return;
			}

			if (!string.IsNullOrWhiteSpace(PackageHubOperationCoordinator.LastMessage))
			{
				EditorGUILayout.HelpBox(PackageHubOperationCoordinator.LastMessage, MessageType.Info);
			}

			if (!string.IsNullOrWhiteSpace(_statusMessage))
			{
				EditorGUILayout.HelpBox(_statusMessage, MessageType.Info);
			}

			_scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition);
			IReadOnlyList<PackageHubPackageDefinition> packages = PackageHubCatalog.GetPackages(_settings);
			foreach (PackageHubPackageDefinition package in packages)
			{
				DrawPackage(package);
				EditorGUILayout.Space();
			}

			DrawCustomPackages();
			EditorGUILayout.EndScrollView();
		}

		private void DrawToolbar()
		{
			using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
			{
				if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(70f)))
				{
					LoadSettings();
					Repaint();
				}

				if (GUILayout.Button("Review Consumer Update", EditorStyles.toolbarButton, GUILayout.Width(170f)))
				{
					PackageHubCommitWindow.OpenConsumerProject();
				}

				if (GUILayout.Button("Operation Log", EditorStyles.toolbarButton, GUILayout.Width(100f)))
				{
					RevealOperationLog();
				}

				GUILayout.FlexibleSpace();
				if (GUILayout.Button("Open Settings File", EditorStyles.toolbarButton, GUILayout.Width(125f)))
				{
					RevealSettings();
				}
			}
		}

		private void DrawPackage(PackageHubPackageDefinition package)
		{
			PackageHubRepositorySetting repositorySetting = PackageHubSettingsStore.GetOrCreateRepositorySetting(_settings, package.Id);
			if (string.IsNullOrWhiteSpace(repositorySetting.StableTag))
			{
				repositorySetting.StableTag = package.StableTag;
			}

			PackageHubPackageState packageState = PackageHubOperationCoordinator.GetPackageState(package.Id);
			using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
			{
				using (new EditorGUILayout.HorizontalScope())
				{
					EditorGUILayout.LabelField(package.DisplayName, EditorStyles.boldLabel);
					GUILayout.FlexibleSpace();
					EditorGUILayout.LabelField(package.IsBuiltIn ? "Built-in" : "Project custom", EditorStyles.miniLabel, GUILayout.Width(100f));
				}

				EditorGUILayout.LabelField(package.Id, EditorStyles.miniLabel);
				EditorGUILayout.LabelField("Mode", packageState.Mode.ToString());
				EditorGUILayout.LabelField("Resolved", packageState.Message ?? "Unknown");
				if (packageState.Mode == PackageHubMode.AttentionRequired)
				{
					EditorGUILayout.HelpBox(packageState.Message, MessageType.Warning);
				}

				DrawRepositorySettings(package, repositorySetting);
				DrawGitState(package.Id, repositorySetting.LocalPath);
				DrawPackageActions(package, repositorySetting, packageState);
			}
		}

		private void DrawRepositorySettings(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			using (new EditorGUILayout.HorizontalScope())
			{
				EditorGUILayout.PrefixLabel("Local repository");
				repositorySetting.LocalPath = EditorGUILayout.TextField(repositorySetting.LocalPath ?? string.Empty);
				if (GUILayout.Button("Browse", GUILayout.Width(70f)))
				{
					string selectedPath = EditorUtility.OpenFolderPanel($"Select {package.DisplayName} repository", repositorySetting.LocalPath, string.Empty);
					if (!string.IsNullOrWhiteSpace(selectedPath))
					{
						repositorySetting.LocalPath = selectedPath;
						SaveSettings();
					}
				}

				if (GUILayout.Button("Save", GUILayout.Width(55f)))
				{
					SaveSettings();
				}
			}

			using (new EditorGUILayout.HorizontalScope())
			{
				EditorGUILayout.PrefixLabel("Stable tag");
				repositorySetting.StableTag = EditorGUILayout.TextField(repositorySetting.StableTag ?? package.StableTag ?? string.Empty);
			}
		}

		private void DrawGitState(string packageId, string localPath)
		{
			if (string.IsNullOrWhiteSpace(localPath))
			{
				EditorGUILayout.LabelField("Git", "Local repository not configured.");
				return;
			}

			if (_gitFailures.TryGetValue(packageId, out string failureReason))
			{
				EditorGUILayout.HelpBox(failureReason, MessageType.Warning);
				return;
			}

			if (!_gitStatuses.TryGetValue(packageId, out PackageHubGitStatus status))
			{
				EditorGUILayout.LabelField("Git", "Select Save or Refresh to inspect this repository.");
				return;
			}

			EditorGUILayout.LabelField("Branch", string.IsNullOrWhiteSpace(status.Upstream)
				? status.Branch
				: $"{status.Branch} -> {status.Upstream}");
			EditorGUILayout.LabelField("Changes", status.IsClean ? "Clean" : $"{status.Files.Count} changed");
			EditorGUILayout.LabelField("Ahead / Behind", $"{status.Ahead} / {status.Behind}");
		}

		private void DrawPackageActions(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting,
			PackageHubPackageState packageState)
		{
			using (new EditorGUI.DisabledScope(PackageHubOperationCoordinator.IsBusy))
			{
				using (new EditorGUILayout.HorizontalScope())
				{
					if (GUILayout.Button("Use Local Development"))
					{
						UseLocalDevelopment(package, repositorySetting);
					}

					if (GUILayout.Button("Use Stable"))
					{
						UseStable(package, repositorySetting);
					}
				}
			}

			using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(repositorySetting.LocalPath)))
			{
				using (new EditorGUILayout.HorizontalScope())
				{
					if (GUILayout.Button("Review & Commit"))
					{
						PackageHubCommitWindow.OpenPackage(repositorySetting.LocalPath, package.DisplayName);
					}

					if (GUILayout.Button("Push"))
					{
						Push(package, repositorySetting.LocalPath);
					}
				}

				bool allowMissingValidation = _missingValidationOverrides.Contains(package.Id);
				bool updatedOverride = EditorGUILayout.ToggleLeft(
					"Allow recorded override for Unity versions not run",
					allowMissingValidation);
				if (updatedOverride != allowMissingValidation)
				{
					if (updatedOverride)
					{
						_missingValidationOverrides.Add(package.Id);
					}
					else
					{
						_missingValidationOverrides.Remove(package.Id);
					}
				}

				if (GUILayout.Button("Dry-Run Release Plan"))
				{
					ShowReleaseDryRun(package, repositorySetting);
				}
			}

			if (packageState.Mode == PackageHubMode.NotInstalled)
			{
				EditorGUILayout.HelpBox("Choose Stable or Local Development to install this package.", MessageType.Info);
			}
		}

		private void DrawCustomPackages()
		{
			_showCustomPackages = EditorGUILayout.Foldout(_showCustomPackages, "Project-local custom packages", true);
			if (!_showCustomPackages)
			{
				return;
			}

			EditorGUILayout.HelpBox(
				"Custom entries use the same safety rules as built-in packages. They are stored in this project's ignored UserSettings file.",
				MessageType.Info);
			for (int i = _settings.CustomPackages.Count - 1; i >= 0; i--)
			{
				PackageHubPackageDefinition customPackage = _settings.CustomPackages[i];
				using (new EditorGUILayout.HorizontalScope())
				{
					EditorGUILayout.LabelField($"{customPackage.DisplayName} ({customPackage.Id})");
					if (GUILayout.Button("Remove", GUILayout.Width(70f)))
					{
						_settings.CustomPackages.RemoveAt(i);
						SaveSettings();
					}
				}
			}

			EditorGUILayout.Space();
			EditorGUILayout.LabelField("Add custom package", EditorStyles.boldLabel);
			_customId = EditorGUILayout.TextField("Package ID", _customId ?? string.Empty);
			_customDisplayName = EditorGUILayout.TextField("Display name", _customDisplayName ?? string.Empty);
			_customGitUrl = EditorGUILayout.TextField("Git URL", _customGitUrl ?? string.Empty);
			_customStableTag = EditorGUILayout.TextField("Stable tag", _customStableTag ?? string.Empty);
			if (GUILayout.Button("Add Custom Package"))
			{
				AddCustomPackage();
			}
		}

		private void UseLocalDevelopment(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			if (!EditorUtility.DisplayDialog(
				"Switch to Local Development",
				$"Package: {package.Id}\nLocal repository: {repositorySetting.LocalPath}\n\nUnity will update this project's package dependency.",
				"Switch",
				"Cancel"))
			{
				return;
			}

			if (!PackageHubOperationCoordinator.TryUseLocal(package, repositorySetting.LocalPath, out string failureReason))
			{
				_statusMessage = failureReason;
			}
		}

		private void UseStable(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			string tag = repositorySetting.StableTag;
			if (!EditorUtility.DisplayDialog(
				"Switch to Stable",
				$"Package: {package.Id}\nSource: {package.GitUrl}#{tag}\n\nUnity will update this project's package dependency.",
				"Switch",
				"Cancel"))
			{
				return;
			}

			if (!PackageHubOperationCoordinator.TryUseStable(package, tag, out string failureReason))
			{
				_statusMessage = failureReason;
			}
		}

		private void Push(PackageHubPackageDefinition package, string repositoryPath)
		{
			if (!PackageHubGitClient.TryGetStatus(repositoryPath, out PackageHubGitStatus status, out string failureReason))
			{
				_statusMessage = failureReason;
				return;
			}

			PackageHubCommandResult outgoingResult = PackageHubGitClient.GetOutgoingCommits(repositoryPath);
			string outgoing = outgoingResult.IsSuccessful && !string.IsNullOrWhiteSpace(outgoingResult.StandardOutput)
				? outgoingResult.StandardOutput
				: "No outgoing commits were reported.";
			if (!EditorUtility.DisplayDialog(
				"Confirm package push",
				$"Package: {package.Id}\n" +
				$"Branch: {status.Branch}\n" +
				$"Upstream: {status.Upstream}\n" +
				$"Ahead / Behind: {status.Ahead} / {status.Behind}\n\n" +
				$"Outgoing commits:\n{outgoing}",
				"Push",
				"Cancel"))
			{
				return;
			}

			PackageHubCommandResult pushResult = PackageHubGitClient.Push(repositoryPath);
			_statusMessage = pushResult.IsSuccessful ? $"Push completed.\n{pushResult.CombinedOutput}" : pushResult.CombinedOutput;
			RefreshGitStates();
		}

		private void ShowReleaseDryRun(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			bool isValid = PackageHubGitClient.TryBuildReleaseDryRun(
				package,
				repositorySetting.LocalPath,
				repositorySetting.StableTag,
				_missingValidationOverrides.Contains(package.Id),
				out string report);
			EditorUtility.DisplayDialog(isValid ? "Release dry run passed" : "Release dry run blocked", report, "OK");
		}

		private void AddCustomPackage()
		{
			PackageHubPackageDefinition package = new PackageHubPackageDefinition
			{
				Id = _customId?.Trim(),
				DisplayName = _customDisplayName?.Trim(),
				GitUrl = _customGitUrl?.Trim(),
				DevelopmentBranch = "dev",
				ReleaseBranch = "main",
				StableTag = _customStableTag?.Trim(),
				SupportedUnityVersions = new[] { "2022.3", "6000" },
				IsBuiltIn = false
			};
			HashSet<string> existingIds = new HashSet<string>(PackageHubCatalog.GetPackages(_settings).Select(item => item.Id), StringComparer.Ordinal);
			if (!PackageHubCatalog.TryValidateCustomPackage(package, existingIds, out string failureReason))
			{
				_statusMessage = failureReason;
				return;
			}

			_settings.CustomPackages.Add(package);
			SaveSettings();
			_customId = string.Empty;
			_customDisplayName = string.Empty;
			_customGitUrl = string.Empty;
			_customStableTag = "v0.1.0";
		}

		private void LoadSettings()
		{
			if (!PackageHubSettingsStore.TryLoad(out _settings, out _settingsFailure))
			{
				return;
			}

			_settingsFailure = null;
			RefreshGitStates();
		}

		private void SaveSettings()
		{
			if (!PackageHubSettingsStore.TrySave(_settings, out string failureReason))
			{
				_statusMessage = failureReason;
				return;
			}

			_statusMessage = $"Settings saved to '{PackageHubSettingsStore.SettingsPath}'.";
			RefreshGitStates();
		}

		private void RevealSettings()
		{
			if (!File.Exists(PackageHubSettingsStore.SettingsPath))
			{
				SaveSettings();
			}

			EditorUtility.RevealInFinder(PackageHubSettingsStore.SettingsPath);
		}

		private static void RevealOperationLog()
		{
			if (!File.Exists(PackageHubOperationLog.LogPath))
			{
				PackageHubOperationLog.Append("operation log opened", "Package Hub", 0, "Operation log created.");
			}

			EditorUtility.RevealInFinder(PackageHubOperationLog.LogPath);
		}

		private void HandleStateChanged()
		{
			Repaint();
		}

		private void RefreshGitStates()
		{
			_gitStatuses.Clear();
			_gitFailures.Clear();
			if (_settings == null)
			{
				return;
			}

			foreach (PackageHubRepositorySetting repositorySetting in _settings.Repositories)
			{
				if (string.IsNullOrWhiteSpace(repositorySetting.PackageId) || string.IsNullOrWhiteSpace(repositorySetting.LocalPath))
				{
					continue;
				}

				if (PackageHubGitClient.TryGetStatus(repositorySetting.LocalPath, out PackageHubGitStatus status, out string failureReason))
				{
					_gitStatuses[repositorySetting.PackageId] = status;
				}
				else
				{
					_gitFailures[repositorySetting.PackageId] = failureReason;
				}
			}
		}
	}
}
