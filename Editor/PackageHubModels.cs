using System;
using System.Collections.Generic;

using UnityEditor.PackageManager;

namespace AweDev.PackageHub.Editor
{
	internal enum PackageHubMode
	{
		NotInstalled,
		Stable,
		LocalDevelopment,
		EmbeddedCopy,
		Resolving,
		AttentionRequired,
		Unavailable
	}

	[Serializable]
	internal sealed class PackageHubPackageDefinition
	{
		public string Id;
		public string DisplayName;
		public string GitUrl;
		public string DevelopmentBranch = "dev";
		public string ReleaseBranch = "main";
		public string InstallTag;
		public string[] SupportedUnityVersions = Array.Empty<string>();
		public bool IsBuiltIn;
	}

	[Serializable]
	internal sealed class PackageHubRepositorySetting
	{
		public string PackageId;
		public string LocalPath;
		public string InstallTag;
		public string ReleaseVersion;
	}

	[Serializable]
	internal sealed class PackageHubSettingsData
	{
		public int Version = 1;
		public List<PackageHubRepositorySetting> Repositories = new List<PackageHubRepositorySetting>();
		public List<PackageHubPackageDefinition> CustomPackages = new List<PackageHubPackageDefinition>();
	}

	internal sealed class PackageHubPackageState
	{
		public PackageHubMode Mode;
		public PackageSource Source;
		public string Version;
		public string DependencyIdentifier;
		public string ResolvedPath;
		public string Message;
	}

	internal sealed class PackageHubGitFile
	{
		public string IndexStatus;
		public string WorkTreeStatus;
		public string Path;

		public bool IsDeleted => IndexStatus == "D" || WorkTreeStatus == "D";
		public bool IsStaged => IndexStatus != " " && IndexStatus != "?";
	}

	internal sealed class PackageHubGitStatus
	{
		public string Branch;
		public string Upstream;
		public int Ahead;
		public int Behind;
		public readonly List<PackageHubGitFile> Files = new List<PackageHubGitFile>();

		public bool IsClean => Files.Count == 0;
	}

	internal sealed class PackageHubCommandResult
	{
		public int ExitCode;
		public string StandardOutput;
		public string StandardError;

		public bool IsSuccessful => ExitCode == 0;
		public string CombinedOutput => string.IsNullOrWhiteSpace(StandardError) ? StandardOutput : $"{StandardOutput}\n{StandardError}".Trim();
	}
}
