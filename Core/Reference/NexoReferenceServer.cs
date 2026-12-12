using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace NexoConverter.Core;

/// <summary>
/// Runs Nexo's OWN converter (inside nexo.jar) on a local, offline Paper test server. Nexo's converter classes need
/// a running server (plugin instance, Bukkit block data, the vanilla pack it downloads, libraries Paper loads), so
/// this is the only faithful way to get its output for any Nexo version.
/// <para>Nexo converts plugins/Nexo/converter/&lt;Plugin&gt; while it enables. Every file under plugins/Nexo that is
/// new or changed after that start (caches excluded) is the converter's output.</para>
/// <para>Starting the server requires the Minecraft EULA: <see cref="Run"/> refuses unless the user accepted it.</para>
/// </summary>
public sealed class NexoReferenceServer
{
    public const string EulaUrl = "https://aka.ms/MinecraftEULA";

    public required string ServerDir { get; init; }
    public required string JavaExe { get; init; }
    public required string NexoJar { get; init; }
    /// <summary>Must be true: the user accepted the Minecraft EULA (written to eula.txt).</summary>
    public required bool EulaAccepted { get; init; }
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public sealed record Result(string OutputNexo, string LogFile, string LogText);

    private string Plugins => Path.Combine(ServerDir, "plugins");
    private string Nexo => Path.Combine(Plugins, "Nexo");

    /// <summary>Converts <paramref name="sourceDir"/> as plugin <paramref name="plugin"/> ("ItemsAdder" or "Oraxen"); output goes to outDir/Nexo.</summary>
    public async Task<Result> RunAsync(string plugin, string sourceDir, string outDir, ILog log, CancellationToken ct)
    {
        if (!EulaAccepted) throw new InvalidOperationException("The Minecraft EULA has not been accepted (" + EulaUrl + ")");
        if (plugin is not ("ItemsAdder" or "Oraxen")) throw new ArgumentException("Nexo only converts ItemsAdder and Oraxen", nameof(plugin));
        Prepare();

        // a Nexo folder created by another nexo.jar is thrown away (defaults differ between versions)
        var marker = Path.Combine(Plugins, ".nexo-jar.sha256");
        var jarHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(NexoJar)));
        if (!File.Exists(marker) || File.ReadAllText(marker).Trim() != jarHash)
        {
            if (Directory.Exists(Nexo)) Directory.Delete(Nexo, true);
            foreach (var j in Directory.EnumerateFiles(Plugins, "nexo*.jar")) File.Delete(j);
            File.Copy(NexoJar, Path.Combine(Plugins, "nexo.jar"));
            File.WriteAllText(marker, jarHash);
        }

        if (!File.Exists(Path.Combine(Nexo, "settings.yml")))
        {
            log.Info("Test server: first start (Nexo writes its default files) ...");
            await StartAndStopAsync(log, ct);
        }
        // Nexo would add equippable components to armor items while loading them: keep the converter's files as written
        var settings = Path.Combine(Nexo, "settings.yml");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace("  auto_assign_settings: true", "  auto_assign_settings: false"));

        // remove what earlier conversions left, let Nexo settle its defaults, then snapshot
        foreach (var rel in new[] { "items/itemsadder", "items/oraxen_items", "glyphs/itemsadder", "glyphs/oraxen_glyphs",
                     "pack/external_packs/ItemsAdder", "pack/external_packs/Oraxen", "converter", "converter.yml", "recipes" })
        {
            var p = Path.Combine(Nexo, rel);
            if (Directory.Exists(p)) Directory.Delete(p, true);
            else if (File.Exists(p)) File.Delete(p);
        }
        log.Info("Test server: preparing Nexo defaults ...");
        await StartAndStopAsync(log, ct);
        var before = Snapshot(Nexo);

        FileUtil.CopyRecursively(sourceDir, Path.Combine(Nexo, "converter", plugin));
        log.Info($"Test server: Nexo converts {plugin} ...");
        var logFile = await StartAndStopAsync(log, ct);
        var text = File.ReadAllText(logFile);
        if (!text.Contains("Finished conversion of " + plugin))
            throw new InvalidDataException($"Nexo did not finish converting {plugin}; see {logFile}");

        var dest = Path.Combine(outDir, "Nexo");
        if (Directory.Exists(dest)) Directory.Delete(dest, true);
        foreach (var (rel, hash) in Snapshot(Nexo))
        {
            if (IsServerCache(rel)) continue;
            // converter.yml is the merge target of the converter: always collected, even when the merge changed nothing
            if (rel != "converter.yml" && before.TryGetValue(rel, out var h) && h == hash) continue;
            var to = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(Nexo, rel), to);
        }
        Directory.CreateDirectory(dest);
        var savedLog = Path.Combine(outDir, "server.log");
        File.Copy(logFile, savedLog, true);
        return new Result(dest, savedLog, text);
    }

    /// <summary>Files Nexo writes for itself (input copy, pack caches), never converter output.</summary>
    public static bool IsServerCache(string rel) =>
        rel.StartsWith("converter/") || rel.StartsWith("pack/.deobfCachedPacks/") || rel == "pack/pack.zip";

    private void Prepare()
    {
        Directory.CreateDirectory(Plugins);
        if (!File.Exists(Path.Combine(ServerDir, "paper.jar"))) throw new FileNotFoundException("paper.jar missing in " + ServerDir);
        File.WriteAllText(Path.Combine(ServerDir, "eula.txt"), "# accepted by the user in Nexo Converter (" + EulaUrl + ")\neula=true\n");
        int port = FreePort();
        File.WriteAllText(Path.Combine(ServerDir, "server.properties"), string.Join("\n",
            "online-mode=false", "server-ip=127.0.0.1", "server-port=" + port, "level-type=minecraft\\:flat",
            "generate-structures=false", "spawn-protection=0", "view-distance=2", "simulation-distance=2",
            "enable-query=false", "enable-rcon=false", "max-players=1", "motd=Nexo Converter reference check") + "\n");
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>Starts the server, waits for "Done (", lets Nexo's async work settle, sends "stop". Returns logs/latest.log.</summary>
    private async Task<string> StartAndStopAsync(ILog log, CancellationToken ct)
    {
        var logs = Path.Combine(ServerDir, "logs");
        if (Directory.Exists(logs)) Directory.Delete(logs, true);
        var logFile = Path.Combine(logs, "latest.log");
        var psi = new ProcessStartInfo(JavaExe, "-Xmx2G -jar paper.jar --nogui")
        {
            WorkingDirectory = ServerDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start Java");
        var console = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (console) console.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (console) console.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var sw = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (p.HasExited)
                    throw new InvalidOperationException($"Test server stopped early (exit {p.ExitCode}): {Tail(console)}");
                if (sw.Elapsed > StartTimeout)
                    throw new TimeoutException($"Test server did not start within {StartTimeout.TotalMinutes:0} min");
                if (File.Exists(logFile) && ReadShared(logFile).Contains("Done ("))
                    break;
                log.Progress(Math.Min(0.9, sw.Elapsed.TotalSeconds / 90), "server");
                await Task.Delay(500, ct);
            }
            await Task.Delay(5000, ct);  // pack generation and other async work after "Done"
            p.StandardInput.WriteLine("stop");
            p.StandardInput.Flush();
            using var exit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            exit.CancelAfter(TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(exit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        }
        finally
        {
            if (!p.HasExited) try { p.Kill(true); } catch { }
        }
        return logFile;
    }

    private static string Tail(StringBuilder sb)
    {
        lock (sb)
        {
            var s = sb.ToString().TrimEnd();
            return s.Length > 600 ? "..." + s[^600..] : s;
        }
    }

    /// <summary>Reads a file the server still has open for writing.</summary>
    private static string ReadShared(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            return r.ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    private static Dictionary<string, string> Snapshot(string dir)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(dir)) return map;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            using var s = File.OpenRead(f);
            map[FileUtil.Rel(dir, f)] = Convert.ToHexString(SHA256.HashData(s));
        }
        return map;
    }
}
