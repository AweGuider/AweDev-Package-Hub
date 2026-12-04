using System;
using System.Collections.Generic;
using System.IO;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubConsumerStateStore
	{
		private const int CurrentVersion = 1;
		private const string RelativePath = "Library/AweDev/PackageHub/consumer-state.json";

		public static bool TryGetManagedLocal(
			string packageId,
			out PackageHubManagedLocalDependency dependency,
			out string failureReason)
		{
			dependency = null;
			if (!TryLoad(out PackageHubConsumerStateData state, out failureReason))
			{
				return false;
			}

			dependency = state.ManagedLocalDependencies.Find(item => item.PackageId == packageId);
			return true;
		}

		public static bool TryGetManagedLocalIds(out IReadOnlyList<string> packageIds, out string failureReason)
		{
			packageIds = Array.Empty<string>();
			if (!TryLoad(out PackageHubConsumerStateData state, out failureReason))
			{
				return false;
			}

			List<string> managedIds = new List<string>();
			foreach (PackageHubManagedLocalDependency dependency in state.ManagedLocalDependencies)
			{
				if (PackageHubConsumerProject.TryGetDependencyIdentifier(
					dependency.PackageId,
					out string currentIdentifier,
					out _) &&
					string.Equals(currentIdentifier, dependency.LocalIdentifier, StringComparison.OrdinalIgnoreCase))
				{
					managedIds.Add(dependency.PackageId);
				}
			}

			packageIds = managedIds;
			return true;
		}

		public static bool TryRecordLocal(
			string packageId,
			string previousIdentifier,
			string localIdentifier,
			out string failureReason)
		{
			if (!TryLoad(out PackageHubConsumerStateData state, out failureReason))
			{
				return false;
			}

			PackageHubManagedLocalDependency dependency = state.ManagedLocalDependencies.Find(item => item.PackageId == packageId);
			if (dependency == null)
			{
				dependency = new PackageHubManagedLocalDependency { PackageId = packageId };
				state.ManagedLocalDependencies.Add(dependency);
			}

			dependency.PreviousIdentifier = previousIdentifier;
			dependency.LocalIdentifier = localIdentifier;
			dependency.RecordedUtc = DateTime.UtcNow.ToString("O");
			return TrySave(state, out failureReason);
		}

		public static bool TryRemove(string packageId, out string failureReason)
		{
			if (!TryLoad(out PackageHubConsumerStateData state, out failureReason))
			{
				return false;
			}

			state.ManagedLocalDependencies.RemoveAll(item => item.PackageId == packageId);
			return TrySave(state, out failureReason);
		}

		private static bool TryLoad(out PackageHubConsumerStateData state, out string failureReason)
		{
			state = new PackageHubConsumerStateData { Version = CurrentVersion };
			failureReason = null;
			string path = GetPath();
			if (!File.Exists(path))
			{
				return true;
			}

			try
			{
				PackageHubConsumerStateData loaded = JsonUtility.FromJson<PackageHubConsumerStateData>(File.ReadAllText(path));
				if (loaded == null || loaded.Version != CurrentVersion)
				{
					failureReason = $"[Package Hub] Unsupported consumer state in '{path}'.";
					return false;
				}

				loaded.ManagedLocalDependencies ??= new List<PackageHubManagedLocalDependency>();
				state = loaded;
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not load consumer state '{path}': {exception.Message}";
				return false;
			}
		}

		private static bool TrySave(PackageHubConsumerStateData state, out string failureReason)
		{
			try
			{
				string path = GetPath();
				string directory = Path.GetDirectoryName(path);
				if (string.IsNullOrWhiteSpace(directory))
				{
					failureReason = $"[Package Hub] Consumer state directory is invalid for '{path}'.";
					return false;
				}

				Directory.CreateDirectory(directory);
				File.WriteAllText(path, JsonUtility.ToJson(state, true));
				failureReason = null;
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not save consumer state: {exception.Message}";
				return false;
			}
		}

		private static string GetPath()
		{
			return Path.GetFullPath(Path.Combine(PackageHubConsumerProject.ProjectRoot, RelativePath));
		}

		[Serializable]
		private sealed class PackageHubConsumerStateData
		{
			public int Version;
			public List<PackageHubManagedLocalDependency> ManagedLocalDependencies = new List<PackageHubManagedLocalDependency>();
		}
	}

	[Serializable]
	internal sealed class PackageHubManagedLocalDependency
	{
		public string PackageId;
		public string PreviousIdentifier;
		public string LocalIdentifier;
		public string RecordedUtc;
	}
}
