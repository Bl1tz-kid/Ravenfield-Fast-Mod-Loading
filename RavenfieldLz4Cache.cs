using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldLz4
{
    [BepInPlugin(PluginId, "Ravenfield LZ4 Cache", "1.0.0")]
    public sealed class RavenfieldLz4Cache : BaseUnityPlugin
    {
        private const string PluginId = "local.codex.ravenfield.lz4cache";
        private const string DefaultPath = @"D:\RavenfieldCache";
        private static RavenfieldLz4Cache instance;
        private readonly Dictionary<AssetBundleCreateRequest, CacheRequest> requests =
            new Dictionary<AssetBundleCreateRequest, CacheRequest>();
        private readonly HashSet<string> refresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private CacheStore store;
        private Harmony harmony;
        private bool refreshInMenu;
        private Coroutine builder;
        private int hits, originals, fallbacks;
        private double sourceSelectionMilliseconds;

        private void Awake()
        {
            instance = this;
            string path = Config.Bind("Cache", "Directory", DefaultPath,
                "Local folder for generated copies. Keep it outside the Steam Workshop folders.").Value;
            refreshInMenu = Config.Bind("Cache", "RefreshInMenu", true,
                "Build missing or changed entries on the main menu after the normal load.").Value;
            bool enabled = Config.Bind("Cache", "Enabled", true,
                "Choose verified LZ4 cache copies when Ravenfield loads RFC files.").Value;
            if (!enabled)
                return;
            try
            {
                store = new CacheStore(path, Application.unityVersion);
                var method = AccessTools.Method(typeof(LoadModWorker), "LoadContentFileAsync",
                    new[] { typeof(FileInfo), typeof(ModInformation) });
                var iterator = method == null ? null : AccessTools.EnumeratorMoveNext(method);
                var loaded = AccessTools.Method(typeof(GameManager), "OnAllContentLoaded", Type.EmptyTypes);
                if (iterator == null || loaded == null)
                    throw new InvalidOperationException("The Ravenfield loader no longer matches.");
                harmony = new Harmony(PluginId);
                harmony.Patch(iterator, transpiler: new HarmonyMethod(typeof(RavenfieldLz4Cache), "HookLoader"));
                harmony.Patch(loaded, postfix: new HarmonyMethod(typeof(RavenfieldLz4Cache), "ContentReady"));
                Logger.LogInfo("Cache enabled for RFC startup loads: " + store.Root);
            }
            catch (Exception error)
            {
                if (harmony != null)
                    harmony.UnpatchSelf();
                Logger.LogWarning("The native loader will be used: " + error.Message);
            }
        }

        private static IEnumerable<CodeInstruction> HookLoader(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var open = AccessTools.Method(typeof(AssetBundle), "LoadFromFileAsync", new[] { typeof(string) });
            var resolve = AccessTools.PropertyGetter(typeof(AssetBundleCreateRequest), "assetBundle");
            var openCalls = code.Where(ins => ins.Calls(open)).ToArray();
            var resolveCalls = code.Where(ins => ins.Calls(resolve)).ToArray();
            if (openCalls.Length != 1 || resolveCalls.Length != 1)
                throw new InvalidOperationException("Expected one RFC open and one result read.");
            openCalls[0].opcode = OpCodes.Call;
            openCalls[0].operand = AccessTools.Method(typeof(RavenfieldLz4Cache), "OpenPreferred");
            resolveCalls[0].opcode = OpCodes.Call;
            resolveCalls[0].operand = AccessTools.Method(typeof(RavenfieldLz4Cache), "ResolveBundle");
            return code;
        }

        private static AssetBundleCreateRequest OpenPreferred(string source)
        {
            var self = instance;
            string cache = null;
            var watch = Stopwatch.StartNew();
            try
            {
                if (CacheStore.Eligible(source))
                    cache = self.store.Select(source);
            }
            catch (Exception error)
            {
                self.Logger.LogDebug("RFC cache lookup failed: " + error.Message);
            }
            self.sourceSelectionMilliseconds += watch.Elapsed.TotalMilliseconds;
            if (cache != null)
            {
                try
                {
                    var request = AssetBundle.LoadFromFileAsync(cache);
                    if (request != null)
                    {
                        self.requests.Add(request, new CacheRequest { Source = source, Blob = cache });
                        return request;
                    }
                }
                catch (Exception error)
                {
                    self.Logger.LogWarning("Cache open raised " + error.Message + ". Using original " + Path.GetFileName(source));
                }
                self.fallbacks++;
            }
            self.originals++;
            if (self.refreshInMenu && CacheStore.Eligible(source))
                self.refresh.Add(source);
            return AssetBundle.LoadFromFileAsync(source);
        }

        private static AssetBundle ResolveBundle(AssetBundleCreateRequest request)
        {
            var self = instance;
            var bundle = request.assetBundle;
            CacheRequest entry;
            if (!self.requests.TryGetValue(request, out entry))
                return bundle;
            self.requests.Remove(request);
            if (bundle != null && string.Equals(self.store.Select(entry.Source), entry.Blob, StringComparison.OrdinalIgnoreCase))
            {
                self.hits++;
                return bundle;
            }
            self.fallbacks++;
            self.originals++;
            if (bundle == null)
            {
                self.Logger.LogWarning("Bad cache copy. Reopening original " + Path.GetFileName(entry.Source));
                try { self.store.Reject(entry.Source, entry.Blob); }
                catch (Exception error) { self.Logger.LogDebug(error.Message); }
            }
            else
            {
                bundle.Unload(true);
                self.Logger.LogWarning("The source or cache changed during loading. Reopening original " + Path.GetFileName(entry.Source));
            }
            if (self.refreshInMenu)
                self.refresh.Add(entry.Source);
            return AssetBundle.LoadFromFile(entry.Source);
        }

        private static void ContentReady()
        {
            var self = instance;
            self.Logger.LogInfo(string.Format("Cache results: hits={0}, originals={1}, fallbacks={2}, lookup={3:F1} ms.",
                self.hits, self.originals, self.fallbacks, self.sourceSelectionMilliseconds));
            self.hits = self.originals = self.fallbacks = 0;
            self.sourceSelectionMilliseconds = 0;
            if (self.refreshInMenu && self.builder == null && self.refresh.Count > 0)
                self.builder = self.StartCoroutine(self.RefreshInMenu());
        }

        private IEnumerator RefreshInMenu()
        {
            // Let the main menu finish initialising before starting disk or compression work.
            yield return new WaitForSecondsRealtime(6);
            while (refresh.Count > 0)
            {
                var batch = refresh.ToArray();
                refresh.Clear();
                yield return BuildCache(store.Root, batch, true, line => Logger.LogInfo(line));
            }
            builder = null;
        }

        public static IEnumerator BuildCache(string root, IEnumerable<string> paths, bool menuOnly, Action<string> report)
        {
            CacheStore target;
            FileStream lockHandle;
            try
            {
                target = new CacheStore(root, Application.unityVersion);
                lockHandle = target.AcquireBuilder();
            }
            catch (Exception error)
            {
                report("Cache builder is unavailable: " + error.Message);
                yield break;
            }
            int built = 0, skipped = 0, failed = 0;
            using (lockHandle)
            {
                foreach (string source in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    bool unused;
                    while (menuOnly && (GameManager.IsIngame(out unused) || !GameManager.IsInMainMenu()))
                        yield return new WaitForSecondsRealtime(2);
                    var copy = Task.Run(() =>
                        !CacheStore.Eligible(source) || target.Select(source) != null ? null : target.Snapshot(source));
                    while (!copy.IsCompleted)
                        yield return null;
                    if (copy.IsFaulted)
                    {
                        failed++;
                        report("Could not snapshot " + Path.GetFileName(source) + ": " + copy.Exception.GetBaseException().Message);
                        continue;
                    }
                    if (copy.Result == null)
                    {
                        skipped++;
                        continue;
                    }
                    using (var job = copy.Result)
                    {
                        while (menuOnly && (GameManager.IsIngame(out unused) || !GameManager.IsInMainMenu()))
                            yield return new WaitForSecondsRealtime(2);
                        AssetBundleRecompressOperation operation;
                        try
                        {
                            operation = AssetBundle.RecompressAssetBundleAsync(job.Input, job.Output,
                                BuildCompression.LZ4Runtime, 0, UnityEngine.ThreadPriority.Low);
                        }
                        catch (Exception error)
                        {
                            failed++;
                            report("Could not recompress " + Path.GetFileName(source) + ": " + error.Message);
                            continue;
                        }
                        yield return operation;
                        if (!operation.success)
                        {
                            failed++;
                            report("Native recompression skipped " + Path.GetFileName(source) + ": " + operation.humanReadableResult);
                            continue;
                        }
                        try
                        {
                            target.Publish(job);
                            built++;
                            if (built % 25 == 0)
                                report("Cache entries built: " + built);
                        }
                        catch (Exception error)
                        {
                            failed++;
                            report("Could not publish " + Path.GetFileName(source) + ": " + error.Message);
                        }
                    }
                }
            }
            report(string.Format("Cache build complete: built={0}, skipped={1}, failed={2}.", built, skipped, failed));
        }

        public static string SelectForCheck(string root, string source)
        {
            return new CacheStore(root, Application.unityVersion).Select(source);
        }

        private sealed class CacheRequest
        {
            internal string Source, Blob;
        }
    }
}
