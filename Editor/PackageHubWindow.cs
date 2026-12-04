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
				RefreshAll(false);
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
			_refreshButton.clicked += () => RefreshAll(false);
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
				PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package.Id);
				bool requiresAttention = state.Mode == PackageHubMode.AttentionRequired || state.Mode == PackageHubMode.Unavailable;
				_navigationEntries.Add(new NavigationEntry(
					package.Id,
					package.DisplayName,
					GetModeLabel(state.Mode),
					requiresAttention,
					package));
			}
		}

		private void BuildProjectUpdateEntry()
		{
			bool inspected = TryGetConsumerDependencyChanges(out IReadOnlyList<string> changedPaths, out string failureReason);
			bool requiresAttention = !inspected || changedPaths.Count > 0;
			string summary = !inspected
				? "Unavailable"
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
				failureReason));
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
			AddStatusCard(state, entry.FailureReason ?? GetProjectUpdateSummary(entry.ChangedPaths.Count), entry.RequiresAttention);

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
		}

		private void DrawPackageDetail(PackageHubPackageDefinition package)
		{
			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package.Id);
			PackageHubRepositorySetting repositorySetting = PackageHubSettingsStore.GetOrCreateRepositorySetting(_settings, package.Id);
			if (string.IsNullOrWhiteSpace(repositorySetting.StableTag))
			{
				repositorySetting.StableTag = package.StableTag;
			}

			_detailSubtitle.text = package.Id;
			bool requiresAttention = state.Mode == PackageHubMode.AttentionRequired || state.Mode == PackageHubMode.Unavailable;
			AddStatusCard(GetModeLabel(state.Mode), state.Message ?? "Package state is unavailable.", requiresAttention);

			VisualElement packageCard = CreateCard("Package");
			AddInfoRow(packageCard, "Source", state.Source.ToString());
			AddInfoRow(packageCard, "Resolved version", string.IsNullOrWhiteSpace(state.Version) ? "Not available" : state.Version);
			AddInfoRow(packageCard, "Install version", repositorySetting.StableTag ?? package.StableTag ?? "Not configured");
			_detailContent.Add(packageCard);

			VisualElement repositoryCard = CreateCard("Development repository");
			AddInfoRow(repositoryCard, "Location", string.IsNullOrWhiteSpace(repositorySetting.LocalPath) ? "Not configured" : repositorySetting.LocalPath);
			DrawGitSummary(repositoryCard, package.Id);
			_detailContent.Add(repositoryCard);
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

		private bool TryGetConsumerDependencyChanges(out IReadOnlyList<string> changedPaths, out string failureReason)
		{
			changedPaths = Array.Empty<string>();
			string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
			if (!PackageHubGitClient.TryGetRepositoryRoot(projectRoot, out string repositoryRoot, out failureReason))
			{
				return false;
			}

			if (!PackageHubGitClient.TryGetStatus(repositoryRoot, out PackageHubGitStatus status, out failureReason))
			{
				return false;
			}

			string projectRelativePath = GetRelativePath(repositoryRoot, projectRoot);
			string manifestPath = NormalizeGitPath(Path.Combine(projectRelativePath, "Packages/manifest.json"));
			string lockPath = NormalizeGitPath(Path.Combine(projectRelativePath, "Packages/packages-lock.json"));
			changedPaths = status.Files
				.Where(file =>
					string.Equals(file.Path, manifestPath, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(file.Path, lockPath, StringComparison.OrdinalIgnoreCase))
				.Select(file => file.Path)
				.ToArray();
			failureReason = null;
			return true;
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
				case PackageHubMode.Resolving:
					return "Resolving";
				case PackageHubMode.Unavailable:
					return "Unavailable";
				default:
					return "Needs attention";
			}
		}

		private static string GetProjectUpdateSummary(int changedFileCount)
		{
			return changedFileCount == 0
				? "The consumer project has no pending package dependency changes."
				: $"{changedFileCount} consumer dependency file{(changedFileCount == 1 ? string.Empty : "s")} changed.";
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

		private sealed class NavigationEntry
		{
			public NavigationEntry(
				string id,
				string displayName,
				string summary,
				bool requiresAttention,
				PackageHubPackageDefinition package,
				IReadOnlyList<string> changedPaths = null,
				string failureReason = null)
			{
				Id = id;
				DisplayName = displayName;
				Summary = summary;
				RequiresAttention = requiresAttention;
				Package = package;
				ChangedPaths = changedPaths ?? Array.Empty<string>();
				FailureReason = failureReason;
			}

			public string Id { get; }
			public string DisplayName { get; }
			public string Summary { get; }
			public bool RequiresAttention { get; }
			public PackageHubPackageDefinition Package { get; }
			public IReadOnlyList<string> ChangedPaths { get; }
			public string FailureReason { get; }
			public bool IsProjectUpdate => Package == null;
		}
	}
}
