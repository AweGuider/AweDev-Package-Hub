using System;
using System.IO;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubSettingsStore
	{
		private const int CurrentVersion = 2;
		private const string RelativeSettingsPath = "UserSettings/AweDev/PackageHubSettings.json";

		public static string SettingsPath => Path.GetFullPath(Path.Combine(GetProjectRoot(), RelativeSettingsPath));

		public static bool TryLoad(out PackageHubSettingsData settings, out string failureReason)
		{
			settings = CreateDefault();
			failureReason = null;

			if (!File.Exists(SettingsPath))
			{
				return true;
			}

			try
			{
				string json = File.ReadAllText(SettingsPath);
				if (string.IsNullOrWhiteSpace(json))
				{
					failureReason = $"[Package Hub] Settings file is empty: '{SettingsPath}'.";
					return false;
				}

				SettingsVersionData versionData = JsonUtility.FromJson<SettingsVersionData>(json);
				if (versionData == null || versionData.Version < 1 || versionData.Version > CurrentVersion)
				{
					failureReason = $"[Package Hub] Unsupported settings version in '{SettingsPath}'.";
					return false;
				}

				if (versionData.Version == 1)
				{
					json = json.Replace("\"StableTag\"", "\"InstallTag\"");
				}

				PackageHubSettingsData loaded = JsonUtility.FromJson<PackageHubSettingsData>(json);
				if (loaded == null)
				{
					failureReason = $"[Package Hub] Settings could not be parsed from '{SettingsPath}'.";
					return false;
				}

				loaded.Repositories ??= new System.Collections.Generic.List<PackageHubRepositorySetting>();
				loaded.CustomPackages ??= new System.Collections.Generic.List<PackageHubPackageDefinition>();
				loaded.Version = CurrentVersion;
				settings = loaded;
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not load settings from '{SettingsPath}': {exception.Message}";
				return false;
			}
		}

		public static bool TrySave(PackageHubSettingsData settings, out string failureReason)
		{
			failureReason = null;
			if (settings == null)
			{
				failureReason = "[Package Hub] Cannot save missing settings.";
				return false;
			}

			try
			{
				settings.Version = CurrentVersion;
				string directory = Path.GetDirectoryName(SettingsPath);
				if (string.IsNullOrWhiteSpace(directory))
				{
					failureReason = $"[Package Hub] Settings directory is invalid for '{SettingsPath}'.";
					return false;
				}

				Directory.CreateDirectory(directory);
				PackageHubReleaseStateStore.WriteAtomically(SettingsPath, JsonUtility.ToJson(settings, true));
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not save settings to '{SettingsPath}': {exception.Message}";
				return false;
			}
		}

		public static PackageHubRepositorySetting GetOrCreateRepositorySetting(PackageHubSettingsData settings, string packageId)
		{
			PackageHubRepositorySetting existing = settings.Repositories.Find(item => item.PackageId == packageId);
			if (existing != null)
			{
				return existing;
			}

			PackageHubRepositorySetting created = new PackageHubRepositorySetting
			{
				PackageId = packageId
			};
			settings.Repositories.Add(created);
			return created;
		}

		private static PackageHubSettingsData CreateDefault()
		{
			return new PackageHubSettingsData
			{
				Version = CurrentVersion
			};
		}

		private static string GetProjectRoot()
		{
			return Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
		}

		[Serializable]
		private sealed class SettingsVersionData
		{
			public int Version = 0;
		}
	}
}
