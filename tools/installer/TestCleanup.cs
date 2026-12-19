using System;
using System.IO;
using TernSetup;

// Compile with Cleanup.cs. Test only fixture paths and target matching, never the live vault.
static class TestCleanup
{
    static void Check(bool success)
    {
        if (!success) throw new Exception("Unexpected cleanup result");
    }

    static void Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "Tern-fixture-" + Guid.NewGuid().ToString("N"));
        var local = Path.Combine(root, "local");
        var roaming = Path.Combine(root, "roaming");
        Directory.CreateDirectory(root);
        try
        {
            foreach (var name in new[] { "history/a/identity.origin", "history/a/v.json", "workspace-contexts/context.json",
                "recovery/discarded/a.tern-recovery", "index/index-a.db-wal", "recent.json", "linked-images.json", "session.json",
                "diagnostics.log", "browser-reading/cache/file", "remote-cache/entry/document.md", "Distribution/hash/file" })
            {
                var file = Path.Combine(local, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, "fixture");
            }
            Directory.CreateDirectory(roaming);
            foreach (var name in new[] { "settings.json.bak", "settings.json", "settings.json.123.corrupt", "ai-connections.json",
                "active-ai-connection.json", "integration-connections.json", "ai-config.json", "notes.md" })
                File.WriteAllText(Path.Combine(roaming, name), "fixture");

            Cleanup.CleanRoot(local, false);
            Check(!Directory.Exists(local));
            Cleanup.CleanRoot(local, false);
            bool locked = false;
            using (File.Open(Path.Combine(roaming, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { Cleanup.CleanRoot(roaming, true); }
                catch (IOException) { locked = true; }
            }
            Check(locked);
            Cleanup.CleanRoot(roaming, true);
            Check(Directory.GetFiles(roaming).Length == 1 && File.Exists(Path.Combine(roaming, "notes.md")));
            string id = Guid.NewGuid().ToString("N");
            Check(Cleanup.OwnedTarget("Tern.AI/" + id));
            Check(!Cleanup.OwnedTarget("Tern.AI/other"));
            Check(!Cleanup.OwnedTarget("Other/" + id));
            Console.WriteLine("Fixture cleanup, retry, preservation and credential matching passed.");
        }
        finally { Directory.Delete(root, true); }
    }
}
