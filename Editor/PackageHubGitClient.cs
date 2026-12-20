using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubGitClient
	{
		private const int CommandTimeoutMilliseconds = 60000;
		private const long MaximumInlineDiffBytes = 524288;

		public static bool TryGetRepositoryRoot(string path, out string repositoryRoot, out string failureReason)
		{
			repositoryRoot = null;
			failureReason = null;
			if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
			{
				failureReason = $"[Package Hub] Repository path is unavailable: '{path}'.";
				return false;
			}

			PackageHubCommandResult result = RunGit(path, new[] { "rev-parse", "--show-toplevel" });
			if (!result.IsSuccessful)
			{
				failureReason = $"[Package Hub] Could not identify the Git repository for '{path}': {result.CombinedOutput}";
				return false;
			}

			repositoryRoot = Path.GetFullPath(result.StandardOutput.Trim());
			return true;
		}

		public static bool TryGetStatus(string repositoryPath, out PackageHubGitStatus status, out string failureReason)
		{
			status = new PackageHubGitStatus();
			failureReason = null;
			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out failureReason))
			{
				return false;
			}

			PackageHubCommandResult result = RunGit(
				repositoryRoot,
				new[] { "status", "--porcelain=v1", "--branch", "--untracked-files=all" });
			if (!result.IsSuccessful)
			{
				failureReason = $"[Package Hub] Could not read Git status for '{repositoryRoot}': {result.CombinedOutput}";
				return false;
			}

			string[] lines = result.StandardOutput.Replace("\r", string.Empty).Split('\n');
			if (lines.Length > 0 && lines[0].StartsWith("## ", StringComparison.Ordinal))
			{
				ParseBranchHeader(lines[0].Substring(3), status);
			}

			for (int i = 1; i < lines.Length; i++)
			{
				string line = lines[i];
				if (line.Length < 4)
				{
					continue;
				}

				string filePath = line.Substring(3);
				int renameSeparator = filePath.IndexOf(" -> ", StringComparison.Ordinal);
				if (renameSeparator >= 0)
				{
					filePath = filePath.Substring(renameSeparator + 4);
				}

				status.Files.Add(new PackageHubGitFile
				{
					IndexStatus = line[0].ToString(),
					WorkTreeStatus = line[1].ToString(),
					Path = filePath.Trim('"')
				});
			}

			return true;
		}

		public static PackageHubCommandResult GetDiff(string repositoryPath, string relativePath, bool staged)
		{
			if (!TryValidateRelativePath(repositoryPath, relativePath, out string repositoryRoot, out string failureReason))
			{
				return Failure(failureReason);
			}

			List<string> arguments = new List<string> { "diff" };
			if (staged)
			{
				arguments.Add("--cached");
			}

			arguments.Add("--");
			arguments.Add(relativePath);
			PackageHubCommandResult result = RunGit(repositoryRoot, arguments);
			if (result.IsSuccessful && string.IsNullOrWhiteSpace(result.StandardOutput))
			{
				string fullPath = Path.GetFullPath(Path.Combine(repositoryRoot, relativePath));
				if (File.Exists(fullPath))
				{
					try
					{
						FileInfo fileInfo = new FileInfo(fullPath);
						if (fileInfo.Length > MaximumInlineDiffBytes)
						{
							result.StandardOutput = $"File is too large for inline review ({fileInfo.Length} bytes). Open it in an external diff tool.";
						}
						else
						{
							byte[] bytes = File.ReadAllBytes(fullPath);
							result.StandardOutput = Array.IndexOf(bytes, (byte)0) >= 0
								? "Binary file cannot be shown as a text diff."
								: Encoding.UTF8.GetString(bytes);
						}
					}
					catch (Exception exception)
					{
						result.StandardError = $"Binary or unreadable file: {exception.Message}";
					}
				}
			}

			return result;
		}

		public static PackageHubCommandResult CommitSelected(
			string repositoryPath,
			IReadOnlyList<string> selectedPaths,
			string message)
		{
			if (string.IsNullOrWhiteSpace(message))
			{
				return Failure("[Package Hub] Commit message is required.");
			}

			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out string failureReason))
			{
				return Failure(failureReason);
			}

			if (selectedPaths.Count > 0)
			{
				List<string> stageArguments = new List<string> { "add", "--" };
				foreach (string selectedPath in selectedPaths)
				{
					if (!TryValidateRelativePath(repositoryRoot, selectedPath, out _, out failureReason))
					{
						return Failure(failureReason);
					}

					stageArguments.Add(selectedPath);
				}

				PackageHubCommandResult stageResult = RunGit(repositoryRoot, stageArguments);
				if (!stageResult.IsSuccessful)
				{
					return stageResult;
				}
			}

			return CommitStaged(repositoryRoot, message);
		}

		public static PackageHubCommandResult CommitSelectedContents(
			string repositoryPath,
			IReadOnlyDictionary<string, string> selectedContents,
			string message)
		{
			return CommitSelectedContents(
				repositoryPath,
				selectedContents,
				Array.Empty<string>(),
				message);
		}

		public static PackageHubCommandResult CommitSelectedContents(
			string repositoryPath,
			IReadOnlyDictionary<string, string> selectedContents,
			IReadOnlyCollection<string> deletedPaths,
			string message)
		{
			if (string.IsNullOrWhiteSpace(message))
			{
				return Failure("[Package Hub] Commit message is required.");
			}

			int contentCount = selectedContents?.Count ?? 0;
			int deletionCount = deletedPaths?.Count ?? 0;
			if (contentCount == 0 && deletionCount == 0)
			{
				return Failure("[Package Hub] Select at least one project update to commit.");
			}

			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out string failureReason))
			{
				return Failure(failureReason);
			}

			foreach (KeyValuePair<string, string> selectedContent in selectedContents ??
				new Dictionary<string, string>())
			{
				if (!TryValidateRelativePath(repositoryRoot, selectedContent.Key, out _, out failureReason))
				{
					return Failure(failureReason);
				}
			}

			HashSet<string> deletionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (string deletedPath in deletedPaths ?? Array.Empty<string>())
			{
				if (selectedContents != null && selectedContents.ContainsKey(deletedPath))
				{
					return Failure($"[Package Hub] Project update cannot both write and delete '{deletedPath}'.");
				}

				if (!deletionPaths.Add(deletedPath))
				{
					return Failure($"[Package Hub] Project update contains the deletion more than once: '{deletedPath}'.");
				}

				if (!TryValidateRelativePath(repositoryRoot, deletedPath, out _, out failureReason))
				{
					return Failure(failureReason);
				}
			}

			if (!TryGetStatus(repositoryRoot, out PackageHubGitStatus status, out failureReason))
			{
				return Failure(failureReason);
			}

			foreach (string deletedPath in deletionPaths)
			{
				PackageHubGitFile gitFile = status.Files.FirstOrDefault(file =>
					string.Equals(file.Path, deletedPath, StringComparison.OrdinalIgnoreCase));
				if (gitFile == null || !gitFile.IsDeleted)
				{
					string gitState = gitFile == null
						? "not present in Git status"
						: $"reported as '{gitFile.IndexStatus}{gitFile.WorkTreeStatus}'";
					return Failure(
						$"[Package Hub] Git no longer reports the selected project file as deleted: '{deletedPath}' ({gitState}). Refresh and review the project update again.");
				}
			}

			foreach (KeyValuePair<string, string> selectedContent in selectedContents ??
				new Dictionary<string, string>())
			{

				PackageHubCommandResult blobResult = RunGit(
					repositoryRoot,
					new[] { "hash-object", "-w", "--stdin" },
					selectedContent.Value);
				if (!blobResult.IsSuccessful || string.IsNullOrWhiteSpace(blobResult.StandardOutput))
				{
					return blobResult.IsSuccessful
						? Failure($"[Package Hub] Git did not create a blob for '{selectedContent.Key}'.")
						: blobResult;
				}

				string cacheInfo = $"100644,{blobResult.StandardOutput.Trim()},{selectedContent.Key}";
				PackageHubCommandResult stageResult = RunGit(
					repositoryRoot,
					new[] { "update-index", "--add", "--cacheinfo", cacheInfo });
				if (!stageResult.IsSuccessful)
				{
					return stageResult;
				}
			}

			foreach (string deletedPath in deletionPaths)
			{
				PackageHubCommandResult stageResult = RunGit(
					repositoryRoot,
					new[] { "update-index", "--force-remove", "--", deletedPath });
				if (!stageResult.IsSuccessful)
				{
					return stageResult;
				}
			}

			if (!TryGetStatus(repositoryRoot, out PackageHubGitStatus stagedStatus, out failureReason))
			{
				return Failure(failureReason);
			}

			foreach (string deletedPath in deletionPaths)
			{
				PackageHubGitFile stagedFile = stagedStatus.Files.FirstOrDefault(file =>
					string.Equals(file.Path, deletedPath, StringComparison.OrdinalIgnoreCase));
				if (stagedFile == null || stagedFile.IndexStatus != "D")
				{
					return Failure($"[Package Hub] Git did not stage the selected project deletion: '{deletedPath}'.");
				}
			}

			return CommitStaged(repositoryRoot, message);
		}

		public static PackageHubCommandResult GetFileAtHead(string repositoryPath, string relativePath)
		{
			if (!TryValidateRelativePath(repositoryPath, relativePath, out string repositoryRoot, out string failureReason))
			{
				return Failure(failureReason);
			}

			return RunGit(repositoryRoot, new[] { "show", $"HEAD:{relativePath}" });
		}

		public static PackageHubCommandResult GetContentDiff(
			string repositoryPath,
			string relativePath,
			string proposedContent)
		{
			PackageHubCommandResult head = GetFileAtHead(repositoryPath, relativePath);
			if (!head.IsSuccessful)
			{
				return head;
			}

			string originalPath = Path.GetTempFileName();
			string proposedPath = Path.GetTempFileName();
			try
			{
				string originalContent = proposedContent != null && proposedContent.EndsWith("\r\n", StringComparison.Ordinal)
					? head.StandardOutput + "\r\n"
					: proposedContent != null && proposedContent.EndsWith("\n", StringComparison.Ordinal)
						? head.StandardOutput + "\n"
						: head.StandardOutput;
				File.WriteAllText(originalPath, originalContent);
				File.WriteAllText(proposedPath, proposedContent ?? string.Empty);
				PackageHubCommandResult diff = RunGit(
					repositoryPath,
					new[] { "diff", "--no-index", "--no-ext-diff", "--", originalPath, proposedPath });
				if (diff.ExitCode == 1)
				{
					diff.ExitCode = 0;
				}

				diff.StandardOutput = diff.StandardOutput
					.Replace(originalPath.Replace('\\', '/'), $"a/{relativePath}")
					.Replace(proposedPath.Replace('\\', '/'), $"b/{relativePath}")
					.Replace(originalPath, $"a/{relativePath}")
					.Replace(proposedPath, $"b/{relativePath}");
				return diff;
			}
			catch (Exception exception)
			{
				return Failure($"[Package Hub] Could not build the consumer diff for '{relativePath}': {exception.Message}");
			}
			finally
			{
				TryDeleteTemporaryFile(originalPath);
				TryDeleteTemporaryFile(proposedPath);
			}
		}

		public static PackageHubCommandResult GetFileComparisonDiff(
			string repositoryPath,
			string originalPath,
			string proposedPath,
			string displayPath)
		{
			if (!File.Exists(originalPath) || !File.Exists(proposedPath))
			{
				return Failure($"[Package Hub] Both files are required for comparison: '{displayPath}'.");
			}

			PackageHubCommandResult diff = RunGit(
				repositoryPath,
				new[] { "diff", "--no-index", "--no-ext-diff", "--", originalPath, proposedPath });
			if (diff.ExitCode == 1)
			{
				diff.ExitCode = 0;
			}

			diff.StandardOutput = diff.StandardOutput
				.Replace(originalPath.Replace('\\', '/'), $"a/{displayPath}")
				.Replace(proposedPath.Replace('\\', '/'), $"b/{displayPath}")
				.Replace(originalPath, $"a/{displayPath}")
				.Replace(proposedPath, $"b/{displayPath}");
			return diff;
		}

		private static PackageHubCommandResult CommitStaged(string repositoryRoot, string message)
		{
			PackageHubCommandResult stagedCheck = RunGit(repositoryRoot, new[] { "diff", "--cached", "--quiet" });
			if (stagedCheck.ExitCode == 0)
			{
				return Failure("[Package Hub] No staged changes are available to commit.");
			}
			if (stagedCheck.ExitCode > 1)
			{
				return stagedCheck;
			}

			PackageHubCommandResult commitResult = RunGit(repositoryRoot, new[] { "commit", "-m", message });
			PackageHubOperationLog.Append("git commit", repositoryRoot, commitResult.ExitCode, commitResult.CombinedOutput);
			return commitResult;
		}

		public static bool TryBuildPushPlan(
			string repositoryPath,
			out PackageHubPushPlan plan,
			out string failureReason)
		{
			plan = null;
			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out failureReason))
			{
				return false;
			}

			if (!TryGetStatus(repositoryRoot, out PackageHubGitStatus status, out failureReason))
			{
				return false;
			}

			plan = new PackageHubPushPlan
			{
				RepositoryRoot = repositoryRoot,
				LocalBranch = status.Branch,
				Upstream = status.Upstream,
				Ahead = status.Ahead,
				Behind = status.Behind,
				IsDirty = !status.IsClean
			};

			if (string.IsNullOrWhiteSpace(status.Upstream))
			{
				plan.BlockReason = "The current branch has no configured upstream. Configure it outside the Hub before pushing.";
				return true;
			}

			int separatorIndex = status.Upstream.IndexOf('/');
			if (separatorIndex <= 0 || separatorIndex == status.Upstream.Length - 1)
			{
				plan.BlockReason = $"The configured upstream '{status.Upstream}' is not a valid remote branch.";
				return true;
			}

			plan.RemoteName = status.Upstream.Substring(0, separatorIndex);
			plan.RemoteBranch = status.Upstream.Substring(separatorIndex + 1);
			PackageHubCommandResult outgoingResult = GetOutgoingCommits(repositoryRoot);
			if (!outgoingResult.IsSuccessful)
			{
				failureReason = $"[Package Hub] Could not inspect outgoing commits for '{repositoryRoot}': {outgoingResult.CombinedOutput}";
				plan = null;
				return false;
			}

			plan.OutgoingCommits.AddRange(outgoingResult.StandardOutput
				.Replace("\r", string.Empty)
				.Split('\n')
				.Where(line => !string.IsNullOrWhiteSpace(line)));
			if (plan.IsDirty)
			{
				plan.BlockReason = "Review and commit or discard working-tree changes before pushing.";
			}
			else if (plan.Behind > 0)
			{
				plan.BlockReason = $"The local branch is behind {plan.Upstream} by {plan.Behind}. Resolve it outside the Hub before pushing.";
			}
			else if (plan.Ahead == 0 || plan.OutgoingCommits.Count == 0)
			{
				plan.BlockReason = "The branch has no outgoing commits to push.";
			}

			failureReason = null;
			return true;
		}

		public static PackageHubCommandResult Push(PackageHubPushPlan expectedPlan)
		{
			if (expectedPlan == null)
			{
				return Failure("[Package Hub] Push confirmation is missing.");
			}

			if (!TryBuildPushPlan(expectedPlan.RepositoryRoot, out PackageHubPushPlan currentPlan, out string failureReason))
			{
				return Failure(failureReason);
			}

			if (!currentPlan.CanPush)
			{
				return Failure($"[Package Hub] Push is blocked: {currentPlan.BlockReason}");
			}

			if (!expectedPlan.Matches(currentPlan))
			{
				return Failure("[Package Hub] Repository state changed after confirmation. Refresh and review the push again.");
			}

			PackageHubCommandResult pushResult = RunGit(
				currentPlan.RepositoryRoot,
				new[]
				{
					"push",
					"--porcelain",
					"--",
					currentPlan.RemoteName,
					$"{currentPlan.LocalBranch}:{currentPlan.RemoteBranch}"
				});
			PackageHubOperationLog.Append("git push", currentPlan.RepositoryRoot, pushResult.ExitCode, pushResult.CombinedOutput);
			return pushResult;
		}

		public static PackageHubCommandResult GetOutgoingCommits(string repositoryPath)
		{
			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out string failureReason))
			{
				return Failure(failureReason);
			}

			return RunGit(repositoryRoot, new[] { "log", "--format=%h %s", "@{upstream}..HEAD" });
		}

		public static PackageHubCommandResult GetHeadSummary(string repositoryPath)
		{
			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out string failureReason))
			{
				return Failure(failureReason);
			}

			return RunGit(repositoryRoot, new[] { "log", "-1", "--format=%h %s" });
		}

		public static bool TryBuildReleasePlan(
			PackageHubPackageDefinition package,
			string repositoryPath,
			string requestedVersion,
			out PackageHubReleasePlan plan,
			out string failureReason)
		{
			plan = null;
			if (package == null)
			{
				failureReason = "[Package Hub] Package definition is missing.";
				return false;
			}

			if (!TryGetRepositoryRoot(repositoryPath, out string repositoryRoot, out failureReason))
			{
				return false;
			}

			if (!PackageHubReleaseVersion.TryNormalize(requestedVersion, out string releaseVersion, out failureReason))
			{
				failureReason = $"[Package Hub] {failureReason}";
				return false;
			}

			if (!TryGetStatus(repositoryRoot, out PackageHubGitStatus status, out failureReason))
			{
				return false;
			}

			bool manifestRead = PackageHubReleaseVersion.TryReadManifest(
				repositoryRoot,
				out string manifestPackageId,
				out string currentVersion,
				out string manifestFailure);
			bool releaseVersionIsNewer = false;
			string versionComparisonFailure = manifestFailure;
			bool releaseVersionCompared = manifestRead && PackageHubReleaseVersion.TryIsNewerThan(
				currentVersion,
				releaseVersion,
				out releaseVersionIsNewer,
				out versionComparisonFailure);
			plan = new PackageHubReleasePlan
			{
				RepositoryRoot = repositoryRoot,
				CurrentVersion = currentVersion,
				ReleaseVersion = releaseVersion,
				Tag = $"v{releaseVersion}"
			};
			AddReleaseCheck(
				plan,
				manifestRead && manifestPackageId == package.Id,
				"Package identity",
				manifestRead
					? $"Manifest package ID is '{manifestPackageId}', expected '{package.Id}'."
					: manifestFailure);
			AddReleaseCheck(
				plan,
				releaseVersionCompared && releaseVersionIsNewer,
				"Release version",
				!releaseVersionCompared
					? versionComparisonFailure ?? manifestFailure
					: $"Release version {releaseVersion} must be newer than {currentVersion}.");
			AddReleaseCheck(plan, status.IsClean, "Clean repository", status.IsClean ? "No uncommitted changes." : "Commit or discard repository changes first.");
			AddReleaseCheck(
				plan,
				status.Branch == package.DevelopmentBranch,
				"Development branch",
				$"Current branch is '{status.Branch}', expected '{package.DevelopmentBranch}'.");

			bool developmentBranchExists = RunGit(
				repositoryRoot,
				new[] { "show-ref", "--verify", "--quiet", $"refs/heads/{package.DevelopmentBranch}" }).ExitCode == 0;
			bool releaseBranchExists = RunGit(
				repositoryRoot,
				new[] { "show-ref", "--verify", "--quiet", $"refs/heads/{package.ReleaseBranch}" }).ExitCode == 0;
			AddReleaseCheck(
				plan,
				developmentBranchExists && releaseBranchExists,
				"Required branches",
				$"Expected local branches '{package.DevelopmentBranch}' and '{package.ReleaseBranch}'.");

			PackageHubCommandResult mergeState = RunGit(repositoryRoot, new[] { "rev-parse", "-q", "--verify", "MERGE_HEAD" });
			bool hasRebaseState = GitStateDirectoryExists(repositoryRoot, "rebase-merge") ||
				GitStateDirectoryExists(repositoryRoot, "rebase-apply");
			AddReleaseCheck(
				plan,
				mergeState.ExitCode != 0 && !hasRebaseState,
				"Merge and rebase state",
				"Finish or abort the active merge or rebase outside the Hub.");

			bool hasUpstream = !string.IsNullOrWhiteSpace(status.Upstream);
			if (hasUpstream)
			{
				int separatorIndex = status.Upstream.IndexOf('/');
				if (separatorIndex > 0)
				{
					plan.RemoteName = status.Upstream.Substring(0, separatorIndex);
				}
			}

			AddReleaseCheck(
				plan,
				hasUpstream,
				"Development upstream",
				hasUpstream
					? $"'{status.Branch}' is ahead {status.Ahead} and behind {status.Behind} relative to '{status.Upstream}'."
					: $"'{status.Branch}' has no configured upstream.");

			PackageHubCommandResult fastForwardCheck = RunGit(
				repositoryRoot,
				new[] { "merge-base", "--is-ancestor", package.ReleaseBranch, package.DevelopmentBranch });
			AddReleaseCheck(
				plan,
				fastForwardCheck.IsSuccessful,
				"Fast-forward release branch",
				$"'{package.ReleaseBranch}' must be an ancestor of '{package.DevelopmentBranch}'.");

			PackageHubCommandResult localTagCheck = RunGit(
				repositoryRoot,
				new[] { "show-ref", "--verify", "--quiet", $"refs/tags/{plan.Tag}" });
			AddReleaseCheck(
				plan,
				localTagCheck.ExitCode == 1,
				"Local tag",
				localTagCheck.ExitCode == 0 ? $"Tag '{plan.Tag}' already exists locally." : $"Could not verify local tag '{plan.Tag}'.");

			bool remoteTagAvailable = false;
			string remoteTagDetail = "The development branch has no valid upstream remote.";
			if (!string.IsNullOrWhiteSpace(plan.RemoteName))
			{
				PackageHubCommandResult remoteTagCheck = RunGit(
					repositoryRoot,
					new[] { "ls-remote", "--exit-code", "--tags", plan.RemoteName, $"refs/tags/{plan.Tag}" });
				remoteTagAvailable = remoteTagCheck.ExitCode == 2;
				remoteTagDetail = remoteTagCheck.ExitCode == 0
					? $"Tag '{plan.Tag}' already exists on '{plan.RemoteName}'."
					: remoteTagCheck.ExitCode == 2
						? $"Tag '{plan.Tag}' is available on '{plan.RemoteName}'."
						: $"Could not verify '{plan.Tag}' on '{plan.RemoteName}': {remoteTagCheck.CombinedOutput}";
			}

			AddReleaseCheck(plan, remoteTagAvailable, "Remote tag", remoteTagDetail);
			bool releaseRefsReady = TryReadReleaseRefs(package, repositoryRoot, plan.RemoteName, plan.Tag, out ReleaseRefs refs, out string refsFailure);
			AddReleaseCheck(plan, releaseRefsReady && CanFastForwardRelease(repositoryRoot, refs), "Live release refs",
				refsFailure ?? "Both live branches must be ancestors of the local development commit.");
			failureReason = null;
			return true;
		}

		public static bool TryBuildReleaseDryRun(
			PackageHubPackageDefinition package,
			string repositoryPath,
			string tag,
			bool allowMissingUnityValidation,
			out string report)
		{
			StringBuilder builder = new StringBuilder();
			bool isValid = true;
			if (!TryGetStatus(repositoryPath, out PackageHubGitStatus status, out string failureReason))
			{
				report = failureReason;
				return false;
			}

			AppendCheck(builder, status.IsClean, "Repository is clean.", "Repository has uncommitted changes.", ref isValid);
			AppendCheck(
				builder,
				status.Branch == package.DevelopmentBranch,
				$"Current branch is '{package.DevelopmentBranch}'.",
				$"Current branch is '{status.Branch}', expected '{package.DevelopmentBranch}'.",
				ref isValid);
			AppendCheck(
				builder,
				status.Behind == 0,
				"Development branch is not behind upstream.",
				$"Development branch is behind by {status.Behind}.",
				ref isValid);

			PackageHubCommandResult mainCheck = RunGit(repositoryPath, new[]
			{
				"merge-base",
				"--is-ancestor",
				package.ReleaseBranch,
				package.DevelopmentBranch
			});
			AppendCheck(
				builder,
				mainCheck.IsSuccessful,
				$"'{package.ReleaseBranch}' can fast-forward to '{package.DevelopmentBranch}'.",
				$"'{package.ReleaseBranch}' cannot fast-forward to '{package.DevelopmentBranch}'.",
				ref isValid);

			PackageHubCommandResult tagCheck = RunGit(repositoryPath, new[] { "show-ref", "--verify", "--quiet", $"refs/tags/{tag}" });
			AppendCheck(builder, tagCheck.ExitCode != 0, $"Tag '{tag}' is available locally.", $"Tag '{tag}' already exists locally.", ref isValid);
			PackageHubCommandResult remoteTagCheck = RunGit(repositoryPath, new[]
			{
				"ls-remote",
				"--exit-code",
				"--tags",
				"origin",
				$"refs/tags/{tag}"
			});
			bool remoteTagIsAvailable = remoteTagCheck.ExitCode == 2;
			AppendCheck(
				builder,
				remoteTagIsAvailable,
				$"Tag '{tag}' is available on origin.",
				remoteTagCheck.ExitCode == 0
					? $"Tag '{tag}' already exists on origin."
					: $"Could not verify tag '{tag}' on origin: {remoteTagCheck.CombinedOutput}",
				ref isValid);

			List<string> missingUnityVersions = package.SupportedUnityVersions
				.Where(version => !UnityEngine.Application.unityVersion.StartsWith(version, StringComparison.Ordinal))
				.ToList();
			if (missingUnityVersions.Count > 0)
			{
				if (allowMissingUnityValidation)
				{
					builder.AppendLine($"OVERRIDE: Unity validation not run for {string.Join(", ", missingUnityVersions)}. Override recorded in this dry run.");
				}
				else
				{
					builder.AppendLine($"FAIL: Unity validation not run for {string.Join(", ", missingUnityVersions)}.");
					isValid = false;
				}
			}

			builder.AppendLine();
			builder.AppendLine("Dry-run release plan (nothing will be published):");
			builder.AppendLine($"1. Push '{package.DevelopmentBranch}'.");
			builder.AppendLine($"2. Fast-forward and push '{package.ReleaseBranch}'.");
			builder.AppendLine($"3. Create and push lightweight tag '{tag}'.");
			builder.AppendLine("4. Switch the consumer to the tagged Git dependency.");
			builder.AppendLine("5. Review the consumer dependency update as a separate commit.");

			report = builder.ToString().TrimEnd();
			PackageHubOperationLog.Append(
				allowMissingUnityValidation ? "release dry run with validation override" : "release dry run",
				repositoryPath,
				isValid ? 0 : 1,
				report);
			return isValid;
		}

		internal sealed class ReleaseRefs
		{
			public string Dev;
			public string LocalMain;
			public string RemoteDev;
			public string RemoteMain;
			public string LocalTag;
			public string RemoteTag;
		}

		internal static bool TryReadReleaseRefs(
			PackageHubPackageDefinition package, string root, string remote, string tag, out ReleaseRefs refs, out string failure)
		{
			refs = null;
			failure = "Configure the development upstream and a single fetch and push endpoint matching the package catalog.";
			if (string.IsNullOrEmpty(remote) || remote.StartsWith("-", StringComparison.Ordinal) || string.IsNullOrEmpty(package.GitUrl))
			{
				return false;
			}

			string Normalize(string url) => url.Trim().TrimEnd('/').Replace("git+https://", "https://");
			string catalogUrl = Normalize(package.GitUrl);
			PackageHubCommandResult fetchUrl = RunGit(root, new[] { "remote", "get-url", "--all", remote });
			PackageHubCommandResult pushUrl = RunGit(root, new[] { "remote", "get-url", "--push", "--all", remote });
			string devRef = $"refs/heads/{package.DevelopmentBranch}";
			string mainRef = $"refs/heads/{package.ReleaseBranch}";
			string tagRef = $"refs/tags/{tag}";
			PackageHubCommandResult upstream = RunGit(root, new[] { "rev-parse", "--symbolic-full-name", $"{package.DevelopmentBranch}@{{upstream}}" });
			if (!fetchUrl.IsSuccessful || !pushUrl.IsSuccessful || !upstream.IsSuccessful ||
				Normalize(fetchUrl.StandardOutput) != catalogUrl || Normalize(pushUrl.StandardOutput) != catalogUrl ||
				upstream.StandardOutput != $"refs/remotes/{remote}/{package.DevelopmentBranch}")
			{
				return false;
			}

			PackageHubCommandResult local = RunGit(root, new[] { "show-ref" });
			PackageHubCommandResult live = RunGit(root, new[] { "ls-remote", "--refs", "--", remote, devRef, mainRef, tagRef });
			if (!local.IsSuccessful || !live.IsSuccessful)
			{
				failure = $"Could not read release refs. {local.StandardError} {live.CombinedOutput}";
				return false;
			}

			string ReadRef(string output, string reference)
			{
				string[] row = output.Split('\n').Select(line => line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
					.FirstOrDefault(fields => fields.Length == 2 && fields[1] == reference);
				return row?[0];
			}

			refs = new ReleaseRefs
			{
				Dev = ReadRef(local.StandardOutput, devRef),
				LocalMain = ReadRef(local.StandardOutput, mainRef),
				LocalTag = ReadRef(local.StandardOutput, tagRef),
				RemoteDev = ReadRef(live.StandardOutput, devRef),
				RemoteMain = ReadRef(live.StandardOutput, mainRef),
				RemoteTag = ReadRef(live.StandardOutput, tagRef)
			};
			if (refs.Dev == null || refs.LocalMain == null || refs.RemoteDev == null || refs.RemoteMain == null)
			{
				failure = "A required local or remote release branch is missing.";
				return false;
			}

			failure = null;
			return true;
		}

		internal static bool CanFastForwardRelease(string root, ReleaseRefs refs)
		{
			return new[] { refs.LocalMain, refs.RemoteMain, refs.RemoteDev }.All(previous =>
				RunGit(root, new[] { "merge-base", "--is-ancestor", previous, refs.Dev }).IsSuccessful);
		}

		internal static string DescribeOutgoingRelease(string root, ReleaseRefs refs)
		{
			PackageHubCommandResult result = RunGit(root, new[] { "log", "--format=%h %s", $"{refs.RemoteDev}..{refs.Dev}" });
			return result.CombinedOutput;
		}

		internal static bool HasReleaseGitOperation(string root)
		{
			return new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(name =>
				RunGit(root, new[] { "rev-parse", "-q", "--verify", name }).IsSuccessful) ||
				GitStateDirectoryExists(root, "rebase-merge") || GitStateDirectoryExists(root, "rebase-apply");
		}

		internal static bool IsReleasePath(string path)
		{
			const string documentation = "Documentation~/";
			return path == "package.json" || path == "CHANGELOG.md" || path == "README.md" ||
				(path.StartsWith(documentation, StringComparison.Ordinal) && path.Length > documentation.Length &&
				 !path.Split('/').Any(part => part.Length == 0 || part == "." || part == ".."));
		}

		internal static bool AreReleaseChangesAllowed(string[] paths)
		{
			return paths.Contains("package.json") && paths.All(IsReleasePath);
		}

		internal static bool IsReviewedReleaseCommit(PackageHubReleaseExecution release, string commit)
		{
			// Check both sides of renames so a source deletion cannot hide behind a documentation destination.
			PackageHubCommandResult changed = RunGit(release.Root, new[]
			{
				"diff", "--name-only", "--no-renames", "-z", release.PreparationHead, commit, "--"
			});
			return changed.IsSuccessful &&
				RunGit(release.Root, new[] { "merge-base", "--is-ancestor", release.PreparationHead, commit }).IsSuccessful &&
				AreReleaseChangesAllowed(changed.StandardOutput.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries));
		}

		internal static bool CanCreateLightweightReleaseTag(string root)
		{
			PackageHubCommandResult setting = RunGit(root, new[] { "config", "--bool", "--get", "tag.gpgSign" });
			return setting.ExitCode == 1 || (setting.IsSuccessful && setting.StandardOutput == "false");
		}

		internal static PackageHubCommandResult ExecuteReleaseGitStep(PackageHubReleaseExecution release)
		{
			string devRef = $"refs/heads/{release.DevBranch}";
			string mainRef = $"refs/heads/{release.MainBranch}";
			string tagRef = $"refs/tags/{release.Tag}";
			string[] arguments;
			switch (release.Step)
			{
				case PackageHubReleaseStep.PushDev:
					arguments = new[] { "-c", "push.followTags=false", "push", "--porcelain", "--", release.Remote, $"{release.Commit}:{devRef}" };
					break;
				case PackageHubReleaseStep.FastForwardMain:
					arguments = new[] { "fetch", "--no-tags", "--no-prune", "--no-recurse-submodules", "--no-write-fetch-head",
						"--", ".", $"{release.Commit}:{mainRef}" };
					break;
				case PackageHubReleaseStep.PushMain:
					arguments = new[] { "-c", "push.followTags=false", "push", "--porcelain", "--", release.Remote, $"{release.Commit}:{mainRef}" };
					break;
				case PackageHubReleaseStep.CreateTag:
					arguments = new[] { "tag", "--", release.Tag, release.Commit };
					break;
				case PackageHubReleaseStep.PushTag:
					arguments = new[] { "-c", "push.followTags=false", "push", "--porcelain", "--", release.Remote, $"{release.Commit}:{tagRef}" };
					break;
				default:
					return Failure("Invalid release Git checkpoint.");
			}

			PackageHubCommandResult result = RunGit(release.Root, arguments);
			PackageHubOperationLog.Append($"release {release.Step}", release.Root, result.ExitCode, result.CombinedOutput);
			return result;
		}

		private static PackageHubCommandResult RunGit(
			string repositoryPath,
			IEnumerable<string> arguments,
			string standardInput = null)
		{
			try
			{
				ProcessStartInfo startInfo = new ProcessStartInfo
				{
					FileName = "git",
					Arguments = string.Join(" ", arguments.Select(QuoteArgument)),
					WorkingDirectory = Path.GetFullPath(repositoryPath),
					UseShellExecute = false,
					CreateNoWindow = true,
					WindowStyle = ProcessWindowStyle.Hidden,
					RedirectStandardInput = standardInput != null,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};

				using (Process process = Process.Start(startInfo))
				{
					if (process == null)
					{
						return Failure("[Package Hub] Git process could not be started.");
					}

					Task<string> standardOutputTask = process.StandardOutput.ReadToEndAsync();
					Task<string> standardErrorTask = process.StandardError.ReadToEndAsync();
					if (standardInput != null)
					{
						process.StandardInput.Write(standardInput);
						process.StandardInput.Close();
					}
					if (!process.WaitForExit(CommandTimeoutMilliseconds))
					{
						process.Kill();
						return Failure($"[Package Hub] Git operation timed out after {CommandTimeoutMilliseconds / 1000} seconds.");
					}

					string standardOutput = standardOutputTask.GetAwaiter().GetResult();
					string standardError = standardErrorTask.GetAwaiter().GetResult();

					return new PackageHubCommandResult
					{
						ExitCode = process.ExitCode,
						StandardOutput = standardOutput.TrimEnd(),
						StandardError = standardError.TrimEnd()
					};
				}
			}
			catch (Exception exception)
			{
				return Failure($"[Package Hub] Git operation failed in '{repositoryPath}': {exception.Message}");
			}
		}

		private static void TryDeleteTemporaryFile(string path)
		{
			try
			{
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
			catch (Exception)
			{
				// Temporary diff files are best-effort cleanup and contain no credentials.
			}
		}

		private static bool TryValidateRelativePath(
			string repositoryPath,
			string relativePath,
			out string repositoryRoot,
			out string failureReason)
		{
			if (!TryGetRepositoryRoot(repositoryPath, out repositoryRoot, out failureReason))
			{
				return false;
			}

			if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
			{
				failureReason = $"[Package Hub] Invalid repository-relative path: '{relativePath}'.";
				return false;
			}

			string rootWithSeparator = repositoryRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			string fullPath = Path.GetFullPath(Path.Combine(repositoryRoot, relativePath));
			if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
			{
				failureReason = $"[Package Hub] Path escapes the registered repository: '{relativePath}'.";
				return false;
			}

			return true;
		}

		private static void ParseBranchHeader(string header, PackageHubGitStatus status)
		{
			int trackingStart = header.IndexOf("...", StringComparison.Ordinal);
			int detailsStart = header.IndexOf(" [", StringComparison.Ordinal);
			status.Branch = trackingStart >= 0 ? header.Substring(0, trackingStart) : (detailsStart >= 0 ? header.Substring(0, detailsStart) : header);

			if (trackingStart >= 0)
			{
				int upstreamEnd = detailsStart >= 0 ? detailsStart : header.Length;
				status.Upstream = header.Substring(trackingStart + 3, upstreamEnd - trackingStart - 3);
			}

			status.Ahead = ParseCount(header, "ahead ");
			status.Behind = ParseCount(header, "behind ");
		}

		private static int ParseCount(string value, string marker)
		{
			int start = value.IndexOf(marker, StringComparison.Ordinal);
			if (start < 0)
			{
				return 0;
			}

			start += marker.Length;
			int end = start;
			while (end < value.Length && char.IsDigit(value[end]))
			{
				end++;
			}

			return int.TryParse(value.Substring(start, end - start), out int count) ? count : 0;
		}

		private static void AppendCheck(
			StringBuilder builder,
			bool passed,
			string successMessage,
			string failureMessage,
			ref bool isValid)
		{
			builder.AppendLine($"{(passed ? "PASS" : "FAIL")}: {(passed ? successMessage : failureMessage)}");
			isValid &= passed;
		}

		private static void AddReleaseCheck(
			PackageHubReleasePlan plan,
			bool passed,
			string label,
			string detail)
		{
			plan.Checks.Add(new PackageHubReleaseCheck
			{
				Label = label,
				Passed = passed,
				Detail = passed ? GetPassedReleaseDetail(label, plan) : detail
			});
		}

		private static string GetPassedReleaseDetail(string label, PackageHubReleasePlan plan)
		{
			switch (label)
			{
				case "Package identity":
					return "Manifest identity matches the selected package.";
				case "Release version":
					return $"Version will change from {plan.CurrentVersion} to {plan.ReleaseVersion}.";
				case "Local tag":
					return $"Tag '{plan.Tag}' is available locally.";
				default:
					return "Ready.";
			}
		}

		private static bool GitStateDirectoryExists(string repositoryRoot, string stateName)
		{
			PackageHubCommandResult pathResult = RunGit(repositoryRoot, new[] { "rev-parse", "--git-path", stateName });
			if (!pathResult.IsSuccessful || string.IsNullOrWhiteSpace(pathResult.StandardOutput))
			{
				return false;
			}

			string path = pathResult.StandardOutput.Trim();
			if (!Path.IsPathRooted(path))
			{
				path = Path.Combine(repositoryRoot, path);
			}

			return Directory.Exists(Path.GetFullPath(path));
		}

		private static PackageHubCommandResult Failure(string message)
		{
			return new PackageHubCommandResult
			{
				ExitCode = -1,
				StandardError = message ?? "[Package Hub] Unknown Git failure.",
				StandardOutput = string.Empty
			};
		}

		private static string QuoteArgument(string value)
		{
			if (value == null)
			{
				return "\"\"";
			}

			StringBuilder builder = new StringBuilder(value.Length + 2);
			builder.Append('"');
			int backslashCount = 0;
			foreach (char character in value)
			{
				if (character == '\\')
				{
					backslashCount++;
					continue;
				}

				if (character == '"')
				{
					builder.Append('\\', backslashCount * 2 + 1);
					builder.Append('"');
					backslashCount = 0;
					continue;
				}

				builder.Append('\\', backslashCount);
				backslashCount = 0;
				builder.Append(character);
			}

			builder.Append('\\', backslashCount * 2);
			builder.Append('"');
			return builder.ToString();
		}
	}
}
