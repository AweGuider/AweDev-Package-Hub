using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubWindow : EditorWindow
	{
		private const float MinimumWindowHeight = 520f;
		private const float MinimumWindowWidth = 760f;
		private const float NavigationItemHeight = 48f;
		private const string LastSelectionKey = "AweDev.PackageHub.LastSelection";
		private const string ProjectUpdateEntryId = "project-update";
		private const string StyleSheetPath = "Packages/com.awedev.package-hub/Editor/PackageHubWindow.uss";
		private const string VisualTreePath = "Packages/com.awedev.package-hub/Editor/PackageHubWindow.uxml";

		private readonly Dictionary<string, string> _gitFailures = new Dictionary<string, string>(StringComparer.Ordinal);
		private readonly Dictionary<string, PackageHubGitStatus> _gitStatuses = new Dictionary<string, PackageHubGitStatus>(StringComparer.Ordinal);
		private readonly List<NavigationEntry> _navigationEntries = new List<NavigationEntry>();

		private VisualElement _detailContent;
		private Label _detailSubtitle;
		private Label _detailTitle;
		private Label _globalMessage;
		private ListView _navigationList;
		private PackageHubSettingsData _settings;
		private string _settingsFailure;
		private Button _settingsButton;
		private Button _operationLogButton;
		private Button _refreshButton;
		private PackageHubEmbeddedConversionView _conversionView;
		private PackageHubPushView _pushView;
		private PackageHubReleaseView _releaseView;
		private PackageHubReviewView _reviewView;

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

		private void OnFocus()
		{
			if (_navigationList != null)
			{
				if (_releaseView != null)
				{
					_releaseView.RefreshState();
					RefreshNavigationState();
				}
				else if (_pushView != null)
				{
					_pushView.RefreshState();
					RefreshNavigationState();
				}
				else if (_conversionView != null)
				{
					_conversionView.RefreshState();
					RefreshNavigationState();
				}
				else if (_reviewView != null)
				{
					_reviewView.RefreshState();
					RefreshNavigationState();
				}
				else
				{
					RefreshAll(false);
				}
			}
		}

		private void CreateGUI()
		{
			VisualTreeAsset visualTree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(VisualTreePath);
			StyleSheet styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
			if (visualTree == null || styleSheet == null)
			{
				rootVisualElement.Add(new Label("Package Hub UI assets could not be loaded."));
				Debug.LogError($"[Package Hub] Could not load UI assets '{VisualTreePath}' and '{StyleSheetPath}'.");
				return;
			}

			visualTree.CloneTree(rootVisualElement);
			rootVisualElement.styleSheets.Add(styleSheet);

			_navigationList = rootVisualElement.Q<ListView>("navigation-list");
			_detailTitle = rootVisualElement.Q<Label>("detail-title");
			_detailSubtitle = rootVisualElement.Q<Label>("detail-subtitle");
			_detailContent = rootVisualElement.Q<VisualElement>("detail-content");
			_globalMessage = rootVisualElement.Q<Label>("global-message");
			_refreshButton = rootVisualElement.Q<Button>("refresh-button");
			_operationLogButton = rootVisualElement.Q<Button>("operation-log-button");
			_settingsButton = rootVisualElement.Q<Button>("settings-button");

			ConfigureNavigation();
			_refreshButton.clicked += RefreshCurrentView;
			_operationLogButton.clicked += RevealOperationLog;
			_settingsButton.clicked += RevealSettings;

			RefreshAll(true);
		}

		private void ConfigureNavigation()
		{
			_navigationList.itemsSource = _navigationEntries;
			_navigationList.fixedItemHeight = NavigationItemHeight;
			_navigationList.selectionType = SelectionType.Single;
			_navigationList.makeItem = MakeNavigationItem;
			_navigationList.bindItem = BindNavigationItem;
			_navigationList.selectionChanged += HandleNavigationSelectionChanged;
		}

		private void RefreshCurrentView()
		{
			if (_releaseView != null)
			{
				_releaseView.RefreshState();
				RefreshNavigationState();
				return;
			}

			if (_pushView != null)
			{
				_pushView.RefreshState();
				RefreshNavigationState();
				return;
			}

			if (_conversionView != null)
			{
				_conversionView.RefreshState();
				RefreshNavigationState();
				return;
			}

			if (_reviewView != null)
			{
				_reviewView.RefreshState();
				RefreshNavigationState();
				return;
			}

			RefreshAll(false);
		}

		private static VisualElement MakeNavigationItem()
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-navigation-item");

			VisualElement text = new VisualElement();
			text.AddToClassList("package-hub-navigation-text");
			Label title = new Label { name = "navigation-title" };
			title.AddToClassList("package-hub-navigation-title");
			Label summary = new Label { name = "navigation-summary" };
			summary.AddToClassList("package-hub-navigation-summary");
			text.Add(title);
			text.Add(summary);

			Label attention = new Label("●") { name = "navigation-attention" };
			attention.tooltip = "Needs attention";
			attention.AddToClassList("package-hub-navigation-attention");

			row.Add(text);
			row.Add(attention);
			return row;
		}

		private void BindNavigationItem(VisualElement row, int index)
		{
			NavigationEntry entry = _navigationEntries[index];
			row.Q<Label>("navigation-title").text = entry.DisplayName;
			row.Q<Label>("navigation-summary").text = entry.Summary;
			row.Q<Label>("navigation-attention").style.display = entry.RequiresAttention
				? DisplayStyle.Flex
				: DisplayStyle.None;
		}

		private void HandleNavigationSelectionChanged(IEnumerable<object> selectedItems)
		{
			NavigationEntry entry = selectedItems.OfType<NavigationEntry>().FirstOrDefault();
			if (entry == null)
			{
				return;
			}

			SessionState.SetString(LastSelectionKey, entry.Id);
			DrawDetail(entry);
		}

		private void RefreshAll(bool selectInitialEntry)
		{
			LoadSettings();
			RefreshGitStates();
			BuildNavigationEntries();
			_navigationList.Rebuild();
			UpdateGlobalMessage();

			int selectedIndex = ResolveSelectionIndex(selectInitialEntry);
			if (selectedIndex >= 0)
			{
				_navigationList.SetSelection(selectedIndex);
				DrawDetail(_navigationEntries[selectedIndex]);
			}
			else
			{
				DrawEmptyDetail();
			}
		}

		private void LoadSettings()
		{
			if (!PackageHubSettingsStore.TryLoad(out _settings, out _settingsFailure))
			{
				_settings = null;
				return;
			}

			_settingsFailure = null;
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

		private void BuildNavigationEntries()
		{
			_navigationEntries.Clear();
			BuildProjectUpdateEntry();
			if (_settings == null)
			{
				return;
			}

			foreach (PackageHubPackageDefinition package in PackageHubCatalog.GetPackages(_settings))
			{
				PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package);
				bool requiresAttention = RequiresAttention(package.Id, state);
				_navigationEntries.Add(new NavigationEntry(
					package.Id,
					package.DisplayName,
					GetNavigationSummary(package.Id, state),
					requiresAttention,
					package));
			}
		}

		private bool RequiresAttention(string packageId, PackageHubPackageState state)
		{
			if (state.Mode == PackageHubMode.AttentionRequired ||
				state.Mode == PackageHubMode.EmbeddedCopy ||
				state.Mode == PackageHubMode.Unavailable)
			{
				return true;
			}

			return state.Mode == PackageHubMode.LocalDevelopment &&
				_gitStatuses.TryGetValue(packageId, out PackageHubGitStatus gitStatus) &&
				(!gitStatus.IsClean || gitStatus.Ahead > 0 || gitStatus.Behind > 0);
		}

		private string GetNavigationSummary(string packageId, PackageHubPackageState state)
		{
			if (state.Mode == PackageHubMode.LocalDevelopment &&
				_gitStatuses.TryGetValue(packageId, out PackageHubGitStatus gitStatus))
			{
				if (!gitStatus.IsClean)
				{
					return "Changes to review";
				}

				if (gitStatus.Behind > 0)
				{
					return $"Behind by {gitStatus.Behind}";
				}

				if (gitStatus.Ahead > 0)
				{
					return "Ready to push";
				}

				return "Local · up to date";
			}

			return state.Mode == PackageHubMode.Stable && !string.IsNullOrWhiteSpace(state.Version)
				? $"Stable · {state.Version}"
				: GetModeLabel(state.Mode);
		}

		private void BuildProjectUpdateEntry()
		{
			bool inspected = TryBuildConsumerChangePlan(out PackageHubConsumerChangePlan plan, out string failureReason);
			IReadOnlyList<string> changedPaths = inspected
				? plan.ChangedPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray()
				: Array.Empty<string>();
			string projectUpdateFailure = inspected && changedPaths.Count == 0
				? plan.CommitBlockReason
				: failureReason;
			bool requiresAttention = !inspected || changedPaths.Count > 0 || !string.IsNullOrWhiteSpace(projectUpdateFailure);
			string summary = !inspected
				? "Unavailable"
				: !string.IsNullOrWhiteSpace(projectUpdateFailure)
					? "Staged changes blocked"
					: changedPaths.Count > 0
						? $"{changedPaths.Count} pending"
						: "Clean";
			_navigationEntries.Add(new NavigationEntry(
				ProjectUpdateEntryId,
				"Project Update",
				summary,
				requiresAttention,
				null,
				changedPaths,
				projectUpdateFailure,
				inspected ? plan.IgnoredPackageIds : Array.Empty<string>(),
				inspected ? plan.ChangedPackageIds : Array.Empty<string>()));
		}

		private int ResolveSelectionIndex(bool selectInitialEntry)
		{
			if (_navigationEntries.Count == 0)
			{
				return -1;
			}

			if (selectInitialEntry)
			{
				int attentionIndex = _navigationEntries.FindIndex(entry => entry.RequiresAttention);
				if (attentionIndex >= 0)
				{
					return attentionIndex;
				}
			}

			string selectedId = SessionState.GetString(LastSelectionKey, string.Empty);
			int previousIndex = _navigationEntries.FindIndex(entry => entry.Id == selectedId);
			return previousIndex >= 0 ? previousIndex : 0;
		}

		private void UpdateGlobalMessage()
		{
			string message = !string.IsNullOrWhiteSpace(_settingsFailure)
				? _settingsFailure
				: PackageHubOperationCoordinator.LastMessage;
			_globalMessage.text = message ?? string.Empty;
			_globalMessage.style.display = string.IsNullOrWhiteSpace(message)
				? DisplayStyle.None
				: DisplayStyle.Flex;
		}

		private void DrawDetail(NavigationEntry entry)
		{
			_conversionView = null;
			_pushView = null;
			_releaseView = null;
			_reviewView = null;
			_detailContent.Clear();
			_detailTitle.text = entry.DisplayName;
			if (entry.IsProjectUpdate)
			{
				DrawProjectUpdateDetail(entry);
				return;
			}

			DrawPackageDetail(entry.Package);
		}

		private void DrawProjectUpdateDetail(NavigationEntry entry)
		{
			_detailSubtitle.text = "Consumer package dependencies";
			string state = !string.IsNullOrWhiteSpace(entry.FailureReason)
				? "Unavailable"
				: entry.ChangedPaths.Count > 0
					? "Pending review"
					: "Up to date";
			AddStatusCard(
				state,
				entry.FailureReason ?? GetProjectUpdateSummary(entry.ChangedPaths.Count, entry.IgnoredPackageIds.Count),
				entry.RequiresAttention);

			VisualElement card = CreateCard("Dependency files");
			if (entry.ChangedPaths.Count == 0)
			{
				AddMutedText(card, "No consumer dependency changes are pending.");
			}
			else
			{
				foreach (string changedPath in entry.ChangedPaths)
				{
					AddPathRow(card, changedPath);
				}
			}

			_detailContent.Add(card);
			if (entry.ChangedPackageIds.Count > 0)
			{
				VisualElement packageCard = CreateCard("Package changes included");
				foreach (string packageId in entry.ChangedPackageIds)
				{
					AddPathRow(packageCard, packageId);
				}
				_detailContent.Add(packageCard);
			}

			if (entry.IgnoredPackageIds.Count > 0)
			{
				VisualElement excludedCard = CreateCard("Temporary local dependencies excluded");
				foreach (string packageId in entry.IgnoredPackageIds)
				{
					AddPathRow(excludedCard, packageId);
				}
				_detailContent.Add(excludedCard);
			}

			if (entry.ChangedPaths.Count > 0 && string.IsNullOrWhiteSpace(entry.FailureReason))
			{
				Button reviewButton = new Button(OpenConsumerReview)
				{
					text = "Review Project Update"
				};
				reviewButton.AddToClassList("package-hub-primary-button");
				_detailContent.Add(reviewButton);
			}
		}

		private void DrawPackageDetail(PackageHubPackageDefinition package)
		{
			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package);
			PackageHubRepositorySetting repositorySetting = PackageHubSettingsStore.GetOrCreateRepositorySetting(_settings, package.Id);
			if (string.IsNullOrWhiteSpace(repositorySetting.InstallTag))
			{
				repositorySetting.InstallTag = package.InstallTag;
			}

			_detailSubtitle.text = package.Id;
			bool requiresAttention = state.Mode == PackageHubMode.AttentionRequired ||
				state.Mode == PackageHubMode.EmbeddedCopy ||
				state.Mode == PackageHubMode.Unavailable;
			AddStatusCard(GetModeLabel(state.Mode), state.Message ?? "Package state is unavailable.", requiresAttention);

			VisualElement packageCard = CreateCard("Package");
			AddInfoRow(packageCard, "Source", state.Source.ToString());
			AddInfoRow(packageCard, "Resolved version", string.IsNullOrWhiteSpace(state.Version) ? "Not available" : state.Version);
			_detailContent.Add(packageCard);

			VisualElement repositoryCard = CreateCard("Package configuration");
			TextField installVersionField = AddTextField(repositoryCard, "Install version", repositorySetting.InstallTag);
			installVersionField.tooltip = "The version tag installed by Stable mode, for example v0.1.0.";
			TextField localPathField = null;
			localPathField = AddPathField(repositoryCard, "Local repository", repositorySetting.LocalPath, () =>
			{
				string selectedPath = EditorUtility.OpenFolderPanel("Select package repository", repositorySetting.LocalPath, string.Empty);
				if (!string.IsNullOrWhiteSpace(selectedPath))
				{
					localPathField.value = selectedPath;
				}
			});
			Button saveButton = new Button(() => SavePackageConfiguration(
				package,
				repositorySetting,
				installVersionField.value,
				localPathField.value))
			{
				text = "Save Settings"
			};
			saveButton.AddToClassList("package-hub-secondary-button");
			repositoryCard.Add(saveButton);
			_detailContent.Add(repositoryCard);

			VisualElement repositoryStatusCard = CreateCard("Development status");
			DrawGitSummary(repositoryStatusCard, package.Id);
			_detailContent.Add(repositoryStatusCard);

			DrawPackageActions(package, state, repositorySetting);
		}

		private void DrawPackageActions(
			PackageHubPackageDefinition package,
			PackageHubPackageState state,
			PackageHubRepositorySetting repositorySetting)
		{
			PackageHubOperationCoordinator.TryValidateUseStable(
				package,
				repositorySetting.InstallTag,
				out string stableFailure);
			bool canUseStable = string.IsNullOrWhiteSpace(stableFailure);
			PackageHubOperationCoordinator.TryValidateUseLocal(
				package,
				repositorySetting.LocalPath,
				out string localFailure);
			bool canUseLocal = string.IsNullOrWhiteSpace(localFailure);
			_gitStatuses.TryGetValue(package.Id, out PackageHubGitStatus gitStatus);
			PackageHubActionDecision decision = PackageHubActionPolicy.Resolve(state, gitStatus, canUseStable, canUseLocal);

			VisualElement actions = CreateCard("Available action");
			if (decision.Action != PackageHubPrimaryAction.None)
			{
				Button primaryButton = new Button(() => ExecutePrimaryAction(decision.Action, package, repositorySetting))
				{
					text = decision.Label
				};
				primaryButton.AddToClassList("package-hub-primary-button");
				actions.Add(primaryButton);
			}
			else
			{
				AddMutedText(actions, GetNoPrimaryActionMessage(state, gitStatus));
			}

			if (state.Mode == PackageHubMode.Stable && canUseLocal)
			{
				AddSecondaryAction(actions, "Use For Development", () => UseLocalDevelopment(package, repositorySetting));
			}
			else if (state.Mode == PackageHubMode.LocalDevelopment && canUseStable)
			{
				AddSecondaryAction(actions, "Return To Stable", () => UseStable(package, repositorySetting));
			}
			else if (state.Mode == PackageHubMode.NotInstalled && canUseLocal)
			{
				AddSecondaryAction(actions, "Use Local Development", () => UseLocalDevelopment(package, repositorySetting));
			}
			else if (state.Mode == PackageHubMode.LocalDevelopment &&
				gitStatus != null && gitStatus.IsClean && gitStatus.Ahead == 0 && gitStatus.Behind == 0)
			{
				AddSecondaryAction(actions, "Prepare Release", () => OpenRelease(package, repositorySetting));
			}

			if (state.Mode == PackageHubMode.Stable && !canUseLocal)
			{
				AddMutedText(actions, GetShortFailure(localFailure));
			}
			else if ((state.Mode == PackageHubMode.NotInstalled || state.Mode == PackageHubMode.AttentionRequired) && !canUseStable)
			{
				AddMutedText(actions, GetShortFailure(stableFailure));
			}
			else if (state.Mode == PackageHubMode.EmbeddedCopy && !canUseLocal)
			{
				AddMutedText(actions, GetShortFailure(localFailure));
			}

			_detailContent.Add(actions);
		}

		private void ExecutePrimaryAction(
			PackageHubPrimaryAction action,
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			switch (action)
			{
				case PackageHubPrimaryAction.InstallStable:
				case PackageHubPrimaryAction.RepairStable:
					UseStable(package, repositorySetting);
					break;
				case PackageHubPrimaryAction.ReviewChanges:
					OpenPackageReview(package, repositorySetting);
					break;
				case PackageHubPrimaryAction.Push:
					OpenPush(package, repositorySetting);
					break;
				case PackageHubPrimaryAction.ConvertEmbedded:
					OpenEmbeddedConversion(package, repositorySetting);
					break;
			}
		}

		private void OpenEmbeddedConversion(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			SessionState.SetString(LastSelectionKey, package.Id);
			_detailTitle.text = "Embedded Conversion";
			_detailSubtitle.text = package.DisplayName;
			_detailContent.Clear();
			_pushView = null;
			_releaseView = null;
			_reviewView = null;
			_conversionView = new PackageHubEmbeddedConversionView(
				package,
				repositorySetting.LocalPath,
				CloseConversion,
				HandleConversionStarted);
			_detailContent.Add(_conversionView);
		}

		private void CloseConversion()
		{
			_conversionView = null;
			RefreshAll(false);
		}

		private void HandleConversionStarted(string message)
		{
			_conversionView = null;
			RefreshAll(false);
			SetTransientMessage(message);
		}

		private void OpenPackageReview(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			OpenReview(
				repositorySetting.LocalPath,
				$"{package.DisplayName} changes",
				null,
				package.DisplayName,
				package.Id);
		}

		private void OpenConsumerReview()
		{
			if (!TryBuildConsumerChangePlan(out PackageHubConsumerChangePlan plan, out string failureReason))
			{
				SetTransientMessage(failureReason);
				return;
			}

			if (plan.ChangedPaths.Count == 0)
			{
				RefreshAll(false);
				SetTransientMessage("Only temporary local dependency state is pending. Package Hub will not commit it.");
				return;
			}

			OpenReview(
				plan.RepositoryRoot,
				"Consumer dependency changes",
				plan.ChangedPaths,
				"Project Update",
				ProjectUpdateEntryId,
				plan.GetDiff,
				plan.Commit,
				plan.CommitBlockReason,
				HandleConsumerReviewChanged);
		}

		private void OpenReview(
			string repositoryPath,
			string reviewTitle,
			IEnumerable<string> allowedPaths,
			string contextTitle,
			string contextId,
			Func<string, bool, PackageHubCommandResult> getDiff = null,
			Func<IReadOnlyList<string>, string, PackageHubCommandResult> commit = null,
			string fixedBlockReason = null,
			Action<bool> onRepositoryChanged = null)
		{
			SessionState.SetString(LastSelectionKey, contextId);
			_conversionView = null;
			_pushView = null;
			_releaseView = null;
			_detailTitle.text = "Review & Commit";
			_detailSubtitle.text = contextTitle;
			_detailContent.Clear();
			_reviewView = new PackageHubReviewView(
				repositoryPath,
				reviewTitle,
				allowedPaths,
				CloseReview,
				onRepositoryChanged ?? (_ => RefreshNavigationState()),
				getDiff,
				commit,
				fixedBlockReason);
			_detailContent.Add(_reviewView);
		}

		private void HandleConsumerReviewChanged(bool succeeded)
		{
			if (succeeded)
			{
				string resultMessage = "Consumer dependency update committed.";
				if (PackageHubGitClient.TryGetRepositoryRoot(
					PackageHubConsumerProject.ProjectRoot,
					out string repositoryRoot,
					out _))
				{
					PackageHubCommandResult head = PackageHubGitClient.GetHeadSummary(repositoryRoot);
					if (head.IsSuccessful)
					{
						resultMessage = $"Committed {head.StandardOutput.Trim()}";
					}
				}

				OpenConsumerReview();
				SetTransientMessage(resultMessage);
				return;
			}

			RefreshNavigationState();
		}

		private void CloseReview()
		{
			_reviewView = null;
			RefreshAll(false);
		}

		private void RefreshNavigationState()
		{
			LoadSettings();
			RefreshGitStates();
			BuildNavigationEntries();
			_navigationList.Rebuild();
			UpdateGlobalMessage();
		}

		private void UseLocalDevelopment(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			if (!PackageHubOperationCoordinator.TryUseLocal(package, repositorySetting.LocalPath, out string failureReason))
			{
				SetTransientMessage(failureReason);
				return;
			}

			RefreshAll(false);
		}

		private void UseStable(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			if (!PackageHubOperationCoordinator.TryUseStable(package, repositorySetting.InstallTag, out string failureReason))
			{
				SetTransientMessage(failureReason);
				return;
			}

			RefreshAll(false);
		}

		private void OpenPush(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			SessionState.SetString(LastSelectionKey, package.Id);
			_conversionView = null;
			_releaseView = null;
			_reviewView = null;
			_detailTitle.text = "Push Changes";
			_detailSubtitle.text = package.DisplayName;
			_detailContent.Clear();
			_pushView = new PackageHubPushView(
				repositorySetting.LocalPath,
				ClosePush,
				HandlePushCompleted);
			_detailContent.Add(_pushView);
		}

		private void ClosePush()
		{
			_pushView = null;
			RefreshAll(false);
		}

		private void HandlePushCompleted(bool succeeded, string message)
		{
			if (succeeded)
			{
				_pushView = null;
				RefreshAll(false);
			}
			else
			{
				RefreshNavigationState();
			}

			SetTransientMessage(message);
		}

		private void OpenRelease(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting)
		{
			SessionState.SetString(LastSelectionKey, package.Id);
			_conversionView = null;
			_pushView = null;
			_reviewView = null;
			_detailTitle.text = "Prepare Release";
			_detailSubtitle.text = package.DisplayName;
			_detailContent.Clear();
			_releaseView = new PackageHubReleaseView(
				package,
				repositorySetting.LocalPath,
				repositorySetting.ReleaseVersion,
				CloseRelease,
				version => SaveReleaseVersion(package, repositorySetting, version));
			_detailContent.Add(_releaseView);
		}

		private void CloseRelease()
		{
			_releaseView = null;
			RefreshAll(false);
		}

		private void SaveReleaseVersion(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting,
			string releaseVersion)
		{
			repositorySetting.ReleaseVersion = releaseVersion;
			if (!PackageHubSettingsStore.TrySave(_settings, out string failureReason))
			{
				SetTransientMessage(failureReason);
				return;
			}

			SetTransientMessage($"Saved {package.DisplayName} release version {releaseVersion}.");
		}

		private void SavePackageConfiguration(
			PackageHubPackageDefinition package,
			PackageHubRepositorySetting repositorySetting,
			string installTag,
			string localPath)
		{
			if (!PackageHubConsumerProject.TryValidateInstallTag(installTag, out string failureReason))
			{
				SetTransientMessage(failureReason);
				return;
			}

			repositorySetting.InstallTag = installTag.Trim();
			repositorySetting.LocalPath = localPath?.Trim();
			if (!PackageHubSettingsStore.TrySave(_settings, out failureReason))
			{
				SetTransientMessage(failureReason);
				return;
			}

			SetTransientMessage($"Saved settings for {package.DisplayName}.");
			RefreshAll(false);
		}

		private void DrawGitSummary(VisualElement card, string packageId)
		{
			if (_gitFailures.TryGetValue(packageId, out string failureReason))
			{
				AddMutedText(card, failureReason);
				return;
			}

			if (!_gitStatuses.TryGetValue(packageId, out PackageHubGitStatus status))
			{
				AddInfoRow(card, "Git", "Repository not inspected");
				return;
			}

			AddInfoRow(card, "Branch", string.IsNullOrWhiteSpace(status.Upstream) ? status.Branch : $"{status.Branch} → {status.Upstream}");
			AddInfoRow(card, "Changes", status.IsClean ? "Clean" : $"{status.Files.Count} changed");
			AddInfoRow(card, "Ahead / behind", $"{status.Ahead} / {status.Behind}");
		}

		private void AddStatusCard(string title, string message, bool requiresAttention)
		{
			VisualElement card = new VisualElement();
			card.AddToClassList("package-hub-status-card");
			card.AddToClassList(requiresAttention ? "package-hub-status-card--attention" : "package-hub-status-card--neutral");
			Label titleLabel = new Label(title);
			titleLabel.AddToClassList("package-hub-status-title");
			Label messageLabel = new Label(message);
			messageLabel.AddToClassList("package-hub-status-message");
			card.Add(titleLabel);
			card.Add(messageLabel);
			_detailContent.Add(card);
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

		private static TextField AddTextField(VisualElement parent, string label, string value)
		{
			TextField field = new TextField(label)
			{
				value = value ?? string.Empty
			};
			field.AddToClassList("package-hub-field");
			parent.Add(field);
			return field;
		}

		private static TextField AddPathField(
			VisualElement parent,
			string label,
			string value,
			Action browse)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-path-field-row");
			TextField field = new TextField(label)
			{
				value = value ?? string.Empty
			};
			field.AddToClassList("package-hub-field");
			field.AddToClassList("package-hub-path-field");
			Button browseButton = new Button(browse)
			{
				text = "Browse"
			};
			browseButton.AddToClassList("package-hub-browse-button");
			row.Add(field);
			row.Add(browseButton);
			parent.Add(row);
			return field;
		}

		private static void AddSecondaryAction(VisualElement parent, string label, Action action)
		{
			Button button = new Button(action)
			{
				text = label
			};
			button.AddToClassList("package-hub-secondary-button");
			parent.Add(button);
		}

		private static void AddMutedText(VisualElement parent, string text)
		{
			Label label = new Label(text);
			label.AddToClassList("package-hub-muted-text");
			parent.Add(label);
		}

		private static void AddPathRow(VisualElement parent, string path)
		{
			Label label = new Label(path);
			label.AddToClassList("package-hub-path-row");
			parent.Add(label);
		}

		private void DrawEmptyDetail()
		{
			_detailTitle.text = "Package Hub";
			_detailSubtitle.text = "No package entries are available.";
			_detailContent.Clear();
		}

		private bool TryBuildConsumerChangePlan(
			out PackageHubConsumerChangePlan plan,
			out string failureReason)
		{
			plan = null;
			List<string> ignoredIds = new List<string>();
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
			return PackageHubConsumerChangePlanner.TryBuild(ignoredIds, out plan, out failureReason);
		}

		private void RevealSettings()
		{
			if (!File.Exists(PackageHubSettingsStore.SettingsPath) &&
				!PackageHubSettingsStore.TrySave(_settings, out string failureReason))
			{
				SetTransientMessage(failureReason);
				return;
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

		private void SetTransientMessage(string message)
		{
			_globalMessage.text = message ?? string.Empty;
			_globalMessage.style.display = string.IsNullOrWhiteSpace(message)
				? DisplayStyle.None
				: DisplayStyle.Flex;
		}

		private void HandleStateChanged()
		{
			if (_navigationList == null)
			{
				return;
			}

			rootVisualElement.schedule.Execute(() => RefreshAll(false));
		}

		private static string GetModeLabel(PackageHubMode mode)
		{
			switch (mode)
			{
				case PackageHubMode.NotInstalled:
					return "Not installed";
				case PackageHubMode.Stable:
					return "Stable";
				case PackageHubMode.LocalDevelopment:
					return "Local development";
				case PackageHubMode.EmbeddedCopy:
					return "Copied into project";
				case PackageHubMode.Resolving:
					return "Resolving";
				case PackageHubMode.Unavailable:
					return "Unavailable";
				default:
					return "Needs attention";
			}
		}

		private static string GetNoPrimaryActionMessage(
			PackageHubPackageState state,
			PackageHubGitStatus gitStatus)
		{
			if (state.Mode == PackageHubMode.Stable)
			{
				return "Stable is installed. No action is required.";
			}

			if (state.Mode == PackageHubMode.LocalDevelopment && gitStatus != null && gitStatus.IsClean && gitStatus.Ahead == 0)
			{
				return "Local development is clean and fully pushed.";
			}

			if (state.Mode == PackageHubMode.EmbeddedCopy)
			{
				return "Configure and validate a local repository to begin guided conversion.";
			}

			if (state.Mode == PackageHubMode.Resolving)
			{
				return "Wait for Package Manager to finish resolving the dependency.";
			}

			return "Resolve the configuration issue shown above before continuing.";
		}

		private static string GetShortFailure(string failureReason)
		{
			return string.IsNullOrWhiteSpace(failureReason)
				? "This action is not currently available."
				: failureReason.Replace("[Package Hub] ", string.Empty);
		}

		private static string GetProjectUpdateSummary(int changedFileCount, int ignoredPackageCount)
		{
			if (changedFileCount == 0 && ignoredPackageCount > 0)
			{
				return $"Only {ignoredPackageCount} temporary local dependenc{(ignoredPackageCount == 1 ? "y is" : "ies are")} pending. Package Hub will not commit {(ignoredPackageCount == 1 ? "it" : "them")}.";
			}

			return changedFileCount == 0
				? "The consumer project has no pending package dependency changes."
				: $"{changedFileCount} consumer dependency file{(changedFileCount == 1 ? string.Empty : "s")} changed.";
		}

		private sealed class NavigationEntry
		{
			public NavigationEntry(
				string id,
				string displayName,
				string summary,
				bool requiresAttention,
				PackageHubPackageDefinition package,
				IReadOnlyList<string> changedPaths = null,
				string failureReason = null,
				IReadOnlyList<string> ignoredPackageIds = null,
				IReadOnlyList<string> changedPackageIds = null)
			{
				Id = id;
				DisplayName = displayName;
				Summary = summary;
				RequiresAttention = requiresAttention;
				Package = package;
				ChangedPaths = changedPaths ?? Array.Empty<string>();
				FailureReason = failureReason;
				IgnoredPackageIds = ignoredPackageIds ?? Array.Empty<string>();
				ChangedPackageIds = changedPackageIds ?? Array.Empty<string>();
			}

			public string Id { get; }
			public string DisplayName { get; }
			public string Summary { get; }
			public bool RequiresAttention { get; }
			public PackageHubPackageDefinition Package { get; }
			public IReadOnlyList<string> ChangedPaths { get; }
			public string FailureReason { get; }
			public IReadOnlyList<string> IgnoredPackageIds { get; }
			public IReadOnlyList<string> ChangedPackageIds { get; }
			public bool IsProjectUpdate => Package == null;
		}
	}
}
