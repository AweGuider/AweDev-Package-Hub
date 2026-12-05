using System;
using System.Collections.Generic;
using System.Linq;

using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubEmbeddedConversionView : VisualElement
	{
		private enum TransferDecision
		{
			Unresolved,
			KeepRepository,
			UseEmbedded
		}

		private readonly VisualElement _body;
		private readonly Dictionary<string, TransferDecision> _decisions =
			new Dictionary<string, TransferDecision>(StringComparer.OrdinalIgnoreCase);
		private readonly Dictionary<string, Label> _decisionLabels =
			new Dictionary<string, Label>(StringComparer.OrdinalIgnoreCase);
		private readonly Dictionary<string, VisualElement> _fileRows =
			new Dictionary<string, VisualElement>(StringComparer.OrdinalIgnoreCase);
		private readonly string _localRepositoryPath;
		private readonly Action _onBack;
		private readonly Action<string> _onCompleted;
		private readonly PackageHubPackageDefinition _package;
		private readonly Label _stepLabel;

		private PackageHubEmbeddedConversionPlan _plan;
		private Button _applyButton;
		private bool _automaticFilesExpanded;
		private Button _continueButton;
		private Button _discardButton;
		private VisualElement _previewPane;
		private Label _progressLabel;
		private string _selectedPath;
		private bool _showingConfirmation;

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
			header.AddToClassList("package-hub-conversion-header");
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

			_stepLabel = new Label();
			_stepLabel.AddToClassList("package-hub-conversion-step");
			header.Add(_stepLabel);
			Add(header);

			_body = new VisualElement();
			_body.AddToClassList("package-hub-conversion-body");
			Add(_body);
			RefreshState();
		}

		public void RefreshState()
		{
			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(_package);
			if (!PackageHubEmbeddedConversion.TryBuildPlan(_package, state, _localRepositoryPath, out _plan, out string failureReason))
			{
				DrawFailure(failureReason);
				return;
			}

			HashSet<string> currentPaths = new HashSet<string>(
				_plan.Differences.Where(difference => difference.CanTransfer).Select(difference => difference.RelativePath),
				StringComparer.OrdinalIgnoreCase);
			foreach (string stalePath in _decisions.Keys.Where(path => !currentPaths.Contains(path)).ToArray())
			{
				_decisions.Remove(stalePath);
			}

			foreach (string path in currentPaths)
			{
				if (!_decisions.ContainsKey(path))
				{
					_decisions[path] = TransferDecision.Unresolved;
				}
			}

			if (!string.IsNullOrWhiteSpace(_selectedPath) && !_plan.TryGetDifference(_selectedPath, out _))
			{
				_selectedPath = null;
			}

			if (_showingConfirmation && HasUnresolvedDecisions())
			{
				_showingConfirmation = false;
			}

			DrawCurrentStep();
		}

		private void DrawCurrentStep()
		{
			_body.Clear();
			if (_showingConfirmation)
			{
				DrawConfirmation();
			}
			else
			{
				DrawComparison();
			}
		}

		private void DrawFailure(string failureReason)
		{
			_stepLabel.text = "Unavailable";
			_body.Clear();
			Label message = new Label(failureReason);
			message.AddToClassList("package-hub-review-message");
			message.AddToClassList("package-hub-review-message--error");
			_body.Add(message);
		}

		private void DrawComparison()
		{
			_body.Clear();
			_fileRows.Clear();
			_decisionLabels.Clear();
			_stepLabel.text = "Step 1 of 2 · Compare files";
			AddNotice("Review each changed file. Nothing is copied or removed until the next step is confirmed.");

			PackageHubEmbeddedDifference[] transferable = _plan.Differences.Where(difference => difference.CanTransfer).ToArray();
			PackageHubEmbeddedDifference[] repositoryOnly = _plan.Differences.Where(difference => !difference.CanTransfer).ToArray();
			VisualElement comparison = new VisualElement();
			comparison.AddToClassList("package-hub-conversion-comparison");
			VisualElement filesPane = new VisualElement();
			filesPane.AddToClassList("package-hub-conversion-files");
			Label fileTitle = new Label($"Files requiring a choice ({transferable.Length})");
			fileTitle.AddToClassList("package-hub-review-section-title");
			filesPane.Add(fileTitle);
			ScrollView fileScroll = new ScrollView(ScrollViewMode.Vertical);
			fileScroll.AddToClassList("package-hub-review-file-scroll");
			foreach (PackageHubEmbeddedDifference difference in transferable)
			{
				fileScroll.Add(CreateDecisionRow(difference));
			}

			if (transferable.Length == 0)
			{
				AddMutedText(fileScroll, "No embedded file differences require a decision.");
			}

			if (repositoryOnly.Length > 0)
			{
				Foldout automatic = new Foldout
				{
					text = $"Shared-only files ({repositoryOnly.Length})",
					tooltip = "These files exist only in the shared package and remain unchanged.",
					value = _automaticFilesExpanded
				};
				automatic.AddToClassList("package-hub-review-group");
				automatic.RegisterValueChangedCallback(change => _automaticFilesExpanded = change.newValue);
				foreach (PackageHubEmbeddedDifference difference in repositoryOnly)
				{
					automatic.Add(CreateAutomaticRow(difference));
				}
				fileScroll.Add(automatic);
			}
			filesPane.Add(fileScroll);
			comparison.Add(filesPane);

			_previewPane = new VisualElement();
			_previewPane.AddToClassList("package-hub-conversion-preview");
			comparison.Add(_previewPane);
			_body.Add(comparison);
			DrawPreview();

			VisualElement footer = new VisualElement();
			footer.AddToClassList("package-hub-conversion-footer");
			_progressLabel = new Label();
			_progressLabel.AddToClassList("package-hub-muted-text");
			footer.Add(_progressLabel);
			_continueButton = new Button(ShowConfirmation) { text = "Continue to confirmation" };
			_continueButton.AddToClassList("package-hub-primary-button");
			footer.Add(_continueButton);
			_body.Add(footer);
			UpdateProgress();
		}

		private VisualElement CreateDecisionRow(PackageHubEmbeddedDifference difference)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-conversion-file");
			row.EnableInClassList(
				"package-hub-conversion-file--selected",
				string.Equals(_selectedPath, difference.RelativePath, StringComparison.OrdinalIgnoreCase));
			_fileRows[difference.RelativePath] = row;

			VisualElement heading = new VisualElement();
			heading.AddToClassList("package-hub-conversion-file-heading");
			Button fileButton = new Button(() => SelectFile(difference.RelativePath))
			{
				text = difference.RelativePath,
				tooltip = difference.RelativePath
			};
			fileButton.AddToClassList("package-hub-conversion-file-button");
			heading.Add(fileButton);
			Label decisionLabel = new Label();
			decisionLabel.AddToClassList("package-hub-conversion-file-decision");
			heading.Add(decisionLabel);
			row.Add(heading);
			_decisionLabels[difference.RelativePath] = decisionLabel;
			UpdateDecisionLabel(difference.RelativePath);

			string note = GetFileNote(difference);
			if (!string.IsNullOrWhiteSpace(note))
			{
				Label noteLabel = new Label(note);
				noteLabel.AddToClassList("package-hub-conversion-file-kind");
				row.Add(noteLabel);
			}
			return row;
		}

		private VisualElement CreateAutomaticRow(PackageHubEmbeddedDifference difference)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-conversion-automatic-file");
			row.EnableInClassList(
				"package-hub-conversion-file--selected",
				string.Equals(_selectedPath, difference.RelativePath, StringComparison.OrdinalIgnoreCase));
			_fileRows[difference.RelativePath] = row;
			Button fileButton = new Button(() => SelectFile(difference.RelativePath))
			{
				text = difference.RelativePath,
				tooltip = difference.RelativePath
			};
			fileButton.AddToClassList("package-hub-review-file-button");
			row.Add(fileButton);
			return row;
		}

		private void DrawPreview()
		{
			_previewPane.Clear();
			_applyButton = null;
			_discardButton = null;
			Label title = new Label(string.IsNullOrWhiteSpace(_selectedPath) ? "Select a file to compare" : _selectedPath);
			title.AddToClassList("package-hub-review-section-title");
			_previewPane.Add(title);

			PackageHubSemanticDiffView preview = new PackageHubSemanticDiffView();
			if (string.IsNullOrWhiteSpace(_selectedPath) ||
				!_plan.TryGetDifference(_selectedPath, out PackageHubEmbeddedDifference selected))
			{
				preview.SetContent("Select a file to review its differences.");
				_previewPane.Add(preview);
				return;
			}

			if (selected.CanTransfer)
			{
				Label direction = new Label(
					"If applied: red − lines are removed from the shared package; green + lines are added.");
				direction.AddToClassList("package-hub-conversion-diff-direction");
				_previewPane.Add(direction);

				VisualElement choices = new VisualElement();
				choices.AddToClassList("package-hub-conversion-choices");
				_discardButton = new Button(() => SetDecision(_selectedPath, TransferDecision.KeepRepository))
				{
					text = "Discard changes",
					tooltip = "Leave the shared package unchanged and discard this project's version during conversion."
				};
				_discardButton.AddToClassList("package-hub-conversion-choice");
				choices.Add(_discardButton);
				_applyButton = new Button(() => SetDecision(_selectedPath, TransferDecision.UseEmbedded))
				{
					text = "Apply changes",
					tooltip = "Copy this project's version into the shared package."
				};
				_applyButton.AddToClassList("package-hub-conversion-choice");
				_applyButton.AddToClassList("package-hub-conversion-choice--apply");
				choices.Add(_applyButton);
				_previewPane.Add(choices);
				UpdatePreviewDecisionState();
			}

			PackageHubCommandResult result = PackageHubEmbeddedConversion.GetPreview(_plan, selected.RelativePath);
			preview.SetContent(result.IsSuccessful ? result.StandardOutput : result.CombinedOutput);
			_previewPane.Add(preview);
		}

		private void SelectFile(string path)
		{
			if (_fileRows.TryGetValue(_selectedPath ?? string.Empty, out VisualElement previousRow))
			{
				previousRow.RemoveFromClassList("package-hub-conversion-file--selected");
			}

			_selectedPath = path;
			if (_fileRows.TryGetValue(_selectedPath, out VisualElement selectedRow))
			{
				selectedRow.AddToClassList("package-hub-conversion-file--selected");
			}
			DrawPreview();
		}

		private void SetDecision(string path, TransferDecision decision)
		{
			_decisions[path] = decision;
			UpdateDecisionLabel(path);
			UpdatePreviewDecisionState();
			UpdateProgress();
		}

		private void UpdateDecisionLabel(string path)
		{
			if (!_decisionLabels.TryGetValue(path, out Label label) || !_decisions.TryGetValue(path, out TransferDecision decision))
			{
				return;
			}

			label.text = decision == TransferDecision.UseEmbedded
				? "Apply"
				: decision == TransferDecision.KeepRepository
					? "Discard"
					: "Undecided";
			label.EnableInClassList("package-hub-conversion-file-decision--apply", decision == TransferDecision.UseEmbedded);
			label.EnableInClassList("package-hub-conversion-file-decision--discard", decision == TransferDecision.KeepRepository);
		}

		private void UpdatePreviewDecisionState()
		{
			if (_applyButton == null || _discardButton == null || !_decisions.TryGetValue(_selectedPath ?? string.Empty, out TransferDecision decision))
			{
				return;
			}

			_applyButton.EnableInClassList("package-hub-conversion-choice--selected", decision == TransferDecision.UseEmbedded);
			_discardButton.EnableInClassList("package-hub-conversion-choice--selected", decision == TransferDecision.KeepRepository);
		}

		private void UpdateProgress()
		{
			if (_progressLabel == null || _continueButton == null)
			{
				return;
			}

			int unresolved = CountDecisions(TransferDecision.Unresolved);
			_progressLabel.text = unresolved == 0
				? "All file decisions are complete."
				: $"{unresolved} file decision{(unresolved == 1 ? string.Empty : "s")} remaining";
			_continueButton.SetEnabled(unresolved == 0);
		}

		private void ShowConfirmation()
		{
			if (HasUnresolvedDecisions())
			{
				DrawComparison();
				return;
			}
			_showingConfirmation = true;
			DrawCurrentStep();
		}

		private void DrawConfirmation()
		{
			_stepLabel.text = "Step 2 of 2 · Confirm conversion";
			AddNotice(
				"Review the complete plan below. Confirming will copy the selected embedded files, " +
				"remove the embedded package, and switch this project to Local Development.");
			VisualElement summary = CreateCard("Decision summary");
			AddInfoRow(summary, "Apply project changes", CountDecisions(TransferDecision.UseEmbedded).ToString());
			AddInfoRow(summary, "Discard project changes", CountDecisions(TransferDecision.KeepRepository).ToString());
			AddInfoRow(summary, "Repository-only files kept", _plan.Differences.Count(difference => !difference.CanTransfer).ToString());
			_body.Add(summary);

			VisualElement decisions = CreateCard("File decisions");
			foreach (PackageHubEmbeddedDifference difference in _plan.Differences.Where(item => item.CanTransfer))
			{
				string decision = _decisions[difference.RelativePath] == TransferDecision.UseEmbedded
					? "Apply changes"
					: "Discard changes";
				AddInfoRow(decisions, decision, difference.RelativePath);
			}
			_body.Add(decisions);

			VisualElement plan = CreateCard("Conversion plan");
			AddPlanStep(plan, "1", $"Copy {CountDecisions(TransferDecision.UseEmbedded)} selected file(s) into the shared repository.");
			AddPlanStep(plan, "2", $"Remove the embedded package at {_plan.EmbeddedRoot}.");
			AddPlanStep(plan, "3", $"Set the project dependency to file:{_plan.PackageRoot.Replace('\\', '/')}.");
			_body.Add(plan);

			VisualElement actions = new VisualElement();
			actions.AddToClassList("package-hub-conversion-confirm-actions");
			Button backButton = new Button(() => { _showingConfirmation = false; DrawCurrentStep(); }) { text = "Back to file decisions" };
			backButton.AddToClassList("package-hub-secondary-button");
			actions.Add(backButton);
			Button convertButton = new Button(Convert) { text = "Confirm and convert" };
			convertButton.AddToClassList("package-hub-primary-button");
			actions.Add(convertButton);
			_body.Add(actions);
		}

		private void Convert()
		{
			if (HasUnresolvedDecisions())
			{
				_showingConfirmation = false;
				DrawComparison();
				return;
			}

			string[] selectedPaths = _decisions.Where(pair => pair.Value == TransferDecision.UseEmbedded).Select(pair => pair.Key).ToArray();
			if (!PackageHubEmbeddedConversion.TryExecute(_package, _plan, selectedPaths, out string resultMessage))
			{
				Label message = new Label(resultMessage);
				message.AddToClassList("package-hub-review-message");
				message.AddToClassList("package-hub-review-message--error");
				_body.Insert(0, message);
				return;
			}
			_onCompleted?.Invoke(resultMessage);
		}

		private void AddNotice(string text)
		{
			Label notice = new Label(text);
			notice.AddToClassList("package-hub-review-message");
			_body.Add(notice);
		}

		private static VisualElement CreateCard(string title)
		{
			VisualElement card = new VisualElement();
			card.AddToClassList("package-hub-card");
			Label heading = new Label(title);
			heading.AddToClassList("package-hub-card-title");
			card.Add(heading);
			return card;
		}

		private static void AddInfoRow(VisualElement parent, string label, string value)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-info-row");
			Label labelElement = new Label(label);
			labelElement.AddToClassList("package-hub-info-label");
			Label valueElement = new Label(value);
			valueElement.AddToClassList("package-hub-info-value");
			row.Add(labelElement);
			row.Add(valueElement);
			parent.Add(row);
		}

		private static void AddPlanStep(VisualElement parent, string number, string text)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-conversion-plan-step");
			Label index = new Label(number);
			index.AddToClassList("package-hub-conversion-plan-number");
			row.Add(index);
			Label description = new Label(text);
			description.AddToClassList("package-hub-info-value");
			row.Add(description);
			parent.Add(row);
		}

		private static void AddMutedText(VisualElement parent, string text)
		{
			Label label = new Label(text);
			label.AddToClassList("package-hub-muted-text");
			parent.Add(label);
		}

		private int CountDecisions(TransferDecision decision)
		{
			return _decisions.Count(pair => pair.Value == decision);
		}

		private bool HasUnresolvedDecisions()
		{
			return _decisions.Any(pair => pair.Value == TransferDecision.Unresolved);
		}

		private static string GetFileNote(PackageHubEmbeddedDifference difference)
		{
			List<string> notes = new List<string>();
			if (difference.Kind == PackageHubEmbeddedDifferenceKind.EmbeddedOnly)
			{
				notes.Add("New in project");
			}

			if (difference.IsBinary)
			{
				notes.Add("Binary file");
			}

			if (difference.IsRepositoryDirty)
			{
				notes.Add("Shared file has Git changes");
			}

			return string.Join(" · ", notes);
		}
	}
}
