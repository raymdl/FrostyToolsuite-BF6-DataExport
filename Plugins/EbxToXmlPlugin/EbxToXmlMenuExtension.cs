using Frosty.Controls;
using Frosty.Core;
using Frosty.Core.Windows;
using FrostySdk.IO;
using FrostySdk.Managers;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Windows.Media;
using FrostySdk.Managers.Entries;
using EbxToXmlPlugin.Windows;

namespace EbxToXmlPlugin
{
    public class EbxToXmlMenuExtension : MenuExtension
    {
        private const int ExportTimeoutMs = 30000;
        private const int AbortWaitMs = 5000;

        internal static ImageSource imageSource = new ImageSourceConverter().ConvertFromString("pack://application:,,,/EbxToXmlPlugin;component/Images/EbxToXml.png") as ImageSource;

        public override string TopLevelMenuName => "Tools";
        public override string SubLevelMenuName => null;

        public override string MenuItemName => "Export EBX to XML";
        public override ImageSource Icon => imageSource;

        public override RelayCommand MenuItemClicked => new RelayCommand((o) =>
        {
            EbxToXmlWindow win = new EbxToXmlWindow();
            if (win.ShowDialog() == false)
                return;

            bool exportAsYaml = win.exportAsYamlCheckBox.IsChecked ?? false;
            ExportMode exportMode = win.SelectedExportMode;
            HashSet<string> selectedFolders = win.GetSelectedFolders();
            HashSet<string> excludedFolderNames = win.GetExcludedFolderNames();
            HashSet<string> excludedPaths = win.GetExcludedPaths();
            int tabSize = Config.Get<int>("ExportTabSize", 2);

            FolderBrowserDialog fbd = new FolderBrowserDialog();
            if (fbd.ShowDialog() != DialogResult.OK)
                return;

            string outDir = fbd.SelectedPath;
            int exportedCount = 0;
            int skippedExistingCount = 0;
            int failedCount = 0;
            int timeoutCount = 0;

            FrostyTaskWindow.Show("Exporting EBX", "", (task) =>
            {
                uint totalCount = App.AssetManager.GetEbxCount();
                uint idx = 0;

                foreach (EbxAssetEntry entry in App.AssetManager.EnumerateEbx())
                {
                    task.Update(entry.Name, (idx++ / (double)totalCount) * 100.0d);

                    string entryPath = NormalizePath(entry.Path);
                    bool matchesSelectedFolder = MatchesSelectedFolder(entryPath, selectedFolders);
                    bool matchesExclusionRule = MatchesExclusionRule(entryPath, excludedFolderNames, excludedPaths);

                    bool shouldExport;
                    switch (exportMode)
                    {
                        case ExportMode.All:
                            shouldExport = !matchesExclusionRule;
                            break;
                        case ExportMode.SelectedOnly:
                            shouldExport = matchesSelectedFolder && !matchesExclusionRule;
                            break;
                        case ExportMode.ExcludeSelected:
                            shouldExport = !matchesSelectedFolder && !matchesExclusionRule;
                            break;
                        default:
                            shouldExport = false;
                            break;
                    }

                    if (!shouldExport)
                        continue;

                    string fullPath = Path.Combine(outDir, entryPath.Replace('/', Path.DirectorySeparatorChar));
                    string extension = exportAsYaml ? ".yaml" : ".xml";
                    string filename = string.Concat((entry.Filename + extension).Split(Path.GetInvalidFileNameChars()));
                    string finalPath = Path.Combine(fullPath, filename);
                    string tempPath = finalPath + ".tmp";

                    if (File.Exists(finalPath))
                    {
                        skippedExistingCount++;
                        continue;
                    }

                    try
                    {
                        Directory.CreateDirectory(fullPath);
                        TryDeleteTempFile(tempPath);

                        Exception threadException = null;
                        bool completed = false;
                        FileStream fileStream = null;
                        EbxXmlWriter xmlWriter = null;
                        EbxYamlWriter yamlWriter = null;

                        Thread workerThread = new Thread(() =>
                        {
                            try
                            {
                                App.Logger.Log("DIAGNOSTIC: Starting EBX read for {0}", entry.Filename);
                                EbxAsset asset = App.AssetManager.GetEbx(entry);
                                App.Logger.Log("DIAGNOSTIC: Completed EBX read for {0}; starting serialization", entry.Filename);
                                fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);

                                if (exportAsYaml)
                                {
                                    yamlWriter = new EbxYamlWriter(asset, fileStream, App.AssetManager, tabSize, false);
                                    yamlWriter.WriteObjects();
                                    yamlWriter.Dispose();
                                    yamlWriter = null;
                                }
                                else
                                {
                                    xmlWriter = new EbxXmlWriter(asset, fileStream, App.AssetManager, tabSize, false);
                                    xmlWriter.WriteObjects();
                                    xmlWriter.Dispose();
                                    xmlWriter = null;
                                }

                                App.Logger.Log("DIAGNOSTIC: Completed serialization for {0}", entry.Filename);

                                fileStream.Dispose();
                                fileStream = null;
                                asset = null;
                                completed = true;
                            }
                            catch (ThreadAbortException)
                            {
                                // The main thread records the timeout. The finally block below
                                // closes the writer/stream so the temporary file can be removed.
                            }
                            catch (Exception ex)
                            {
                                threadException = ex;
                            }
                            finally
                            {
                                try { xmlWriter?.Dispose(); } catch { }
                                try { yamlWriter?.Dispose(); } catch { }
                                try { fileStream?.Dispose(); } catch { }
                            }
                        }) { IsBackground = true };

                        workerThread.Start();

                        if (!workerThread.Join(ExportTimeoutMs))
                        {
                            timeoutCount++;
                            App.Logger.Log("TIMEOUT: Aborting export after {0}ms for {1}", ExportTimeoutMs, entry.Filename);
                            workerThread.Abort();

                            if (!workerThread.Join(AbortWaitMs))
                            {
                                App.Logger.Log("WARNING: Export thread did not abort cleanly for {0}; temporary file may remain", entry.Filename);
                            }

                            TryDeleteTempFile(tempPath);
                            continue;
                        }

                        if (threadException != null)
                        {
                            failedCount++;
                            App.Logger.Log("Error processing {0}:{1}{2}", entry.Filename, Environment.NewLine, threadException.ToString());
                            TryDeleteTempFile(tempPath);
                            continue;
                        }

                        if (!completed)
                        {
                            failedCount++;
                            App.Logger.Log("Failed to export {0}: worker exited without completing", entry.Filename);
                            TryDeleteTempFile(tempPath);
                            continue;
                        }

                        // Only a fully serialized temporary file is promoted to the final output.
                        File.Move(tempPath, finalPath);
                        exportedCount++;
                    }
                    catch (Exception ex)
                    {
                        failedCount++;
                        App.Logger.Log("Failed to export {0}:{1}{2}", entry.Filename, Environment.NewLine, ex.ToString());
                        TryDeleteTempFile(tempPath);
                    }
                    finally
                    {
                        if (idx % 100 == 0)
                        {
                            GC.Collect();
                            GC.WaitForPendingFinalizers();
                        }
                    }
                }
            });

            string summary = string.Format(
                "EBX export complete.\n\nExported: {0}\nSkipped existing: {1}\nFailed: {2}\nTimed out: {3}\n\nOutput: {4}",
                exportedCount,
                skippedExistingCount,
                failedCount,
                timeoutCount,
                outDir);

            FrostyMessageBox.Show(summary, "Frosty Editor");
        });

        private static string NormalizePath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').Trim('/');
        }

        private static bool MatchesSelectedFolder(string entryPath, HashSet<string> selectedFolders)
        {
            foreach (string selectedFolderRaw in selectedFolders)
            {
                string selectedFolder = NormalizePath(selectedFolderRaw);
                if (string.IsNullOrEmpty(selectedFolder))
                    continue;

                if (entryPath.Equals(selectedFolder, StringComparison.OrdinalIgnoreCase) ||
                    entryPath.StartsWith(selectedFolder + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }


        private static bool MatchesExclusionRule(
            string entryPath,
            HashSet<string> excludedFolderNames,
            HashSet<string> excludedPaths)
        {
            // Full-path rules exclude that exact folder and everything below it.
            foreach (string excludedPathRaw in excludedPaths)
            {
                string excludedPath = NormalizePath(excludedPathRaw);
                if (string.IsNullOrEmpty(excludedPath))
                    continue;

                if (entryPath.Equals(excludedPath, StringComparison.OrdinalIgnoreCase) ||
                    entryPath.StartsWith(excludedPath + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // A single folder-name rule (for example Art, Skins, or _Textures)
            // excludes that folder name anywhere in the path. This avoids having
            // to select hundreds of per-weapon cosmetic subfolders individually.
            string[] pathSegments = entryPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string segment in pathSegments)
            {
                if (excludedFolderNames.Contains(segment))
                    return true;
            }

            return false;
        }

        private static void TryDeleteTempFile(string tempPath)
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex)
            {
                App.Logger.Log("WARNING: Could not remove temporary export file {0}: {1}", tempPath, ex.Message);
            }
        }
    }


    /// <summary>
    /// Writes a metadata-only inventory of every EBX entry known to Frosty.
    /// This does not call AssetManager.GetEbx() or serialize any asset contents,
    /// so it is much faster and safer than a full XML export.
    /// </summary>
    public class EbxManifestMenuExtension : MenuExtension
    {
        public override string TopLevelMenuName => "Tools";
        public override string SubLevelMenuName => null;
        public override string MenuItemName => "Export EBX Manifest";
        public override ImageSource Icon => EbxToXmlMenuExtension.imageSource;

        public override RelayCommand MenuItemClicked => new RelayCommand((o) =>
        {
            FolderBrowserDialog fbd = new FolderBrowserDialog();
            if (fbd.ShowDialog() != DialogResult.OK)
                return;

            string outDir = fbd.SelectedPath;
            List<Tuple<string, string, string>> rows = new List<Tuple<string, string, string>>();
            HashSet<string> seenAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            FrostyTaskWindow.Show("Exporting EBX manifest", "", (task) =>
            {
                uint totalCount = App.AssetManager.GetEbxCount();
                uint idx = 0;

                foreach (EbxAssetEntry entry in App.AssetManager.EnumerateEbx())
                {
                    task.Update(entry.Name, (idx++ / (double)totalCount) * 100.0d);

                    string directory = NormalizeManifestPath(entry.Path);
                    string filename = entry.Filename ?? string.Empty;
                    string fullPath = string.IsNullOrEmpty(directory)
                        ? filename
                        : directory + "/" + filename;

                    // The AssetManager should already expose unique EBX entries, but
                    // dedupe by normalized full path so the manifest stays convenient
                    // for scripts and diffs if duplicate metadata ever appears.
                    if (seenAssets.Add(fullPath))
                        rows.Add(Tuple.Create(directory, filename, fullPath));

                    if (!string.IsNullOrEmpty(directory))
                    {
                        string[] parts = directory.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                        string current = string.Empty;

                        for (int i = 0; i < parts.Length; i++)
                        {
                            current = i == 0 ? parts[i] : current + "/" + parts[i];
                            directories.Add(current);
                        }
                    }
                }
            });

            rows.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item3, b.Item3));

            List<string> manifestLines = new List<string>(rows.Count);
            List<string> csvLines = new List<string>(rows.Count + 1)
            {
                "Directory,Filename,FullPath"
            };

            foreach (Tuple<string, string, string> row in rows)
            {
                manifestLines.Add(row.Item3);
                csvLines.Add(
                    EscapeCsv(row.Item1) + "," +
                    EscapeCsv(row.Item2) + "," +
                    EscapeCsv(row.Item3));
            }

            List<string> directoryLines = new List<string>(directories);
            directoryLines.Sort(StringComparer.OrdinalIgnoreCase);

            string manifestPath = Path.Combine(outDir, "ebx_manifest.txt");
            string csvPath = Path.Combine(outDir, "ebx_manifest.csv");
            string directoriesPath = Path.Combine(outDir, "ebx_directories.txt");

            try
            {
                // Metadata-only output: write directly. No temporary promotion is needed.
                File.WriteAllLines(manifestPath, manifestLines);
                File.WriteAllLines(csvPath, csvLines);
                File.WriteAllLines(directoriesPath, directoryLines);

                string summary = string.Format(
                    "EBX manifest export complete.\n\nAssets: {0}\nDirectories: {1}\n\nCreated:\n{2}\n{3}\n{4}",
                    rows.Count,
                    directoryLines.Count,
                    manifestPath,
                    csvPath,
                    directoriesPath);

                FrostyMessageBox.Show(summary, "Frosty Editor");
            }
            catch (Exception ex)
            {
                App.Logger.Log("EBX manifest export failed: {0}", ex);
                FrostyMessageBox.Show(
                    "Unable to create EBX manifest:\n\n" + ex.Message,
                    "Frosty Editor");
            }
        });

        private static string NormalizeManifestPath(string path)
        {
            return (path ?? string.Empty).Replace('\\', '/').Trim('/');
        }

        private static string EscapeCsv(string value)
        {
            string safe = value ?? string.Empty;
            if (safe.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
                return safe;

            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }
    }
}
