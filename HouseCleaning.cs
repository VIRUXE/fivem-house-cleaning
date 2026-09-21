using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using CitizenFX.Core;
using CitizenFX.Core.Native;
using Debug = CitizenFX.Core.Debug;

namespace HouseCleaning;

public record QuarantineEntry(string File, string Reason, string QuarantinedAt);

public class HouseCleaningScript : BaseScript
{
    private static readonly HashSet<string> UnwantedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Project and 3D modeling source files
        ".cwproj",
        ".blend", ".blend1", ".obj", ".fbx", ".max", ".dae", ".3ds", ".c4d", ".mb", ".ma",

        // Documentation, notes and raw XML
        ".txt", ".md", ".pdf", ".docx", ".doc", ".rtf", ".xml",

        // Archives & Backups
        ".zip", ".rar", ".7z", ".tar", ".gz",
        ".bak", ".old", ".backup",

        // Loose images (textures must be inside .ytd)
        ".png", ".jpg", ".jpeg", ".dds", ".tga", ".bmp", ".psd", ".tiff"
    };

    private static readonly HashSet<string> UnwantedFilenames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ds_store",
        "thumbs.db",
        ".gitkeep",
        ".gitignore"
    };

    public HouseCleaningScript()
    {
        Debug.WriteLine("^2[HouseCleaning]^7 Resource initialized.");

        // Run initial scan in background thread to never block the main game tick
        Task.Run(() =>
        {
            var swTotal = Stopwatch.StartNew();

            var swClean = Stopwatch.StartNew();
            int quarantined = CleanAll();
            swClean.Stop();

            var swCollisions = Stopwatch.StartNew();
            int collisions = DetectGlobalCollisions();
            swCollisions.Stop();

            swTotal.Stop();

            if (quarantined > 0)
            {
                Debug.WriteLine($"^2[HouseCleaning]^7 Startup cleanup complete: {quarantined} file(s) moved to _quarantine.");
            }
            else
            {
                Debug.WriteLine("^2[HouseCleaning]^7 Startup check complete: all stream folders are clean.");
            }

            if (collisions > 0)
            {
                Debug.WriteLine($"^1[HouseCleaning]^7 WARNING: {collisions} streaming collision(s) detected across resources!^7");
            }

            Debug.WriteLine($"^5[HouseCleaning][PERF]^7 Full Server Scan: {swTotal.ElapsedMilliseconds} ms (Clean: {swClean.ElapsedMilliseconds} ms | Collisions: {swCollisions.ElapsedMilliseconds} ms) | Main Thread Impact: 0.00 ms (Async Worker Thread)");
        });
    }

    [EventHandler("onResourceStart")]
    public void OnResourceStart(string resourceName)
    {
        if (resourceName == API.GetCurrentResourceName())
        {
            return;
        }

        Task.Run(() =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                string path = API.GetResourcePath(resourceName);
                if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                {
                    int quarantined = CleanResourceFolder(path, resourceName);
                    sw.Stop();
                    if (quarantined > 0)
                    {
                        Debug.WriteLine($"^3[HouseCleaning]^7 Quarantined {quarantined} unwanted file(s) from '{resourceName}' in {sw.ElapsedMilliseconds} ms.");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"^1[HouseCleaning] Error checking resource '{resourceName}': {ex.Message}^7");
            }
        });
    }

    private int CleanAll()
    {
        int totalQuarantined = 0;
        try
        {
            int numResources = API.GetNumResources();
            for (int i = 0; i < numResources; i++)
            {
                string resName = API.GetResourceByFindIndex(i);
                if (string.IsNullOrEmpty(resName) || resName == API.GetCurrentResourceName())
                {
                    continue;
                }

                string resPath = API.GetResourcePath(resName);
                if (!string.IsNullOrEmpty(resPath) && Directory.Exists(resPath))
                {
                    totalQuarantined += CleanResourceFolder(resPath, resName);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"^1[HouseCleaning] Error during CleanAll: {ex.Message}^7");
        }

        return totalQuarantined;
    }

    private int CleanResourceFolder(string resourcePath, string resourceName)
    {
        string streamDir = Path.Combine(resourcePath, "stream");
        if (!Directory.Exists(streamDir))
        {
            return 0;
        }

        string quarantineDir = Path.Combine(resourcePath, "_quarantine");
        int quarantinedCount = 0;
        List<QuarantineEntry> newEntries = [];

        try
        {
            bool hasYtyp = ResourceHasExtension(streamDir, ".ytyp");

            string[] allFiles = Directory.GetFiles(streamDir, "*", SearchOption.AllDirectories);
            foreach (string file in allFiles)
            {
                string fileName = Path.GetFileName(file);
                string ext = Path.GetExtension(file);

                bool isUnwanted = false;
                string reason = "";

                // 1. Check unwanted extensions
                if (UnwantedExtensions.Contains(ext))
                {
                    isUnwanted = true;
                    reason = $"unwanted extension '{ext}'";
                }
                // 2. Check unwanted filenames
                else if (UnwantedFilenames.Contains(fileName))
                {
                    isUnwanted = true;
                    reason = $"unwanted system file '{fileName}'";
                }
                // 3. Check empty YMAP (712 bytes is the exact CodeWalker empty template)
                else if (ext.Equals(".ymap", StringComparison.OrdinalIgnoreCase))
                {
                    FileInfo fi = new(file);
                    if (fi.Length == 712)
                    {
                        isUnwanted = true;
                        reason = $"empty YMAP ({fi.Length} bytes, 0 entities)";
                    }
                }
                // 4. Check redundant generic _manifest.ymf in resources without .ytyp
                else if (fileName.Equals("_manifest.ymf", StringComparison.OrdinalIgnoreCase))
                {
                    if (!hasYtyp)
                    {
                        isUnwanted = true;
                        reason = "generic _manifest.ymf without custom .ytyp (causes global manifest collisions)";
                    }
                    else
                    {
                        Debug.WriteLine($"^3[HouseCleaning] NOTICE: '{resourceName}' uses generic '_manifest.ymf' with an MLO. Rename to '_manifest_{resourceName}.ymf' to prevent collision!^7");
                    }
                }

                if (isUnwanted)
                {
                    string relativeToStream = file.Substring(streamDir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string destinationPath = Path.Combine(quarantineDir, relativeToStream);
                    string destDirectory = Path.GetDirectoryName(destinationPath);

                    if (!Directory.Exists(destDirectory))
                    {
                        Directory.CreateDirectory(destDirectory);
                    }

                    if (File.Exists(destinationPath))
                    {
                        File.Delete(destinationPath);
                    }

                    File.Move(file, destinationPath);
                    quarantinedCount++;

                    newEntries.Add(new QuarantineEntry(relativeToStream, reason, DateTime.UtcNow.ToString("o")));

                    Debug.WriteLine($"^3[HouseCleaning]^7 [{resourceName}] Moved '{relativeToStream}' to _quarantine ({reason}).");
                }
            }

            if (newEntries.Count > 0)
            {
                UpdateQuarantineManifest(quarantineDir, newEntries);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"^1[HouseCleaning] Error scanning '{resourceName}' stream: {ex.Message}^7");
        }

        return quarantinedCount;
    }

    private int DetectGlobalCollisions(bool verbose = true)
    {
        var filesByResource = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        int crossResourceCollisions = 0;
        int internalCollisions = 0;

        try
        {
            int numResources = API.GetNumResources();
            for (int i = 0; i < numResources; i++)
            {
                string resName = API.GetResourceByFindIndex(i);
                if (string.IsNullOrEmpty(resName) || resName == API.GetCurrentResourceName())
                {
                    continue;
                }

                string resPath = API.GetResourcePath(resName);
                if (string.IsNullOrEmpty(resPath) || !Directory.Exists(resPath))
                {
                    continue;
                }

                string streamDir = Path.Combine(resPath, "stream");
                if (!Directory.Exists(streamDir))
                {
                    continue;
                }

                string[] files = Directory.GetFiles(streamDir, "*", SearchOption.AllDirectories);
                foreach (string filePath in files)
                {
                    string fileName = Path.GetFileName(filePath);
                    if (!filesByResource.TryGetValue(fileName, out var list))
                    {
                        list = [];
                        filesByResource[fileName] = list;
                    }

                    string relative = filePath.Substring(resPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    list.Add($"{resName} ({relative})");
                }
            }

            var resourcePairCollisions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var pair in filesByResource)
            {
                var fileName = pair.Key;
                var occurrences = pair.Value;
                if (occurrences.Count <= 1) continue;

                // Determine if it's cross-resource or internal
                var distinctResources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in occurrences)
                {
                    int spaceIdx = item.IndexOf(' ');
                    distinctResources.Add(spaceIdx > 0 ? item.Substring(0, spaceIdx) : item);
                }

                if (distinctResources.Count > 1)
                {
                    crossResourceCollisions++;
                    if (verbose)
                    {
                        Debug.WriteLine($"^1[HouseCleaning] CROSS-RESOURCE COLLISION: '{fileName}' is shared by: {string.Join(" <-> ", occurrences)}^7");
                    }

                    // Track collision pairs to detect identical/duplicate resources
                    var resArray = new List<string>(distinctResources);
                    for (int a = 0; a < resArray.Count; a++)
                    {
                        for (int b = a + 1; b < resArray.Count; b++)
                        {
                            string key = string.Compare(resArray[a], resArray[b], StringComparison.OrdinalIgnoreCase) < 0
                                ? $"{resArray[a]} <=> {resArray[b]}"
                                : $"{resArray[b]} <=> {resArray[a]}";

                            resourcePairCollisions[key] = resourcePairCollisions.TryGetValue(key, out int count) ? count + 1 : 1;
                        }
                    }
                }
                else
                {
                    internalCollisions++;
                    if (verbose)
                    {
                        Debug.WriteLine($"^3[HouseCleaning] INTERNAL COLLISION: '{fileName}' duplicated inside: {string.Join(", ", occurrences)}^7");
                    }
                }
            }

            // Warn if two resources share multiple files (indicating duplicate folders/mods)
            foreach (var pair in resourcePairCollisions)
            {
                if (pair.Value >= 3)
                {
                    Debug.WriteLine($"^1[HouseCleaning] ⚠️ DUPLICATE RESOURCE WARNING: '{pair.Key}' share {pair.Value} identical files! One of them may be an unneeded duplicate folder.^7");
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"^1[HouseCleaning] Error detecting collisions: {ex.Message}^7");
        }

        return crossResourceCollisions + internalCollisions;
    }

    private static bool ResourceHasExtension(string streamDir, string ext)
    {
        try
        {
            return Directory.GetFiles(streamDir, $"*{ext}", SearchOption.AllDirectories).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateQuarantineManifest(string quarantineDir, List<QuarantineEntry> newEntries)
    {
        try
        {
            string manifestPath = Path.Combine(quarantineDir, "manifest.json");
            var existingEntries = File.Exists(manifestPath)
                ? ParseSimpleJson(File.ReadAllText(manifestPath))
                : [];

            var merged = new Dictionary<string, QuarantineEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in existingEntries)
            {
                merged[entry.File] = entry;
            }
            foreach (var entry in newEntries)
            {
                merged[entry.File] = entry;
            }

            StringBuilder sb = new();
            sb.AppendLine("[");
            int index = 0;
            foreach (var item in merged.Values)
            {
                sb.AppendLine("  {");
                sb.AppendLine($"    \"file\": \"{EscapeJson(item.File)}\",");
                sb.AppendLine($"    \"reason\": \"{EscapeJson(item.Reason)}\",");
                sb.AppendLine($"    \"quarantinedAt\": \"{EscapeJson(item.QuarantinedAt)}\"");
                sb.Append("  }");
                if (++index < merged.Count) sb.Append(',');
                sb.AppendLine();
            }
            sb.AppendLine("]");

            File.WriteAllText(manifestPath, sb.ToString());
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"^1[HouseCleaning] Failed to update manifest.json: {ex.Message}^7");
        }
    }

    private static List<QuarantineEntry> ParseSimpleJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        List<QuarantineEntry> list = [];
        try
        {
            string[] blocks = json.Split(new[] { '{' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string block in blocks)
            {
                if (!block.Contains("}")) continue;
                string content = block.Substring(0, block.IndexOf('}'));

                string file = ExtractJsonValue(content, "file");
                string reason = ExtractJsonValue(content, "reason");
                string quarantinedAt = ExtractJsonValue(content, "quarantinedAt");

                if (!string.IsNullOrEmpty(file))
                {
                    list.Add(new QuarantineEntry(file, reason, quarantinedAt));
                }
            }
        }
        catch
        {
        }

        return list;
    }

    private static string ExtractJsonValue(string block, string key)
    {
        int keyIdx = block.IndexOf($"\"{key}\"");
        if (keyIdx == -1) return "";

        int colonIdx = block.IndexOf(':', keyIdx);
        if (colonIdx == -1) return "";

        int firstQuote = block.IndexOf('\"', colonIdx);
        if (firstQuote == -1) return "";

        int secondQuote = block.IndexOf('\"', firstQuote + 1);
        return secondQuote == -1 ? "" : block.Substring(firstQuote + 1, secondQuote - firstQuote - 1);
    }

    private static string EscapeJson(string? str) =>
        str?.Replace("\\", "\\\\").Replace("\"", "\\\"") ?? "";
}
