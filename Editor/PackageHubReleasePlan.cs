using System.Collections.Generic;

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
}
