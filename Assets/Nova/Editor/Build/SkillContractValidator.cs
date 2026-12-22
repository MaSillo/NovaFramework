#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Build
{
    /// <summary>
    /// Validates the front matter and relative links of the skills shipped with Nova.
    /// The same validator is used by the editor menu and EditMode tests so a new agent
    /// cannot silently add a skill that the packaged index cannot discover.
    /// </summary>
    public static class SkillContractValidator
    {
        private const string ManifestRelativePath = "Assets/Nova/Knowledge/skills/skill-manifest.json";
        private static readonly Regex LinkRegex = new Regex(@"\]\(([^)]+)\)", RegexOptions.Compiled);

        [Serializable]
        public sealed class SkillManifest
        {
            public string schemaVersion = "nova.skill.manifest@1";
            public string generatedAtUtc;
            public SkillManifestEntry[] skills = Array.Empty<SkillManifestEntry>();
        }

        [Serializable]
        public sealed class SkillManifestEntry
        {
            public string name;
            public string path;
            public string description;
            public string sha256;
        }

        public sealed class ValidationReport
        {
            public readonly List<string> Errors = new List<string>();
            public readonly List<string> Warnings = new List<string>();
            public readonly List<SkillManifestEntry> Skills = new List<SkillManifestEntry>();
            public bool IsValid => Errors.Count == 0;
        }

        [MenuItem("Nova/AI/Validate Skills")]
        public static void ValidateMenu()
        {
            var root = Path.Combine(Application.dataPath, "Nova", "Skills");
            var report = ValidateSkills(root, writeManifest: true);
            var message = $"Skill contract: {report.Skills.Count} skills, " +
                          $"{report.Errors.Count} errors, {report.Warnings.Count} warnings";
            if (report.IsValid)
                Debug.Log("[NovaSkillContract] " + message + "\n" + string.Join("\n", report.Warnings));
            else
                Debug.LogError("[NovaSkillContract] " + message + "\n" + string.Join("\n", report.Errors));
        }

        public static ValidationReport ValidateSkills(string skillsRoot, bool writeManifest)
        {
            var report = new ValidationReport();
            if (string.IsNullOrWhiteSpace(skillsRoot) || !Directory.Exists(skillsRoot))
            {
                report.Errors.Add("skills root does not exist: " + skillsRoot);
                return report;
            }

            var directories = Directory.GetDirectories(skillsRoot)
                .Where(path => !Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var indexPath = Path.Combine(skillsRoot, "SKILL_INDEX.md");
            string indexText = null;
            if (!File.Exists(indexPath))
                report.Errors.Add("missing SKILL_INDEX.md");
            else
                indexText = File.ReadAllText(indexPath, Encoding.UTF8);

            foreach (var directory in directories)
            {
                var directoryName = Path.GetFileName(directory);
                var skillPath = Path.Combine(directory, "SKILL.md");
                if (!File.Exists(skillPath))
                {
                    report.Errors.Add($"{directoryName}: missing SKILL.md");
                    continue;
                }

                var text = File.ReadAllText(skillPath, Encoding.UTF8);
                if (!TryReadFrontMatter(text, out var fields, out var frontMatterError))
                {
                    report.Errors.Add($"{directoryName}: {frontMatterError}");
                    continue;
                }

                fields.TryGetValue("name", out var name);
                fields.TryGetValue("description", out var description);
                if (string.IsNullOrWhiteSpace(name))
                    report.Errors.Add($"{directoryName}: front matter requires name");
                if (string.IsNullOrWhiteSpace(description))
                    report.Errors.Add($"{directoryName}: front matter requires description");
                if (!string.Equals(name, directoryName, StringComparison.Ordinal))
                    report.Errors.Add($"{directoryName}: name '{name}' must match directory name");
                if (!names.Add(name ?? string.Empty))
                    report.Errors.Add($"{directoryName}: duplicate skill name '{name}'");

                ValidateRelativeLinks(skillPath, text, report);
                if (indexText != null && !indexText.Contains($"({directoryName}/SKILL.md)"))
                    report.Errors.Add($"SKILL_INDEX.md does not route to {directoryName}/SKILL.md");

                report.Skills.Add(new SkillManifestEntry
                {
                    name = name ?? string.Empty,
                    path = ToProjectPath(skillPath),
                    description = description ?? string.Empty,
                    sha256 = ComputeSha256(skillPath),
                });
            }

            if (writeManifest && report.IsValid)
                WriteManifest(report, skillsRoot);
            return report;
        }

        private static bool TryReadFrontMatter(string text, out Dictionary<string, string> fields, out string error)
        {
            fields = new Dictionary<string, string>(StringComparer.Ordinal);
            error = string.Empty;
            if (string.IsNullOrEmpty(text))
            {
                error = "SKILL.md is empty";
                return false;
            }

            var lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != "---")
            {
                error = "SKILL.md must start with YAML front matter (---)";
                return false;
            }

            var closing = -1;
            for (var i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---")
                {
                    closing = i;
                    break;
                }
            }

            if (closing < 0)
            {
                error = "YAML front matter has no closing ---";
                return false;
            }

            for (var i = 1; i < closing; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                var separator = line.IndexOf(':');
                if (separator <= 0)
                {
                    error = $"invalid front matter line {i + 1}: {line}";
                    return false;
                }

                var key = line.Substring(0, separator).Trim();
                var value = line.Substring(separator + 1).Trim().Trim('"', '\'');
                fields[key] = value;
            }

            return true;
        }

        private static void ValidateRelativeLinks(string skillPath, string text, ValidationReport report)
        {
            foreach (Match match in LinkRegex.Matches(text))
            {
                var link = match.Groups[1].Value.Trim();
                if (link.Length == 0 || link.StartsWith("#", StringComparison.Ordinal) ||
                    link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    link.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                    continue;

                var hash = link.IndexOf('#');
                if (hash >= 0) link = link.Substring(0, hash);
                var query = link.IndexOf('?');
                if (query >= 0) link = link.Substring(0, query);
                if (link.Length == 0) continue;

                var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(skillPath) ?? string.Empty, link));
                if (!File.Exists(target) && !Directory.Exists(target))
                    report.Errors.Add($"{ToProjectPath(skillPath)}: broken relative link '{link}'");
            }
        }

        private static void WriteManifest(ValidationReport report, string skillsRoot)
        {
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
            var absolutePath = Path.Combine(projectRoot, ManifestRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(absolutePath) ?? projectRoot);

            var manifest = new SkillManifest
            {
                generatedAtUtc = DateTime.UtcNow.ToString("O"),
                skills = report.Skills.ToArray(),
            };
            File.WriteAllText(absolutePath, JsonUtility.ToJson(manifest, true) + Environment.NewLine, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(ManifestRelativePath, ImportAssetOptions.ForceUpdate);
        }

        private static string ComputeSha256(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            var bytes = sha.ComputeHash(stream);
            var result = new StringBuilder(bytes.Length * 2);
            for (var i = 0; i < bytes.Length; i++) result.Append(bytes[i].ToString("x2"));
            return result.ToString();
        }

        private static string ToProjectPath(string path)
        {
            var projectRoot = Directory.GetParent(Application.dataPath)?.FullName ?? string.Empty;
            var relative = Path.GetRelativePath(projectRoot, path);
            return relative.Replace(Path.DirectorySeparatorChar, '/');
        }
    }
}
#endif
