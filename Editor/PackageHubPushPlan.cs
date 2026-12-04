using System;
using System.Collections.Generic;
using System.Linq;

namespace AweDev.PackageHub.Editor
{
	internal sealed class PackageHubPushPlan
	{
		public string RepositoryRoot;
		public string LocalBranch;
		public string Upstream;
		public string RemoteName;
		public string RemoteBranch;
		public int Ahead;
		public int Behind;
		public bool IsDirty;
		public string BlockReason;
		public readonly List<string> OutgoingCommits = new List<string>();

		public bool CanPush => string.IsNullOrWhiteSpace(BlockReason);

		public bool Matches(PackageHubPushPlan other)
		{
			return other != null &&
				string.Equals(RepositoryRoot, other.RepositoryRoot, StringComparison.OrdinalIgnoreCase) &&
				string.Equals(LocalBranch, other.LocalBranch, StringComparison.Ordinal) &&
				string.Equals(Upstream, other.Upstream, StringComparison.Ordinal) &&
				Ahead == other.Ahead &&
				Behind == other.Behind &&
				IsDirty == other.IsDirty &&
				OutgoingCommits.SequenceEqual(other.OutgoingCommits, StringComparer.Ordinal);
		}
	}
}
