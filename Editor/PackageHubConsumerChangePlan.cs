using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubConsumerChangePlan
	{
		internal const string HubId = "com.awedev.package-hub";

		private readonly HashSet<string> _deletedPaths;
		private readonly Dictionary<string, string> _stagedContents;
		private readonly Dictionary<string, string> _sourceContents;
		private readonly IReadOnlyList<(string Id, string Tag, bool Upgrade)> _taggedChanges;

		public PackageHubConsumerChangePlan(
			string repositoryRoot,
			Dictionary<string, string> stagedContents,
			Dictionary<string, string> sourceContents,
			IEnumerable<string> deletedPaths,
			IReadOnlyList<string> changedPackageIds,
			IReadOnlyList<string> ignoredPackageIds,
			string commitBlockReason,
			IReadOnlyList<(string Id, string Tag, bool Upgrade)> taggedChanges)
		{
			RepositoryRoot = repositoryRoot;
			_stagedContents = stagedContents;
			_sourceContents = sourceContents;
			_deletedPaths = new HashSet<string>(deletedPaths, StringComparer.OrdinalIgnoreCase);
			ChangedPackageIds = changedPackageIds;
			IgnoredPackageIds = ignoredPackageIds;
			CommitBlockReason = commitBlockReason;
			_taggedChanges = taggedChanges;
		}

		public string RepositoryRoot { get; }
		public IReadOnlyCollection<string> ChangedPaths => _stagedContents.Keys
			.Concat(_deletedPaths)
			.OrderBy(path => path, StringComparer.Ordinal)
			.ToArray();
		public IReadOnlyList<string> ChangedPackageIds { get; }
		public IReadOnlyList<string> IgnoredPackageIds { get; }
		public string CommitBlockReason { get; }
		internal (string Message, string Reason) GetSuggestion(IReadOnlyCollection<string> paths, Func<string, string> getDisplayName)
		{
			if (!string.IsNullOrEmpty(CommitBlockReason))
			{
				return (null, "Resolve the commit warning above before requesting a suggestion.");
			}
			if (_deletedPaths.Count > 0)
			{
				return (null, "Describe the embedded package removal in your own message.");
			}
			if (_stagedContents.Count != 2)
			{
				return (null, "A tagged update needs changes to both manifest.json and packages-lock.json.");
			}
			if (paths.Count != _stagedContents.Count || !paths.All(_stagedContents.ContainsKey))
			{
				return (null, "Select both manifest.json and packages-lock.json to see a suggestion.");
			}
			if (_taggedChanges.Count == 0)
			{
				return (null, "The changes could not be matched to tagged installs or upgrades for known packages.");
			}

			if (_taggedChanges.Count == 1 && _taggedChanges[0].Id == HubId && _taggedChanges[0].Upgrade)
			{
				return ($"[Update : Package Hub] Upgraded Package Hub to {_taggedChanges[0].Tag}", null);
			}

			string action = _taggedChanges.Any(change => change.Upgrade) ? "Update" : "Add";
			string[] clauses = _taggedChanges.Select((change, index) =>
			{
				string displayName = change.Id == HubId ? "Package Hub" : getDisplayName(change.Id);
				string name = string.IsNullOrWhiteSpace(displayName) ? change.Id : displayName;
				string clause = change.Upgrade ? $"Upgraded {name} to {change.Tag}" : $"Installed {name} {change.Tag}";
				return index == 0 ? clause : char.ToLowerInvariant(clause[0]) + clause.Substring(1);
			}).ToArray();
			string message = clauses.Length == 1 ? clauses[0] : $"{string.Join(", ", clauses.Take(clauses.Length - 1))} and {clauses[clauses.Length - 1]}";
			return ($"[{action} : Project Dependencies] {message}", null);
		}

		public PackageHubCommandResult GetDiff(string relativePath, bool staged)
		{
			if (_stagedContents.TryGetValue(relativePath, out string content))
			{
				return PackageHubGitClient.GetContentDiff(RepositoryRoot, relativePath, content);
			}

			if (_deletedPaths.Contains(relativePath))
			{
				return PackageHubGitClient.GetDiff(RepositoryRoot, relativePath, staged);
			}

			return new PackageHubCommandResult
			{
				ExitCode = 1,
				StandardError = $"[Package Hub] Consumer file is outside the approved change plan: '{relativePath}'."
			};
		}

		public PackageHubCommandResult Commit(IReadOnlyList<string> selectedPaths, string message)
		{
			if (!string.IsNullOrWhiteSpace(CommitBlockReason))
			{
				return Failure(CommitBlockReason);
			}

			if (!PackageHubGitClient.TryGetStatus(RepositoryRoot, out PackageHubGitStatus status, out string statusFailure))
			{
				return Failure(statusFailure);
			}

			string[] stagedPaths = status.Files.Where(file => file.IsStaged).Select(file => file.Path).ToArray();
			if (stagedPaths.Length > 0)
			{
				return Failure("Unstage existing files before creating a sanitized Project Update commit:\n" +
					string.Join("\n", stagedPaths));
			}

			Dictionary<string, string> selectedContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			List<string> selectedDeletions = new List<string>();
			foreach (string selectedPath in selectedPaths)
			{
				if (_deletedPaths.Contains(selectedPath))
				{
					selectedDeletions.Add(selectedPath);
					continue;
				}

				if (!_stagedContents.TryGetValue(selectedPath, out string content))
				{
					return new PackageHubCommandResult
					{
						ExitCode = 1,
						StandardError = $"[Package Hub] Consumer file is outside the approved change plan: '{selectedPath}'."
					};
				}

				string fullPath = Path.GetFullPath(Path.Combine(RepositoryRoot, selectedPath));
				if (!_sourceContents.TryGetValue(selectedPath, out string sourceContent) ||
					!File.Exists(fullPath) ||
					!string.Equals(File.ReadAllText(fullPath), sourceContent, StringComparison.Ordinal))
				{
					return Failure($"Consumer dependency file changed after review. Refresh before committing: '{selectedPath}'.");
				}

				selectedContents[selectedPath] = content;
			}

			return PackageHubGitClient.CommitSelectedContents(
				RepositoryRoot,
				selectedContents,
				selectedDeletions,
				message);
		}

		private static PackageHubCommandResult Failure(string message)
		{
			return new PackageHubCommandResult
			{
				ExitCode = 1,
				StandardError = $"[Package Hub] {message}"
			};
		}
	}

	internal static class PackageHubConsumerChangePlanner
	{
		private const string LockRelativePath = "Packages/packages-lock.json";
		private const string ManifestRelativePath = "Packages/manifest.json";

		public static bool TryBuild(
			IEnumerable<string> ignoredPackageIds,
			out PackageHubConsumerChangePlan plan,
			out string failureReason)
		{
			return TryBuild(
				ignoredPackageIds,
				Array.Empty<string>(),
				out plan,
				out failureReason);
		}

		public static bool TryBuild(
			IEnumerable<string> ignoredPackageIds,
			IEnumerable<string> managedPackageIds,
			out PackageHubConsumerChangePlan plan,
			out string failureReason)
		{
			plan = null;
			failureReason = null;
			HashSet<string> ignoredIds = new HashSet<string>(
				ignoredPackageIds?.Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
				StringComparer.Ordinal);
			HashSet<string> managedIds = new HashSet<string>(
				managedPackageIds?.Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
				StringComparer.Ordinal);

			string projectRoot = PackageHubConsumerProject.ProjectRoot;
			if (!PackageHubGitClient.TryGetRepositoryRoot(projectRoot, out string repositoryRoot, out failureReason))
			{
				failureReason = "Project Update needs a Git repository for this Unity project. Initialize or open the consumer repository, " +
					"commit its current manifest and lock file, then refresh. " + failureReason;
				return false;
			}

			string projectRelativePath = GetRelativePath(repositoryRoot, projectRoot);
			string manifestPath = NormalizeGitPath(Path.Combine(projectRelativePath, ManifestRelativePath));
			string lockPath = NormalizeGitPath(Path.Combine(projectRelativePath, LockRelativePath));
			Dictionary<string, string> stagedContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, string> sourceContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			HashSet<string> changedIds = new HashSet<string>(StringComparer.Ordinal);
			HashSet<string> ignoredChangedIds = new HashSet<string>(StringComparer.Ordinal);
			if (!TryPlanFile(
				repositoryRoot,
				Path.Combine(projectRoot, ManifestRelativePath),
				manifestPath,
				ignoredIds,
				stagedContents,
				sourceContents,
				changedIds,
				ignoredChangedIds,
				out string manifestBaseline,
				out failureReason) ||
				!TryPlanFile(
					repositoryRoot,
					Path.Combine(projectRoot, LockRelativePath),
					lockPath,
					ignoredIds,
					stagedContents,
					sourceContents,
					changedIds,
					ignoredChangedIds,
				out string lockBaseline,
				out failureReason))
			{
				return false;
			}

			if (!PackageHubGitClient.TryGetStatus(repositoryRoot, out PackageHubGitStatus status, out failureReason))
			{
				return false;
			}

			IReadOnlyDictionary<string, string> deletionPackageIds = GetManagedPackageDeletionPaths(
				status.Files,
				projectRelativePath,
				managedIds);
			HashSet<string> deletedPackageIds = new HashSet<string>(deletionPackageIds.Values, StringComparer.Ordinal);
			List<string> commitBlockReasons = new List<string>();
			string deletionBlockReason = GetManagedPackageDeletionBlockReason(
				deletedPackageIds,
				ignoredIds,
				changedIds);
			if (!string.IsNullOrWhiteSpace(deletionBlockReason))
			{
				commitBlockReasons.Add(deletionBlockReason);
			}

			HashSet<string> plannedPaths = new HashSet<string>(deletionPackageIds.Keys, StringComparer.OrdinalIgnoreCase)
			{
				manifestPath,
				lockPath
			};
			string[] stagedDependencyPaths = status.Files
				.Where(file => file.IsStaged &&
					plannedPaths.Contains(file.Path))
				.Select(file => file.Path)
				.ToArray();
			if (stagedDependencyPaths.Length > 0)
			{
				commitBlockReasons.Add(
					"Unstage consumer project-update files before using the sanitized Project Update commit:\n" +
					string.Join("\n", stagedDependencyPaths));
			}

			plan = new PackageHubConsumerChangePlan(
				repositoryRoot,
				stagedContents,
				sourceContents,
				deletionPackageIds.Keys,
				changedIds.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
				ignoredChangedIds.OrderBy(id => id, StringComparer.Ordinal).ToArray(),
				commitBlockReasons.Count == 0 ? null : string.Join("\n\n", commitBlockReasons),
				deletionPackageIds.Count == 0 &&
				stagedContents.TryGetValue(manifestPath, out string stagedManifest) && stagedContents.TryGetValue(lockPath, out string stagedLock)
					? DescribeTaggedChanges(manifestBaseline, stagedManifest, lockBaseline, stagedLock, changedIds, managedIds)
					: Array.Empty<(string Id, string Tag, bool Upgrade)>());
			return true;
		}

		internal static IReadOnlyList<(string Id, string Tag, bool Upgrade)> DescribeTaggedChanges(
			string manifestBaseline, string manifest, string lockBaseline, string lockFile,
			IReadOnlyCollection<string> changedIds, IEnumerable<string> managedIds)
		{
			var noSuggestion = Array.Empty<(string Id, string Tag, bool Upgrade)>();
			if (!TryParseDependencies(manifestBaseline, out var before, out _) ||
				!TryParseDependencies(manifest, out var after, out _) ||
				!TryParseDependencies(lockBaseline, out var previousLock, out _) ||
				!TryParseDependencies(lockFile, out var currentLock, out _))
			{
				return noSuggestion;
			}

			HashSet<string> directChanges = GetChangedIds(manifest, after, manifestBaseline, before);
			if (directChanges.Count == 0 || !directChanges.IsSubsetOf(managedIds.Append(PackageHubConsumerChangePlan.HubId)))
			{
				return noSuggestion;
			}

			foreach (string id in changedIds.Where(id => !directChanges.Contains(id)))
			{
				bool wasLocked = previousLock.TryGetValue(id, out JsonProperty prior);
				bool isLocked = currentLock.TryGetValue(id, out JsonProperty current);
				if (before.ContainsKey(id) || after.ContainsKey(id) || (!wasLocked && !isLocked) ||
					(wasLocked && !(ReadLockEntry(lockBaseline, prior)?.depth > 0)) ||
					(isLocked && !(ReadLockEntry(lockFile, current)?.depth > 0)))
				{
					return noSuggestion;
				}
			}

			var changes = new List<(string Id, string Tag, bool Upgrade)>();
			foreach (string id in directChanges.OrderBy(id => id, StringComparer.Ordinal))
			{
				if (!after.TryGetValue(id, out JsonProperty dependency) || !currentLock.TryGetValue(id, out JsonProperty locked))
				{
					return noSuggestion;
				}

				string identifier = manifest.Substring(dependency.ValueStart, dependency.ValueLength).Trim('"');
				GitLockEntry lockEntry = ReadLockEntry(lockFile, locked);
				if (!PackageHubConsumerProject.TryParseTaggedGitDependency(identifier, out string newUrl, out string tag) ||
					lockEntry?.source != "git" || lockEntry.depth != 0 || lockEntry.version != identifier || string.IsNullOrEmpty(lockEntry.hash))
				{
					return noSuggestion;
				}

				bool upgrade = before.TryGetValue(id, out JsonProperty prior);
				if (upgrade)
				{
					string previous = manifestBaseline.Substring(prior.ValueStart, prior.ValueLength).Trim('"');
					if (!PackageHubConsumerProject.TryParseTaggedGitDependency(previous, out string oldUrl, out string oldTag) ||
						!string.Equals(oldUrl, newUrl, StringComparison.Ordinal) ||
						!PackageHubReleaseVersion.TryIsNewerThan(oldTag, tag, out bool newer, out _) || !newer)
					{
						return noSuggestion;
					}
				}

				changes.Add((id, tag, upgrade));
			}
			return changes;
		}

		private static GitLockEntry ReadLockEntry(string lockFile, JsonProperty entry)
		{
			try
			{
				return UnityEngine.JsonUtility.FromJson<GitLockEntry>(lockFile.Substring(entry.ValueStart, entry.ValueLength));
			}
			catch (ArgumentException)
			{
				return null;
			}
		}

		internal static IReadOnlyDictionary<string, string> GetManagedPackageDeletionPaths(
			IEnumerable<PackageHubGitFile> files,
			string projectRelativePath,
			IEnumerable<string> managedPackageIds)
		{
			Dictionary<string, string> deletions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			string packagesRoot = NormalizeGitPath(Path.Combine(projectRelativePath ?? string.Empty, "Packages")).TrimEnd('/');
			foreach (string packageId in managedPackageIds ?? Enumerable.Empty<string>())
			{
				if (string.IsNullOrWhiteSpace(packageId))
				{
					continue;
				}

				string packagePrefix = $"{packagesRoot}/{packageId}/";
				string packageMetaPath = $"{packagesRoot}/{packageId}.meta";
				foreach (PackageHubGitFile file in files ?? Enumerable.Empty<PackageHubGitFile>())
				{
					bool isDeletion = file != null && file.IsDeleted;
					if (!isDeletion || string.IsNullOrWhiteSpace(file.Path))
					{
						continue;
					}

					if (file.Path.StartsWith(packagePrefix, StringComparison.OrdinalIgnoreCase) ||
						string.Equals(file.Path, packageMetaPath, StringComparison.OrdinalIgnoreCase))
					{
						deletions[file.Path] = packageId;
					}
				}
			}

			return deletions;
		}

		internal static string GetManagedPackageDeletionBlockReason(
			IEnumerable<string> deletedPackageIds,
			IEnumerable<string> ignoredPackageIds,
			IEnumerable<string> changedPackageIds)
		{
			HashSet<string> deletedIds = new HashSet<string>(
				deletedPackageIds ?? Enumerable.Empty<string>(),
				StringComparer.Ordinal);
			HashSet<string> ignoredIds = new HashSet<string>(
				ignoredPackageIds ?? Enumerable.Empty<string>(),
				StringComparer.Ordinal);
			HashSet<string> changedIds = new HashSet<string>(
				changedPackageIds ?? Enumerable.Empty<string>(),
				StringComparer.Ordinal);
			List<string> reasons = new List<string>();
			string[] localDeletionIds = deletedIds
				.Where(ignoredIds.Contains)
				.OrderBy(id => id, StringComparer.Ordinal)
				.ToArray();
			if (localDeletionIds.Length > 0)
			{
				reasons.Add(
					"Return converted packages to Stable before committing their embedded-package removal:\n" +
					string.Join("\n", localDeletionIds));
			}

			string[] unmatchedDeletionIds = deletedIds
				.Where(id => !ignoredIds.Contains(id) && !changedIds.Contains(id))
				.OrderBy(id => id, StringComparer.Ordinal)
				.ToArray();
			if (unmatchedDeletionIds.Length > 0)
			{
				reasons.Add(
					"Embedded-package removals require a matching tagged dependency update before commit:\n" +
					string.Join("\n", unmatchedDeletionIds));
			}

			return reasons.Count == 0 ? null : string.Join("\n\n", reasons);
		}

		internal static bool TrySanitizeDependencyFile(
			string current,
			string baseline,
			IEnumerable<string> ignoredPackageIds,
			out string sanitized,
			out IReadOnlyList<string> meaningfulChangedIds,
			out IReadOnlyList<string> ignoredChangedIds,
			out string failureReason)
		{
			sanitized = current;
			meaningfulChangedIds = Array.Empty<string>();
			ignoredChangedIds = Array.Empty<string>();
			failureReason = null;
			HashSet<string> ignoredIds = new HashSet<string>(
				ignoredPackageIds ?? Enumerable.Empty<string>(),
				StringComparer.Ordinal);
			if (!TryParseDependencies(current, out Dictionary<string, JsonProperty> currentEntries, out failureReason) ||
				!TryParseDependencies(baseline, out Dictionary<string, JsonProperty> baselineEntries, out failureReason))
			{
				return false;
			}

			HashSet<string> originalChanges = GetChangedIds(current, currentEntries, baseline, baselineEntries);
			ignoredChangedIds = originalChanges
				.Where(ignoredIds.Contains)
				.OrderBy(id => id, StringComparer.Ordinal)
				.ToArray();
			if (!TryRestoreIgnoredDependencies(current, baseline, ignoredIds, out sanitized, out failureReason) ||
				!TryParseDependencies(sanitized, out Dictionary<string, JsonProperty> sanitizedEntries, out failureReason))
			{
				return false;
			}

			HashSet<string> meaningfulChanges = GetChangedIds(sanitized, sanitizedEntries, baseline, baselineEntries);
			if (!TryGetDependencyEnvelope(sanitized, out string sanitizedEnvelope, out failureReason) ||
				!TryGetDependencyEnvelope(baseline, out string baselineEnvelope, out failureReason))
			{
				return false;
			}

			if (!string.Equals(sanitizedEnvelope, baselineEnvelope, StringComparison.Ordinal))
			{
				meaningfulChanges.Add("Project package configuration");
			}

			meaningfulChangedIds = meaningfulChanges.OrderBy(id => id, StringComparer.Ordinal).ToArray();
			return true;
		}

		private static bool TryPlanFile(
			string repositoryRoot,
			string fullPath,
			string relativePath,
			IReadOnlyCollection<string> ignoredIds,
			Dictionary<string, string> stagedContents,
			Dictionary<string, string> sourceContents,
			HashSet<string> changedIds,
			HashSet<string> ignoredChangedIds,
			out string baseline,
			out string failureReason)
		{
			baseline = null;
			failureReason = null;
			if (!File.Exists(fullPath))
			{
				failureReason = $"[Package Hub] Consumer dependency file is missing: '{fullPath}'.";
				return false;
			}

			PackageHubCommandResult head = PackageHubGitClient.GetFileAtHead(repositoryRoot, relativePath);
			if (!head.IsSuccessful)
			{
				failureReason = "Project Update needs a baseline commit containing Packages/manifest.json and Packages/packages-lock.json. " +
					"Commit the current dependency files before changing packages, then refresh. " + head.CombinedOutput;
				return false;
			}

			string current = File.ReadAllText(fullPath);
			baseline = PreserveTrailingNewline(head.StandardOutput, current);
			if (!TrySanitizeDependencyFile(
				current,
				baseline,
				ignoredIds,
				out string sanitized,
				out IReadOnlyList<string> meaningfulChanges,
				out IReadOnlyList<string> ignoredChanges,
				out failureReason))
			{
				failureReason = $"[Package Hub] Could not inspect '{relativePath}': {failureReason}";
				return false;
			}

			ignoredChangedIds.UnionWith(ignoredChanges);
			changedIds.UnionWith(meaningfulChanges);
			if (meaningfulChanges.Count > 0)
			{
				stagedContents[relativePath] = sanitized;
				sourceContents[relativePath] = current;
			}

			return true;
		}

		private static bool TryRestoreIgnoredDependencies(
			string current,
			string baseline,
			IEnumerable<string> ignoredIds,
			out string sanitized,
			out string failureReason)
		{
			sanitized = current;
			failureReason = null;
			foreach (string ignoredId in ignoredIds)
			{
				if (!TryParseDependencies(sanitized, out Dictionary<string, JsonProperty> currentEntries, out failureReason) ||
					!TryParseDependencies(baseline, out Dictionary<string, JsonProperty> baselineEntries, out failureReason))
				{
					return false;
				}

				currentEntries.TryGetValue(ignoredId, out JsonProperty currentEntry);
				baselineEntries.TryGetValue(ignoredId, out JsonProperty baselineEntry);
				if (currentEntry == null && baselineEntry == null)
				{
					continue;
				}

				if (currentEntry == null)
				{
					failureReason = $"'{ignoredId}' is missing from the working dependency file and cannot be restored safely.";
					return false;
				}

				if (baselineEntry != null)
				{
					string baselineValue = baseline.Substring(baselineEntry.ValueStart, baselineEntry.ValueLength);
					sanitized = sanitized.Remove(currentEntry.ValueStart, currentEntry.ValueLength)
						.Insert(currentEntry.ValueStart, baselineValue);
					continue;
				}

				sanitized = RemoveProperty(sanitized, currentEntry);
			}

			return true;
		}

		private static string RemoveProperty(string json, JsonProperty property)
		{
			int lineStart = json.LastIndexOf('\n', Math.Max(0, property.KeyStart - 1));
			lineStart = lineStart < 0 ? property.KeyStart : lineStart + 1;
			int cursor = property.ValueStart + property.ValueLength;
			while (cursor < json.Length && char.IsWhiteSpace(json[cursor]) && json[cursor] != '\r' && json[cursor] != '\n')
			{
				cursor++;
			}

			if (cursor < json.Length && json[cursor] == ',')
			{
				cursor++;
				if (cursor < json.Length && json[cursor] == '\r')
				{
					cursor++;
				}
				if (cursor < json.Length && json[cursor] == '\n')
				{
					cursor++;
				}
				return json.Remove(lineStart, cursor - lineStart);
			}

			int previous = lineStart - 1;
			while (previous >= 0 && char.IsWhiteSpace(json[previous]))
			{
				previous--;
			}

			int removeStart = previous >= 0 && json[previous] == ',' ? previous : lineStart;
			return json.Remove(removeStart, property.ValueStart + property.ValueLength - removeStart);
		}

		private static HashSet<string> GetChangedIds(
			string current,
			IReadOnlyDictionary<string, JsonProperty> currentEntries,
			string baseline,
			IReadOnlyDictionary<string, JsonProperty> baselineEntries)
		{
			HashSet<string> ids = new HashSet<string>(currentEntries.Keys, StringComparer.Ordinal);
			ids.UnionWith(baselineEntries.Keys);
			ids.RemoveWhere(id =>
				currentEntries.TryGetValue(id, out JsonProperty currentEntry) &&
				baselineEntries.TryGetValue(id, out JsonProperty baselineEntry) &&
				string.Equals(
					NormalizeJson(current.Substring(currentEntry.ValueStart, currentEntry.ValueLength)),
					NormalizeJson(baseline.Substring(baselineEntry.ValueStart, baselineEntry.ValueLength)),
					StringComparison.Ordinal));
			return ids;
		}

		internal static bool MatchesGitLock(string id, string identifier, string commit)
		{
			try
			{
				string json = File.ReadAllText(Path.Combine(PackageHubConsumerProject.ProjectRoot, "Packages/packages-lock.json"));
				return TryParseDependencies(json, out Dictionary<string, JsonProperty> dependencies, out _) &&
					dependencies.TryGetValue(id, out JsonProperty property) &&
					UnityEngine.JsonUtility.FromJson<GitLockEntry>(json.Substring(property.ValueStart, property.ValueLength)) is GitLockEntry entry &&
					entry.source == "git" && entry.version == identifier && entry.hash == commit;
			}
			catch (Exception)
			{
				return false;
			}
		}

		[Serializable]
		private sealed class GitLockEntry
		{
			public string source = null;
			public string version = null;
			public string hash = null;
			public int depth = 0;
		}

		private static bool TryParseDependencies(
			string json,
			out Dictionary<string, JsonProperty> properties,
			out string failureReason)
		{
			properties = new Dictionary<string, JsonProperty>(StringComparer.Ordinal);
			failureReason = null;
			if (!TryGetDependenciesObjectRange(json, out int objectStart, out int objectEnd, out failureReason))
			{
				return false;
			}

			int cursor = objectStart + 1;
			while (cursor < objectEnd)
			{
				SkipWhitespaceAndCommas(json, ref cursor, objectEnd);
				if (cursor >= objectEnd)
				{
					break;
				}

				if (json[cursor] != '"' || !TryReadString(json, cursor, out int keyEnd))
				{
					failureReason = $"Dependency key is malformed near character {cursor}.";
					return false;
				}

				string key = json.Substring(cursor + 1, keyEnd - cursor - 1);
				int keyStart = cursor;
				cursor = keyEnd + 1;
				SkipWhitespace(json, ref cursor, objectEnd);
				if (cursor >= objectEnd || json[cursor] != ':')
				{
					failureReason = $"Dependency '{key}' has no value separator.";
					return false;
				}

				cursor++;
				SkipWhitespace(json, ref cursor, objectEnd);
				int valueStart = cursor;
				if (!TryReadValue(json, ref cursor, objectEnd))
				{
					failureReason = $"Dependency '{key}' has a malformed value.";
					return false;
				}

				properties[key] = new JsonProperty(keyStart, valueStart, cursor - valueStart);
			}

			return true;
		}

		private static bool TryGetDependencyEnvelope(
			string json,
			out string envelope,
			out string failureReason)
		{
			envelope = null;
			if (!TryGetDependenciesObjectRange(json, out int objectStart, out int objectEnd, out failureReason))
			{
				return false;
			}

			envelope = NormalizeJson(json.Remove(objectStart, objectEnd - objectStart + 1).Insert(objectStart, "{}"));
			return true;
		}

		private static bool TryGetDependenciesObjectRange(
			string json,
			out int objectStart,
			out int objectEnd,
			out string failureReason)
		{
			int dependencyName = json.IndexOf("\"dependencies\"", StringComparison.Ordinal);
			if (dependencyName < 0)
			{
				objectStart = -1;
				objectEnd = -1;
				failureReason = "Root dependencies object is missing.";
				return false;
			}

			objectStart = json.IndexOf('{', dependencyName + 14);
			objectEnd = -1;
			if (objectStart < 0 || !TryFindMatching(json, objectStart, '{', '}', out objectEnd))
			{
				failureReason = "Root dependencies object is malformed.";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool TryReadValue(string json, ref int cursor, int limit)
		{
			if (cursor >= limit)
			{
				return false;
			}

			char start = json[cursor];
			if (start == '"')
			{
				if (!TryReadString(json, cursor, out int stringEnd))
				{
					return false;
				}

				cursor = stringEnd + 1;
				return true;
			}

			if (start == '{' || start == '[')
			{
				char close = start == '{' ? '}' : ']';
				if (!TryFindMatching(json, cursor, start, close, out int valueEnd))
				{
					return false;
				}

				cursor = valueEnd + 1;
				return true;
			}

			while (cursor < limit && json[cursor] != ',' && json[cursor] != '}')
			{
				cursor++;
			}

			return cursor > 0;
		}

		private static bool TryFindMatching(
			string json,
			int start,
			char open,
			char close,
			out int end)
		{
			int depth = 0;
			bool inString = false;
			bool escaped = false;
			for (int i = start; i < json.Length; i++)
			{
				char character = json[i];
				if (inString)
				{
					if (escaped)
					{
						escaped = false;
					}
					else if (character == '\\')
					{
						escaped = true;
					}
					else if (character == '"')
					{
						inString = false;
					}
					continue;
				}

				if (character == '"')
				{
					inString = true;
				}
				else if (character == open)
				{
					depth++;
				}
				else if (character == close && --depth == 0)
				{
					end = i;
					return true;
				}
			}

			end = -1;
			return false;
		}

		private static bool TryReadString(string json, int start, out int end)
		{
			bool escaped = false;
			for (int i = start + 1; i < json.Length; i++)
			{
				if (escaped)
				{
					escaped = false;
					continue;
				}

				if (json[i] == '\\')
				{
					escaped = true;
				}
				else if (json[i] == '"')
				{
					end = i;
					return true;
				}
			}

			end = -1;
			return false;
		}

		private static string NormalizeJson(string json)
		{
			StringBuilder builder = new StringBuilder(json.Length);
			bool inString = false;
			bool escaped = false;
			foreach (char character in json)
			{
				if (inString)
				{
					builder.Append(character);
					if (escaped)
					{
						escaped = false;
					}
					else if (character == '\\')
					{
						escaped = true;
					}
					else if (character == '"')
					{
						inString = false;
					}
				}
				else if (character == '"')
				{
					inString = true;
					builder.Append(character);
				}
				else if (!char.IsWhiteSpace(character))
				{
					builder.Append(character);
				}
			}

			return builder.ToString();
		}

		private static string PreserveTrailingNewline(string baseline, string current)
		{
			return current.EndsWith("\r\n", StringComparison.Ordinal)
				? baseline + "\r\n"
				: current.EndsWith("\n", StringComparison.Ordinal)
					? baseline + "\n"
					: baseline;
		}

		private static void SkipWhitespace(string json, ref int cursor, int limit)
		{
			while (cursor < limit && char.IsWhiteSpace(json[cursor]))
			{
				cursor++;
			}
		}

		private static void SkipWhitespaceAndCommas(string json, ref int cursor, int limit)
		{
			while (cursor < limit && (char.IsWhiteSpace(json[cursor]) || json[cursor] == ','))
			{
				cursor++;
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

		private sealed class JsonProperty
		{
			public JsonProperty(int keyStart, int valueStart, int valueLength)
			{
				KeyStart = keyStart;
				ValueStart = valueStart;
				ValueLength = valueLength;
			}

			public int KeyStart { get; }
			public int ValueStart { get; }
			public int ValueLength { get; }
		}
	}
}
