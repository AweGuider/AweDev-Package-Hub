namespace AweDev.PackageHub.Editor
{
	internal enum PackageHubPrimaryAction
	{
		None,
		InstallStable,
		ReviewChanges,
		Push,
		RepairStable,
		ConvertEmbedded
	}

	internal readonly struct PackageHubActionDecision
	{
		public PackageHubActionDecision(PackageHubPrimaryAction action, string label)
		{
			Action = action;
			Label = label;
		}

		public PackageHubPrimaryAction Action { get; }
		public string Label { get; }
	}

	internal static class PackageHubActionPolicy
	{
		public static PackageHubActionDecision Resolve(
			PackageHubPackageState state,
			PackageHubGitStatus gitStatus,
			bool canUseStable,
			bool canUseLocal)
		{
			switch (state.Mode)
			{
				case PackageHubMode.NotInstalled when canUseStable:
					return new PackageHubActionDecision(PackageHubPrimaryAction.InstallStable, "Install Stable");
				case PackageHubMode.LocalDevelopment when gitStatus != null && !gitStatus.IsClean:
					return new PackageHubActionDecision(PackageHubPrimaryAction.ReviewChanges, "Review Changes");
				case PackageHubMode.LocalDevelopment when gitStatus != null && gitStatus.IsClean && gitStatus.Ahead > 0 && gitStatus.Behind == 0:
					return new PackageHubActionDecision(PackageHubPrimaryAction.Push, "Push Changes");
				case PackageHubMode.AttentionRequired when canUseStable:
					return new PackageHubActionDecision(PackageHubPrimaryAction.RepairStable, "Use Stable");
				case PackageHubMode.EmbeddedCopy when canUseLocal:
					return new PackageHubActionDecision(PackageHubPrimaryAction.ConvertEmbedded, "Review Conversion");
				default:
					return new PackageHubActionDecision(PackageHubPrimaryAction.None, null);
			}
		}
	}
}
