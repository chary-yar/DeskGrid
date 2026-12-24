using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DeskGrid
{
    public static class Storage
    {
        public static readonly string DataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskGrid");
        public static string LinksDir { get { return Path.Combine(DataRoot, "Links"); } }
        public static string ConfigPath { get { return Path.Combine(DataRoot, "config.json"); } }

        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = 10 * 1024 * 1024 };

        public static void EnsureDirectories()
        {
            Directory.CreateDirectory(DataRoot);
            Directory.CreateDirectory(LinksDir);
        }

        public static AppConfig LoadConfig()
        {
            EnsureDirectories();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    AppConfig cfg = Serializer.Deserialize<AppConfig>(json);
                    if (cfg != null && cfg.Fences != null)
                    {
                        NormalizeConfig(cfg);
                        return cfg;
                    }
                }
            }
            catch
            {
                try
                {
                    string backup = ConfigPath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    File.Copy(ConfigPath, backup, true);
                }
                catch { }
            }
            return null;
        }

        public static void SaveConfig(AppConfig config)
        {
            EnsureDirectories();
            string tmp = ConfigPath + ".tmp";
            string json = Serializer.Serialize(config);
            File.WriteAllText(tmp, json, System.Text.Encoding.UTF8);
            if (File.Exists(ConfigPath))
            {
                File.Copy(tmp, ConfigPath, true);
                File.Delete(tmp);
            }
            else
            {
                File.Move(tmp, ConfigPath);
            }
        }

        public static ItemConfig ImportPath(string sourcePath)
        {
            if (string.IsNullOrWhiteSpace(sourcePath)) return null;
            if (!File.Exists(sourcePath) && !Directory.Exists(sourcePath)) return null;

            string ext = Path.GetExtension(sourcePath);
            string id = Guid.NewGuid().ToString("N");
            string launchPath;

            if (ext.Equals(".lnk", System.StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".url", System.StringComparison.OrdinalIgnoreCase))
            {
                launchPath = Path.Combine(LinksDir, id + ext.ToLowerInvariant());
                File.Copy(sourcePath, launchPath, true);
            }
            else
            {
                launchPath = Path.Combine(LinksDir, id + ".lnk");
                CreateShortcutFile(launchPath, sourcePath);
            }

            bool isDir = Directory.Exists(sourcePath);
            string name = isDir ? Path.GetFileName(sourcePath.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(sourcePath);
            if (string.IsNullOrEmpty(name)) name = sourcePath;

            ItemConfig item = new ItemConfig();
            item.Id = id;
            item.DisplayName = name;
            item.LaunchPath = launchPath;
            item.OriginalPath = sourcePath;
            return item;
        }

        public static void CreateShortcutFile(string lnkPath, string targetPath)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new Exception("无法访问系统快捷方式组件 WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
            Type scType = sc.GetType();
            scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { targetPath });
            string workDir = Directory.Exists(targetPath) ? targetPath : Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(workDir))
                scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, sc, new object[] { workDir });
            scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, sc, null);
            Marshal.ReleaseComObject(sc);
            Marshal.ReleaseComObject(shell);
        }

        public static string ResolveShortcutTarget(string lnkPath)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return null;
                object shell = Activator.CreateInstance(shellType);
                object sc = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                object val = sc.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, sc, null);
                Marshal.ReleaseComObject(sc);
                Marshal.ReleaseComObject(shell);
                return val as string;
            }
            catch { return null; }
        }

        // 快捷方式目标解析缓存：lnk 文件内容很少变化，按最后写入时间失效，避免每次重建都走 COM
        private class TargetCacheEntry
        {
            public DateTime Stamp;
            public string Target;
        }
        private static readonly Dictionary<string, TargetCacheEntry> TargetCache =
            new Dictionary<string, TargetCacheEntry>(StringComparer.OrdinalIgnoreCase);

        public static string ResolveShortcutTargetCached(string lnkPath)
        {
            try
            {
                DateTime stamp = File.GetLastWriteTimeUtc(lnkPath);
                TargetCacheEntry entry;
                if (TargetCache.TryGetValue(lnkPath, out entry) && entry.Stamp == stamp)
                    return entry.Target;
                string target = ResolveShortcutTarget(lnkPath);
                TargetCache[lnkPath] = new TargetCacheEntry { Stamp = stamp, Target = target };
                return target;
            }
            catch
            {
                return ResolveShortcutTarget(lnkPath);
            }
        }

        public static bool IsItemValid(ItemConfig item, out string reason)
        {
            reason = null;
            if (item == null || string.IsNullOrEmpty(item.LaunchPath))
            {
                reason = "快捷方式记录缺失";
                return false;
            }
            string launch = item.LaunchPath;
            if (!File.Exists(launch) && !Directory.Exists(launch))
            {
                reason = "快捷方式文件丢失";
                return false;
            }
            string ext = Path.GetExtension(launch);
            if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase)) return true;
            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string target = ResolveShortcutTargetCached(launch);
                if (string.IsNullOrEmpty(target)) return true; // UWP / 特殊外壳快捷方式无法直接校验，按有效处理
                if (File.Exists(target) || Directory.Exists(target)) return true;
                reason = "找不到目标：" + target;
                return false;
            }
            return true;
        }

        /// <summary>清理 Links 目录中不再被任何分区引用的快捷方式副本（仅删除本软件自己复制的文件）。</summary>
        public static int PurgeOrphanLinks(AppConfig cfg)
        {
            int removed = 0;
            try
            {
                if (!Directory.Exists(LinksDir)) return 0;
                HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (cfg != null && cfg.Fences != null)
                {
                    foreach (FenceConfig f in cfg.Fences)
                    {
                        if (f == null || f.Items == null) continue;
                        foreach (ItemConfig it in f.Items)
                            if (it != null && !string.IsNullOrEmpty(it.LaunchPath))
                                used.Add(Path.GetFullPath(it.LaunchPath));
                    }
                }
                foreach (string file in Directory.GetFiles(LinksDir))
                {
                    if (used.Contains(Path.GetFullPath(file))) continue;
                    try { File.Delete(file); removed++; } catch { }
                }
            }
            catch { }
            return removed;
        }

        public static string CreateDesktopShortcut(ItemConfig item, out string error)
        {
            error = null;
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (!Directory.Exists(desktop)) { error = "桌面目录不存在"; return null; }
                string original = item.OriginalPath;

                // 原文件本身就是快捷方式且还在 → 直接复制一份
                if (!string.IsNullOrEmpty(original) && File.Exists(original) &&
                    (original.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                     original.EndsWith(".url", StringComparison.OrdinalIgnoreCase)))
                {
                    string ext = Path.GetExtension(original);
                    string safe = SanitizeFileName(item.DisplayName);
                    string dest = UniquePath(Path.Combine(desktop, safe + ext));
                    File.Copy(original, dest, false);
                    return dest;
                }

                string target = null;
                if (!string.IsNullOrEmpty(original) && (File.Exists(original) || Directory.Exists(original)) &&
                    !original.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    target = original;
                }
                if (string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(item.LaunchPath) &&
                    File.Exists(item.LaunchPath) && item.LaunchPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    string resolved = ResolveShortcutTarget(item.LaunchPath);
                    if (!string.IsNullOrEmpty(resolved) && (File.Exists(resolved) || Directory.Exists(resolved)))
                        target = resolved;
                }
                if (string.IsNullOrEmpty(target))
                {
                    error = "原目标已不存在，无法重建快捷方式。";
                    return null;
                }

                string name = SanitizeFileName(item.DisplayName);
                string destLnk = UniquePath(Path.Combine(desktop, name + ".lnk"));
                CreateShortcutFile(destLnk, target);
                return destLnk;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, name + " (" + DateTime.Now.Ticks + ")" + ext);
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "快捷方式";
            string result = name;
            foreach (char c in Path.GetInvalidFileNameChars()) result = result.Replace(c, '_');
            result = result.Trim().TrimEnd('.');
            return string.IsNullOrEmpty(result) ? "快捷方式" : result;
        }

        public static void RemoveManagedFile(ItemConfig item)
        {
            try
            {
                if (item == null || string.IsNullOrEmpty(item.LaunchPath)) return;
                string full = Path.GetFullPath(item.LaunchPath);
                string linksRoot = Path.GetFullPath(LinksDir);
                if (full.StartsWith(linksRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                    File.Delete(full);
            }
            catch { }
        }

        public static void NormalizeConfig(AppConfig cfg)
        {
            if (cfg == null) return;
            if (cfg.Fences == null) cfg.Fences = new List<FenceConfig>();
            if (cfg.Layouts == null) cfg.Layouts = new List<LayoutPreset>();
            if (cfg.ThemeMode < 0 || cfg.ThemeMode > 2) cfg.ThemeMode = 0;
            if (cfg.OpacityPercent <= 0) cfg.OpacityPercent = 85;
            if (cfg.OpacityPercent < 45) cfg.OpacityPercent = 45;
            if (cfg.OpacityPercent > 100) cfg.OpacityPercent = 100;
            if (cfg.GlassLevel < 0 || cfg.GlassLevel > 2) cfg.GlassLevel = 1;
            if (!string.IsNullOrWhiteSpace(cfg.ActiveLayout))
            {
                cfg.ActiveLayout = cfg.ActiveLayout.Trim();
                bool found = cfg.Layouts.Any(delegate(LayoutPreset p) { return p != null && string.Equals(p.Name, cfg.ActiveLayout, StringComparison.OrdinalIgnoreCase); });
                if (!found) cfg.ActiveLayout = null;
            }
            else cfg.ActiveLayout = null;

            foreach (FenceConfig f in cfg.Fences)
            {
                if (f == null) continue;
                if (string.IsNullOrEmpty(f.Id)) f.Id = Guid.NewGuid().ToString("N");
                if (f.Items == null) f.Items = new List<ItemConfig>();
                if (f.Width < 230) f.Width = 230;
                if (f.Height < 160) f.Height = 160;
                f.IconSize = FenceConfig.NormalizeIconSize(f.IconSize);
                if (f.ColorIndex < 0 || f.ColorIndex >= 6) f.ColorIndex = 0;
                if (f.CollapseEdge < 0 || f.CollapseEdge > 3) f.CollapseEdge = 0;
            }

            List<LayoutPreset> cleanLayouts = new List<LayoutPreset>();
            foreach (LayoutPreset p in cfg.Layouts)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Name)) continue;
                if (p.Fences == null) p.Fences = new List<FenceLayout>();
                p.Fences.RemoveAll(delegate(FenceLayout fl) { return fl == null || string.IsNullOrEmpty(fl.Id); });
                bool duplicated = cleanLayouts.Any(delegate(LayoutPreset x) { return string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase); });
                if (!duplicated) cleanLayouts.Add(p);
            }
            cfg.Layouts = cleanLayouts;
        }

        // ---------------- 配置导出 / 导入（zip：config.json + Links/） ----------------

        public static bool ExportBundle(string zipPath, AppConfig config, out string error, string sourceDataRoot = null)
        {
            error = null;
            string tmpZip = zipPath + ".tmp";
            try
            {
                if (string.IsNullOrWhiteSpace(zipPath)) { error = "导出路径为空"; return false; }
                if (config == null) { error = "没有可导出的配置"; return false; }
                string root = string.IsNullOrEmpty(sourceDataRoot) ? DataRoot : sourceDataRoot;
                string linksDir = Path.Combine(root, "Links");
                string dir = Path.GetDirectoryName(Path.GetFullPath(zipPath));
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(tmpZip)) File.Delete(tmpZip);

                HashSet<string> linkFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (config.Fences != null)
                {
                    foreach (FenceConfig f in config.Fences)
                    {
                        if (f == null || f.Items == null) continue;
                        foreach (ItemConfig it in f.Items)
                        {
                            if (it == null || string.IsNullOrEmpty(it.LaunchPath)) continue;
                            string fileName = Path.GetFileName(it.LaunchPath);
                            if (string.IsNullOrEmpty(fileName)) continue;
                            if (File.Exists(Path.Combine(linksDir, fileName))) linkFiles.Add(fileName);
                        }
                    }
                }

                using (FileStream fs = new FileStream(tmpZip, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    string json = Serializer.Serialize(config);
                    ZipArchiveEntry cfgEntry = zip.CreateEntry("config.json", CompressionLevel.Optimal);
                    using (Stream s = cfgEntry.Open())
                    using (StreamWriter sw = new StreamWriter(s, new UTF8Encoding(false)))
                    {
                        sw.Write(json);
                    }

                    foreach (string fileName in linkFiles)
                    {
                        ZipArchiveEntry e = zip.CreateEntry("Links/" + fileName, CompressionLevel.Optimal);
                        using (Stream src = File.OpenRead(Path.Combine(linksDir, fileName)))
                        using (Stream dst = e.Open())
                        {
                            src.CopyTo(dst);
                        }
                    }
                }

                if (File.Exists(zipPath)) File.Delete(zipPath);
                File.Move(tmpZip, zipPath);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                try { if (File.Exists(tmpZip)) File.Delete(tmpZip); } catch { }
                return false;
            }
        }

        public static bool ImportBundle(string zipPath, out AppConfig config, out string error, string targetDataRoot = null)
        {
            config = null;
            error = null;
            string staging = Path.Combine(Path.GetTempPath(), "DeskGridImport_" + Guid.NewGuid().ToString("N"));
            try
            {
                if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath)) { error = "找不到要导入的配置文件"; return false; }
                string root = string.IsNullOrEmpty(targetDataRoot) ? DataRoot : targetDataRoot;
                string linksDir = Path.Combine(root, "Links");
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(linksDir);
                string stagingLinks = Path.Combine(staging, "Links");
                Directory.CreateDirectory(stagingLinks);

                AppConfig cfg = null;
                using (FileStream fs = File.OpenRead(zipPath))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    ZipArchiveEntry cfgEntry = zip.GetEntry("config.json");
                    if (cfgEntry == null) { error = "这不是桌面格子导出的配置文件（压缩包内缺少 config.json）"; return false; }
                    string json;
                    using (Stream s = cfgEntry.Open())
                    using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    {
                        json = sr.ReadToEnd();
                    }
                    try { cfg = Serializer.Deserialize<AppConfig>(json); }
                    catch { error = "配置文件内容损坏，无法解析"; return false; }
                    if (cfg == null || cfg.Fences == null) { error = "配置文件内容无效"; return false; }

                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string full = (e.FullName ?? "").Replace('\\', '/');
                        if (!full.StartsWith("Links/", StringComparison.OrdinalIgnoreCase)) continue;
                        string fileName = Path.GetFileName(full);
                        if (string.IsNullOrEmpty(fileName)) continue;
                        string dest = Path.Combine(stagingLinks, fileName);
                        using (Stream src = e.Open())
                        using (FileStream dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            src.CopyTo(dst);
                        }
                    }
                }

                HashSet<string> stagedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in Directory.GetFiles(stagingLinks))
                {
                    string name = Path.GetFileName(file);
                    string dest = Path.Combine(linksDir, name);
                    try
                    {
                        File.Copy(file, dest, true);
                        stagedNames.Add(name);
                    }
                    catch { }
                }

                NormalizeConfig(cfg);
                foreach (FenceConfig f in cfg.Fences)
                {
                    if (f.Items == null) continue;
                    foreach (ItemConfig it in f.Items)
                    {
                        if (it == null || string.IsNullOrEmpty(it.LaunchPath)) continue;
                        string fileName = Path.GetFileName(it.LaunchPath);
                        if (!string.IsNullOrEmpty(fileName) && stagedNames.Contains(fileName))
                            it.LaunchPath = Path.Combine(linksDir, fileName);
                    }
                }
                config = cfg;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            }
        }

        public static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key == null) return false;
                    object val = key.GetValue("DeskGrid");
                    if (val == null) return false;
                    string expected = "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"";
                    return string.Equals(val.ToString().Trim('"'), expected.Trim('"'), StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static void SetStartupEnabled(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
            {
                if (key == null) return;
                if (enabled)
                    key.SetValue("DeskGrid", "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                else if (key.GetValue("DeskGrid") != null)
                    key.DeleteValue("DeskGrid", false);
            }
        }
    }
}
