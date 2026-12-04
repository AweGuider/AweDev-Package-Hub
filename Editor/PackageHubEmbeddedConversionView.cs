using System;
using System.Collections.Generic;
using System.Linq;

using UnityEditor;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubEmbeddedConversionView : VisualElement
	{
		private readonly Button _convertButton;
		private readonly TextField _diff;
		private readonly Label _diffTitle;
		private readonly VisualElement _fileGroups;
		private readonly string _localRepositoryPath;
		private readonly Action _onBack;
		private readonly Action<string> _onCompleted;
		private readonly PackageHubPackageDefinition _package;
		private readonly HashSet<string> _selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private readonly Label _selectionLabel;
		private readonly VisualElement _summary;
		private readonly Label _statusMessage;

		private PackageHubEmbeddedConversionPlan _plan;

		public PackageHubEmbeddedConversionView(
			PackageHubPackageDefinition package,
			string localRepositoryPath,
			Action onBack,
			Action<string> onCompleted)
		{
			_package = package;
			_localRepositoryPath = localRepositoryPath;
			_onBack = onBack;
			_onCompleted = onCompleted;
			AddToClassList("package-hub-conversion");

			VisualElement header = new VisualElement();
			header.AddToClassList("package-hub-review-header");
			Button backButton = new Button(_onBack) { text = "‹ Back" };
			backButton.AddToClassList("package-hub-review-back");
			header.Add(backButton);
			VisualElement heading = new VisualElement();
			heading.AddToClassList("package-hub-review-heading");
			Label title = new Label("Convert embedded copy");
			title.AddToClassList("package-hub-review-title");
			Label context = new Label(package.DisplayName);
			context.AddToClassList("package-hub-review-context");
			heading.Add(title);
			heading.Add(context);
			header.Add(heading);
			Button refreshButton = new Button(RefreshState) { text = "Refresh" };
			refreshButton.AddToClassList("package-hub-secondary-button");
			header.Add(refreshButton);
			Add(header);

			_statusMessage = new Label();
			_statusMessage.AddToClassList("package-hub-review-message");
			Add(_statusMessage);
			_summary = new VisualElement();
			_summary.AddToClassList("package-hub-conversion-summary");
			Add(_summary);

			TwoPaneSplitView splitView = new TwoPaneSplitView(0, 300f, TwoPaneSplitViewOrientation.Horizontal);
			splitView.AddToClassList("package-hub-review-split");
			VisualElement filesPane = new VisualElement();
			filesPane.AddToClassList("package-hub-review-files");
			_selectionLabel = new Label();
			_selectionLabel.AddToClassList("package-hub-review-section-title");
			filesPane.Add(_selectionLabel);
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
			_diff = new TextField { multiline = true, isReadOnly = true };
			_diff.AddToClassList("package-hub-review-diff-text");
			diffPane.Add(_diff);
			splitView.Add(diffPane);
			Add(splitView);

			VisualElement actions = new VisualElement();
			actions.AddToClassList("package-hub-conversion-actions");
			_convertButton = new Button(Convert) { text = "Convert To Local Development" };
			_convertButton.AddToClassList("package-hub-primary-button");
			actions.Add(_convertButton);
			Add(actions);

			RefreshState();
		}

		public void RefreshState()
		{
			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(_package);
			if (!PackageHubEmbeddedConversion.TryBuildPlan(
				_package,
				state,
				_localRepositoryPath,
				out _plan,
				out string failureReason))
			{
				SetMessage(failureReason, true);
				_summary.Clear();
				_fileGroups.Clear();
				_convertButton.SetEnabled(false);
				return;
			}

			_selectedPaths.RemoveWhere(path => !_plan.TryGetDifference(path, out PackageHubEmbeddedDifference difference) || !difference.CanTransfer);
			SetMessage(null, false);
			DrawSummary();
			DrawDifferences();
			_convertButton.SetEnabled(true);
		}

		private void DrawSummary()
		{
			_summary.Clear();
			AddSummaryRow("Embedded copy to remove", _plan.EmbeddedRoot);
			AddSummaryRow("Local repository", _plan.PackageRoot);
			AddSummaryRow("Replacement dependency", $"file:{_plan.PackageRoot.Replace('\\', '/')}");
			int transferable = _plan.Differences.Count(difference => difference.CanTransfer);
			AddSummaryRow("Differences requiring a choice", transferable.ToString());
		}

		private void DrawDifferences()
		{
			_fileGroups.Clear();
			PackageHubEmbeddedDifference[] transferable = _plan.Differences
				.Where(difference => difference.CanTransfer)
				.ToArray();
			PackageHubEmbeddedDifference[] repositoryOnly = _plan.Differences
				.Where(difference => !difference.CanTransfer)
				.ToArray();
			DrawGroup("Embedded changes", transferable, true);
			DrawGroup("Repository-only or untracked", repositoryOnly, false);
			_selectionLabel.text = $"File comparison  ·  {_selectedPaths.Count} selected for transfer";
			if (_plan.Differences.Count == 0)
			{
				Label identical = new Label("The embedded copy and local repository contain identical files.");
				identical.AddToClassList("package-hub-muted-text");
				_fileGroups.Add(identical);
			}
		}

		private void DrawGroup(
			string title,
			IReadOnlyList<PackageHubEmbeddedDifference> differences,
			bool selectable)
		{
			if (differences.Count == 0)
			{
				return;
			}

			Foldout group = new Foldout { text = $"{title} ({differences.Count})", value = true };
			group.AddToClassList("package-hub-review-group");
			foreach (PackageHubEmbeddedDifference difference in differences)
			{
				VisualElement row = new VisualElement();
				row.AddToClassList("package-hub-review-file-row");
				if (selectable)
				{
					Toggle selection = new Toggle { value = _selectedPaths.Contains(difference.RelativePath) };
					selection.AddToClassList("package-hub-review-toggle");
					selection.RegisterValueChangedCallback(change =>
					{
						if (change.newValue)
						{
							_selectedPaths.Add(difference.RelativePath);
						}
						else
						{
							_selectedPaths.Remove(difference.RelativePath);
						}

						_selectionLabel.text = $"File comparison  ·  {_selectedPaths.Count} selected for transfer";
					});
					row.Add(selection);
				}
				else
				{
					Label status = new Label("Keep");
					status.AddToClassList("package-hub-review-included");
					row.Add(status);
				}

				Button fileButton = new Button(() => SelectDifference(difference))
				{
					text = $"{GetKindLabel(difference)}  ·  {difference.RelativePath}"
				};
				fileButton.tooltip = difference.RelativePath;
				fileButton.AddToClassList("package-hub-review-file-button");
				row.Add(fileButton);
				group.Add(row);
			}

			_fileGroups.Add(group);
		}

		private void SelectDifference(PackageHubEmbeddedDifference difference)
		{
			_diffTitle.text = difference.RelativePath;
			PackageHubCommandResult result = PackageHubEmbeddedConversion.GetPreview(_plan, difference.RelativePath);
			_diff.value = result.IsSuccessful ? result.StandardOutput : result.CombinedOutput;
		}

		private void Convert()
		{
			PackageHubEmbeddedDifference[] unselected = _plan.Differences
				.Where(difference => difference.CanTransfer && !_selectedPaths.Contains(difference.RelativePath))
				.ToArray();
			string selectedSummary = _selectedPaths.Count == 0
				? "No files will be transferred."
				: FormatPathSummary(_selectedPaths);
			string discardedWarning = unselected.Length == 0
				? "All embedded changes are selected for transfer."
				: $"WARNING: {unselected.Length} unselected embedded change(s) will not be transferred before the embedded copy is removed.";
			int dirtyOverwriteCount = _plan.Differences.Count(difference =>
				difference.IsRepositoryDirty && _selectedPaths.Contains(difference.RelativePath));
			string overwriteWarning = dirtyOverwriteCount == 0
				? string.Empty
				: $"\n\nWARNING: {dirtyOverwriteCount} selected file(s) already have Git changes in the repository and will be overwritten.";
			if (!EditorUtility.DisplayDialog(
				"Confirm embedded package conversion",
				$"Embedded directory to remove:\n{_plan.EmbeddedRoot}\n\nReplacement repository:\n{_plan.PackageRoot}\n\nSelected transfers:\n{selectedSummary}\n\n{discardedWarning}{overwriteWarning}",
				"Convert",
				"Cancel"))
			{
				return;
			}

			if (!PackageHubEmbeddedConversion.TryExecute(_package, _plan, _selectedPaths, out string resultMessage))
			{
				SetMessage(resultMessage, true);
				return;
			}

			_convertButton.SetEnabled(false);
			SetMessage(resultMessage, false);
			_onCompleted?.Invoke(resultMessage);
		}

		private void AddSummaryRow(string label, string value)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-info-row");
			Label labelElement = new Label(label);
			labelElement.AddToClassList("package-hub-info-label");
			Label valueElement = new Label(value);
			valueElement.AddToClassList("package-hub-info-value");
			row.Add(labelElement);
			row.Add(valueElement);
			_summary.Add(row);
		}

		private void SetMessage(string message, bool isError)
		{
			_statusMessage.text = message ?? string.Empty;
			_statusMessage.EnableInClassList("package-hub-review-message--error", isError);
			_statusMessage.style.display = string.IsNullOrWhiteSpace(message)
				? DisplayStyle.None
				: DisplayStyle.Flex;
		}

		private static string GetKindLabel(PackageHubEmbeddedDifference difference)
		{
			string label;
			switch (difference.Kind)
			{
				case PackageHubEmbeddedDifferenceKind.Modified:
					label = "Modified";
					break;
				case PackageHubEmbeddedDifferenceKind.EmbeddedOnly:
					label = "Only in embedded";
					break;
				case PackageHubEmbeddedDifferenceKind.UntrackedRepository:
					label = "Untracked in repository";
					break;
				default:
					label = "Only in repository";
					break;
			}

			if (difference.IsBinary)
			{
				label += " · binary";
			}
			else if (difference.IsRepositoryUntracked && difference.Kind != PackageHubEmbeddedDifferenceKind.UntrackedRepository)
			{
				label += " · repository file untracked";
			}

			return label;
		}

		private static string FormatPathSummary(IEnumerable<string> paths)
		{
			string[] ordered = paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
			const int maximumVisiblePaths = 12;
			string summary = string.Join("\n", ordered.Take(maximumVisiblePaths));
			return ordered.Length > maximumVisiblePaths
				? $"{summary}\n… and {ordered.Length - maximumVisiblePaths} more"
				: summary;
		}
	}
}
