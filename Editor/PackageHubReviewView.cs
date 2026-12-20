using System;
using System.Collections.Generic;
using System.Linq;

using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubReviewView : VisualElement
	{
		private readonly Func<string, bool> _isAllowedPath;
		private readonly List<PackageHubGitFile> _files = new List<PackageHubGitFile>();
		private readonly Action _onBack;
		private readonly Action<bool> _onRepositoryChanged;
		private readonly Func<IReadOnlyList<string>, string, PackageHubCommandResult> _commit;
		private readonly Func<string, bool, PackageHubCommandResult> _getDiff;
		private readonly string _fixedBlockReason;
		private readonly string _repositoryRoot;
		private readonly HashSet<string> _selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private readonly Button _commitButton;
		private readonly Label _suggestionReason;
		private readonly Button _suggestion;
		private readonly Func<IReadOnlyCollection<string>, (string Message, string Reason)> _getSuggestion;
		private string _suggestedMessage;
		private readonly TextField _commitMessage;
		private readonly Label _contextLabel;
		private readonly PackageHubSemanticDiffView _diff;
		private readonly Label _diffTitle;
		private readonly VisualElement _fileGroups;
		private readonly Label _selectionLabel;
		private readonly Label _statusMessage;

		private bool _hasBlockedStagedPaths;

		public PackageHubReviewView(
			string repositoryPath,
			string title,
			Func<string, bool> isAllowedPath,
			Action onBack,
			Action<bool> onRepositoryChanged,
			Func<string, bool, PackageHubCommandResult> getDiff = null,
			Func<IReadOnlyList<string>, string, PackageHubCommandResult> commit = null,
			string fixedBlockReason = null,
			Func<IReadOnlyCollection<string>, (string Message, string Reason)> getSuggestion = null,
			Action onRefresh = null,
			string initialMessage = null,
			IEnumerable<string> initialSelection = null)
		{
			_onBack = onBack;
			_onRepositoryChanged = onRepositoryChanged;
			_getDiff = getDiff;
			_commit = commit;
			_fixedBlockReason = fixedBlockReason;
			_getSuggestion = getSuggestion;
			if (initialSelection != null)
			{
				_selectedPaths.UnionWith(initialSelection);
			}
			_isAllowedPath = isAllowedPath;

			AddToClassList("package-hub-review");
			VisualElement header = new VisualElement();
			header.AddToClassList("package-hub-review-header");
			Button backButton = new Button(_onBack) { text = "‹ Back" };
			backButton.AddToClassList("package-hub-review-back");
			header.Add(backButton);
			VisualElement heading = new VisualElement();
			heading.AddToClassList("package-hub-review-heading");
			Label titleLabel = new Label(title);
			titleLabel.AddToClassList("package-hub-review-title");
			_contextLabel = new Label();
			_contextLabel.AddToClassList("package-hub-review-context");
			heading.Add(titleLabel);
			heading.Add(_contextLabel);
			header.Add(heading);
			Button refreshButton = new Button(onRefresh ?? Refresh) { text = "Refresh" };
			refreshButton.AddToClassList("package-hub-secondary-button");
			header.Add(refreshButton);
			Add(header);

			_statusMessage = new Label();
			_statusMessage.AddToClassList("package-hub-review-message");
			Add(_statusMessage);

			TwoPaneSplitView splitView = new TwoPaneSplitView(0, 208f, TwoPaneSplitViewOrientation.Horizontal);
			splitView.AddToClassList("package-hub-review-split");
			VisualElement filesPane = new VisualElement();
			filesPane.AddToClassList("package-hub-review-files");
			VisualElement selectionHeader = new VisualElement();
			selectionHeader.AddToClassList("package-hub-review-selection-header");
			_selectionLabel = new Label();
			_selectionLabel.AddToClassList("package-hub-review-section-title");
			selectionHeader.Add(_selectionLabel);
			VisualElement selectionActions = new VisualElement();
			selectionActions.AddToClassList("package-hub-review-selection-actions");
			selectionActions.Add(CreateSelectionButton("Select all", () => SetSelection(_files.Where(IsSelectable), true)));
			selectionActions.Add(CreateSelectionButton("Deselect all", () => SetSelection(_files, false)));
			selectionHeader.Add(selectionActions);
			filesPane.Add(selectionHeader);
			ScrollView fileScroll = new ScrollView();
			fileScroll.AddToClassList("package-hub-review-file-scroll");
			_fileGroups = new VisualElement();
			fileScroll.Add(_fileGroups);
			filesPane.Add(fileScroll);
			splitView.Add(filesPane);

			VisualElement diffPane = new VisualElement();
			diffPane.AddToClassList("package-hub-review-diff");
			_diffTitle = new Label("Select a file to inspect");
			_diffTitle.AddToClassList("package-hub-review-section-title");
			diffPane.Add(_diffTitle);
			_diff = new PackageHubSemanticDiffView();
			diffPane.Add(_diff);
			splitView.Add(diffPane);
			Add(splitView);

			VisualElement commitArea = new VisualElement();
			commitArea.AddToClassList("package-hub-review-commit");
			_commitMessage = new TextField("Commit message") { value = initialMessage ?? string.Empty };
			_commitMessage.AddToClassList("package-hub-review-commit-message");
			_commitMessage.RegisterValueChangedCallback(_ => UpdateCommitState());
			commitArea.Add(_commitMessage);
			VisualElement suggestionRow = new VisualElement();
			suggestionRow.AddToClassList("package-hub-review-suggestion-row");
			Label suggestionLabel = new Label("Suggested message");
			suggestionLabel.AddToClassList("package-hub-review-suggestion-label");
			suggestionRow.Add(suggestionLabel);
			_suggestion = new Button(() => InsertSuggestion(() => EditorUtility.DisplayDialog(
				"Replace commit message?",
				"Replace the current commit message with the suggested message?",
				"Replace", "Cancel")));
			_suggestion.AddToClassList("package-hub-review-suggestion");
			suggestionRow.Add(_suggestion);
			_suggestionReason = new Label();
			_suggestionReason.AddToClassList("package-hub-review-suggestion");
			suggestionRow.Add(_suggestionReason);
			commitArea.Add(suggestionRow);

			_commitButton = new Button(Commit) { text = "Commit Selected Files" };
			_commitButton.AddToClassList("package-hub-primary-button");
			commitArea.Add(_commitButton);
			Add(commitArea);

			if (!PackageHubGitClient.TryGetRepositoryRoot(repositoryPath, out _repositoryRoot, out string failureReason))
			{
				SetMessage(failureReason, true);
				ShowSuggestion(null, "Restore access to the repository to see a suggestion.");
				_commitButton.SetEnabled(false);
				return;
			}

			Refresh();
		}

		internal string CommitMessage => _commitMessage.value;
		internal IReadOnlyCollection<string> SelectedPaths => _selectedPaths;

		public void RefreshState()
		{
			Refresh();
		}

		private void Refresh()
		{
			_files.Clear();
			_hasBlockedStagedPaths = !string.IsNullOrWhiteSpace(_fixedBlockReason);
			SetMessage(_fixedBlockReason, _hasBlockedStagedPaths);
			if (!PackageHubGitClient.TryGetStatus(_repositoryRoot, out PackageHubGitStatus status, out string failureReason))
			{
				_hasBlockedStagedPaths = true;
				SetMessage(failureReason, true);
				DrawFileGroups();
				UpdateCommitState();
				return;
			}

			_contextLabel.text = string.IsNullOrWhiteSpace(status.Upstream)
				? $"{_repositoryRoot}  ·  {status.Branch}"
				: $"{_repositoryRoot}  ·  {status.Branch} → {status.Upstream}";
			IEnumerable<PackageHubGitFile> visibleFiles = status.Files;
			if (_isAllowedPath != null)
			{
				string[] blockedStagedPaths = status.Files
					.Where(file => file.IsStaged && !_isAllowedPath(file.Path))
					.Select(file => file.Path)
					.ToArray();
				if (blockedStagedPaths.Length > 0)
				{
					_hasBlockedStagedPaths = true;
					SetMessage(
						"Commit is blocked because unrelated staged files would be included:\n" +
						string.Join("\n", blockedStagedPaths),
						true);
				}

				visibleFiles = visibleFiles.Where(file => _isAllowedPath(file.Path));
			}

			_files.AddRange(visibleFiles);
			_selectedPaths.RemoveWhere(path => _files.All(file =>
				!string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase)));
			DrawFileGroups();
			if (_files.Count == 0 && !_hasBlockedStagedPaths)
			{
				SetMessage(_isAllowedPath != null
					? "No changes are pending for this review."
					: "Repository is clean.", false);
			}

			UpdateCommitState();
		}

		private void DrawFileGroups()
		{
			_fileGroups.Clear();
			PackageHubGitFile[] staged = _files.Where(file => file.IsStaged).ToArray();
			PackageHubGitFile[] unstaged = _files.Where(file =>
				file.WorkTreeStatus != " " && file.WorkTreeStatus != "?").ToArray();
			PackageHubGitFile[] untracked = _files.Where(file =>
				file.IndexStatus == "?" && file.WorkTreeStatus == "?").ToArray();
			DrawGroup("Staged", staged, true, true);
			DrawGroup("Unstaged", unstaged, false, false);
			DrawGroup("Untracked", untracked, false, false);
			_selectionLabel.text = $"Changed files  ·  {_selectedPaths.Count} selected";
		}

		private void DrawGroup(
			string title,
			IReadOnlyList<PackageHubGitFile> files,
			bool stagedDiff,
			bool alreadyIncluded)
		{
			if (files.Count == 0)
			{
				return;
			}

			Foldout group = new Foldout
			{
				text = $"{title} ({files.Count})",
				value = true
			};
			group.AddToClassList("package-hub-review-group");
			if (!alreadyIncluded)
			{
				VisualElement actions = new VisualElement();
				actions.AddToClassList("package-hub-review-group-actions");
				actions.Add(CreateSelectionButton("Select all", () => SetSelection(files, true)));
				actions.Add(CreateSelectionButton("Deselect all", () => SetSelection(files, false)));
				group.Add(actions);
			}

			foreach (PackageHubGitFile file in files)
			{
				VisualElement row = new VisualElement();
				row.AddToClassList("package-hub-review-file-row");
				if (alreadyIncluded)
				{
					Label included = new Label("Included");
					included.AddToClassList("package-hub-review-included");
					row.Add(included);
				}
				else
				{
					Toggle selection = new Toggle
					{
						value = _selectedPaths.Contains(file.Path)
					};
					selection.AddToClassList("package-hub-review-toggle");
					selection.RegisterValueChangedCallback(change =>
					{
						if (change.newValue)
						{
							_selectedPaths.Add(file.Path);
						}
						else
						{
							_selectedPaths.Remove(file.Path);
						}

						_selectionLabel.text = $"Changed files  ·  {_selectedPaths.Count} selected";
						UpdateCommitState();
					});
					row.Add(selection);
				}

				Button fileButton = new Button(() => SelectFile(file, stagedDiff))
				{
					text = file.Path
				};
				fileButton.tooltip = file.Path;
				fileButton.AddToClassList("package-hub-review-file-button");
				row.Add(fileButton);
				group.Add(row);
			}

			_fileGroups.Add(group);
		}

		private static Button CreateSelectionButton(string text, Action onClick)
		{
			Button button = new Button(onClick) { text = text };
			button.AddToClassList("package-hub-secondary-button");
			button.AddToClassList("package-hub-review-selection-button");
			return button;
		}

		private static bool IsSelectable(PackageHubGitFile file)
		{
			return file != null && file.WorkTreeStatus != " ";
		}

		private void SetSelection(IEnumerable<PackageHubGitFile> files, bool selected)
		{
			foreach (PackageHubGitFile file in files)
			{
				if (selected)
				{
					if (IsSelectable(file))
					{
						_selectedPaths.Add(file.Path);
					}
				}
				else
				{
					_selectedPaths.Remove(file.Path);
				}
			}

			DrawFileGroups();
			UpdateCommitState();
		}

		private void SelectFile(PackageHubGitFile file, bool staged)
		{
			_diffTitle.text = file.Path;
			_diffTitle.tooltip = file.Path;
			PackageHubCommandResult result = _getDiff != null
				? _getDiff(file.Path, staged)
				: PackageHubGitClient.GetDiff(_repositoryRoot, file.Path, staged);
			_diff.SetContent(result.IsSuccessful ? result.StandardOutput : result.CombinedOutput);
		}

		private void Commit()
		{
			string selectedSummary = _selectedPaths.Count == 0
				? "No additional paths will be staged. Existing staged changes will be committed."
				: string.Join("\n", _selectedPaths.OrderBy(path => path, StringComparer.Ordinal));
			if (!EditorUtility.DisplayDialog(
				"Confirm package commit",
				$"Repository:\n{_repositoryRoot}\n\nPaths:\n{selectedSummary}\n\nMessage:\n{_commitMessage.value}",
				"Commit",
				"Cancel"))
			{
				return;
			}

			string[] selectedPaths = _selectedPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray();
			PackageHubCommandResult result = _commit != null
				? _commit(selectedPaths, _commitMessage.value)
				: PackageHubGitClient.CommitSelected(_repositoryRoot, selectedPaths, _commitMessage.value);
			string resultMessage = result.CombinedOutput;
			if (result.IsSuccessful)
			{
				PackageHubCommandResult head = PackageHubGitClient.GetHeadSummary(_repositoryRoot);
				resultMessage = head.IsSuccessful ? $"Committed {head.StandardOutput.Trim()}" : resultMessage;
				_commitMessage.value = string.Empty;
				_selectedPaths.Clear();
			}

			Refresh();
			SetMessage(resultMessage, !result.IsSuccessful);
			_onRepositoryChanged?.Invoke(result.IsSuccessful);
		}

		private void InsertSuggestion(Func<bool> confirmReplacement)
		{
			string suggestion = _suggestedMessage;
			if (string.IsNullOrEmpty(suggestion))
			{
				return;
			}

			string currentMessage = _commitMessage.value;
			if (!string.IsNullOrEmpty(currentMessage) && currentMessage != suggestion && !confirmReplacement())
			{
				return;
			}

			_commitMessage.value = suggestion;
			_commitMessage.Focus();
		}

		internal static (string Message, string Reason) SuggestPackageChanges(
			string displayName, IReadOnlyCollection<string> paths, string releaseTag = null)
		{
			if (paths.Count == 0)
			{
				return (null, "Select files to see a suggested message.");
			}

			const string prefix = "AweDev ";
			string area = displayName.StartsWith(prefix, StringComparison.Ordinal) ? displayName.Substring(prefix.Length) : displayName;
			if (!string.IsNullOrEmpty(releaseTag))
			{
				if (!paths.Contains("package.json"))
				{
					return (null, "Include package.json to prepare the release with its documentation.");
				}
				if (paths.All(PackageHubGitClient.IsReleasePath))
				{
					return ($"[Update : {area}] Prepared {releaseTag}", null);
				}
			}
			if (paths.All(path => path != "package.json" && PackageHubGitClient.IsReleasePath(path)))
			{
				return ($"[Update : {area}] Updated package documentation", null);
			}

			return (null, "This selection includes changes beyond documentation. Describe the change in your own words.");
		}

		private void ShowSuggestion(string message, string reason)
		{
			_suggestedMessage = message;
			bool available = !string.IsNullOrEmpty(message);
			_suggestion.text = message ?? string.Empty;
			_suggestion.style.display = available ? DisplayStyle.Flex : DisplayStyle.None;
			_suggestionReason.text = reason ?? string.Empty;
			_suggestionReason.style.display = available ? DisplayStyle.None : DisplayStyle.Flex;
		}

		private void UpdateCommitState()
		{
			if (_hasBlockedStagedPaths)
			{
				ShowSuggestion(null, "Resolve the review warning above to see a suggestion.");
			}
			else if (_files.Count == 0 || _getSuggestion == null)
			{
				ShowSuggestion(null, "There are no changes to suggest a message for.");
			}
			else
			{
				IReadOnlyCollection<string> paths = _selectedPaths;
				if (_commit == null)
				{
					paths = _selectedPaths.Union(_files.Where(file => file.IsStaged).Select(file => file.Path)).ToArray();
				}
				var suggestion = _getSuggestion(paths);
				ShowSuggestion(suggestion.Message, suggestion.Reason);
			}

			bool hasExistingStagedChanges = _commit == null && _files.Any(file => file.IsStaged);
			_commitButton.SetEnabled(
				!_hasBlockedStagedPaths &&
				!string.IsNullOrWhiteSpace(_commitMessage.value) &&
				(_selectedPaths.Count > 0 || hasExistingStagedChanges));
		}

		private void SetMessage(string message, bool isError)
		{
			_statusMessage.text = message ?? string.Empty;
			_statusMessage.EnableInClassList("package-hub-review-message--error", isError);
			_statusMessage.style.display = string.IsNullOrWhiteSpace(message)
				? DisplayStyle.None
				: DisplayStyle.Flex;
		}
	}
}
