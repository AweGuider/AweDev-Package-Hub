using System;
using System.Collections.Generic;
using System.IO;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal enum PackageHubValidationStatus
	{
		NotRun,
		Passed,
		Failed
	}

	[Serializable]
	internal sealed class PackageHubValidationRecord
	{
		public string UnityVersion;
		public PackageHubValidationStatus Status;
		public string Evidence;
		public string TimestampUtc;
		public bool OverrideApproved;
		public string OverrideReason;
		public string OverrideTimestampUtc;
	}

	[Serializable]
	internal sealed class PackageHubReleaseState
	{
		public int Version = 1;
		public string PackageId;
		public string Tag;
		public PackageHubReleaseExecution Execution;
		public List<PackageHubValidationRecord> Validations = new List<PackageHubValidationRecord>();
	}

	internal static class PackageHubReleaseStateStore
	{
		private const int CurrentVersion = 2;
		private const string RelativeDirectory = "Library/AweDev/PackageHub/releases";

		public static bool TryLoad(
			string packageId,
			string tag,
			IReadOnlyList<string> supportedUnityVersions,
			out PackageHubReleaseState state,
			out string failureReason)
		{
			state = CreateDefault(packageId, tag, supportedUnityVersions);
			failureReason = null;
			string path = GetPath(packageId);
			if (!File.Exists(path))
			{
				return true;
			}

			try
			{
				PackageHubReleaseState loaded = JsonUtility.FromJson<PackageHubReleaseState>(File.ReadAllText(path));
				if (loaded == null || (loaded.Version != 1 && loaded.Version != CurrentVersion) || loaded.PackageId != packageId)
				{
					failureReason = $"[Package Hub] Invalid release state at {path}.";
					return false;
				}

				// Unity can deserialize a missing inline serializable field as an empty object.
				PackageHubReleaseExecution execution = loaded.Execution;
				if (loaded.Version == 1 || (execution != null && string.IsNullOrEmpty(execution.Root) &&
					string.IsNullOrEmpty(execution.PreparationHead) && string.IsNullOrEmpty(execution.ConfirmedUtc) &&
					execution.Step == PackageHubReleaseStep.Review))
				{
					loaded.Execution = null;
				}
				else if (execution != null && (string.IsNullOrEmpty(execution.Root) ||
					string.IsNullOrEmpty(execution.PreparationHead) || execution.Tag != loaded.Tag ||
					!Enum.IsDefined(typeof(PackageHubReleaseStep), execution.Step)))
				{
					failureReason = $"[Package Hub] Invalid release checkpoint at '{path}'.";
					return false;
				}

				if (loaded.Tag != tag && loaded.Execution?.IsActive != true)
				{
					return true;
				}

				loaded.Validations ??= new List<PackageHubValidationRecord>();
				foreach (string unityVersion in supportedUnityVersions)
				{
					if (loaded.Validations.Exists(record => record.UnityVersion == unityVersion))
					{
						continue;
					}

					loaded.Validations.Add(CreateNotRunRecord(unityVersion));
				}

				loaded.Validations.RemoveAll(record => !Contains(supportedUnityVersions, record.UnityVersion));
				state = loaded;
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not load release state '{path}': {exception.Message}";
				return false;
			}
		}

		public static bool TrySave(PackageHubReleaseState state, out string failureReason)
		{
			failureReason = null;
			if (state == null || string.IsNullOrWhiteSpace(state.PackageId))
			{
				failureReason = "[Package Hub] Cannot save missing release state.";
				return false;
			}

			try
			{
				state.Version = CurrentVersion;
				string path = GetPath(state.PackageId);
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				WriteAtomically(path, JsonUtility.ToJson(state, true));
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not save release state for '{state.PackageId}': {exception.Message}";
				return false;
			}
		}

		internal static void WriteAtomically(string path, string content)
		{
			string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
			try
			{
				File.WriteAllText(temporaryPath, content);
				if (File.Exists(path))
				{
					File.Replace(temporaryPath, path, null);
				}
				else
				{
					File.Move(temporaryPath, path);
				}
			}
			finally
			{
				File.Delete(temporaryPath);
			}
		}

		private static PackageHubReleaseState CreateDefault(
			string packageId,
			string tag,
			IReadOnlyList<string> supportedUnityVersions)
		{
			PackageHubReleaseState state = new PackageHubReleaseState
			{
				PackageId = packageId,
				Tag = tag
			};
			foreach (string unityVersion in supportedUnityVersions)
			{
				state.Validations.Add(CreateNotRunRecord(unityVersion));
			}

			return state;
		}

		private static PackageHubValidationRecord CreateNotRunRecord(string unityVersion)
		{
			return new PackageHubValidationRecord
			{
				UnityVersion = unityVersion,
				Status = PackageHubValidationStatus.NotRun,
				Evidence = "Validation has not been run for this Unity version."
			};
		}

		private static bool Contains(IReadOnlyList<string> values, string value)
		{
			for (int i = 0; i < values.Count; i++)
			{
				if (values[i] == value)
				{
					return true;
				}
			}

			return false;
		}

		private static string GetPath(string packageId)
		{
			string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
			return Path.GetFullPath(Path.Combine(projectRoot, RelativeDirectory, $"{packageId}.json"));
		}
	}
}
