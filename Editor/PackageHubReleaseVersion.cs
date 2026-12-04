using System;
using System.IO;
using System.Text.RegularExpressions;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal enum PackageHubVersionIncrement
	{
		Patch,
		Minor,
		Major
	}

	internal static class PackageHubReleaseVersion
	{
		private static readonly Regex SemanticVersionPattern = new Regex(
			@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$",
			RegexOptions.Compiled);

		public static bool TryNormalize(string value, out string version, out string failureReason)
		{
			version = value?.Trim();
			if (!string.IsNullOrEmpty(version) && version[0] == 'v')
			{
				version = version.Substring(1);
			}
			if (string.IsNullOrWhiteSpace(version) || !SemanticVersionPattern.IsMatch(version))
			{
				failureReason = "Use a semantic version such as 0.2.0 or 1.0.0-beta.1.";
				return false;
			}

			failureReason = null;
			return true;
		}

		public static bool TryIncrement(
			string currentVersion,
			PackageHubVersionIncrement increment,
			out string nextVersion,
			out string failureReason)
		{
			nextVersion = null;
			if (!TryNormalize(currentVersion, out string normalized, out failureReason))
			{
				return false;
			}

			string[] parts = normalized.Split('-')[0].Split('+')[0].Split('.');
			if (!int.TryParse(parts[0], out int major) ||
				!int.TryParse(parts[1], out int minor) ||
				!int.TryParse(parts[2], out int patch))
			{
				failureReason = $"Could not increment version '{currentVersion}'.";
				return false;
			}

			switch (increment)
			{
				case PackageHubVersionIncrement.Major:
					major++;
					minor = 0;
					patch = 0;
					break;
				case PackageHubVersionIncrement.Minor:
					minor++;
					patch = 0;
					break;
				default:
					patch++;
					break;
			}

			nextVersion = $"{major}.{minor}.{patch}";
			failureReason = null;
			return true;
		}

		public static bool TryIsNewerThan(
			string currentVersion,
			string requestedVersion,
			out bool isNewer,
			out string failureReason)
		{
			isNewer = false;
			if (!TryParse(currentVersion, out int[] currentCore, out string[] currentPreRelease, out failureReason) ||
				!TryParse(requestedVersion, out int[] requestedCore, out string[] requestedPreRelease, out failureReason))
			{
				return false;
			}

			for (int i = 0; i < currentCore.Length; i++)
			{
				if (requestedCore[i] == currentCore[i])
				{
					continue;
				}

				isNewer = requestedCore[i] > currentCore[i];
				failureReason = null;
				return true;
			}

			if (currentPreRelease.Length == 0 || requestedPreRelease.Length == 0)
			{
				isNewer = currentPreRelease.Length > 0 && requestedPreRelease.Length == 0;
				failureReason = null;
				return true;
			}

			int sharedLength = Math.Min(currentPreRelease.Length, requestedPreRelease.Length);
			for (int i = 0; i < sharedLength; i++)
			{
				if (currentPreRelease[i] == requestedPreRelease[i])
				{
					continue;
				}

				bool currentIsNumeric = int.TryParse(currentPreRelease[i], out int currentNumber);
				bool requestedIsNumeric = int.TryParse(requestedPreRelease[i], out int requestedNumber);
				isNewer = currentIsNumeric && requestedIsNumeric
					? requestedNumber > currentNumber
					: currentIsNumeric != requestedIsNumeric
						? !requestedIsNumeric
						: string.CompareOrdinal(requestedPreRelease[i], currentPreRelease[i]) > 0;
				failureReason = null;
				return true;
			}

			isNewer = requestedPreRelease.Length > currentPreRelease.Length;
			failureReason = null;
			return true;
		}

		public static bool TryReadManifest(
			string repositoryRoot,
			out string packageId,
			out string version,
			out string failureReason)
		{
			packageId = null;
			version = null;
			string manifestPath = Path.Combine(repositoryRoot, "package.json");
			if (!File.Exists(manifestPath))
			{
				failureReason = $"Package manifest is missing: '{manifestPath}'.";
				return false;
			}

			try
			{
				PackageManifestData manifest = JsonUtility.FromJson<PackageManifestData>(File.ReadAllText(manifestPath));
				if (manifest == null || string.IsNullOrWhiteSpace(manifest.name) || string.IsNullOrWhiteSpace(manifest.version))
				{
					failureReason = $"Package manifest identity or version is missing in '{manifestPath}'.";
					return false;
				}

				packageId = manifest.name;
				version = manifest.version;
				failureReason = null;
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"Could not read package manifest '{manifestPath}': {exception.Message}";
				return false;
			}
		}

		private static bool TryParse(
			string value,
			out int[] core,
			out string[] preRelease,
			out string failureReason)
		{
			core = null;
			preRelease = Array.Empty<string>();
			if (!TryNormalize(value, out string normalized, out failureReason))
			{
				return false;
			}

			string withoutBuild = normalized.Split('+')[0];
			string[] versionParts = withoutBuild.Split(new[] { '-' }, 2);
			string[] coreParts = versionParts[0].Split('.');
			core = new int[3];
			for (int i = 0; i < core.Length; i++)
			{
				if (!int.TryParse(coreParts[i], out core[i]))
				{
					failureReason = $"Could not compare semantic version '{value}'.";
					return false;
				}
			}

			if (versionParts.Length > 1)
			{
				preRelease = versionParts[1].Split('.');
			}

			failureReason = null;
			return true;
		}

		[Serializable]
		private sealed class PackageManifestData
		{
			public string name = string.Empty;
			public string version = string.Empty;
		}
	}
}
