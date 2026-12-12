using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using UnityEditor;
using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubReleaseCheck
	{
		public string Label;
		public bool Passed;
		public string Detail;
	}

	internal sealed class PackageHubReleasePlan
	{
		public string RepositoryRoot;
		public string CurrentVersion;
		public string ReleaseVersion;
		public string Tag;
		public string RemoteName;
		public readonly List<PackageHubReleaseCheck> Checks = new List<PackageHubReleaseCheck>();

		public bool IsReady => Checks.TrueForAll(check => check.Passed);
	}

	internal enum PackageHubReleaseStep
	{
		Review = 0,
		PushDev = 1,
		FastForwardMain = 2,
		PushMain = 3,
		CreateTag = 4,
		PushTag = 5,
		SwitchConsumer = 6,
		ProjectUpdate = 7
	}

	[Serializable]
	internal sealed class PackageHubReleaseExecution
	{
		public string Root;
		public string Remote;
		public string GitUrl;
		public string DevBranch;
		public string MainBranch;
		public string Version;
		public string Tag;
		public string PreparationHead;
		public string Commit;
		public string InitialRemoteDev;
		public string InitialLocalMain;
		public string InitialRemoteMain;
		public string ConfirmedUtc;
		public PackageHubReleaseStep Step;
		public bool Attempted;
		public string LastFailure;

		public bool IsActive => Step != PackageHubReleaseStep.ProjectUpdate;
		public string Identifier => $"{GitUrl}#{Tag}";
	}

	internal static class PackageHubReleaseWorkflow
	{
		private static Task<string> _publishing;
		private static volatile string _publicationStatus;

		internal static bool IsPublishing => _publishing != null;
		internal static string PublicationStatus => _publicationStatus;

		internal static bool TryStartPublishing(
			PackageHubPackageDefinition package,
			string path,
			PackageHubReleaseState state,
			Action<string> finished,
			out string failure)
		{
			if (PackageHubOperationCoordinator.IsBusy)
			{
				failure = "Wait for the current package operation to finish.";
				return false;
			}

			// Cache the project path on the editor thread before Git can write checkpoints and logs.
			_ = PackageHubConsumerProject.ProjectRoot;
			_publicationStatus = DescribeStep(state.Execution.Step);
			EditorApplication.LockReloadAssemblies();
			_publishing = Task.Run(() =>
				TryPublishGit(package, path, state, step => _publicationStatus = DescribeStep(step), out string blocked) ? null : blocked);
			EditorApplication.update += CompletePublication;
			failure = null;
			return true;

			void CompletePublication()
			{
				if (!_publishing.IsCompleted)
				{
					return;
				}

				EditorApplication.update -= CompletePublication;
				Task<string> publication = _publishing;
				_publishing = null;
				string error;
				try
				{
					error = publication.GetAwaiter().GetResult();
					if (error == null)
					{
						TrySwitchConsumer(package, state, out error);
					}
				}
				catch (Exception exception)
				{
					error = $"Release stopped at {DescribeStep(state.Execution.Step)}. {exception.GetBaseException().Message}";
					Stop(state, error);
				}
				finally
				{
					EditorApplication.UnlockReloadAssemblies();
				}

				finished(error);
			}
		}

		internal static string DescribeStep(PackageHubReleaseStep step)
		{
			return step switch
			{
				PackageHubReleaseStep.Review => "Review package changes",
				PackageHubReleaseStep.PushDev => "Push development branch",
				PackageHubReleaseStep.FastForwardMain => "Fast-forward local release branch",
				PackageHubReleaseStep.PushMain => "Push release branch",
				PackageHubReleaseStep.CreateTag => "Create local tag",
				PackageHubReleaseStep.PushTag => "Publish tag",
				PackageHubReleaseStep.SwitchConsumer => "Switch the consumer to the published tag",
				PackageHubReleaseStep.ProjectUpdate => "Review Project Update",
				_ => step.ToString()
			};
		}

		public static bool HasValidations(PackageHubReleaseState state)
		{
			return state.Validations.All(record => record.Status == PackageHubValidationStatus.Passed ||
				(record.Status == PackageHubValidationStatus.NotRun && record.OverrideApproved));
		}

		public static bool TryPrepare(
			PackageHubPackageDefinition package, string path, PackageHubReleaseState state, string version, out string failure)
		{
			if (!HasValidations(state) ||
				!PackageHubGitClient.TryBuildReleasePlan(package, path, version, out PackageHubReleasePlan plan, out _) ||
				!plan.IsReady || plan.Tag != state.Tag)
			{
				failure = "Refresh and resolve the release preflight requirements.";
				return false;
			}

			if (!ValidateLocalConsumer(package, plan.RepositoryRoot, plan.Tag, out failure) ||
				!PackageHubGitClient.TryReadReleaseRefs(package, plan.RepositoryRoot, plan.RemoteName, plan.Tag, out var refs, out failure))
			{
				return false;
			}

			state.Execution = new PackageHubReleaseExecution
			{
				Root = plan.RepositoryRoot,
				Remote = plan.RemoteName,
				GitUrl = package.GitUrl,
				DevBranch = package.DevelopmentBranch,
				MainBranch = package.ReleaseBranch,
				Version = version,
				Tag = plan.Tag,
				PreparationHead = refs.Dev,
				Step = PackageHubReleaseStep.Review
			};
			return PackageHubReleaseStateStore.TrySave(state, out failure) &&
				TryWritePreparedVersion(package, path, state.Execution, out failure);
		}

		public static bool TryWritePreparedVersion(
			PackageHubPackageDefinition package, string path, PackageHubReleaseExecution release, out string failure)
		{
			if (release.Step != PackageHubReleaseStep.Review ||
				!TryReadCheckout(package, path, release, out var refs, out failure) || refs.Dev != release.PreparationHead ||
				refs.LocalTag != null || refs.RemoteTag != null)
			{
				failure = "Preparation is blocked because the checkout or tag changed. Review the current repository.";
				return false;
			}

			if (!ValidateLocalConsumer(package, release.Root, release.Tag, out failure))
			{
				return false;
			}

			try
			{
				string manifest = Path.Combine(release.Root, "package.json");
				if (!PackageHubReleaseVersion.TryReadManifest(release.Root, out string id, out string current, out failure) || id != package.Id)
				{
					failure ??= "Package identity changed during preparation.";
					return false;
				}

				if (current == release.Version)
				{
					return true;
				}

				if (!PackageHubGitClient.TryGetStatus(release.Root, out PackageHubGitStatus status, out failure) || !status.IsClean ||
					!PackageHubReleaseVersion.TryIsNewerThan(current, release.Version, out bool newer, out failure) || !newer)
				{
					failure ??= "Preparation requires a clean checkout and a newer version.";
					return false;
				}

				string json = File.ReadAllText(manifest);
				MatchCollection matches = Regex.Matches(json, "\"version\"\\s*:\\s*\"(?<value>[^\"\\\\]*)\"");
				if (matches.Count != 1 || matches[0].Groups["value"].Value != current)
				{
					failure = "Could not safely locate one package.json version field. Edit the version in the file and review it.";
					return false;
				}

				Group value = matches[0].Groups["value"];
				PackageHubReleaseStateStore.WriteAtomically(manifest, json.Remove(value.Index, value.Length).Insert(value.Index, release.Version));
				return true;
			}
			catch (Exception exception)
			{
				failure = $"Could not prepare package.json in '{release.Root}': {exception.Message}";
				return false;
			}
		}

		public static bool TryBuildConfirmation(
			PackageHubPackageDefinition package, string path, PackageHubReleaseState state,
			out PackageHubGitClient.ReleaseRefs refs, out string failure)
		{
			refs = null;
			PackageHubReleaseExecution release = state.Execution;
			if (!HasValidations(state))
			{
				failure = "Resolve outstanding validation requirements.";
				return false;
			}

			if (!TryReadCheckout(package, path, release, out refs, out failure) ||
				!ValidateLocalConsumer(package, release.Root, release.Tag, out failure))
			{
				return false;
			}

			if (!PackageHubGitClient.TryGetStatus(release.Root, out PackageHubGitStatus status, out failure) || !status.IsClean ||
				!PackageHubReleaseVersion.TryReadManifest(release.Root, out string id, out string version, out failure) ||
				id != package.Id || version != release.Version || refs.Dev == release.PreparationHead ||
				!PackageHubGitClient.IsReviewedReleaseCommit(release, refs.Dev))
			{
				failure ??= "Commit the prepared version through Review & Commit and return with a clean development checkout.";
				return false;
			}

			if (refs.LocalTag != null || refs.RemoteTag != null || !PackageHubGitClient.CanFastForwardRelease(release.Root, refs) ||
				!PackageHubGitClient.CanCreateLightweightReleaseTag(release.Root))
			{
				failure = "Release requires an unused tag, fast-forward branches, and Git settings that allow lightweight tags.";
				return false;
			}

			return true;
		}

		public static bool TryConfirm(
			PackageHubPackageDefinition package, string path, PackageHubReleaseState state,
			PackageHubGitClient.ReleaseRefs expected, out string failure)
		{
			if (!TryBuildConfirmation(package, path, state, out var actual, out failure))
			{
				return false;
			}

			if (actual.Dev != expected.Dev || actual.LocalMain != expected.LocalMain ||
				actual.RemoteDev != expected.RemoteDev || actual.RemoteMain != expected.RemoteMain)
			{
				failure = "Release refs changed. Review the refreshed plan before confirming.";
				return false;
			}

			PackageHubReleaseExecution release = state.Execution;
			release.Commit = actual.Dev;
			release.InitialLocalMain = actual.LocalMain;
			release.InitialRemoteDev = actual.RemoteDev;
			release.InitialRemoteMain = actual.RemoteMain;
			release.ConfirmedUtc = DateTime.UtcNow.ToString("O");
			release.Step = PackageHubReleaseStep.PushDev;
			return PackageHubReleaseStateStore.TrySave(state, out failure);
		}

		public static bool TryRun(PackageHubPackageDefinition package, string path, PackageHubReleaseState state, out string failure)
		{
			return TryPublishGit(package, path, state, null, out failure) && TrySwitchConsumer(package, state, out failure);
		}

		private static bool TryPublishGit(
			PackageHubPackageDefinition package,
			string path,
			PackageHubReleaseState state,
			Action<PackageHubReleaseStep> progress,
			out string failure)
		{
			PackageHubReleaseExecution release = state.Execution;
			failure = null;
			if (release.Step < PackageHubReleaseStep.PushDev || release.Step > PackageHubReleaseStep.SwitchConsumer ||
				!HasValidations(state) || string.IsNullOrEmpty(release.ConfirmedUtc) ||
				!Regex.IsMatch(release.Commit ?? "", @"\A(?:[a-f0-9]{40}|[a-f0-9]{64})\z"))
			{
				failure = "There is no valid confirmed checkpoint to resume.";
				return false;
			}

			while (release.Step < PackageHubReleaseStep.SwitchConsumer)
			{
				progress?.Invoke(release.Step);
				if (!TryReadCheckout(package, path, release, out var refs, out failure) ||
					!PackageHubGitClient.TryGetStatus(release.Root, out PackageHubGitStatus status, out failure) || !status.IsClean ||
					!CheckRefs(release, refs, out bool complete))
				{
					failure ??= $"Unexpected ref or worktree change at {release.Step}. Inspect dev, main and {release.Tag} before resuming.";
					return Stop(state, failure);
				}

				if (!complete)
				{
					if (release.Step == PackageHubReleaseStep.CreateTag && !PackageHubGitClient.CanCreateLightweightReleaseTag(release.Root))
					{
						failure = "Git tag signing settings changed. Lightweight tag creation is blocked.";
						return Stop(state, failure);
					}

					release.Attempted = true;
					release.LastFailure = null;
					if (!PackageHubReleaseStateStore.TrySave(state, out failure))
					{
						return false;
					}

					PackageHubCommandResult result = PackageHubGitClient.ExecuteReleaseGitStep(release);
					if (!result.IsSuccessful)
					{
						failure = $"{release.Step} failed. Resolve the Git error and resume to reconcile the refs.\n{result.CombinedOutput}";
						return Stop(state, failure);
					}

					if (!TryReadCheckout(package, path, release, out refs, out failure) || !CheckRefs(release, refs, out complete) || !complete)
					{
						failure ??= $"Could not verify {release.Step}. Refresh and reconcile before resuming.";
						return Stop(state, failure);
					}
				}

				release.Step++;
				release.Attempted = false;
				release.LastFailure = null;
				if (!PackageHubReleaseStateStore.TrySave(state, out failure))
				{
					return false;
				}
			}

			progress?.Invoke(PackageHubReleaseStep.SwitchConsumer);
			if (!MatchesSelection(package, path, release, out failure) ||
				!PackageHubGitClient.TryReadReleaseRefs(package, release.Root, release.Remote, release.Tag, out var published, out failure) ||
				published.RemoteTag != release.Commit)
			{
				failure ??= "The published tag no longer matches the confirmed commit.";
				return Stop(state, failure);
			}

			return true;
		}

		private static bool TrySwitchConsumer(PackageHubPackageDefinition package, PackageHubReleaseState state, out string failure)
		{
			PackageHubReleaseExecution release = state.Execution;
			if (TryObserveConsumer(state, out failure))
			{
				return true;
			}

			if (PackageHubOperationCoordinator.IsBusy)
			{
				failure = "Wait for Package Manager to finish before resuming.";
				return false;
			}

			if (!ValidateLocalConsumer(package, release.Root, release.Tag, out failure))
			{
				return Stop(state, failure);
			}

			release.Attempted = true;
			release.LastFailure = null;
			if (!PackageHubReleaseStateStore.TrySave(state, out failure))
			{
				return false;
			}

			return PackageHubOperationCoordinator.TryUseStable(package, release.Tag, release.Commit, out failure) || Stop(state, failure);
		}

		public static bool TryObserveConsumer(PackageHubReleaseState state, out string failure)
		{
			failure = null;
			PackageHubReleaseExecution release = state.Execution;
			if (release.Step != PackageHubReleaseStep.SwitchConsumer || !release.Attempted || PackageHubOperationCoordinator.IsBusy)
			{
				return false;
			}

			UnityEditor.PackageManager.PackageInfo resolved = UnityEditor.PackageManager.PackageInfo.GetAllRegisteredPackages()
				.FirstOrDefault(package => package.name == state.PackageId);
			if (!PackageHubOperationCoordinator.MatchesResolvedGitRevision(resolved, state.PackageId, release.Identifier, release.Commit))
			{
				failure = "The dependency is present, but Unity and the lock file must both resolve the confirmed Git commit.";
				return false;
			}

			release.Step = PackageHubReleaseStep.ProjectUpdate;
			release.Attempted = false;
			release.LastFailure = null;
			return PackageHubReleaseStateStore.TrySave(state, out failure);
		}

		private static bool ValidateLocalConsumer(PackageHubPackageDefinition package, string root, string tag, out string failure)
		{
			PackageHubPackageState installed = PackageHubOperationCoordinator.GetPackageState(package);
			if (installed.Mode != PackageHubMode.LocalDevelopment || string.IsNullOrEmpty(installed.ResolvedPath) ||
				!string.Equals(Path.GetFullPath(installed.ResolvedPath), root, StringComparison.OrdinalIgnoreCase))
			{
				failure = "The consumer must use the registered Local Development checkout. Resolve any interrupted switch before resuming.";
				return false;
			}

			return PackageHubOperationCoordinator.TryValidateUseStable(package, tag, out failure);
		}

		private static bool MatchesSelection(
			PackageHubPackageDefinition package, string path, PackageHubReleaseExecution release, out string failure)
		{
			if (!PackageHubGitClient.TryGetRepositoryRoot(path, out string root, out failure))
			{
				return false;
			}

			if (!string.Equals(root, release.Root, StringComparison.OrdinalIgnoreCase) || package.GitUrl != release.GitUrl ||
				package.DevelopmentBranch != release.DevBranch || package.ReleaseBranch != release.MainBranch ||
				!PackageHubConsumerProject.TryValidateInstallTag(release.Tag, out failure) || release.Tag != $"v{release.Version}")
			{
				failure ??= "Catalog or checkout changed after the release was prepared.";
				return false;
			}

			return true;
		}

		private static bool TryReadCheckout(PackageHubPackageDefinition package, string path, PackageHubReleaseExecution release,
			out PackageHubGitClient.ReleaseRefs refs, out string failure)
		{
			refs = null;
			if (!MatchesSelection(package, path, release, out failure) ||
				!PackageHubGitClient.TryGetStatus(release.Root, out PackageHubGitStatus status, out failure))
			{
				return false;
			}

			if (status.Branch != release.DevBranch || PackageHubGitClient.HasReleaseGitOperation(release.Root))
			{
				failure = $"Check out {release.DevBranch} and finish any active Git operation before continuing.";
				return false;
			}

			return PackageHubGitClient.TryReadReleaseRefs(package, release.Root, release.Remote, release.Tag, out refs, out failure);
		}

		private static bool CheckRefs(PackageHubReleaseExecution release, PackageHubGitClient.ReleaseRefs refs, out bool complete)
		{
			complete = false;
			string commit = release.Commit;
			if (refs.Dev != commit)
			{
				return false;
			}

			bool Match(PackageHubReleaseStep step, string current, string baseline)
			{
				if (release.Step == step)
				{
					return current == baseline || (release.Attempted && current == commit);
				}

				return current == (release.Step > step ? commit : baseline);
			}

			if (!Match(PackageHubReleaseStep.PushDev, refs.RemoteDev, release.InitialRemoteDev) ||
				!Match(PackageHubReleaseStep.FastForwardMain, refs.LocalMain, release.InitialLocalMain) ||
				!Match(PackageHubReleaseStep.PushMain, refs.RemoteMain, release.InitialRemoteMain) ||
				!Match(PackageHubReleaseStep.CreateTag, refs.LocalTag, null) ||
				!Match(PackageHubReleaseStep.PushTag, refs.RemoteTag, null))
			{
				return false;
			}

			complete = release.Step switch
			{
				PackageHubReleaseStep.PushDev => refs.RemoteDev == commit,
				PackageHubReleaseStep.FastForwardMain => refs.LocalMain == commit,
				PackageHubReleaseStep.PushMain => refs.RemoteMain == commit,
				PackageHubReleaseStep.CreateTag => refs.LocalTag == commit,
				PackageHubReleaseStep.PushTag => refs.RemoteTag == commit,
				_ => false
			};
			return true;
		}

		private static bool Stop(PackageHubReleaseState state, string failure)
		{
			state.Execution.LastFailure = PackageHubOperationLog.Sanitize(failure);
			PackageHubReleaseStateStore.TrySave(state, out _);
			PackageHubOperationLog.Append($"release stopped at {state.Execution.Step}", state.Execution.Root, 1, failure);
			return false;
		}
	}
}
