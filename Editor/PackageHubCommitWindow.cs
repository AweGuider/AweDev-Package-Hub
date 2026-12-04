using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using UnityEditor;
using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubCommitWindow : EditorWindow
	{
		private const float MinimumWindowWidth = 760f;
		private const float MinimumWindowHeight = 520f;
		private readonly HashSet<string> _allowedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private readonly HashSet<string> _selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private readonly List<PackageHubGitFile> _files = new List<PackageHubGitFile>();
		private string _repositoryRoot;
		private string _selectedFile;
		private string _diffText;
		private string _commitMessage;
		private string _statusMessage;
		private bool _hasBlockedStagedPaths;
		private Vector2 _fileScroll;
		private Vector2 _diffScroll;

		public static void OpenPackage(string repositoryPath, string displayName)
		{
			Open(repositoryPath, $"Commit {displayName}", null);
		}

		public static void OpenConsumerProject()
		{
			string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
			if (!PackageHubGitClient.TryGetRepositoryRoot(projectRoot, out string repositoryRoot, out string failureReason))
			{
				EditorUtility.DisplayDialog("Package Hub", failureReason, "OK");
				return;
			}

			string projectRelativePath = GetRelativePath(repositoryRoot, projectRoot);
			string[] allowedPaths =
			{
				NormalizeGitPath(Path.Combine(projectRelativePath, "Packages/manifest.json")),
				NormalizeGitPath(Path.Combine(projectRelativePath, "Packages/packages-lock.json"))
			};
			Open(repositoryRoot, "Review Consumer Update", allowedPaths);
		}

		private static void Open(string repositoryPath, string title, IEnumerable<string> allowedPaths)
		{
			if (!PackageHubGitClient.TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out string failureReason))
			{
				EditorUtility.DisplayDialog("Package Hub", failureReason, "OK");
				return;
			}

			PackageHubCommitWindow window = CreateInstance<PackageHubCommitWindow>();
			window.titleContent = new GUIContent(title);
			window.minSize = new Vector2(MinimumWindowWidth, MinimumWindowHeight);
			window._repositoryRoot = repositoryRoot;
			if (allowedPaths != null)
			{
				foreach (string allowedPath in allowedPaths)
				{
					window._allowedPaths.Add(allowedPath);
				}
			}

			window.Refresh();
			window.Show();
		}

		private void OnGUI()
		{
			EditorGUILayout.LabelField(_repositoryRoot ?? "Repository unavailable", EditorStyles.miniLabel);
			using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
			{
				if (GUILayout.Button("Refresh", EditorStyles.toolbarButton, GUILayout.Width(70f)))
				{
					Refresh();
				}

				GUILayout.FlexibleSpace();
				EditorGUILayout.LabelField($"Selected: {_selectedPaths.Count}", EditorStyles.miniLabel, GUILayout.Width(90f));
			}

			if (!string.IsNullOrWhiteSpace(_statusMessage))
			{
				EditorGUILayout.HelpBox(_statusMessage, MessageType.Info);
			}

			using (new EditorGUILayout.HorizontalScope())
			{
				DrawFileList();
				DrawDiff();
			}

			DrawCommitControls();
		}

		private void DrawFileList()
		{
			using (new EditorGUILayout.VerticalScope(GUILayout.Width(300f)))
			{
				EditorGUILayout.LabelField("Changed files", EditorStyles.boldLabel);
				_fileScroll = EditorGUILayout.BeginScrollView(_fileScroll, EditorStyles.helpBox);
				foreach (PackageHubGitFile file in _files)
				{
					using (new EditorGUILayout.HorizontalScope())
					{
						bool wasSelected = _selectedPaths.Contains(file.Path);
						bool isSelected = EditorGUILayout.Toggle(wasSelected, GUILayout.Width(18f));
						if (isSelected != wasSelected)
						{
							if (isSelected)
							{
								_selectedPaths.Add(file.Path);
							}
							else
							{
								_selectedPaths.Remove(file.Path);
							}
						}

						string stagedMarker = file.IsStaged ? "[staged] " : string.Empty;
						if (GUILayout.Button($"{stagedMarker}{file.IndexStatus}{file.WorkTreeStatus} {file.Path}", EditorStyles.label))
						{
							SelectFile(file);
						}
					}
				}

				EditorGUILayout.EndScrollView();
			}
		}

		private void DrawDiff()
		{
			using (new EditorGUILayout.VerticalScope())
			{
				EditorGUILayout.LabelField(_selectedFile ?? "Select a file to inspect", EditorStyles.boldLabel);
				_diffScroll = EditorGUILayout.BeginScrollView(_diffScroll, EditorStyles.helpBox);
				EditorGUILayout.SelectableLabel(_diffText ?? string.Empty, EditorStyles.textArea, GUILayout.ExpandHeight(true));
				EditorGUILayout.EndScrollView();
			}
		}

		private void DrawCommitControls()
		{
			bool hasExistingStagedChanges = _files.Any(file => file.IsStaged);
			if (hasExistingStagedChanges)
			{
				EditorGUILayout.HelpBox("Existing staged changes are preserved and will be included in this commit.", MessageType.Warning);
			}

			EditorGUILayout.LabelField("Commit message", EditorStyles.boldLabel);
			_commitMessage = EditorGUILayout.TextField(_commitMessage ?? string.Empty);
			using (new EditorGUI.DisabledScope(
				_hasBlockedStagedPaths || string.IsNullOrWhiteSpace(_commitMessage) || (_selectedPaths.Count == 0 && !hasExistingStagedChanges)))
			{
				if (GUILayout.Button("Commit Selected Files", GUILayout.Height(28f)))
				{
					Commit();
				}
			}
		}

		private void SelectFile(PackageHubGitFile file)
		{
			_selectedFile = file.Path;
			PackageHubCommandResult result = PackageHubGitClient.GetDiff(_repositoryRoot, file.Path, file.IsStaged);
			_diffText = result.IsSuccessful ? result.StandardOutput : result.CombinedOutput;
		}

		private void Commit()
		{
			string selectedSummary = _selectedPaths.Count == 0
				? "No additional paths will be staged. Existing staged changes will be committed."
				: string.Join("\n", _selectedPaths.OrderBy(path => path, StringComparer.Ordinal));
			if (!EditorUtility.DisplayDialog(
				"Confirm package commit",
				$"Repository:\n{_repositoryRoot}\n\nPaths:\n{selectedSummary}\n\nMessage:\n{_commitMessage}",
				"Commit",
				"Cancel"))
			{
				return;
			}

			PackageHubCommandResult result = PackageHubGitClient.CommitSelected(
				_repositoryRoot,
				_selectedPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
				_commitMessage);
			string resultMessage = result.CombinedOutput;
			if (result.IsSuccessful)
			{
				_commitMessage = string.Empty;
				_selectedPaths.Clear();
			}

			Refresh();
			_statusMessage = resultMessage;
		}

		private void Refresh()
		{
			_files.Clear();
			_hasBlockedStagedPaths = false;
			_statusMessage = null;
			if (!PackageHubGitClient.TryGetStatus(_repositoryRoot, out PackageHubGitStatus status, out string failureReason))
			{
				_statusMessage = failureReason;
				return;
			}

			IEnumerable<PackageHubGitFile> files = status.Files;
			if (_allowedPaths.Count > 0)
			{
				string[] blockedStagedPaths = status.Files
					.Where(file => file.IsStaged && !_allowedPaths.Contains(file.Path))
					.Select(file => file.Path)
					.ToArray();
				if (blockedStagedPaths.Length > 0)
				{
					_hasBlockedStagedPaths = true;
					_statusMessage = "Consumer commit is blocked because unrelated staged paths would be included:\n" +
						string.Join("\n", blockedStagedPaths);
				}

				files = files.Where(file => _allowedPaths.Contains(file.Path));
			}

			_files.AddRange(files);
			_selectedPaths.RemoveWhere(path => _files.All(file => !string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)));
			if (_files.Count == 0 && !_hasBlockedStagedPaths)
			{
				_statusMessage = _allowedPaths.Count > 0
					? "No consumer dependency changes are pending."
					: "Repository is clean.";
			}
		}

		private static string GetRelativePath(string basePath, string targetPath)
		{
			Uri baseUri = new Uri(basePath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
			Uri targetUri = new Uri(targetPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
			return Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString()).TrimEnd('/');
		}

		private static string NormalizeGitPath(string path)
		{
			return path.Replace('\\', '/').TrimStart('/');
		}
	}
}
