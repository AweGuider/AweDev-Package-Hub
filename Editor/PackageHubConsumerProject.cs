using System;
using System.IO;
using System.Text.RegularExpressions;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubConsumerProject
	{
		private const string ManifestRelativePath = "Packages/manifest.json";
		private static readonly string CachedProjectRoot =
			Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
		private static readonly Regex InstallTagPattern = new Regex(
			@"^v\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
			RegexOptions.Compiled | RegexOptions.CultureInvariant);

		public static string ProjectRoot => CachedProjectRoot;

		public static bool TryGetDependencyIdentifier(string packageId, out string identifier, out string failureReason)
		{
			identifier = null;
			failureReason = null;
			if (string.IsNullOrWhiteSpace(packageId))
			{
				failureReason = "[Package Hub] Package ID is required to inspect the consumer manifest.";
				return false;
			}

			string manifestPath = Path.Combine(ProjectRoot, ManifestRelativePath);
			if (!File.Exists(manifestPath))
			{
				failureReason = $"[Package Hub] Consumer manifest is missing: '{manifestPath}'.";
				return false;
			}

			try
			{
				string json = File.ReadAllText(manifestPath);
				string propertyPattern = $"\"{Regex.Escape(packageId)}\"\\s*:\\s*\"(?<value>(?:\\\\.|[^\"\\\\])*)\"";
				Match match = Regex.Match(json, propertyPattern, RegexOptions.CultureInvariant);
				if (!match.Success)
				{
					return true;
				}

				identifier = Regex.Unescape(match.Groups["value"].Value);
				return true;
			}
			catch (Exception exception)
			{
				failureReason = $"[Package Hub] Could not inspect consumer manifest '{manifestPath}': {exception.Message}";
				return false;
			}
		}

		public static bool TryParseTaggedGitDependency(
			string identifier,
			out string gitUrl,
			out string installTag)
		{
			gitUrl = null;
			installTag = null;
			if (string.IsNullOrWhiteSpace(identifier))
			{
				return false;
			}

			int tagSeparator = identifier.LastIndexOf('#');
			if (tagSeparator <= 0 || tagSeparator == identifier.Length - 1)
			{
				return false;
			}

			string candidateUrl = identifier.Substring(0, tagSeparator);
			string candidateTag = identifier.Substring(tagSeparator + 1);
			if (!IsGitUrl(candidateUrl) || !TryValidateInstallTag(candidateTag, out _))
			{
				return false;
			}

			gitUrl = candidateUrl;
			installTag = candidateTag;
			return true;
		}

		public static bool TryValidateInstallTag(string installTag, out string failureReason)
		{
			if (string.IsNullOrWhiteSpace(installTag) || !InstallTagPattern.IsMatch(installTag))
			{
				failureReason = "[Package Hub] Install version must use a semantic tag such as 'v0.1.0'.";
				return false;
			}

			failureReason = null;
			return true;
		}

		private static bool IsGitUrl(string value)
		{
			return value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("git://", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("git+", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("git@", StringComparison.OrdinalIgnoreCase);
		}
	}
}
