using System;

using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubPushView : VisualElement
	{
		private readonly Action _onBack;
		private readonly Action<bool, string> _onPushCompleted;
		private readonly string _repositoryPath;
		private readonly VisualElement _content;
		private readonly Label _message;

		private PackageHubPushPlan _plan;

		public PackageHubPushView(
			string repositoryPath,
			Action onBack,
			Action<bool, string> onPushCompleted)
		{
			_repositoryPath = repositoryPath;
			_onBack = onBack;
			_onPushCompleted = onPushCompleted;

			AddToClassList("package-hub-push");
			VisualElement header = new VisualElement();
			header.AddToClassList("package-hub-review-header");
			Button backButton = new Button(_onBack) { text = "‹ Back" };
			backButton.AddToClassList("package-hub-review-back");
			header.Add(backButton);
			VisualElement heading = new VisualElement();
			heading.AddToClassList("package-hub-review-heading");
			Label title = new Label("Confirm Push");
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
			if (!PackageHubGitClient.TryBuildPushPlan(_repositoryPath, out _plan, out string failureReason))
			{
				SetMessage(failureReason, true);
				return;
			}

			VisualElement destinationCard = CreateCard("Destination");
			AddInfoRow(destinationCard, "Repository", _plan.RepositoryRoot);
			AddInfoRow(destinationCard, "Local branch", _plan.LocalBranch);
			AddInfoRow(destinationCard, "Upstream", _plan.Upstream);
			_content.Add(destinationCard);

			VisualElement statusCard = CreateCard("Push status");
			AddInfoRow(statusCard, "Ahead / behind", $"{_plan.Ahead} / {_plan.Behind}");
			AddInfoRow(statusCard, "Working tree", _plan.IsDirty ? "Dirty" : "Clean");
			_content.Add(statusCard);

			VisualElement commitsCard = CreateCard($"Outgoing commits ({_plan.OutgoingCommits.Count})");
			if (_plan.OutgoingCommits.Count == 0)
			{
				AddMutedText(commitsCard, "No outgoing commits.");
			}
			else
			{
				foreach (string commit in _plan.OutgoingCommits)
				{
					Label commitLabel = new Label(commit);
					commitLabel.AddToClassList("package-hub-push-commit");
					commitsCard.Add(commitLabel);
				}
			}

			_content.Add(commitsCard);
			if (!_plan.CanPush)
			{
				SetMessage(_plan.BlockReason, true);
				return;
			}

			Button pushButton = new Button(Push)
			{
				text = _plan.OutgoingCommits.Count == 1 ? "Push 1 Commit" : $"Push {_plan.OutgoingCommits.Count} Commits"
			};
			pushButton.AddToClassList("package-hub-primary-button");
			_content.Add(pushButton);
		}

		private void Push()
		{
			PackageHubCommandResult result = PackageHubGitClient.Push(_plan);
			_onPushCompleted?.Invoke(
				result.IsSuccessful,
				result.IsSuccessful ? $"Pushed {_plan.OutgoingCommits.Count} commit{(_plan.OutgoingCommits.Count == 1 ? string.Empty : "s")} to {_plan.Upstream}." : result.CombinedOutput);
			if (!result.IsSuccessful)
			{
				RefreshState();
				SetMessage(result.CombinedOutput, true);
			}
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
