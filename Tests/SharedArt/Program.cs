using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Mono.Cecil;
using Silverpine.ModdingTools;

string scratch = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "modtools-art-delete-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(scratch);
int passed = 0;
byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aE3sAAAAASUVORK5CYII=");
void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
    Console.WriteLine("PASS " + message); passed++;
}
void Reject<T>(Action action, string message) where T : Exception
{
    bool rejected = false;
    try { action(); } catch (T) { rejected = true; }
    Check(rejected, message);
}
void Case(string name) => SharedArtLibrary.Root = Path.Combine(scratch, name);
string Manifest(string id) => Path.Combine(SharedArtLibrary.Root, "entries", id + ".json");
string[] Snapshot() => Directory.GetFiles(SharedArtLibrary.Root, "*", SearchOption.AllDirectories)
    .OrderBy(p => p).Select(p => p + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))).ToArray();
SharedArtLibrary.Entry Publish() => SharedArtLibrary.Publish("Test art", "test.png", new[] { png });
void LinkDirectory(string link, string target)
{
    try { Directory.CreateSymbolicLink(link, target); }
    catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xffff) == 1314)
    {
        // Windows junctions exercise the same reparse-point protection without
        // enabling Developer Mode or requiring symbolic-link privileges.
        string command = "$ErrorActionPreference = 'Stop'; New-Item -ItemType Junction -Path '" +
            link.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' | Out-Null";
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        using var process = Process.Start(start)!;
        if (!process.WaitForExit(20000)) { process.Kill(); throw new IOException("Test junction creation timed out."); }
        if (process.ExitCode != 0) throw new IOException("Test junction creation failed.");
    }
}

try
{
    SharedArtLibrary.Root = "";
    Reject<InvalidOperationException>(() => SharedArtApi.Delete(new string('a', 64)), "uninitialized library rejects deletion");
    Case("missing");
    long initialRevision = SharedArtApi.Revision;
    foreach (string? id in new string?[] { null, "", "../outside", new string('a', 63), new string('A', 64), new string('g', 64) })
        Reject<ArgumentException>(() => SharedArtApi.Delete(id!), "invalid ID cannot select a filesystem path");
    var missing = SharedArtApi.Delete(new string('a', 64));
    Check(!missing.Deleted && missing.RecoveryDirectory == null && !Directory.Exists(SharedArtLibrary.Root),
        "missing entry is an idempotent no-op without directory creation");
    Check(SharedArtApi.Revision == initialRevision, "invalid and absent deletion do not trigger browser refreshes");

    Case("shared");
    var single = Publish();
    long publishRevision = SharedArtApi.Revision;
    Check(publishRevision != initialRevision, "publishing signals all consumers through the shared revision");
    Publish();
    Check(SharedArtApi.Revision == publishRevision, "identical republishing does not invalidate thumbnails");
    var four = SharedArtLibrary.Publish("Four views", "model.glb", new[] { png, png, png, png });
    string image = SharedArtApi.GetViewPath(single.id);
    string pack = Path.Combine(scratch, "pack");
    string packImage = SharedArtApi.CopyViewToPack(single.id, pack);
    string model = Path.Combine(SharedArtLibrary.Root, "models", "source.glb");
    Directory.CreateDirectory(Path.GetDirectoryName(model)!); File.WriteAllText(model, "untouched source model");
    string unrelated = Path.Combine(SharedArtLibrary.Root, "images", "unrelated.png");
    File.WriteAllBytes(unrelated, png);
    long beforeDeletion = SharedArtApi.Revision;
    var first = SharedArtApi.Delete(single.id);
    Check(SharedArtApi.Revision != beforeDeletion, "deletion through one consumer invalidates other consumer snapshots");
    Check(first.Deleted && first.DeletedImageCount == 0 && first.SharedImageCount == 1 && File.Exists(image),
        "deleting one entry preserves its image while another entry uses it");
    Check(SharedArtApi.GetEntries().Single().Id == four.id && !File.Exists(Manifest(single.id)),
        "deleted entry disappears from API listing without hiding its neighbor");
    Check(File.ReadAllBytes(Path.Combine(pack, packImage)).SequenceEqual(png), "independent pack copy is unchanged");
    Check(File.Exists(Path.Combine(first.RecoveryDirectory!, "entries", single.id + ".json")) &&
        File.ReadAllBytes(Path.Combine(first.RecoveryDirectory!, single.views[0])).SequenceEqual(png),
        "recovery copy contains manifest and even the retained shared image");
    Reject<FileNotFoundException>(() => SharedArtApi.GetViewPath(single.id), "deleted entry no longer resolves by ID");
    int backups = Directory.GetDirectories(Path.Combine(SharedArtLibrary.Root, "trash")).Length;
    Check(!SharedArtApi.Delete(single.id).Deleted &&
        Directory.GetDirectories(Path.Combine(SharedArtLibrary.Root, "trash")).Length == backups,
        "repeated delete creates no extra backups");
    var last = SharedArtLibrary.Delete(four.id);
    Check(last.DeletedImageCount == 1 && last.SharedImageCount == 0 && !File.Exists(image),
        "final reference removes one unique blob, not four duplicate paths");
    Check(!SharedArtApi.GetEntries().Any() && File.Exists(unrelated) && File.Exists(model),
        "deletion does not prune unrelated images, source models or recovery copies");
    Check(File.Exists(Path.Combine(pack, packImage)), "pack image survives deleting every library entry");
    File.Copy(Path.Combine(first.RecoveryDirectory!, single.views[0]), image);
    File.Copy(Path.Combine(first.RecoveryDirectory!, "entries", single.id + ".json"), Manifest(single.id));
    Check(SharedArtApi.GetEntries().Single().Id == single.id, "documented manual recovery restores a usable entry");
    SharedArtApi.Delete(single.id);
    Check(Publish().id == single.id && File.Exists(image), "explicit republish can recreate a deleted entry");

    Case("mixed");
    // Distinct byte payloads are sufficient for file identity tests; no decoder is invoked.
    byte[] second = png.Concat(new byte[] { 1 }).ToArray(), third = png.Concat(new byte[] { 2 }).ToArray();
    var common = Publish();
    var mixed = SharedArtLibrary.Publish("../not-a-path", "../../source.glb", new[] { png, second, png, third });
    var mixedPaths = SharedArtLibrary.CopyToPack(mixed, Path.Combine(scratch, "mixed-pack"));
    Check(mixedPaths.Length == 4 && mixedPaths.Distinct().Count() == 3 && mixedPaths[0] == mixedPaths[2],
        "legacy directional copying deduplicates identical views without changing their order");
    var tampered = new SharedArtLibrary.Entry { views = mixed.views.ToArray() };
    tampered.views[3] = "entries/" + mixed.id + ".json";
    string invalidPack = Path.Combine(scratch, "invalid-pack");
    Reject<InvalidDataException>(() => SharedArtLibrary.CopyToPack(tampered, invalidPack),
        "mutated entries cannot import non-image library files");
    Check(!Directory.Exists(invalidPack), "validation finishes before any directional copy starts");
    var mixedResult = SharedArtApi.Delete(mixed.id);
    Check(mixedResult.DeletedImageCount == 2 && mixedResult.SharedImageCount == 1 &&
        Directory.GetFiles(Path.Combine(SharedArtLibrary.Root, "images")).Length == 1,
        "mixed directional asset only removes its two exclusive images");
    Check(Directory.GetFiles(Path.Combine(mixedResult.RecoveryDirectory!, "images")).Length == 3,
        "recovery images are deduplicated and names cannot affect destination paths");

    Case("incomplete-neighbor");
    var intact = Publish();
    var neighbor = SharedArtLibrary.Publish("Incomplete neighbor", "neighbor.glb", new[] { png, second, png, second });
    File.Delete(SharedArtLibrary.Resolve(neighbor.views[1]));
    var protectedImage = SharedArtApi.Delete(intact.id);
    Check(protectedImage.SharedImageCount == 1 && File.Exists(SharedArtLibrary.Resolve(intact.views[0])),
        "an entry skipped by browsing for missing images still protects its other referenced blobs");

    foreach (string defect in new[] { "broken-json", "future-version", "null-views", "duplicate-key", "mismatched-id", "traversal", "noncanonical" })
    {
        Case(defect);
        var target = Publish();
        var other = SharedArtLibrary.Publish("Other", "other.png", new[] { second });
        string path = Manifest(other.id);
        JObject json = JObject.Parse(File.ReadAllText(path));
        switch (defect)
        {
            case "broken-json": File.WriteAllText(path, "{"); break;
            case "future-version": json["version"] = 2; File.WriteAllText(path, json.ToString()); break;
            case "null-views": json["views"] = null; File.WriteAllText(path, json.ToString()); break;
            case "duplicate-key": File.WriteAllText(path, File.ReadAllText(path).Replace("\"version\": 1", "\"version\": 1, \"version\": 1")); break;
            case "mismatched-id": json["id"] = target.id; File.WriteAllText(path, json.ToString()); break;
            case "traversal": json["views"] = new JArray("../outside.png"); File.WriteAllText(path, json.ToString()); break;
            case "noncanonical": json["views"] = new JArray("models/source.glb"); File.WriteAllText(path, json.ToString()); break;
        }
        string[] before = Snapshot();
        Reject<InvalidDataException>(() => SharedArtApi.Delete(target.id), defect + " in another entry blocks unsafe deletion");
        Check(before.SequenceEqual(Snapshot()), defect + " causes no writes or deletions");
    }

    Case("invalid-target");
    var invalidTarget = Publish();
    File.WriteAllText(Manifest(invalidTarget.id), "{");
    string[] invalidBefore = Snapshot();
    Reject<InvalidDataException>(() => SharedArtApi.Delete(invalidTarget.id), "invalid target manifest is not blindly removed");
    Check(invalidBefore.SequenceEqual(Snapshot()), "invalid target remains recoverable without mutation");

    Case("backup-failure");
    var blocked = Publish();
    File.WriteAllText(Path.Combine(SharedArtLibrary.Root, "trash"), "not a directory");
    string[] blockedBefore = Snapshot();
    Reject<IOException>(() => SharedArtApi.Delete(blocked.id), "backup failure prevents deletion");
    Check(blockedBefore.SequenceEqual(Snapshot()), "failed recovery setup preserves every original file");

    Case("missing-image");
    var incomplete = Publish();
    File.Delete(SharedArtLibrary.Resolve(incomplete.views[0]));
    var incompleteResult = SharedArtApi.Delete(incomplete.id);
    Check(incompleteResult.Deleted && incompleteResult.DeletedImageCount == 0 &&
        File.Exists(Path.Combine(incompleteResult.RecoveryDirectory!, "entries", incomplete.id + ".json")),
        "entry with an already missing image can be removed with metadata backed up");

    Case("locked-entry");
    var locked = Publish();
    using (var held = new FileStream(Manifest(locked.id), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        Reject<IOException>(() => SharedArtApi.Delete(locked.id), "unreadable target fails before any mutation");
    Check(File.Exists(Manifest(locked.id)) && !Directory.Exists(Path.Combine(SharedArtLibrary.Root, "trash")),
        "locked entry remains in place without a partial recovery directory");

    Case("linked-images");
    var linked = Publish();
    string images = Path.Combine(SharedArtLibrary.Root, "images");
    string redirected = Path.Combine(scratch, "outside-images");
    Directory.Move(images, redirected);
    LinkDirectory(images, redirected);
    Reject<InvalidDataException>(() => SharedArtApi.Delete(linked.id), "linked image directory cannot redirect deletion");
    Reject<InvalidDataException>(() => SharedArtApi.GetViewPath(linked.id), "direct lookup rejects redirected image paths");
    Reject<InvalidDataException>(() => SharedArtLibrary.CopyToPack(linked, Path.Combine(scratch, "redirected-pack")),
        "legacy pack copying revalidates previously listed views after a directory redirect");
    Reject<InvalidDataException>(() => Publish(), "publishing cannot follow an image directory junction");
    Check(File.Exists(Manifest(linked.id)) && Directory.GetFiles(redirected).Length == 1,
        "link rejection preserves both catalog and linked contents");
    Directory.Delete(images); // Only remove the test link, never its target.

    Case("linked-trash");
    var linkedTrash = Publish();
    string outsideTrash = Path.Combine(scratch, "outside-trash");
    Directory.CreateDirectory(outsideTrash);
    string trash = Path.Combine(SharedArtLibrary.Root, "trash");
    LinkDirectory(trash, outsideTrash);
    Reject<InvalidDataException>(() => SharedArtApi.Delete(linkedTrash.id), "linked recovery directory cannot redirect backup writes");
    Check(File.Exists(Manifest(linkedTrash.id)) && Directory.GetFileSystemEntries(outsideTrash).Length == 0,
        "recovery link is rejected before any files are copied or removed");
    Directory.Delete(trash);

    Case("lookup");
    var lookup = Publish();
    var damaged = SharedArtLibrary.Publish("Broken", "other.png", new[] { second });
    File.WriteAllText(Manifest(damaged.id), "{");
    Check(File.Exists(SharedArtApi.GetViewPath(lookup.id)), "direct lookup does not depend on unrelated manifests");
    Reject<InvalidDataException>(() => SharedArtApi.GetViewPath(damaged.id), "direct lookup rejects damaged manifests");
    Reject<InvalidDataException>(() => SharedArtLibrary.Publish("Broken", "other.png", new[] { second }),
        "republishing does not return corrupt existing metadata");
    Reject<InvalidDataException>(() => SharedArtApi.Publish("Broken", "invalid.png", new byte[] {137,80,78,71,0,0,0,0}),
        "rejects a truncated PNG signature before writing");

    Case("parallel");
    Parallel.For(0, 30, i =>
    {
        var entry = Publish();
        if (i % 2 == 0) SharedArtApi.Delete(entry.id);
        else
        {
            try { SharedArtApi.CopyViewToPack(entry.id, Path.Combine(scratch, "parallel-pack")); }
            catch (FileNotFoundException) { } // Another caller legitimately removed the entry first.
        }
    });
    var afterParallel = Publish();
    Check(SharedArtLibrary.ReadEntries().Count() == 1 && File.Exists(SharedArtApi.GetViewPath(afterParallel.id)),
        "concurrent API publish/copy/delete leaves a consistent library");

    if (args.Length > 0)
    {
        foreach (var (project, editorName, escape) in new[] {
            ("CustomItemLoader", "CustomItemEditorUI", "HandleEscapeRequest"),
            ("CustomEnemyLoader", "CustomEnemyEditorUI", "HandleEscape"),
            ("CustomGrowables", "GrowableEditorUI", "HandleEscape") })
        {
            string dll = Path.Combine(args[0], "Plugin Development", project, "bin", "Release", project + ".dll");
            using var assembly = AssemblyDefinition.ReadAssembly(dll);
            var editor = assembly.MainModule.Types.Single(t => t.Name == editorName);
            MethodDefinition Method(string name) => editor.Methods.Single(m => m.Name == name);
            bool Calls(string method, string target) => Method(method).Body.Instructions.Any(i =>
                i.Operand is MethodReference reference && reference.Name == target);
            Check(!Calls("DrawArtCard", "DeleteLibraryEntry") && Calls("DrawArtLibrary", "DeleteLibraryEntry") &&
                Calls("DeleteLibraryEntry", "Delete"), project + " only deletes after a confirmation through the framework");
            Check(Calls("DrawArtLibrary", "get_Revision") && Calls("DrawArtLibrary", "ReloadArtLibrary") &&
                Calls("ReloadArtLibrary", "ClearLibraryThumbnails"), project + " refreshes cached entries and thumbnails across mod changes");
            Check(Method(escape).Body.Instructions.Any(i => i.OpCode == Mono.Cecil.Cil.OpCodes.Stfld &&
                i.Operand is FieldReference f && f.Name == "artDeleteConfirmation"), project + " Escape cancels the delete prompt");
            Check(!Calls("OpenArtLibrary", "IndexExistingArt"), project + " opening the library cannot republish removed entries");
        }
    }
    Console.WriteLine($"{passed} shared-art checks passed; no installed library files were touched.");
}
finally
{
    SharedArtLibrary.Root = "";
    // All fixtures are confined to this freshly created, absolute GUID directory.
    if (Path.GetDirectoryName(scratch) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
        !Path.GetFileName(scratch).StartsWith("modtools-art-delete-", StringComparison.Ordinal))
        throw new InvalidOperationException("Refusing cleanup outside the test directory.");
    Directory.Delete(scratch, recursive: true);
}

namespace Silverpine.ModdingTools
{
    // Only logging is stubbed; every filesystem operation and API is production code.
    internal static class Plugin { internal static readonly TestLog Log = new(); }
    internal sealed class TestLog { internal void LogWarning(string message) => Console.WriteLine("WARN " + message); }
}
