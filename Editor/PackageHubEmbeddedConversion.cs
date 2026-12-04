using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal enum PackageHubEmbeddedDifferenceKind
	{
		Modified,
		EmbeddedOnly,
		RepositoryOnly,
		UntrackedRepository
	}

	internal sealed class PackageHubEmbeddedDifference
	{
		public string RelativePath;
		public string EmbeddedPath;
		public string RepositoryPath;
		public PackageHubEmbeddedDifferenceKind Kind;
		public bool IsBinary;
		public bool IsRepositoryDirty;
		public bool IsRepositoryUntracked;

		public bool CanTransfer => Kind == PackageHubEmbeddedDifferenceKind.Modified ||
			Kind == PackageHubEmbeddedDifferenceKind.EmbeddedOnly;
	}

	internal sealed class PackageHubEmbeddedConversionPlan
	{
		private readonly Dictionary<string, PackageHubEmbeddedDifference> _differencesByPath;

		public PackageHubEmbeddedConversionPlan(
			string packageId,
			string embeddedRoot,
			string embeddedMetaPath,
			string packageRoot,
			string repositoryRoot,
			string signature,
			IReadOnlyList<PackageHubEmbeddedDifference> differences)
		{
			PackageId = packageId;
			EmbeddedRoot = embeddedRoot;
			EmbeddedMetaPath = embeddedMetaPath;
			PackageRoot = packageRoot;
			RepositoryRoot = repositoryRoot;
			Signature = signature;
			Differences = differences;
			_differencesByPath = differences.ToDictionary(
				difference => difference.RelativePath,
				StringComparer.OrdinalIgnoreCase);
		}

		public string PackageId { get; }
		public string EmbeddedRoot { get; }
		public string EmbeddedMetaPath { get; }
		public string PackageRoot { get; }
		public string RepositoryRoot { get; }
		public string Signature { get; }
		public IReadOnlyList<PackageHubEmbeddedDifference> Differences { get; }

		public bool TryGetDifference(string relativePath, out PackageHubEmbeddedDifference difference)
		{
			return _differencesByPath.TryGetValue(relativePath, out difference);
		}
	}

	internal static class PackageHubEmbeddedConversion
	{
		private const long MaximumPreviewBytes = 524288;

		public static bool TryBuildPlan(
			PackageHubPackageDefinition package,
			PackageHubPackageState state,
			string localRepositoryPath,
			out PackageHubEmbeddedConversionPlan plan,
			out string failureReason)
		{
			plan = null;
			failureReason = null;
			if (state == null || state.Mode != PackageHubMode.EmbeddedCopy)
			{
				failureReason = $"[Package Hub] '{package.DisplayName}' is not an embedded package copy.";
				return false;
			}

			if (!PackageHubOperationCoordinator.TryValidateUseLocal(package, localRepositoryPath, out failureReason))
			{
				return false;
			}

			string embeddedRoot = Path.GetFullPath(state.ResolvedPath ?? string.Empty);
			if (!TryValidateEmbeddedRoot(package.Id, embeddedRoot, out failureReason))
			{
				return false;
			}

			string packageRoot = Path.GetFullPath(localRepositoryPath);
			if (!PackageHubGitClient.TryGetRepositoryRoot(packageRoot, out string repositoryRoot, out failureReason))
			{
				return false;
			}

			if (!TryValidatePackageManifest(package.Id, packageRoot, out failureReason))
			{
				return false;
			}

			if (!TryEnumerateFiles(embeddedRoot, false, out Dictionary<string, string> embeddedFiles, out failureReason) ||
				!TryEnumerateFiles(packageRoot, true, out Dictionary<string, string> repositoryFiles, out failureReason))
			{
				return false;
			}

			if (!PackageHubGitClient.TryGetStatus(repositoryRoot, out PackageHubGitStatus gitStatus, out failureReason))
			{
				return false;
			}

			string packagePrefix = GetRelativePath(repositoryRoot, packageRoot);
			Dictionary<string, PackageHubGitFile> gitFiles = gitStatus.Files.ToDictionary(
				file => file.Path,
				StringComparer.OrdinalIgnoreCase);
			Dictionary<string, FileSnapshot> snapshots = new Dictionary<string, FileSnapshot>(StringComparer.OrdinalIgnoreCase);
			List<PackageHubEmbeddedDifference> differences = new List<PackageHubEmbeddedDifference>();
			SortedSet<string> relativePaths = new SortedSet<string>(embeddedFiles.Keys, StringComparer.OrdinalIgnoreCase);
			relativePaths.UnionWith(repositoryFiles.Keys);
			foreach (string relativePath in relativePaths)
			{
				embeddedFiles.TryGetValue(relativePath, out string embeddedPath);
				repositoryFiles.TryGetValue(relativePath, out string repositoryPath);
				FileSnapshot embedded = TryReadSnapshot(embeddedPath, out FileSnapshot embeddedSnapshot, out failureReason)
					? embeddedSnapshot
					: null;
				if (embeddedPath != null && embedded == null)
				{
					return false;
				}

				FileSnapshot repository = TryReadSnapshot(repositoryPath, out FileSnapshot repositorySnapshot, out failureReason)
					? repositorySnapshot
					: null;
				if (repositoryPath != null && repository == null)
				{
					return false;
				}

				snapshots[$"embedded:{relativePath}"] = embedded;
				snapshots[$"repository:{relativePath}"] = repository;
				string gitPath = NormalizeGitPath(string.IsNullOrWhiteSpace(packagePrefix)
					? relativePath
					: Path.Combine(packagePrefix, relativePath));
				gitFiles.TryGetValue(gitPath, out PackageHubGitFile gitFile);
				bool isUntracked = gitFile != null && gitFile.IndexStatus == "?" && gitFile.WorkTreeStatus == "?";
				bool isDirty = gitFile != null;
				if (embedded == null)
				{
					differences.Add(CreateDifference(
						relativePath,
						null,
						repositoryPath,
						null,
						repository,
						isUntracked ? PackageHubEmbeddedDifferenceKind.UntrackedRepository : PackageHubEmbeddedDifferenceKind.RepositoryOnly,
						isDirty,
						isUntracked));
				}
				else if (repository == null)
				{
					differences.Add(CreateDifference(
						relativePath,
						embeddedPath,
						Path.GetFullPath(Path.Combine(packageRoot, relativePath.Replace('/', Path.DirectorySeparatorChar))),
						embedded,
						null,
						PackageHubEmbeddedDifferenceKind.EmbeddedOnly,
						false,
						false));
				}
				else if (!string.Equals(embedded.Hash, repository.Hash, StringComparison.Ordinal))
				{
					differences.Add(CreateDifference(
						relativePath,
						embeddedPath,
						repositoryPath,
						embedded,
						repository,
						PackageHubEmbeddedDifferenceKind.Modified,
						isDirty,
						isUntracked));
				}
				else if (isUntracked)
				{
					differences.Add(CreateDifference(
						relativePath,
						embeddedPath,
						repositoryPath,
						embedded,
						repository,
						PackageHubEmbeddedDifferenceKind.UntrackedRepository,
						true,
						true));
				}
			}

			string signature = BuildSignature(relativePaths, snapshots);
			plan = new PackageHubEmbeddedConversionPlan(
				package.Id,
				embeddedRoot,
				embeddedRoot + ".meta",
				packageRoot,
				repositoryRoot,
				signature,
				differences);
			return true;
		}

		public static PackageHubCommandResult GetPreview(
			PackageHubEmbeddedConversionPlan plan,
			string relativePath)
		{
			if (!plan.TryGetDifference(relativePath, out PackageHubEmbeddedDifference difference))
			{
				return Failure($"Difference is no longer available: '{relativePath}'.");
			}

			if (difference.IsBinary)
			{
				return Success("Binary file. Inline text comparison is unavailable.");
			}

			switch (difference.Kind)
			{
				case PackageHubEmbeddedDifferenceKind.Modified:
					return PackageHubGitClient.GetFileComparisonDiff(
						plan.RepositoryRoot,
						difference.RepositoryPath,
						difference.EmbeddedPath,
						difference.RelativePath);
				case PackageHubEmbeddedDifferenceKind.EmbeddedOnly:
					return BuildAddedFilePreview(difference.EmbeddedPath, difference.RelativePath);
				default:
					return ReadPreview(difference.RepositoryPath, "File exists only in the repository and does not require transfer.");
			}
		}

		public static bool TryExecute(
			PackageHubPackageDefinition package,
			PackageHubEmbeddedConversionPlan plan,
			IReadOnlyCollection<string> selectedPaths,
			out string resultMessage)
		{
			PackageHubPackageState state = PackageHubOperationCoordinator.GetPackageState(package);
			if (!TryBuildPlan(package, state, plan.PackageRoot, out PackageHubEmbeddedConversionPlan currentPlan, out resultMessage))
			{
				return false;
			}

			if (!string.Equals(plan.Signature, currentPlan.Signature, StringComparison.Ordinal))
			{
				resultMessage = "[Package Hub] Embedded or repository files changed after review. Refresh the conversion before continuing.";
				return false;
			}

			HashSet<string> selected = new HashSet<string>(selectedPaths, StringComparer.OrdinalIgnoreCase);
			foreach (string selectedPath in selected)
			{
				if (!currentPlan.TryGetDifference(selectedPath, out PackageHubEmbeddedDifference difference) || !difference.CanTransfer)
				{
					resultMessage = $"[Package Hub] Selected transfer is no longer valid: '{selectedPath}'.";
					return false;
				}
			}

			int transferredCount = 0;
			foreach (string selectedPath in selected.OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
			{
				PackageHubEmbeddedDifference difference = currentPlan.Differences.First(item =>
					string.Equals(item.RelativePath, selectedPath, StringComparison.OrdinalIgnoreCase));
				if (!TryValidateContainedFile(currentPlan.EmbeddedRoot, difference.EmbeddedPath, out resultMessage) ||
					!TryValidateContainedTarget(currentPlan.PackageRoot, difference.RepositoryPath, out resultMessage))
				{
					return false;
				}

				try
				{
					string targetDirectory = Path.GetDirectoryName(difference.RepositoryPath);
					if (string.IsNullOrWhiteSpace(targetDirectory))
					{
						resultMessage = $"[Package Hub] Transfer target is invalid: '{difference.RepositoryPath}'.";
						return false;
					}

					Directory.CreateDirectory(targetDirectory);
					File.Copy(difference.EmbeddedPath, difference.RepositoryPath, true);
					transferredCount++;
				}
				catch (Exception exception)
				{
					resultMessage = $"[Package Hub] Transfer stopped after {transferredCount} file(s). Could not copy '{selectedPath}': {exception.Message}";
					PackageHubOperationLog.Append("embedded conversion transfer failed", package.Id, 1, resultMessage);
					return false;
				}
			}

			if (!TryValidateEmbeddedRoot(package.Id, currentPlan.EmbeddedRoot, out resultMessage))
			{
				return false;
			}

			try
			{
				Directory.Delete(currentPlan.EmbeddedRoot, true);
				if (File.Exists(currentPlan.EmbeddedMetaPath))
				{
					File.Delete(currentPlan.EmbeddedMetaPath);
				}
			}
			catch (Exception exception)
			{
				resultMessage = $"[Package Hub] Transferred {transferredCount} file(s), but could not remove embedded package '{currentPlan.EmbeddedRoot}': {exception.Message}";
				PackageHubOperationLog.Append("embedded conversion removal failed", package.Id, 1, resultMessage);
				return false;
			}

			if (!PackageHubOperationCoordinator.TryUseLocal(package, currentPlan.PackageRoot, out string switchFailure))
			{
				resultMessage = $"[Package Hub] Transferred {transferredCount} file(s) and removed the embedded copy, but Local Development resolution could not start: {switchFailure}";
				PackageHubOperationLog.Append("embedded conversion resolution failed", package.Id, 1, resultMessage);
				return false;
			}

			resultMessage = $"Transferred {transferredCount} file(s), removed '{currentPlan.EmbeddedRoot}', and started Local Development resolution.";
			PackageHubOperationLog.Append("embedded conversion started", package.Id, 0, resultMessage);
			return true;
		}

		private static PackageHubEmbeddedDifference CreateDifference(
			string relativePath,
			string embeddedPath,
			string repositoryPath,
			FileSnapshot embedded,
			FileSnapshot repository,
			PackageHubEmbeddedDifferenceKind kind,
			bool isRepositoryDirty,
			bool isRepositoryUntracked)
		{
			return new PackageHubEmbeddedDifference
			{
				RelativePath = relativePath,
				EmbeddedPath = embeddedPath,
				RepositoryPath = repositoryPath,
				Kind = kind,
				IsBinary = (embedded?.IsBinary ?? false) || (repository?.IsBinary ?? false),
				IsRepositoryDirty = isRepositoryDirty,
				IsRepositoryUntracked = isRepositoryUntracked
			};
		}

		private static bool TryEnumerateFiles(
			string root,
			bool excludeGitDirectory,
			out Dictionary<string, string> files,
			out string failureReason)
		{
			files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			failureReason = null;
			try
			{
				Stack<string> directories = new Stack<string>();
				directories.Push(root);
				while (directories.Count > 0)
				{
					string directory = directories.Pop();
					foreach (string childDirectory in Directory.EnumerateDirectories(directory))
					{
						DirectoryInfo info = new DirectoryInfo(childDirectory);
						if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
							(excludeGitDirectory && string.Equals(info.Name, ".git", StringComparison.OrdinalIgnoreCase)))
						{
							continue;
						}

						directories.Push(info.FullName);
					}

					foreach (string file in Directory.EnumerateFiles(directory))
					{
						FileInfo info = new FileInfo(file);
						if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
							(excludeGitDirectory && string.Equals(info.Name, ".git", StringComparison.OrdinalIgnoreCase)))
						{
							continue;
						}

						string fullPath = Path.GetFullPath(file);
						if (!IsContainedPath(root, fullPath))
						{
							failureReason = $"[Package Hub] File escapes package root: '{fullPath}'.";
							return false;
						}

						files[NormalizeGitPath(GetRelativePath(root, fullPath))] = fullPath;
					}
				}

				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not enumerate package files under '{root}': {exception.Message}";
				return false;
			}
		}

		private static bool TryReadSnapshot(
			string path,
			out FileSnapshot snapshot,
			out string failureReason)
		{
			snapshot = null;
			failureReason = null;
			if (path == null)
			{
				return false;
			}

			try
			{
				byte[] bytes = File.ReadAllBytes(path);
				using (SHA256 sha = SHA256.Create())
				{
					snapshot = new FileSnapshot(
						Convert.ToBase64String(sha.ComputeHash(bytes)),
						bytes.Take(8192).Any(value => value == 0));
				}
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not read package file '{path}': {exception.Message}";
				return false;
			}
		}

		private static string BuildSignature(
			IEnumerable<string> relativePaths,
			IReadOnlyDictionary<string, FileSnapshot> snapshots)
		{
			StringBuilder builder = new StringBuilder();
			foreach (string relativePath in relativePaths)
			{
				snapshots.TryGetValue($"embedded:{relativePath}", out FileSnapshot embedded);
				snapshots.TryGetValue($"repository:{relativePath}", out FileSnapshot repository);
				builder.Append(relativePath).Append('|')
					.Append(embedded?.Hash ?? "missing").Append('|')
					.Append(repository?.Hash ?? "missing").Append('\n');
			}

			using (SHA256 sha = SHA256.Create())
			{
				return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(builder.ToString())));
			}
		}

		private static PackageHubCommandResult ReadPreview(string path, string heading)
		{
			try
			{
				FileInfo info = new FileInfo(path);
				if (info.Length > MaximumPreviewBytes)
				{
					return Success($"{heading}\n\nFile is too large for inline preview ({info.Length} bytes).");
				}

				byte[] bytes = File.ReadAllBytes(path);
				if (bytes.Take(8192).Any(value => value == 0))
				{
					return Success($"{heading}\n\nBinary file. Inline text preview is unavailable.");
				}

				return Success($"{heading}\n\n{Encoding.UTF8.GetString(bytes)}");
			}
			catch (Exception exception)
			{
				return Failure($"Could not preview '{path}': {exception.Message}");
			}
		}

		private static PackageHubCommandResult BuildAddedFilePreview(string path, string relativePath)
		{
			try
			{
				FileInfo info = new FileInfo(path);
				if (info.Length > MaximumPreviewBytes)
				{
					return Success($"File exists only in the embedded copy and is too large for inline preview ({info.Length} bytes).");
				}

				byte[] bytes = File.ReadAllBytes(path);
				if (bytes.Take(8192).Any(value => value == 0))
				{
					return Success("Binary file exists only in the embedded copy. Inline text preview is unavailable.");
				}

				string content = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n").Replace('\r', '\n');
				string[] lines = content.Length == 0 ? Array.Empty<string>() : content.Split('\n');
				StringBuilder preview = new StringBuilder();
				preview.Append("diff --git a/").Append(relativePath).Append(" b/").Append(relativePath).Append('\n')
					.Append("new file mode 100644\n")
					.Append("--- /dev/null\n")
					.Append("+++ b/").Append(relativePath).Append('\n')
					.Append("@@ -0,0 +1,").Append(lines.Length).Append(" @@\n");
				foreach (string line in lines)
				{
					preview.Append('+').Append(line).Append('\n');
				}

				return Success(preview.ToString());
			}
			catch (Exception exception)
			{
				return Failure($"Could not preview '{path}': {exception.Message}");
			}
		}

		private static bool TryValidateEmbeddedRoot(string packageId, string embeddedRoot, out string failureReason)
		{
			string packagesRoot = Path.GetFullPath(Path.Combine(PackageHubConsumerProject.ProjectRoot, "Packages"));
			DirectoryInfo parent = Directory.GetParent(embeddedRoot);
			if (!Directory.Exists(embeddedRoot) ||
				parent == null ||
				!string.Equals(parent.FullName, packagesRoot, StringComparison.OrdinalIgnoreCase) ||
				!string.Equals(Path.GetFileName(embeddedRoot), packageId, StringComparison.OrdinalIgnoreCase))
			{
				failureReason = $"[Package Hub] Embedded package path is not a direct, verified project package: '{embeddedRoot}'.";
				return false;
			}

			return TryValidatePackageManifest(packageId, embeddedRoot, out failureReason);
		}

		private static bool TryValidatePackageManifest(string packageId, string root, out string failureReason)
		{
			string manifestPath = Path.Combine(root, "package.json");
			if (!File.Exists(manifestPath))
			{
				failureReason = $"[Package Hub] Package manifest is missing: '{manifestPath}'.";
				return false;
			}

			try
			{
				PackageManifestData manifest = JsonUtility.FromJson<PackageManifestData>(File.ReadAllText(manifestPath));
				if (manifest == null || manifest.Name != packageId)
				{
					failureReason = $"[Package Hub] Package manifest ID does not match '{packageId}' in '{manifestPath}'.";
					return false;
				}
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not read package manifest '{manifestPath}': {exception.Message}";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool TryValidateContainedFile(string root, string path, out string failureReason)
		{
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !IsContainedPath(root, path))
			{
				failureReason = $"[Package Hub] Embedded transfer source is invalid: '{path}'.";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool TryValidateContainedTarget(string root, string path, out string failureReason)
		{
			if (string.IsNullOrWhiteSpace(path) ||
				!IsContainedPath(root, path) ||
				ContainsReparsePoint(root, path))
			{
				failureReason = $"[Package Hub] Repository transfer target is invalid: '{path}'.";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool IsContainedPath(string root, string path)
		{
			string rootWithSeparator = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			return Path.GetFullPath(path).StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
		}

		private static bool ContainsReparsePoint(string root, string path)
		{
			string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			string current = File.Exists(path) ? path : Path.GetDirectoryName(path);
			while (!string.IsNullOrWhiteSpace(current) && !File.Exists(current) && !Directory.Exists(current))
			{
				current = Path.GetDirectoryName(current);
			}

			while (!string.IsNullOrWhiteSpace(current))
			{
				string fullCurrent = Path.GetFullPath(current).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
				if (!string.Equals(fullCurrent, normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
					!IsContainedPath(normalizedRoot, fullCurrent))
				{
					break;
				}

				if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
				{
					return true;
				}

				if (string.Equals(fullCurrent, normalizedRoot, StringComparison.OrdinalIgnoreCase))
				{
					break;
				}

				current = Path.GetDirectoryName(current);
			}

			return false;
		}

		private static string GetRelativePath(string basePath, string targetPath)
		{
			Uri baseUri = new Uri(Path.GetFullPath(basePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
			Uri targetUri = new Uri(Path.GetFullPath(targetPath));
			return Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString());
		}

		private static string NormalizeGitPath(string path)
		{
			return path.Replace('\\', '/').TrimStart('/');
		}

		private static PackageHubCommandResult Success(string message)
		{
			return new PackageHubCommandResult { ExitCode = 0, StandardOutput = message };
		}

		private static PackageHubCommandResult Failure(string message)
		{
			return new PackageHubCommandResult { ExitCode = 1, StandardError = $"[Package Hub] {message}" };
		}

		[Serializable]
		private sealed class PackageManifestData
		{
			[SerializeField] private string name;

			public string Name => name;
		}

		private sealed class FileSnapshot
		{
			public FileSnapshot(string hash, bool isBinary)
			{
				Hash = hash;
				IsBinary = isBinary;
			}

			public string Hash { get; }
			public bool IsBinary { get; }
		}
	}
}
