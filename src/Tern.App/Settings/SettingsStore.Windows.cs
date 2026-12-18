using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.Workspaces;

namespace Tern.App.Settings;

public sealed partial class SettingsStore
{
    private const string GeometryKey = "WindowGeometries";
    private JsonObject? _initialGeometries;

    // Preference snapshots can predate a move or resize, including while Settings is open.
    private static byte[] PreserveGeometries(byte[] previous, byte[] preferences)
    {
        _ = Deserialize(previous, out _, out var current);
        if (current is null) return preferences;
        var root = ParseRoot(preferences);
        root[GeometryKey] = current.DeepClone();
        return JsonSerializer.SerializeToUtf8Bytes(root, Options);
    }

    /// <summary>Updates just the placement section under the same lock as ordinary settings writes.</summary>
    public sealed class WindowPreferences(SettingsStore store)
    {
        public string FilePath => store.FilePath;
        public JsonObject? Initial => store._initialGeometries?.DeepClone() as JsonObject;

        public Task<JsonObject?> ReadAsync() => AccessAsync(null);

        public Task<JsonObject?> UpdateAsync(Func<JsonObject?, JsonObject> update) => AccessAsync(update);

        private Task<JsonObject?> AccessAsync(Func<JsonObject?, JsonObject>? update) => Task.Run(async () =>
        {
            await SaveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (store._saveBlocked)
                    throw new IOException("Window preferences are unavailable until the settings file can be read safely.");
                byte[]? previous = null;
                try { previous = ReadWithRetry(FilePath); }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
                var root = previous is null ? new JsonObject { ["Version"] = AppSettings.CurrentVersion } : ParseRoot(previous);
                var current = root[GeometryKey] as JsonObject;
                if (update is null) return current;
                var next = update(current);
                if (!ReferenceEquals(current, next)) root[GeometryKey] = next;
                var bytes = JsonSerializer.SerializeToUtf8Bytes(root, Options);
                if (previous is not null || !File.Exists(store.BackupPath))
                    AtomicFile.WriteAllBytes(store.BackupPath, previous ?? bytes);
                AtomicFile.WriteAllBytes(FilePath, bytes);
                store._initialGeometries = (JsonObject)next.DeepClone();
                return next;
            }
            catch (JsonException ex)
            {
                throw new IOException("Invalid window preferences. The settings file was preserved.", ex);
            }
            finally { SaveGate.Release(); }
        });
    }
}
