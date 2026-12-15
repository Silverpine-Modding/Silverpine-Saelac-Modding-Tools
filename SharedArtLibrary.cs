#nullable enable
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Silverpine.ModdingTools;

// Plain files, no plugin-specific IDs or runtime dependency. Other mods may
// publish/read the same versioned entries and content-addressed image blobs.
public static class SharedArtLibrary
{
    // Shared by publishing, pack imports and deletion in this process.
    internal static readonly object Sync = new();
    private static long revision;
    internal static long Revision => Interlocked.Read(ref revision);
    public static string Root { get; internal set; } = "";
    public sealed class Entry
    {
        public int version = 1;
        public string id = "";
        public string originalName = "";
        public string sourceFileName = "";
        public string? modelSha256;
        public string[] views = Array.Empty<string>(); // Front, Right, Back, Left; or Front only.
        public float pixelsPerUnit = 32;
    }

    public static IEnumerable<Entry> ReadEntries(Action<string>? warning = null)
    {
        lock (Sync) return ReadEntriesCore(warning).ToArray();
    }

    private static IEnumerable<Entry> ReadEntriesCore(Action<string>? warning)
    {
        string folder = Resolve("entries");
        if (!Directory.Exists(folder)) yield break;
        foreach (string path in Directory.GetFiles(folder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            Entry? entry = null;
            try
            {
                entry = ReadAvailableEntry(path);
            }
            catch (Exception error) { warning?.Invoke(Path.GetFileName(path) + ": " + error.Message); entry = null; }
            if (entry != null) yield return entry;
        }
    }

    internal static Entry Find(string id)
    {
        lock (Sync)
        {
            if (ValidId(id))
            {
                string path = Resolve("entries/" + id + ".json");
                if (File.Exists(path)) return ReadAvailableEntry(path);
            }
            throw new FileNotFoundException("Shared art entry is unavailable: " + id);
        }
    }

    private static Entry ReadAvailableEntry(string path)
    {
        Entry entry = ReadManifest(path);
        foreach (string view in entry.views)
            if (!File.Exists(Resolve(view))) throw new FileNotFoundException("Missing cached art", view);
        return entry;
    }

    public static string Resolve(string relative)
    {
        if (string.IsNullOrWhiteSpace(Root)) throw new InvalidOperationException("Modding Tools has not initialized the shared art library.");
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidDataException("Art paths must be relative to the shared library.");
        string root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Art path leaves the shared library.");
        return path;
    }

    public static Entry Publish(string originalName, string sourceName, IReadOnlyList<byte[]> pngs, string? modelHash = null)
    {
        lock (Sync) return PublishCore(originalName, sourceName, pngs, modelHash);
    }

    private static Entry PublishCore(string originalName, string sourceName, IReadOnlyList<byte[]> pngs, string? modelHash)
    {
        if (pngs == null) throw new ArgumentNullException(nameof(pngs));
        if (pngs.Count != 1 && pngs.Count != 4) throw new InvalidDataException("Publish Front or all four directional views.");
        var views = new string[pngs.Count];
        for (int i = 0; i < pngs.Count; i++)
        {
            byte[] bytes = pngs[i];
            if (bytes == null || bytes.Length < 8 || bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 || bytes[3] != 71 ||
                bytes[4] != 13 || bytes[5] != 10 || bytes[6] != 26 || bytes[7] != 10)
                throw new InvalidDataException("Shared art must contain PNG images.");
            views[i] = "images/" + Hash(bytes) + ".png";
        }
        string id = Hash(Encoding.UTF8.GetBytes("art-v1|32|" + string.Join("|", views)));
        var entry = new Entry { id = id, originalName = originalName, sourceFileName = sourceName,
            modelSha256 = modelHash, views = views };
        string manifest = CheckedPath("entries/" + id + ".json");
        if (File.Exists(manifest))
        {
            entry = ReadManifest(manifest);
            if (!entry.views.SequenceEqual(views)) throw new InvalidDataException("Shared art manifest does not match its image set.");
        }
        for (int i = 0; i < views.Length; i++)
            if (Array.IndexOf(views, views[i]) == i) WriteImmutable(CheckedPath(views[i]), pngs[i]);
        // The first publisher's original name survives reuse by differently named items.
        if (!File.Exists(manifest)) WriteImmutable(manifest, Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(entry, Formatting.Indented)));
        return entry;
    }

    public static string[] CopyToPack(Entry entry, string packFolder)
    {
        lock (Sync) return CopyToPackCore(entry, packFolder);
    }

    private static string[] CopyToPackCore(Entry entry, string packFolder)
    {
        if (entry == null || entry.version != 1 || entry.views == null || (entry.views.Length != 1 && entry.views.Length != 4))
            throw new InvalidDataException("Unsupported art entry.");
        // Entries are public and mutable. Revalidate every source before writing
        // any pack files, even if the entry came from a previous catalog scan.
        var sources = entry.views.Select(CheckedImage).ToArray();
        foreach (string source in sources)
            if (!File.Exists(source)) throw new FileNotFoundException("Missing cached art", source);
        var paths = new string[sources.Length];
        for (int i = 0; i < sources.Length; ++i)
        {
            int first = Array.IndexOf(sources, sources[i]);
            paths[i] = first < i ? paths[first] : "assets/" + Path.GetFileName(
                SharedArtFiles.ImportImage(sources[i], Path.Combine(packFolder, "assets")));
        }
        return paths;
    }

    /// <summary>
    /// Removes one catalog entry and only its unshared image blobs. Creates a
    /// recovery copy first; never touches pack copies, source models or unrelated files.
    /// Ask for user confirmation before calling. Invalid/unknown manifests block deletion.
    /// </summary>
    public static SharedArtDeleteResult Delete(string id)
    {
        if (!ValidId(id)) throw new ArgumentException("Expected a lowercase 64-character shared art ID.", nameof(id));
        lock (Sync)
        {
            string manifest = CheckedPath("entries/" + id + ".json");
            if (!File.Exists(manifest)) return new SharedArtDeleteResult(false, 0, 0, null);
            RejectLinks(manifest, includeAncestors: true);
            Entry target = ReadManifest(manifest);
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Do not use ReadEntries here: it skips damaged records, which could
            // make a still-referenced image look unused. Fail before any writes.
            foreach (string path in Directory.GetFiles(Path.GetDirectoryName(manifest)!, "*.json"))
            {
                if (string.Equals(path, manifest, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string view in ReadManifest(path).views) referenced.Add(view);
            }

            string[] views = target.views.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            string[] existing = views.Where(view => File.Exists(CheckedPath(view))).ToArray();
            string[] unused = existing.Where(view => !referenced.Contains(view)).ToArray();
            string recoveryRelative = "trash/" + id + "-" + Guid.NewGuid().ToString("N");
            string recovery = CheckedPath(recoveryRelative);
            Directory.CreateDirectory(recovery);
            // A complete recovery copy must exist before removing anything.
            // Include shared images too, so later deletions cannot invalidate it.
            foreach (string view in existing)
                CopyRecoveryFile(CheckedPath(view), recoveryRelative + "/" + view);
            CopyRecoveryFile(manifest, recoveryRelative + "/entries/" + id + ".json");
            try
            {
                File.Delete(manifest);
                Interlocked.Increment(ref revision);
                foreach (string view in unused) File.Delete(CheckedPath(view));
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                throw new IOException("Shared art deletion was interrupted. Recover files from: " + recovery, error);
            }
            return new SharedArtDeleteResult(true, unused.Length,
                views.Count(view => referenced.Contains(view)), recovery);
        }
    }

    private static Entry ReadManifest(string path)
    {
        RejectLinks(path);
        try
        {
            var json = JObject.Parse(File.ReadAllText(path), new JsonLoadSettings
                { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            Entry? entry = json.ToObject<Entry>();
            if (entry == null || entry.version != 1 || !ValidId(entry.id) ||
                !string.Equals(Path.GetFileName(path), entry.id + ".json", StringComparison.Ordinal) ||
                entry.views == null || (entry.views.Length != 1 && entry.views.Length != 4) || entry.pixelsPerUnit != 32)
                throw new InvalidDataException("Unsupported or mismatched entry schema.");
            foreach (string view in entry.views) CheckedImage(view);
            return entry;
        }
        catch (Exception error) when (error is JsonException || error is InvalidDataException)
        {
            throw new InvalidDataException("Invalid shared art entry: " +
                Path.GetFileName(path) + ". Repair the entry first.", error);
        }
    }

    private static string CheckedImage(string view)
    {
        if (view == null || !view.StartsWith("images/", StringComparison.Ordinal) ||
            !view.EndsWith(".png", StringComparison.Ordinal) || view.Length != 75 ||
            !ValidId(view.Substring(7, 64)))
            throw new InvalidDataException("Expected a content-addressed library PNG path.");
        return CheckedPath(view);
    }

    private static string CheckedPath(string relative)
    {
        string path = Resolve(relative);
        RejectLinks(path);
        return path;
    }

    private static void RejectLinks(string path, bool includeAncestors = false)
    {
        // Resolve() provides lexical containment; reject junctions/symlinks as
        // well so a library subdirectory cannot redirect deletion elsewhere.
        string root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar);
        for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Shared art does not follow symbolic links or junctions: " + current);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (!includeAncestors && string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
        }
    }

    private static void CopyRecoveryFile(string source, string relative)
    {
        string destination = CheckedPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, overwrite: false);
    }

    public static string OriginalModelName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "Cached art";
        string fallback = Path.GetFileNameWithoutExtension(path);
        if (!File.Exists(path)) return fallback;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadUInt32() != 0x46546C67 || reader.ReadUInt32() != 2) return fallback;
            reader.ReadUInt32();
            uint length = reader.ReadUInt32(), type = reader.ReadUInt32();
            if (type != 0x4E4F534A || length > 16 * 1024 * 1024) return fallback;
            JObject json = JObject.Parse(Encoding.UTF8.GetString(reader.ReadBytes((int)length)));
            var names = (json["nodes"] as JArray)?.OfType<JObject>()
                .Select(node => (string?)node["name"]).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
            return names?.FirstOrDefault(name => !string.Equals(name, "Scene", StringComparison.OrdinalIgnoreCase)) ?? fallback;
        }
        catch { return fallback; }
    }
    public static string FileHash(string path)
    {
        using var sha = SHA256.Create(); using var input = File.OpenRead(path);
        return Hex(sha.ComputeHash(input));
    }
    private static bool ValidId(string? value) => value != null && value.Length == 64 && value.All(c => c >= '0' && c <= '9' || c >= 'a' && c <= 'f');
    private static string Hash(byte[] bytes) { using var sha = SHA256.Create(); return Hex(sha.ComputeHash(bytes)); }
    private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    private static void WriteImmutable(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            if (!File.ReadAllBytes(path).SequenceEqual(bytes)) throw new IOException("Art content collision: " + path);
            return;
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            try { File.Move(temporary, path); Interlocked.Increment(ref revision); }
            catch (IOException) when (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) { }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public sealed class SharedArtDeleteResult
{
    /// <summary>False if the entry was already absent; no files were changed.</summary>
    public bool Deleted { get; }
    public int DeletedImageCount { get; }
    public int SharedImageCount { get; }
    /// <summary>Recovery directory containing entries/ and images/, or null when absent.</summary>
    public string? RecoveryDirectory { get; }
    internal SharedArtDeleteResult(bool deleted, int deletedImageCount, int sharedImageCount, string? recoveryDirectory)
    {
        Deleted = deleted; DeletedImageCount = deletedImageCount;
        SharedImageCount = sharedImageCount; RecoveryDirectory = recoveryDirectory;
    }
}
