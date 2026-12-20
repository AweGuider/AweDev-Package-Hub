using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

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

		private readonly Dictionary<string, PackageHubPackageInspection> _packageInspections =
			new Dictionary<string, PackageHubPackageInspection>(StringComparer.Ordinal);
		private readonly Dictionary<string, PackageConfigurationDraft> _packageConfigurationDrafts =
			new Dictionary<string, PackageConfigurationDraft>(StringComparer.Ordinal);
		private readonly List<NavigationEntry> _navigationEntries = new List<NavigationEntry>();
		private readonly List<NavigationEntry> _packageNavigationEntries = new List<NavigationEntry>();
		private readonly List<NavigationEntry> _projectNavigationEntries = new List<NavigationEntry>();

		private PackageHubConsumerChangePlan _consumerPlan;
		private string _consumerPlanFailure;
		private VisualElement _detailContent;
		private VisualElement _detailHeader;
		private Label _detailSubtitle;
		private Label _detailTitle;
		private Label _globalMessage;
		private ListView _packageNavigationList;
		private ListView _projectNavigationList;
		private PackageHubSettingsData _settings;
		private bool _catalogOpen;
		private string _settingsFailure;
		private Task<PackageHubInspectionResult> _inspectionTask;
		private bool _inspectionPending;
		private bool _inspectionRefreshPending;
		private bool _hasInspectionResult;
		private bool _suppressFocusRefresh;
		private bool _suppressNavigationSelection;
		private Button _settingsButton;
		private Button _operationLogButton;
		private Button _refreshButton;
		private TwoPaneSplitView _splitView;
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
			EditorApplication.update += HandleInspectionUpdate;
			PackageHubOperationCoordinator.StateChanged += HandleStateChanged;
		}

		private void OnDisable()
		{
			EditorApplication.update -= HandleInspectionUpdate;
			PackageHubOperationCoordinator.StateChanged -= HandleStateChanged;
		}

		private void OnFocus()
		{
			if (_suppressFocusRefresh)
			{
				return;
			}

			if (_packageNavigationList != null)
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
					RequestInspectionRefresh();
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

			_projectNavigationList = rootVisualElement.Q<ListView>("project-navigation-list");
			_packageNavigationList = rootVisualElement.Q<ListView>("package-navigation-list");
			_detailTitle = rootVisualElement.Q<Label>("detail-title");
			_detailSubtitle = rootVisualElement.Q<Label>("detail-subtitle");
			_detailContent = rootVisualElement.Q<VisualElement>("detail-content");
			_detailHeader = rootVisualElement.Q<VisualElement>("detail-header");
			_splitView = rootVisualElement.Q<TwoPaneSplitView>("main-split-view");
			_globalMessage = rootVisualElement.Q<Label>("global-message");
			_refreshButton = rootVisualElement.Q<Button>("refresh-button");
			_operationLogButton = rootVisualElement.Q<Button>("operation-log-button");
			_settingsButton = rootVisualElement.Q<Button>("settings-button");

			ConfigureNavigation(_projectNavigationList, _projectNavigationEntries, _packageNavigationList);
			ConfigureNavigation(_packageNavigationList, _packageNavigationEntries, _projectNavigationList);
			_refreshButton.clicked += RefreshCurrentView;
			_operationLogButton.clicked += RevealOperationLog;
			_settingsButton.clicked += ShowCatalog;

			if (PackageHubReleaseWorkflow.IsPublishing)
			{
				SetPublishingNavigation(true);
				_detailTitle.text = "Publishing release";
				Label progress = new Label(PackageHubReleaseWorkflow.PublicationStatus);
				_detailContent.Add(progress);
				progress.schedule.Execute(() =>
				{
					if (PackageHubReleaseWorkflow.IsPublishing)
					{
						progress.text = PackageHubReleaseWorkflow.PublicationStatus;
						return;
					}

					progress.RemoveFromHierarchy();
					SetPublishingNavigation(false);
					RefreshAll(true);
				}).Every(150);
				return;
			}

			RefreshAll(true);
		}

		private void ConfigureNavigation(
			ListView list,
			List<NavigationEntry> entries,
			ListView otherList)
		{
			list.itemsSource = entries;
			list.fixedItemHeight = NavigationItemHeight;
			list.selectionType = SelectionType.Single;
			list.makeItem = MakeNavigationItem;
			list.bindItem = (row, index) => BindNavigationItem(entries, row, index);
			list.selectionChanged += selectedItems => HandleNavigationSelectionChanged(selectedItems, otherList);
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

		private static void BindNavigationItem(
			IList<NavigationEntry> entries,
			VisualElement row,
			int index)
		{
			NavigationEntry entry = entries[index];
			row.Q<Label>("navigation-title").text = entry.DisplayName;
			row.Q<Label>("navigation-summary").text = entry.Summary;
			row.Q<Label>("navigation-attention").style.display = entry.RequiresAttention
				? DisplayStyle.Flex
				: DisplayStyle.None;
		}

		private void HandleNavigationSelectionChanged(
			IEnumerable<object> selectedItems,
			ListView otherList)
		{
			if (_suppressNavigationSelection)
			{
				return;
			}

			NavigationEntry entry = selectedItems.OfType<NavigationEntry>().FirstOrDefault();
			if (entry == null)
			{
				return;
			}

			_suppressNavigationSelection = true;
			otherList.ClearSelection();
			_suppressNavigationSelection = false;
			SessionState.SetString(LastSelectionKey, entry.Id);
			DrawDetail(entry);
		}

		private void RefreshAll(bool selectInitialEntry)
		{
			if (PackageHubReleaseWorkflow.IsPublishing)
			{
				return;
			}

			LoadSettings();
			RequestInspectionRefresh();
			BuildNavigationEntries();
			RebuildNavigationLists();
			UpdateGlobalMessage();
			if (_catalogOpen)
			{
				return;
			}

			NavigationEntry selectedEntry = ResolveSelection(selectInitialEntry);
			if (selectedEntry != null)
			{
				SelectNavigationEntry(selectedEntry);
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

		private void RequestInspectionRefresh()
		{
			if (_settings == null)
			{
				return;
			}

			if (_inspectionTask != null)
			{
				_inspectionRefreshPending = true;
				return;
			}

			_inspectionPending = true;
			_inspectionTask = PackageHubInspectionService.InspectAsync(_settings);
		}

		private void HandleInspectionUpdate()
		{
			if (_inspectionTask == null || !_inspectionTask.IsCompleted)
			{
				return;
			}

			try
			{
				PackageHubInspectionResult result = _inspectionTask.GetAwaiter().GetResult();
				_packageInspections.Clear();
				foreach (KeyValuePair<string, PackageHubPackageInspection> package in result.Packages)
				{
					_packageInspections[package.Key] = package.Value;
				}

				_consumerPlan = result.ConsumerPlan;
				_consumerPlanFailure = result.ConsumerFailure;
				_hasInspectionResult = true;
			}
			catch (Exception exception)
			{
				_consumerPlan = null;
				_consumerPlanFailure = $"[Package Hub] Background inspection failed: {exception.GetBaseException().Message}";
				_hasInspectionResult = true;
			}

			_inspectionTask = null;
			_inspectionPending = false;
			BuildNavigationEntries();
			RebuildNavigationLists();
			UpdateGlobalMessage();
			if (!PackageHubReleaseWorkflow.IsPublishing && !_catalogOpen && _conversionView == null && _pushView == null && _releaseView == null && _reviewView == null)
			{
				NavigationEntry selectedEntry = ResolveSelection(false);
				if (selectedEntry != null)
				{
					SelectNavigationEntry(selectedEntry);
				}
			}

			if (_inspectionRefreshPending)
			{
				_inspectionRefreshPending = false;
				RequestInspectionRefresh();
			}
		}

		private void BuildNavigationEntries()
		{
			_navigationEntries.Clear();
			_projectNavigationEntries.Clear();
			_packageNavigationEntries.Clear();
			BuildProjectUpdateEntry();
			if (_settings == null)
			{
				return;
			}

			foreach (PackageHubPackageDefinition package in PackageHubCatalog.GetPackages(_settings))
			{
				PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package);
				bool requiresAttention = RequiresAttention(package.Id, state);
				NavigationEntry entry = new NavigationEntry(
					package.Id,
					package.DisplayName,
					GetNavigationSummary(package.Id, state),
					requiresAttention,
					package);
				_navigationEntries.Add(entry);
				_packageNavigationEntries.Add(entry);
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
				TryGetGitStatus(packageId, out PackageHubGitStatus gitStatus) &&
				(!gitStatus.IsClean || gitStatus.Ahead > 0 || gitStatus.Behind > 0);
		}

		private string GetNavigationSummary(string packageId, PackageHubPackageState state)
		{
			if (state.Mode == PackageHubMode.LocalDevelopment && _inspectionPending)
			{
				return "Checking repository…";
			}

			if (state.Mode == PackageHubMode.LocalDevelopment && TryGetGitStatus(packageId, out PackageHubGitStatus gitStatus))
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
			bool inspected = _hasInspectionResult && _consumerPlan != null;
			PackageHubConsumerChangePlan plan = _consumerPlan;
			string failureReason = _consumerPlanFailure;
			IReadOnlyList<string> changedPaths = inspected
				? plan.ChangedPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray()
				: Array.Empty<string>();
			string projectUpdateFailure = inspected && !string.IsNullOrWhiteSpace(plan.CommitBlockReason)
				? plan.CommitBlockReason
				: failureReason;
			bool requiresAttention = !_inspectionPending &&
				(!inspected || changedPaths.Count > 0 || !string.IsNullOrWhiteSpace(projectUpdateFailure));
			string summary = _inspectionPending
				? "Checking dependencies…"
				: !inspected
				? "Unavailable"
				: !string.IsNullOrWhiteSpace(projectUpdateFailure)
					? "Action required"
					: changedPaths.Count > 0
						? $"{changedPaths.Count} pending"
						: "Clean";
			NavigationEntry entry = new NavigationEntry(
				ProjectUpdateEntryId,
				"Project Update",
				summary,
				requiresAttention,
				null,
				changedPaths,
				projectUpdateFailure,
				inspected ? plan.IgnoredPackageIds : Array.Empty<string>(),
				inspected ? plan.ChangedPackageIds : Array.Empty<string>());
			_navigationEntries.Add(entry);
			_projectNavigationEntries.Add(entry);
		}

		private NavigationEntry ResolveSelection(bool selectInitialEntry)
		{
			if (_navigationEntries.Count == 0)
			{
				return null;
			}

			if (selectInitialEntry)
			{
				NavigationEntry attentionEntry = _navigationEntries.FirstOrDefault(entry => entry.RequiresAttention);
				if (attentionEntry != null)
				{
					return attentionEntry;
				}
			}

			string selectedId = SessionState.GetString(LastSelectionKey, string.Empty);
			return _navigationEntries.FirstOrDefault(entry => entry.Id == selectedId) ?? _navigationEntries[0];
		}

		private void RebuildNavigationLists()
		{
			_projectNavigationList.Rebuild();
			_packageNavigationList.Rebuild();
		}

		private void SelectNavigationEntry(NavigationEntry entry)
		{
			_suppressNavigationSelection = true;
			if (entry.IsProjectUpdate)
			{
				_packageNavigationList.ClearSelection();
				_projectNavigationList.SetSelection(_projectNavigationEntries.IndexOf(entry));
			}
			else
			{
				_projectNavigationList.ClearSelection();
				_packageNavigationList.SetSelection(_packageNavigationEntries.IndexOf(entry));
			}
			_suppressNavigationSelection = false;
			SessionState.SetString(LastSelectionKey, entry.Id);
			DrawDetail(entry);
		}

		private bool TryGetGitStatus(string packageId, out PackageHubGitStatus status)
		{
			status = null;
			return _packageInspections.TryGetValue(packageId, out PackageHubPackageInspection inspection) &&
				inspection.GitStatus != null &&
				(status = inspection.GitStatus) != null;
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
			RestoreStandardLayout();
			_catalogOpen = false;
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
			string state = _inspectionPending
				? "Checking"
				: !string.IsNullOrWhiteSpace(entry.FailureReason)
				? "Unavailable"
				: entry.ChangedPaths.Count > 0
					? "Pending review"
					: "Up to date";
			AddStatusCard(
				state,
				_inspectionPending
					? "Checking consumer dependency files…"
					: entry.FailureReason ?? GetProjectUpdateSummary(entry.ChangedPaths.Count, entry.IgnoredPackageIds.Count),
				entry.RequiresAttention);
			if (_inspectionPending)
			{
				AddLoadingRow(_detailContent, "Checking dependency changes and commit safety…");
				return;
			}

			if (!string.IsNullOrWhiteSpace(entry.FailureReason))
			{
				return;
			}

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
			PackageConfigurationDraft configurationDraft = GetOrCreatePackageConfigurationDraft(package.Id, repositorySetting);

			_detailSubtitle.text = package.Id;
			if (!PackageHubReleaseStateStore.TryLoad(package.Id, null, package.SupportedUnityVersions, out var release, out string releaseFailure))
			{
				AddStatusCard("Release state", releaseFailure, true);
				return;
			}

			if (release.Execution?.IsActive == true)
			{
				if (PackageHubReleaseWorkflow.TryObserveConsumer(release, out _))
				{
					_detailContent.Add(new Button(OpenConsumerReview) { text = "Review Project Update" });
				}
				else
				{
					_detailContent.Add(new Button(() => OpenRelease(package, repositorySetting)) { text = "Continue Release" });
				}
				return;
			}

			bool requiresAttention = state.Mode == PackageHubMode.AttentionRequired ||
				state.Mode == PackageHubMode.EmbeddedCopy ||
				state.Mode == PackageHubMode.Unavailable;
			AddStatusCard(GetModeLabel(state.Mode), state.Message ?? "Package state is unavailable.", requiresAttention);

			VisualElement packageCard = CreateCard("Package");
			AddInfoRow(packageCard, "Source", state.Source.ToString());
			AddInfoRow(packageCard, "Resolved version", string.IsNullOrWhiteSpace(state.Version) ? "Not available" : state.Version);
			_detailContent.Add(packageCard);

			VisualElement repositoryCard = CreateCard("Package configuration");
			TextField installVersionField = AddTextField(repositoryCard, "Install version", configurationDraft.InstallTag);
			installVersionField.tooltip = "The version tag installed by Stable mode, for example v0.1.0.";
			installVersionField.RegisterValueChangedCallback(change => configurationDraft.InstallTag = change.newValue);
			TextField localPathField = null;
			localPathField = AddPathField(repositoryCard, "Local repository", configurationDraft.LocalPath, () =>
			{
				_suppressFocusRefresh = true;
				try
				{
					string selectedPath = EditorUtility.OpenFolderPanel(
						"Select package repository",
						localPathField.value,
						string.Empty);
					if (!string.IsNullOrWhiteSpace(selectedPath))
					{
						localPathField.value = selectedPath;
					}
				}
				finally
				{
					rootVisualElement.schedule.Execute(() => _suppressFocusRefresh = false);
				}
			});
			localPathField.RegisterValueChangedCallback(change => configurationDraft.LocalPath = change.newValue);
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
			if (_inspectionPending || !_packageInspections.TryGetValue(package.Id, out PackageHubPackageInspection inspection))
			{
				VisualElement loadingActions = CreateCard("Available action");
				AddLoadingRow(loadingActions, "Checking repository and project safety…");
				_detailContent.Add(loadingActions);
				return;
			}

			bool canUseStable = inspection.CanUseStable;
			string stableFailure = inspection.StableFailure;
			bool canUseLocal = inspection.CanUseLocal;
			string localFailure = inspection.LocalFailure;
			PackageHubGitStatus gitStatus = inspection.GitStatus;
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
			else if (state.Mode == PackageHubMode.LocalDevelopment)
			{
				if (canUseStable)
				{
					AddSecondaryAction(actions, "Return To Stable", () => UseStable(package, repositorySetting));
				}

				if (gitStatus != null && gitStatus.IsClean && gitStatus.Branch == package.DevelopmentBranch)
				{
					AddSecondaryAction(actions, "Prepare Release", () => OpenRelease(package, repositorySetting));
				}
			}
			else if (state.Mode == PackageHubMode.NotInstalled && canUseLocal)
			{
				AddSecondaryAction(actions, "Use Local Development", () => UseLocalDevelopment(package, repositorySetting));
			}

			if (state.Mode == PackageHubMode.Stable && !canUseLocal)
			{
				AddMutedText(actions, string.IsNullOrWhiteSpace(repositorySetting.LocalPath)
					? "To edit this package, choose a local checkout and save its path."
					: GetShortFailure(localFailure));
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
			_detailHeader.style.display = DisplayStyle.None;
			_splitView.CollapseChild(0);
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
			RestoreStandardLayout();
			RefreshAll(false);
		}

		private void HandleConversionStarted(string message)
		{
			_conversionView = null;
			RestoreStandardLayout();
			RefreshAll(false);
			SetTransientMessage(message);
		}

		private void RestoreStandardLayout()
		{
			if (_detailHeader == null || _splitView == null)
			{
				return;
			}

			_detailHeader.style.display = DisplayStyle.Flex;
			_splitView.UnCollapse();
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
				package.Id,
				getSuggestion: paths => PackageHubReviewView.SuggestPackageChanges(package.DisplayName, paths));
		}

		private void OpenConsumerReview()
		{
			OpenConsumerReview(null, null);
		}

		private void RefreshConsumerReview()
		{
			OpenConsumerReview(_reviewView?.CommitMessage, _reviewView?.SelectedPaths.ToArray());
		}

		private void OpenConsumerReview(string message, IReadOnlyCollection<string> selectedPaths)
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

			IReadOnlyList<PackageHubPackageDefinition> catalog = PackageHubCatalog.GetPackages(_settings);
			OpenReview(
				plan.RepositoryRoot,
				"Consumer dependency changes",
				new HashSet<string>(plan.ChangedPaths, StringComparer.OrdinalIgnoreCase).Contains,
				"Project Update",
				ProjectUpdateEntryId,
				plan.GetDiff,
				plan.Commit,
				plan.CommitBlockReason,
				HandleConsumerReviewChanged,
				paths => plan.GetSuggestion(paths, id => catalog.FirstOrDefault(package => package.Id == id)?.DisplayName),
				RefreshConsumerReview,
				message,
				selectedPaths);
		}

		private void OpenReview(
			string repositoryPath,
			string reviewTitle,
			Func<string, bool> isAllowedPath,
			string contextTitle,
			string contextId,
			Func<string, bool, PackageHubCommandResult> getDiff = null,
			Func<IReadOnlyList<string>, string, PackageHubCommandResult> commit = null,
			string fixedBlockReason = null,
			Action<bool> onRepositoryChanged = null,
			Func<IReadOnlyCollection<string>, (string Message, string Reason)> getSuggestion = null,
			Action onRefresh = null,
			string initialMessage = null,
			IEnumerable<string> initialSelection = null)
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
				isAllowedPath,
				CloseReview,
				onRepositoryChanged ?? (_ => RefreshNavigationState()),
				getDiff,
				commit,
				fixedBlockReason,
				getSuggestion,
				onRefresh,
				initialMessage,
				initialSelection);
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
			RequestInspectionRefresh();
			BuildNavigationEntries();
			RebuildNavigationLists();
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
				version => SaveReleaseVersion(package, repositorySetting, version),
				tag => OpenReview(
					repositorySetting.LocalPath, $"{package.DisplayName} release preparation",
					PackageHubGitClient.IsReleasePath, package.DisplayName, package.Id,
					getSuggestion: paths => PackageHubReviewView.SuggestPackageChanges(package.DisplayName, paths, tag),
					onRepositoryChanged: succeeded =>
					{
						if (succeeded)
						{
							EditorApplication.delayCall += () =>
							{
								if (this != null)
								{
									OpenRelease(package, repositorySetting);
								}
							};
						}
						else
						{
							RefreshNavigationState();
						}
					}),
				OpenConsumerReview,
				SetPublishingNavigation);
			_detailContent.Add(_releaseView);
		}

		private void SetPublishingNavigation(bool publishing)
		{
			if (this == null)
			{
				return;
			}

			_projectNavigationList?.SetEnabled(!publishing);
			_packageNavigationList?.SetEnabled(!publishing);
			_settingsButton?.SetEnabled(!publishing);
			_refreshButton?.SetEnabled(!publishing);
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

			_packageConfigurationDrafts.Remove(package.Id);
			SetTransientMessage($"Saved settings for {package.DisplayName}.");
			RefreshAll(false);
		}

		private PackageConfigurationDraft GetOrCreatePackageConfigurationDraft(
			string packageId,
			PackageHubRepositorySetting repositorySetting)
		{
			if (_packageConfigurationDrafts.TryGetValue(packageId, out PackageConfigurationDraft draft))
			{
				return draft;
			}

			draft = new PackageConfigurationDraft
			{
				InstallTag = repositorySetting.InstallTag,
				LocalPath = repositorySetting.LocalPath
			};
			_packageConfigurationDrafts.Add(packageId, draft);
			return draft;
		}

		private void DrawGitSummary(VisualElement card, string packageId)
		{
			if (_inspectionPending)
			{
				AddLoadingRow(card, "Checking repository state…");
				return;
			}

			if (_packageInspections.TryGetValue(packageId, out PackageHubPackageInspection inspection) &&
				!string.IsNullOrWhiteSpace(inspection.GitFailure))
			{
				AddMutedText(card, inspection.GitFailure);
				return;
			}

			if (!TryGetGitStatus(packageId, out PackageHubGitStatus status))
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

		private static void AddLoadingRow(VisualElement parent, string text)
		{
			VisualElement row = new VisualElement();
			row.AddToClassList("package-hub-loading-row");
			Label indicator = new Label("●");
			indicator.AddToClassList("package-hub-loading-indicator");
			Label label = new Label(text);
			label.AddToClassList("package-hub-muted-text");
			row.Add(indicator);
			row.Add(label);
			parent.Add(row);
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
			return PackageHubConsumerChangePlanner.TryBuild(
				ignoredIds,
				PackageHubCatalog.GetPackages(_settings).Select(package => package.Id),
				out plan,
				out failureReason);
		}

		private void ShowCatalog()
		{
			LoadSettings();
			RestoreStandardLayout();
			_catalogOpen = true;
			_conversionView = null;
			_pushView = null;
			_releaseView = null;
			_reviewView = null;
			_detailTitle.text = "Settings";
			_detailSubtitle.text = "Project-local package catalog";
			_detailContent.Clear();
			VisualElement card = CreateCard("Custom packages");
			_detailContent.Add(card);
			if (_settings == null)
			{
				AddMutedText(card, _settingsFailure);
				return;
			}

			AddSecondaryAction(card, "Add Package", () => ShowCatalogEntry(null));
			foreach (PackageHubPackageDefinition entry in _settings.CustomPackages.Where(entry => entry != null))
			{
				VisualElement row = CreateCard(entry.DisplayName ?? entry.Id);
				AddMutedText(row, entry.Id);
				AddSecondaryAction(row, "Edit", () => ShowCatalogEntry(entry));
				AddSecondaryAction(row, "Remove", () => RemoveCatalogEntry(entry));
				card.Add(row);
			}

			AddSecondaryAction(card, "Show Settings File", RevealSettings);
		}

		private void ShowCatalogEntry(PackageHubPackageDefinition existing)
		{
			_detailContent.Clear();
			VisualElement form = CreateCard(existing == null ? "Add Package" : "Edit Package");
			TextField id = AddTextField(form, "Package ID", existing?.Id ?? "");
			id.isReadOnly = existing != null;
			TextField name = AddTextField(form, "Display name", existing?.DisplayName ?? "");
			TextField url = AddTextField(form, "Git repository URL", existing?.GitUrl ?? "");
			string selectedTag = _settings.Repositories.FirstOrDefault(item => item.PackageId == existing?.Id)?.InstallTag;
			TextField tag = AddTextField(form, "Install tag", selectedTag ?? existing?.InstallTag ?? "");
			Label error = new Label();
			error.style.whiteSpace = WhiteSpace.Normal;
			form.Add(error);
			AddSecondaryAction(form, "Save Package", () =>
			{
				PackageHubPackageDefinition candidate = new PackageHubPackageDefinition
				{
					Id = id.value.Trim(),
					DisplayName = name.value.Trim(),
					GitUrl = url.value.Trim(),
					InstallTag = tag.value.Trim(),
					DevelopmentBranch = existing?.DevelopmentBranch ?? "dev",
					ReleaseBranch = existing?.ReleaseBranch ?? "main",
					SupportedUnityVersions = existing?.SupportedUnityVersions ?? new[] { "2022.3", "6000" }
				};
				if (!PackageHubCatalog.TrySaveCustomPackage(candidate, existing != null, out string failure))
				{
					error.text = failure;
					return;
				}

				_catalogOpen = false;
				SessionState.SetString(LastSelectionKey, candidate.Id);
				RefreshAll(false);
			});
			AddSecondaryAction(form, "Cancel", ShowCatalog);
			_detailContent.Add(form);
		}

		private void RemoveCatalogEntry(PackageHubPackageDefinition entry)
		{
			if (!EditorUtility.DisplayDialog("Remove custom package?",
				$"Remove '{entry.DisplayName}' from this project's catalog? Installed dependencies stay installed.", "Remove", "Cancel"))
			{
				return;
			}

			if (!PackageHubCatalog.TryRemoveCustomPackage(entry.Id, out string failure))
			{
				SetTransientMessage(failure);
				return;
			}

			_catalogOpen = false;
			RefreshAll(false);
			ShowCatalog();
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
			if (_packageNavigationList == null)
			{
				return;
			}

			rootVisualElement.schedule.Execute(() =>
			{
				if (_releaseView != null)
				{
					RefreshNavigationState();
					_releaseView?.RefreshState();
				}
				else
				{
					RefreshAll(false);
				}
			});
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

		private sealed class PackageConfigurationDraft
		{
			public string InstallTag;
			public string LocalPath;
		}
	}
}
