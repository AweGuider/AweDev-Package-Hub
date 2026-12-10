using System;
using System.IO;
using System.Text.RegularExpressions;

using UnityEngine;

namespace AweDev.PackageHub.Editor
{
	internal static class PackageHubOperationLog
	{
		private const int MaximumMessageLength = 4000;
		private const string RelativeLogPath = "Library/AweDev/PackageHub/operations.log";
		private static readonly Regex CredentialUrlPattern = new Regex(
			@"(https?://)([^\s/@:]+)(:[^\s/@]+)?@",
			RegexOptions.Compiled | RegexOptions.IgnoreCase);
		private static readonly Regex SecretAssignmentPattern = new Regex(
			@"(?i)(token|password|authorization|api[_-]?key)\s*[:=]\s*[^\s]+",
			RegexOptions.Compiled);

		public static string LogPath
		{
			get
			{
				string projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
				return Path.GetFullPath(Path.Combine(projectRoot, RelativeLogPath));
			}
		}

		public static void Append(string operation, string repository, int exitCode, string message)
		{
			try
			{
				string directory = Path.GetDirectoryName(LogPath);
				if (string.IsNullOrWhiteSpace(directory))
				{
					return;
				}

				Directory.CreateDirectory(directory);
				string sanitizedMessage = Sanitize(message).Replace("\r", string.Empty).Replace("\n", " ");
				string line = $"{DateTime.UtcNow:O}\t{operation}\t{repository}\t{exitCode}\t{sanitizedMessage}{Environment.NewLine}";
				File.AppendAllText(LogPath, line);
			}
			catch (Exception exception)
			{
				Debug.LogWarning($"[Package Hub] Could not append operation log '{LogPath}': {exception.Message}");
			}
		}

		internal static string Sanitize(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return string.Empty;
			}

			string sanitized = CredentialUrlPattern.Replace(value, "$1***@");
			sanitized = SecretAssignmentPattern.Replace(sanitized, "$1=[REDACTED]");
			return sanitized.Length <= MaximumMessageLength
				? sanitized
				: sanitized.Substring(0, MaximumMessageLength) + " [truncated]";
		}
	}
}
