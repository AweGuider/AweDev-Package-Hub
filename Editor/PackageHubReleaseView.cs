using System;
using System.Linq;

using UnityEngine;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubReleaseView : VisualElement
	{
		private readonly Action _onBack;
		private readonly Action<string> _onReleaseVersionChanged;
		private readonly PackageHubPackageDefinition _package;
		private readonly string _repositoryPath;
		private readonly VisualElement _content;
		private readonly Label _message;

		private string _releaseVersion;

		public PackageHubReleaseView(
			PackageHubPackageDefinition package,
			string repositoryPath,
			string releaseVersion,
			Action onBack,
			Action<string> onReleaseVersionChanged)
		{
			_package = package;
			_repositoryPath = repositoryPath;
			_releaseVersion = releaseVersion;
			_onBack = onBack;
			_onReleaseVersionChanged = onReleaseVersionChanged;

			AddToClassList("package-hub-release");
			VisualElement header = new VisualElement();
			header.AddToClassList("package-hub-review-header");
			Button backButton = new Button(_onBack) { text = "‹ Back" };
			backButton.AddToClassList("package-hub-review-back");
			header.Add(backButton);
			VisualElement heading = new VisualElement();
			heading.AddToClassList("package-hub-review-heading");
			Label title = new Label("Prepare Release");
			title.AddToClassList("package-hub-review-title");
			heading.Add(title);
			header.Add(heading);
			Button refreshButton = new Button(RefreshState) { text = "Refresh" };
			refreshButton.AddToClassList("package-hub-secondary-button");
			header.Add(refreshButton);
			Add(header);

			_message = new Label();
			_message.AddToClassList("package-hub-review-message");
			Add(_message);
			_content = new VisualElement();
			Add(_content);

			RefreshState();
		}

		public void RefreshState()
		{
			_content.Clear();
			SetMessage(null, false);
			if (!PackageHubGitClient.TryGetRepositoryRoot(_repositoryPath, out string repositoryRoot, out string repositoryFailure))
			{
				SetMessage(repositoryFailure, true);
				return;
			}

			if (!PackageHubReleaseVersion.TryReadManifest(repositoryRoot, out _, out string currentVersion, out string manifestFailure))
			{
				SetMessage(manifestFailure, true);
				return;
			}

			if (!PackageHubReleaseVersion.TryNormalize(_releaseVersion, out string normalizedReleaseVersion, out _))
			{
				PackageHubReleaseVersion.TryIncrement(
					currentVersion,
					PackageHubVersionIncrement.Patch,
					out normalizedReleaseVersion,
					out _);
			}

			_releaseVersion = normalizedReleaseVersion;
			DrawVersionCard(currentVersion);
			if (!PackageHubGitClient.TryBuildReleasePlan(
				_package,
				_repositoryPath,
				_releaseVersion,
				out PackageHubReleasePlan plan,
				out string preflightFailure))
			{
				SetMessage(preflightFailure, true);
				return;
			}

			DrawPreflight(plan);
			if (!PackageHubReleaseStateStore.TryLoad(
				_package.Id,
				plan.Tag,
				_package.SupportedUnityVersions,
				out PackageHubReleaseState releaseState,
				out string stateFailure))
			{
				SetMessage(stateFailure, true);
				return;
			}

			DrawValidation(releaseState);
			bool validationReady = releaseState.Validations.All(record =>
				record.Status == PackageHubValidationStatus.Passed || record.OverrideApproved);
			if (plan.IsReady && validationReady)
			{
				DrawReleasePlan(plan);
			}
			else
			{
				AddMutedText(
					_content,
					"Resolve failed preflight checks and either provide validation evidence or explicitly override each Not Run version before continuing.");
			}
		}

		private void DrawVersionCard(string currentVersion)
		{
			VisualElement card = CreateCard("Release version");
			AddInfoRow(card, "Current", currentVersion);
			VisualElement presets = new VisualElement();
			presets.AddToClassList("package-hub-release-presets");
			AddPresetButton(presets, "Patch", currentVersion, PackageHubVersionIncrement.Patch);
			AddPresetButton(presets, "Minor", currentVersion, PackageHubVersionIncrement.Minor);
			AddPresetButton(presets, "Major", currentVersion, PackageHubVersionIncrement.Major);
			card.Add(presets);

			TextField releaseVersionField = new TextField("Release version")
			{
				value = _releaseVersion
			};
			releaseVersionField.AddToClassList("package-hub-field");
			releaseVersionField.RegisterCallback<FocusOutEvent>(_ => ApplyReleaseVersion(releaseVersionField.value));
			card.Add(releaseVersionField);
			AddInfoRow(card, "Tag", $"v{_releaseVersion}");
			_content.Add(card);
		}

		private void AddPresetButton(
			VisualElement parent,
			string label,
			string currentVersion,
			PackageHubVersionIncrement increment)
		{
			Button button = new Button(() =>
			{
				if (PackageHubReleaseVersion.TryIncrement(currentVersion, increment, out string version, out string failureReason))
				{
					ApplyReleaseVersion(version);
				}
				else
				{
					SetMessage(failureReason, true);
				}
			})
			{
				text = label
			};
			button.AddToClassList("package-hub-secondary-button");
			parent.Add(button);
		}

		private void ApplyReleaseVersion(string value)
		{
			if (!PackageHubReleaseVersion.TryNormalize(value, out string version, out string failureReason))
			{
				SetMessage(failureReason, true);
				return;
			}

			if (_releaseVersion == version)
			{
				return;
			}

			_releaseVersion = version;
			_onReleaseVersionChanged?.Invoke(version);
			RefreshState();
		}

		private void DrawPreflight(PackageHubReleasePlan plan)
		{
			VisualElement card = CreateCard("Release preflight");
			AddInfoRow(card, "Repository", plan.RepositoryRoot);
			AddInfoRow(card, "Remote", string.IsNullOrWhiteSpace(plan.RemoteName) ? "Not available" : plan.RemoteName);
			foreach (PackageHubReleaseCheck check in plan.Checks)
			{
				VisualElement row = new VisualElement();
				row.AddToClassList("package-hub-release-check");
				Label state = new Label(check.Passed ? "✓" : "!");
				state.AddToClassList(check.Passed ? "package-hub-release-check--passed" : "package-hub-release-check--failed");
				row.Add(state);
				VisualElement text = new VisualElement();
				text.AddToClassList("package-hub-release-check-text");
				Label title = new Label(check.Label);
				title.AddToClassList("package-hub-release-check-title");
				text.Add(title);
				Label detail = new Label(check.Detail);
				detail.AddToClassList("package-hub-muted-text");
				text.Add(detail);
				row.Add(text);
				card.Add(row);
			}

			_content.Add(card);
		}

		private void DrawValidation(PackageHubReleaseState releaseState)
		{
			VisualElement card = CreateCard("Unity validation");
			AddMutedText(card, $"Current editor: {Application.unityVersion}. Missing evidence blocks release unless explicitly recorded below.");
			foreach (PackageHubValidationRecord record in releaseState.Validations)
			{
				VisualElement row = new VisualElement();
				row.AddToClassList("package-hub-release-validation");
				VisualElement text = new VisualElement();
				text.AddToClassList("package-hub-release-check-text");
				Label title = new Label($"Unity {record.UnityVersion}  ·  {GetValidationStatus(record.Status)}");
				title.AddToClassList("package-hub-release-check-title");
				text.Add(title);
				Label evidence = new Label(GetEvidence(record));
				evidence.AddToClassList("package-hub-muted-text");
				text.Add(evidence);
				row.Add(text);
				if (record.Status != PackageHubValidationStatus.Passed)
				{
					Toggle overrideToggle = new Toggle("Override")
					{
						value = record.OverrideApproved
					};
					overrideToggle.tooltip = "Explicitly allow release without validation evidence for this Unity version.";
					overrideToggle.RegisterValueChangedCallback(change => SetValidationOverride(releaseState, record, change.newValue));
					row.Add(overrideToggle);
				}

				card.Add(row);
			}

			_content.Add(card);
		}

		private void SetValidationOverride(
			PackageHubReleaseState releaseState,
			PackageHubValidationRecord record,
			bool approved)
		{
			record.OverrideApproved = approved;
			record.OverrideReason = approved ? "Explicit user override: required Unity validation evidence is missing." : null;
			record.OverrideTimestampUtc = approved ? DateTime.UtcNow.ToString("O") : null;
			if (!PackageHubReleaseStateStore.TrySave(releaseState, out string failureReason))
			{
				SetMessage(failureReason, true);
				return;
			}

			PackageHubOperationLog.Append(
				approved ? "release validation override approved" : "release validation override removed",
				_repositoryPath,
				0,
				$"{_package.Id} {releaseState.Tag} Unity {record.UnityVersion}: {record.OverrideReason ?? "override removed"}");
			RefreshState();
		}

		private void DrawReleasePlan(PackageHubReleasePlan plan)
		{
			VisualElement card = CreateCard("Final release plan");
			string[] steps =
			{
				$"1. Prepare package.json for {plan.ReleaseVersion} and return it to Review & Commit.",
				$"2. Push the prepared '{_package.DevelopmentBranch}' commit.",
				$"3. Fast-forward and push '{_package.ReleaseBranch}'.",
				$"4. Create and push lightweight tag '{plan.Tag}'.",
				$"5. Switch this project to Git tag '{plan.Tag}'.",
				"6. Review the consumer manifest and lock file as a separate Project Update commit."
			};
			foreach (string step in steps)
			{
				Label row = new Label(step);
				row.AddToClassList("package-hub-release-plan-step");
				card.Add(row);
			}

			AddMutedText(card, "The plan is ready. Publication remains unavailable until the final release-execution checkpoint is implemented.");
			_content.Add(card);
		}

		private static string GetValidationStatus(PackageHubValidationStatus status)
		{
			switch (status)
			{
				case PackageHubValidationStatus.Passed:
					return "Passed";
				case PackageHubValidationStatus.Failed:
					return "Failed";
				default:
					return "Not Run";
			}
		}

		private static string GetEvidence(PackageHubValidationRecord record)
		{
			string evidence = string.IsNullOrWhiteSpace(record.Evidence) ? "No evidence recorded." : record.Evidence;
			if (!string.IsNullOrWhiteSpace(record.TimestampUtc))
			{
				evidence += $" Evidence: {record.TimestampUtc}.";
			}
			if (record.OverrideApproved)
			{
				evidence += $" Override recorded: {record.OverrideTimestampUtc}.";
			}

			return evidence;
		}

		private static VisualElement CreateCard(string title)
		{
			VisualElement card = new VisualElement();
			card.AddToClassList("package-hub-card");
			Label titleLabel = new Label(title);
			titleLabel.AddToClassList("package-hub-card-title");
			card.Add(titleLabel);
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

		private static void AddMutedText(VisualElement parent, string text)
		{
			Label label = new Label(text);
			label.AddToClassList("package-hub-muted-text");
			parent.Add(label);
		}

		private void SetMessage(string message, bool isError)
		{
			_message.text = message ?? string.Empty;
			_message.EnableInClassList("package-hub-review-message--error", isError);
			_message.style.display = string.IsNullOrWhiteSpace(message)
				? DisplayStyle.None
				: DisplayStyle.Flex;
		}
	}
}
