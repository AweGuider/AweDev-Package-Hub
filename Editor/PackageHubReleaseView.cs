using System;
using System.IO;
using System.Linq;

using UnityEditor;

using UnityEngine;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubReleaseView : VisualElement
	{
		private readonly Action _onBack;
		private readonly Action<string> _onReleaseVersionChanged;
		private readonly Action<string> _onReview;
		private readonly Action _onProjectUpdate;
		private readonly Action<bool> _onPublishingChanged;
		private readonly Button _backButton;
		private readonly Button _refreshButton;
		private readonly PackageHubPackageDefinition _package;
		private readonly string _repositoryPath;
		private readonly VisualElement _content;
		private readonly Label _message;

		private string _releaseVersion;
		private string _completedTag;

		public PackageHubReleaseView(
			PackageHubPackageDefinition package,
			string repositoryPath,
			string releaseVersion,
			Action onBack,
			Action<string> onReleaseVersionChanged,
			Action<string> onReview,
			Action onProjectUpdate,
			Action<bool> onPublishingChanged)
		{
			_package = package;
			_repositoryPath = repositoryPath;
			_releaseVersion = releaseVersion;
			_onBack = onBack;
			_onReleaseVersionChanged = onReleaseVersionChanged;
			_onReview = onReview;
			_onProjectUpdate = onProjectUpdate;
			_onPublishingChanged = onPublishingChanged;

			AddToClassList("package-hub-release");
			VisualElement header = new VisualElement();
			header.AddToClassList("package-hub-review-header");
			_backButton = new Button(_onBack) { text = "‹ Back" };
			_backButton.AddToClassList("package-hub-review-back");
			header.Add(_backButton);
			VisualElement heading = new VisualElement();
			heading.AddToClassList("package-hub-review-heading");
			Label title = new Label("Prepare Release");
			title.AddToClassList("package-hub-review-title");
			heading.Add(title);
			header.Add(heading);
			_refreshButton = new Button(RefreshState) { text = "Refresh" };
			_refreshButton.AddToClassList("package-hub-secondary-button");
			header.Add(_refreshButton);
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
			bool publishing = PackageHubReleaseWorkflow.IsPublishing;
			_backButton.SetEnabled(!publishing);
			_refreshButton.SetEnabled(!publishing);
			if (publishing)
			{
				VisualElement card = CreateCard("Publishing release");
				Label step = new Label(PackageHubReleaseWorkflow.PublicationStatus);
				step.style.whiteSpace = WhiteSpace.Normal;
				card.Add(step);
				_content.Add(card);
				step.schedule.Execute(() => step.text = PackageHubReleaseWorkflow.PublicationStatus).Every(150);
				return;
			}

			if (!PackageHubReleaseStateStore.TryLoad(_package.Id, null, _package.SupportedUnityVersions, out var saved, out string loadFailure))
			{
				SetMessage(loadFailure, true);
				return;
			}

			if (saved.Execution?.Step == PackageHubReleaseStep.ProjectUpdate && _completedTag == saved.Tag)
			{
				DrawCompleted(saved.Execution);
				return;
			}

			if (saved.Execution?.IsActive == true)
			{
				DrawExecution(saved);
				return;
			}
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
			bool validationReady = PackageHubReleaseWorkflow.HasValidations(releaseState);
			if (plan.IsReady && validationReady)
			{
				AddAction(_content, "Prepare Version", () =>
				{
					if (PackageHubReleaseWorkflow.TryPrepare(_package, _repositoryPath, releaseState, plan.ReleaseVersion, out string failure))
					{
						_onReview(plan.Tag);
					}
					else
					{
						SetMessage(PackageHubOperationLog.Sanitize(failure), true);
					}
				});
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
			AddPresetButton(presets, "Major", currentVersion, PackageHubVersionIncrement.Major);
			AddPresetButton(presets, "Minor", currentVersion, PackageHubVersionIncrement.Minor);
			AddPresetButton(presets, "Patch", currentVersion, PackageHubVersionIncrement.Patch);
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
				if (record.Status == PackageHubValidationStatus.NotRun)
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

		private void DrawExecution(PackageHubReleaseState state)
		{
			PackageHubReleaseExecution release = state.Execution;
			VisualElement card = CreateCard($"Release {release.Tag}");
			AddInfoRow(card, "Repository", release.Root);
			AddInfoRow(card, "Remote", PackageHubOperationLog.Sanitize($"{release.Remote} · {release.GitUrl}"));
			AddInfoRow(card, "Next checkpoint", PackageHubReleaseWorkflow.DescribeStep(release.Step));
			_content.Add(card);
			if (release.Step == PackageHubReleaseStep.Review)
			{
				DrawValidation(state);
				string changelog = Path.Combine(release.Root, "CHANGELOG.md");
				if (File.Exists(changelog))
				{
					AddAction(card, "Open Changelog", () => UnityEditorInternal.InternalEditorUtility.OpenFileAtLineExternal(changelog, 1));
				}

				if (!PackageHubReleaseWorkflow.TryBuildConfirmation(_package, _repositoryPath, state, out var refs, out string failure))
				{
					SetMessage(PackageHubOperationLog.Sanitize(failure), true);
					AddAction(card, "Review & Commit", () =>
					{
						if (PackageHubReleaseWorkflow.TryWritePreparedVersion(_package, _repositoryPath, release, out string preparationFailure))
						{
							_onReview(release.Tag);
						}
						else
						{
							SetMessage(PackageHubOperationLog.Sanitize(preparationFailure), true);
						}
					});
					return;
				}

				string description =
					$"Commit {refs.Dev}\n\n1. Push {release.DevBranch} to {release.Remote} (was {refs.RemoteDev}).\n" +
					$"2. Fast-forward local {release.MainBranch} (was {refs.LocalMain}).\n" +
					$"3. Push {release.MainBranch} to {release.Remote} (was {refs.RemoteMain}).\n" +
					$"4. Create lightweight tag {release.Tag}.\n5. Push {release.Tag} to {release.Remote}.\n" +
					$"6. Switch this consumer to {release.Identifier}.\n7. Review Project Update separately.\n\n" +
					$"Outgoing commits\n{PackageHubGitClient.DescribeOutgoingRelease(release.Root, refs)}";
				AddMutedText(card, PackageHubOperationLog.Sanitize(description));
				AddAction(card, "Confirm and Publish", () =>
				{
					if (!EditorUtility.DisplayDialog($"Publish {release.Tag}?", PackageHubOperationLog.Sanitize(description), "Publish", "Cancel"))
					{
						return;
					}

					if (!PackageHubReleaseWorkflow.TryConfirm(_package, _repositoryPath, state, refs, out string confirmFailure))
					{
						SetMessage(PackageHubOperationLog.Sanitize(confirmFailure), true);
						return;
					}

					RunExecution(state);
				});
				return;
			}

			AddInfoRow(card, "Commit", release.Commit);
			string completed = string.Join(", ", new[] { "dev pushed", "local main advanced", "main pushed", "local tag created", "tag pushed" }
				.Take((int)release.Step - (int)PackageHubReleaseStep.PushDev));
			AddMutedText(card, completed.Length > 0 ? $"Verified checkpoints: {completed}." : "Publication is pending.");
			if (release.Step == PackageHubReleaseStep.SwitchConsumer)
			{
				if (PackageHubReleaseWorkflow.TryObserveConsumer(state, out _))
				{
					_content.Clear();
					DrawCompleted(release);
					return;
				}

				if (PackageHubOperationCoordinator.IsBusy)
				{
					AddMutedText(card, "Waiting for Unity to resolve the published tag.");
					return;
				}
			}

			if (release.LastFailure != null)
			{
				SetMessage(release.LastFailure, true);
			}
			else if (release.Step == PackageHubReleaseStep.SwitchConsumer && release.Attempted)
			{
				SetMessage(PackageHubOperationCoordinator.LastMessage, false);
			}

			Button resume = AddAction(card, "Resume Release", () => RunExecution(state));
			resume.SetEnabled(!PackageHubOperationCoordinator.IsBusy);
		}

		private void DrawCompleted(PackageHubReleaseExecution release)
		{
			_completedTag = release.Tag;
			VisualElement card = CreateCard($"Release {release.Tag} complete");
			AddMutedText(card, "The project is using the published tag. Review and commit the dependency update separately.");
			Button review = AddAction(card, "Review Project Update", _onProjectUpdate);
			review.AddToClassList("package-hub-primary-button");
			_content.Add(card);
		}

		private void RunExecution(PackageHubReleaseState state)
		{
			if (!PackageHubReleaseWorkflow.TryStartPublishing(_package, _repositoryPath, state, finished =>
				{
					_onPublishingChanged?.Invoke(false);
					if (state.Execution.Step == PackageHubReleaseStep.ProjectUpdate)
					{
						_completedTag = state.Execution.Tag;
					}

					if (panel == null)
					{
						return;
					}

					RefreshState();
					if (!string.IsNullOrWhiteSpace(finished))
					{
						SetMessage(PackageHubOperationLog.Sanitize(finished), true);
					}
				}, out string failure))
			{
				SetMessage(PackageHubOperationLog.Sanitize(failure), true);
				return;
			}

			_onPublishingChanged?.Invoke(true);
			RefreshState();
		}

		private static Button AddAction(VisualElement parent, string label, Action action)
		{
			Button button = new Button(action) { text = label };
			parent.Add(button);
			return button;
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
			Label valueElement = new Label(value) { tooltip = value };
			valueElement.AddToClassList("package-hub-info-value");
			valueElement.AddToClassList("package-hub-release-info-value");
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
