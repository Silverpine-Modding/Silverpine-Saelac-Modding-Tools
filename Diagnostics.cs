#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using BepInEx.Logging;
using UnityEngine;

namespace Silverpine.ModdingTools;

/// <summary>An idempotent, exact-registration cleanup handle.</summary>
public sealed class ModRegistration : IDisposable
{
    private Action? unregister;
    internal ModRegistration(Action unregister) => this.unregister = unregister;
    public void Dispose()
    {
        Action? action = unregister;
        unregister = null;
        action?.Invoke();
    }
}

public sealed class FrameworkFeatureStatus
{
    internal FrameworkFeatureStatus(string id, bool available, string detail)
    { Id = id; Available = available; Detail = detail; }
    public string Id { get; }
    public bool Available { get; }
    public string Detail { get; }
}

/// <summary>Bounded, on-demand diagnostics. No per-frame debug output.</summary>
public static class FrameworkDiagnostics
{
    private static readonly Dictionary<string, FrameworkFeatureStatus> features = new();
    private static readonly Queue<string> recent = new();
    private static readonly object gate = new();
    private static string lastMessage = "";
    private static DateTime lastMessageAt;
    public static IReadOnlyList<FrameworkFeatureStatus> Features
    { get { lock (gate) return features.Values.OrderBy(x => x.Id).ToArray(); } }
    public static IReadOnlyList<string> RecentErrors
    { get { lock (gate) return recent.Reverse().ToArray(); } }
    public static bool IsFeatureAvailable(string id)
    { lock (gate) return features.TryGetValue(id, out var status) && status.Available; }
    public static void Report(string ownerId, string operation, Exception exception) =>
        Record(ownerId + ": " + operation + " — " + exception.GetType().Name + ": " + exception.Message);
    internal static void Record(string message)
    {
        if (message.Length > 1191) message = message.Substring(0, 1191);
        lock (gate)
        {
            if (message == lastMessage && (DateTime.UtcNow - lastMessageAt).TotalSeconds < 5) return;
            lastMessage = message; lastMessageAt = DateTime.UtcNow;
            recent.Enqueue(DateTime.Now.ToString("HH:mm:ss") + " " + message);
            while (recent.Count > 100) recent.Dequeue();
        }
    }
    internal static void Invoke(string owner, string operation, Action action)
    {
        try { action(); }
        catch (Exception ex) { Report(owner, operation, ex); }
    }
    internal static void Initialize(string id, Action action)
    {
        try
        {
            action();
            lock (gate) features[id] = new FrameworkFeatureStatus(id, true, "Ready");
        }
        catch (Exception ex)
        {
            lock (gate) features[id] = new FrameworkFeatureStatus(id, false, ex.Message);
            Report(Plugin.PluginGuid, "initialize " + id, ex);
            Plugin.Log?.LogError("Modding Tools feature '" + id + "' is unavailable: " + ex);
        }
    }
    internal static void InstallPatches(string id, params Type[] types) => Initialize(id, () =>
    {
        var harmony = new Harmony(Plugin.PluginGuid + ".feature." + id);
        try { foreach (Type type in types) harmony.CreateClassProcessor(type).Patch(); }
        catch
        {
            try { harmony.UnpatchSelf(); }
            catch (Exception cleanup) { Report(Plugin.PluginGuid, "rollback " + id, cleanup); }
            throw;
        }
    });

    internal sealed class ErrorListener : ILogListener
    {
        public void LogEvent(object sender, LogEventArgs args)
        {
            if ((args.Level & (LogLevel.Error | LogLevel.Fatal)) != 0)
                Record(args.Source.SourceName + ": " + args.Data);
        }
        public void Dispose() { }
    }
}

internal sealed class FrameworkStatusWindow : ModToolBehaviour
{
    private Vector2 scroll;
    private string[]? inventoryRows;
    private readonly List<string> features = new();
    private readonly List<string> menus = new();
    private IReadOnlyList<string> warnings = Array.Empty<string>();
    private IReadOnlyList<string> errors = Array.Empty<string>();
    private float nextRefresh;

    private void RefreshRows()
    {
        nextRefresh = Time.unscaledTime + 0.5f;
        if (inventoryRows == null)
        {
            var inventory = ModInventory.Capture();
            inventoryRows = inventory.Mods.Select(info =>
                info.Name + " " + info.Version + " (" + info.Id + "; " + info.Kind + ")")
                .Concat(inventory.Warnings).ToArray();
        }
        features.Clear();
        foreach (var feature in FrameworkDiagnostics.Features)
            features.Add(feature.Id + ": " + (feature.Available ? "Ready" : "Unavailable — " + feature.Detail));
        menus.Clear();
        foreach (var entry in ModdingToolsMenu.Snapshot()) menus.Add("Main: " + entry.Label + " (" + entry.Id + ")");
        foreach (var entry in InventoryModTools.Snapshot()) menus.Add("Inventory: " + entry.Label + " (" + entry.Id + ")");
        warnings = ModSaveData.Warnings;
        errors = FrameworkDiagnostics.RecentErrors;
    }
    internal static void Open(ModToolSession session)
    {
        var root = new GameObject("ModdingToolsFrameworkStatus");
        root.AddComponent<FrameworkStatusWindow>().AttachSession(session);
    }
    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) ReleaseSessionAndDestroy();
    }
    private void ReleaseSessionAndDestroy() { ReleaseSession(); Destroy(gameObject); }
    private void OnGUI()
    {
        if (FrameworkSession == null || FrameworkSession.IsClosed) return;
        if (inventoryRows == null || (Event.current.type == EventType.Layout && Time.unscaledTime >= nextRefresh))
            RefreshRows();
        using var scope = ModGui.BeginScaled();
        GUI.enabled = true;
        GUI.color = Color.white;
        GUI.backgroundColor = Color.white;
        GUI.contentColor = Color.white;
        GUI.depth = -1000;
        Rect panel = new(320, 100, 1280, 880);
        MenuAppearance.DrawPanel(panel);
        GUILayout.BeginArea(panel, GUI.skin.window);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Modding Tools " + Plugin.PluginVersion + " — Framework Status");
        if (GUILayout.Button("Close", GUILayout.Width(100))) ReleaseSessionAndDestroy();
        GUILayout.EndHorizontal();
        scroll = GUILayout.BeginScrollView(scroll);
        GUILayout.Label("Active inventory GUI: " + (InventoryModTools.ActiveToolId ?? "none"));
        GUILayout.Label("World input: " + InventoryModTools.IsCollectingWorldInput);
        GUILayout.Label("Music: " + (ModAudioEvents.ActiveMusicId ?? "none"));
        GUILayout.Label("Features", GUI.skin.box);
        foreach (string feature in features) GUILayout.Label(feature);
        GUILayout.Label("Loaded plugins and installed patcher assemblies", GUI.skin.box);
        foreach (string row in inventoryRows!) GUILayout.Label(row);
        GUILayout.Label("Registered menus", GUI.skin.box);
        foreach (string menu in menus) GUILayout.Label(menu);
        GUILayout.Label("Save compatibility", GUI.skin.box);
        foreach (string issue in warnings) GUILayout.Label(issue);
        GUILayout.Label("Recent errors (latest 100)", GUI.skin.box);
        foreach (string error in errors) GUILayout.Label(error);
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }
}
