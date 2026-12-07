using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using FrostySdk;
using FrostySdk.Ebx;
using FrostySdk.Interfaces;
using FrostySdk.IO;
using FrostySdk.Managers;
using FrostySdk.Managers.Entries;
using System.Reflection;

namespace FrostyCmd
{
    public class ConsoleLogger : ILogger
    {
        public void Log(string text, params object[] vars)
        {
            Console.WriteLine("[" + DateTime.Now.ToLongTimeString() + "]: " + text, vars);
        }

        public void LogError(string text, params object[] vars)
        {
            Console.Error.WriteLine("[" + DateTime.Now.ToLongTimeString() + "]: ERROR: " + text, vars);
        }

        public void LogWarning(string text, params object[] vars)
        {
            Console.Error.WriteLine("[" + DateTime.Now.ToLongTimeString() + "]: WARNING: " + text, vars);
        }
    }

    class Program
    {
        public delegate void FunctionDelegate(FileSystemManager fs, AssetManager am, string[] args);
        public static readonly ConsoleLogger logger = new ConsoleLogger();

        internal static class Kernel32
        {
            [DllImport("kernel32.dll", EntryPoint = "LoadLibraryEx", SetLastError = true)]
            public static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hReservedNull, uint dwFlags);

            [DllImport("kernel32", EntryPoint = "GetProcAddress", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
            public static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

            [DllImport("kernel32.dll", EntryPoint = "FreeLibrary", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool FreeLibrary(IntPtr hModule);
        }
        internal class LoadLibraryHandle
        {
            IntPtr handle;
            public LoadLibraryHandle(string lib)
            {
                handle = Kernel32.LoadLibraryEx(lib, IntPtr.Zero, 0);
            }
            public static implicit operator IntPtr(LoadLibraryHandle value) { return value.handle; }
            ~LoadLibraryHandle()
            {
                Kernel32.FreeLibrary(handle);
            }
        }
        internal static class Oodle
        {
            public delegate int DecompressFunc(IntPtr srcBuffer, long srcSize, IntPtr dstBuffer, long dstSize, int a5 = 0, int a6 = 0, long a7 = 0, long a8 = 0, long a9 = 0, long a10 = 0, long a11 = 0, long a12 = 0, long a13 = 0, int a14 = 3);
            public static DecompressFunc Decompress;

            public delegate long CompressFunc(int cmpCode, IntPtr srcBuffer, long srcSize, IntPtr cmpBuffer, long cmpSize, long dict = 0, long dictSize = 0);
            public static CompressFunc Compress;

            public delegate long MemorySizeNeededFunc(int a1, long a2);
            public static MemorySizeNeededFunc MemorySizeNeeded;

            internal static LoadLibraryHandle handle;
            internal static void Bind(string basePath)
            {
                string dllPath = basePath + "oo2core_6_win64.dll";

                handle = new LoadLibraryHandle(dllPath);
                if (handle == IntPtr.Zero)
                    return;

                Decompress = Marshal.GetDelegateForFunctionPointer<DecompressFunc>(Kernel32.GetProcAddress(handle, "OodleLZ_Decompress"));
                Compress = Marshal.GetDelegateForFunctionPointer<CompressFunc>(Kernel32.GetProcAddress(handle, "OodleLZ_Compress"));
                MemorySizeNeeded = Marshal.GetDelegateForFunctionPointer<MemorySizeNeededFunc>(Kernel32.GetProcAddress(handle, "OodleLZDecoder_MemorySizeNeeded"));
            }
        }
        internal static class LZ4
        {
            [DllImport("thirdparty/liblz4.so.1.8.0.dll", EntryPoint = "LZ4_decompress_fast")]
            public static extern int Decompress(IntPtr src, IntPtr dst, int outputSize);

            [DllImport("thirdparty/liblz4.so.1.8.0.dll", EntryPoint = "LZ4_compressBound")]
            public static extern int CompressBound(int inputSize);

            [DllImport("thirdparty/liblz4.so.1.8.0.dll", EntryPoint = "LZ4_compress_default")]
            public static extern int Compress(IntPtr src, IntPtr dst, int sourceSize, int maxDestSize);
        }

        internal class BitReader : IDisposable
        {
            public bool EndOfStream => atEnd;

            private Stream stream;
            private byte[] buffer = new byte[4];
            private int value;
            private int shift;
            private bool atEnd;

            public BitReader(Stream inStream)
            {
                stream = inStream;
            }

            ~BitReader()
            {
                Dispose(false);
            }

            public void Dispose()
            {
                Dispose(true);
            }

            public bool GetBit()
            {
                if (shift >= 32)
                {
                    if (stream.Position >= stream.Length)
                    {
                        atEnd = true;
                        return false;
                    }

                    shift = 0;
                    FillBuffer();
                }

                return ((value >> (shift++)) & 1) == 1;
            }

            public void SetPosition(int pos)
            {
                stream.Position = (pos >> 5) * 4;
                shift = pos & 0x1f;

                FillBuffer();
            }

            private void FillBuffer()
            {
                stream.Read(buffer, 0, 4);
                value = BitConverter.ToInt32(buffer, 0);
            }

            private void Dispose(bool disposing = false)
            {
                if (disposing)
                {
                    stream.Dispose();
                    stream = null;

                    GC.SuppressFinalize(this);
                }
            }
        }

        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += CurrentDomain_AssemblyResolve;

            bool exportStrings = args.Length == 5 && args[0].Equals("export-strings", StringComparison.OrdinalIgnoreCase);
            bool exportList = args.Length == 5 && args[0].Equals("export-ebx-list", StringComparison.OrdinalIgnoreCase);
            bool scanStrings = args.Length >= 5 && args[0].Equals("scan-string-usage", StringComparison.OrdinalIgnoreCase);
            bool exportTextures = args.Length == 5 && args[0].Equals("export-textures", StringComparison.OrdinalIgnoreCase);
            bool exportMeshes = args.Length == 5 && args[0].Equals("export-meshes", StringComparison.OrdinalIgnoreCase);
            bool exportRes = args.Length == 5 && args[0].Equals("export-res", StringComparison.OrdinalIgnoreCase);
            bool listBundles = args.Length == 5 && args[0].Equals("list-bundles", StringComparison.OrdinalIgnoreCase);
            if (!scanStrings && (args.Length != 5 || (!args[0].Equals("export-ebx", StringComparison.OrdinalIgnoreCase) && !exportStrings && !exportList && !exportTextures && !exportMeshes && !exportRes && !listBundles)))
            {
                Console.Error.WriteLine(
                    "Usage: FrostyCmd export-ebx <profile> <game-path> <asset-name> <output-file>");
                Console.Error.WriteLine("       FrostyCmd export-ebx-list <profile> <game-path> <assets-file> <output-directory>");
                Console.Error.WriteLine("       FrostyCmd export-textures <profile> <game-path> <assets-file> <output-directory>");
                Console.Error.WriteLine("       FrostyCmd export-meshes <profile> <game-path> <assets-file> <output-directory>");
                Console.Error.WriteLine("       FrostyCmd export-res <profile> <game-path> <name-substrings-file> <output-directory>");
                Console.Error.WriteLine("       FrostyCmd list-bundles <profile> <game-path> <name-substrings-file> <output-tsv>");
                Console.Error.WriteLine(
                    "       FrostyCmd export-strings <profile> <game-path> <language-asset-name> <output-tsv>");
                Console.Error.WriteLine(
                    "       FrostyCmd scan-string-usage <profile> <game-path> <ids-file> <output-tsv> [path-prefix ...]");
                return 2;
            }

            try
            {
                string profile = args[1];
                string gamePath = Path.GetFullPath(args[2]);
                string assetName = args[3].Replace('\\', '/').Trim('/');
                string outputFile = Path.GetFullPath(args[4]);

                ProfilesLibrary.Initialize(Array.Empty<Profile>());
                if (!ProfilesLibrary.HasProfile(profile) || !ProfilesLibrary.Initialize(profile))
                    throw new InvalidDataException("Unknown Frosty profile: " + profile);

                byte[] key = null;
                if (ProfilesLibrary.RequiresKey)
                {
                    string keyPath = ProfilesLibrary.CacheName + ".key";
                    if (!File.Exists(keyPath))
                        throw new FileNotFoundException("Required game key was not found.", keyPath);

                    byte[] keyData = File.ReadAllBytes(keyPath);
                    if (keyData.Length < 0x10)
                        throw new InvalidDataException("The game key must contain at least 16 bytes.");

                    key = new byte[0x10];
                    Array.Copy(keyData, key, key.Length);
                    KeyManager.Instance.AddKey("Key1", key);
                }

                logger.Log("Initializing profile {0}", profile);
                FileSystemManager fileSystem = new FileSystemManager(gamePath);
                foreach (FileSystemSource source in ProfilesLibrary.Sources)
                    fileSystem.AddSource(source.Path, source.SubDirs);
                fileSystem.Initialize(key);

                ResourceManager resourceManager = new ResourceManager(fileSystem);
                resourceManager.SetLogger(logger);
                resourceManager.Initialize();

                TypeLibrary.Initialize();
                AssetManager assetManager = new AssetManager(fileSystem, resourceManager);
                assetManager.SetLogger(logger);
                assetManager.Initialize(true);

                if (exportList)
                {
                    Directory.CreateDirectory(outputFile);
                    string statusFile = Path.Combine(outputFile, "export-status.tsv");
                    using (StreamWriter status = new StreamWriter(statusFile, false))
                    {
                        foreach (string rawName in File.ReadAllLines(assetName))
                        {
                            string name = rawName.Trim().Replace('\\', '/').Trim('/');
                            if (name.Length == 0) continue;
                            try
                            {
                                EbxAssetEntry item = assetManager.GetEbxEntry(name);
                                if (item == null) throw new FileNotFoundException("EBX asset was not found");
                                EbxAsset ebx = assetManager.GetEbx(item);
                                string target = Path.Combine(outputFile, name.Replace('/', Path.DirectorySeparatorChar) + ".xml");
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                using (FileStream stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                                using (EbxXmlWriter writer = new EbxXmlWriter(ebx, stream, assetManager, 2, false))
                                    writer.WriteObjects();
                                status.WriteLine(name + "\tok");
                            }
                            catch (Exception itemError)
                            {
                                status.WriteLine(name + "\terror\t" + itemError.GetType().Name + ": " + itemError.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                            }
                            status.Flush();
                        }
                    }
                    Console.WriteLine(statusFile);
                    return 0;
                }

                if (listBundles)
                {
                    // Bundle membership of every EBX asset whose name contains one of the given substrings (case-insensitive).
                    string[] needles = File.ReadAllLines(assetName).Select(l => l.Trim().Replace('\\', '/').ToLowerInvariant()).Where(l => l.Length > 0).ToArray();
                    Directory.CreateDirectory(Path.GetDirectoryName(outputFile));
                    using (StreamWriter status = new StreamWriter(outputFile, false))
                    {
                        status.WriteLine("ebx	guid	bundles");
                        foreach (EbxAssetEntry e in assetManager.EnumerateEbx())
                        {
                            string lower = e.Name.ToLowerInvariant();
                            if (!needles.Any(n => lower.Contains(n))) continue;
                            string bundles = string.Join(";", e.EnumerateBundles().Select(b => assetManager.GetBundleEntry(b)?.Name ?? ("#" + b)));
                            status.WriteLine(e.Name + "	" + e.Guid + "	" + bundles);
                        }
                    }
                    Console.WriteLine(outputFile);
                    return 0;
                }

                if (exportRes)
                {
                    // Raw dump of every resource whose name contains one of the given substrings (case-insensitive).
                    Directory.CreateDirectory(outputFile);
                    string[] needles = File.ReadAllLines(assetName).Select(l => l.Trim().Replace('\\', '/').ToLowerInvariant()).Where(l => l.Length > 0).ToArray();
                    // A needles file with the line "#list" writes the status rows only (no resource data).
                    bool listOnly = needles.Contains("#list");
                    needles = needles.Where(n => n != "#list").ToArray();
                    string statusFile = Path.Combine(outputFile, "export-status.tsv");
                    using (StreamWriter status = new StreamWriter(statusFile, false))
                    {
                        status.WriteLine("name\tresType\tresRid\tsize\tstatus");
                        foreach (ResAssetEntry resEntry in assetManager.EnumerateRes())
                        {
                            string lower = resEntry.Name.ToLowerInvariant();
                            if (!needles.Any(n => lower.Contains(n))) continue;
                            string line = resEntry.Name + "\t" + resEntry.ResType.ToString("x8") + "\t" + resEntry.ResRid.ToString("x16") + "\t" + resEntry.OriginalSize;
                            if (listOnly) { status.WriteLine(line + "	listed"); continue; }
                            try
                            {
                                string target = Path.Combine(outputFile, resEntry.Name.Replace('/', Path.DirectorySeparatorChar) + "." + resEntry.ResType.ToString("x8"));
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                using (Stream resStream = assetManager.GetRes(resEntry))
                                using (FileStream resOut = new FileStream(target + ".res", FileMode.Create))
                                    resStream.CopyTo(resOut);
                                File.WriteAllBytes(target + ".resmeta", resEntry.ResMeta ?? Array.Empty<byte>());
                                status.WriteLine(line + "\tok");
                            }
                            catch (Exception itemError)
                            {
                                status.WriteLine(line + "\terror " + itemError.Message.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                            }
                            status.Flush();
                        }
                    }
                    Console.WriteLine(statusFile);
                    return 0;
                }

                if (exportMeshes)
                {
                    Directory.CreateDirectory(outputFile);
                    string statusFile = Path.Combine(outputFile, "export-status.tsv");
                    using (StreamWriter status = new StreamWriter(statusFile, false))
                    {
                        status.WriteLine("asset\tstatus\tdetail");
                        foreach (string rawName in File.ReadAllLines(assetName))
                        {
                            string name = rawName.Trim().Replace('\\', '/').Trim('/');
                            if (name.Length == 0) continue;
                            try
                            {
                                EbxAssetEntry item = assetManager.GetEbxEntry(name);
                                if (item == null) throw new FileNotFoundException("EBX asset was not found");
                                EbxAsset ebx = assetManager.GetEbx(item);
                                ulong[] resRids = ebx.RootObject.GetType().GetProperties()
                                    .Where(p => p.PropertyType == typeof(ResourceRef))
                                    .Select(p => (ulong)(ResourceRef)p.GetValue(ebx.RootObject))
                                    .Where(v => v != 0).Distinct().ToArray();
                                if (resRids.Length != 1) throw new InvalidDataException("Expected one ResourceRef field, found " + resRids.Length);
                                ResAssetEntry resEntry = assetManager.GetResEntry(resRids[0]);
                                if (resEntry == null) throw new FileNotFoundException("Mesh resource was not found: " + resRids[0].ToString("x16"));
                                string target = Path.Combine(outputFile, name.Replace('/', Path.DirectorySeparatorChar) + ".obj");
                                Directory.CreateDirectory(Path.GetDirectoryName(target));
                                using (Stream resStream = assetManager.GetRes(resEntry))
                                using (FileStream resOut = new FileStream(Path.ChangeExtension(target, ".res"), FileMode.Create))
                                    resStream.CopyTo(resOut);
                                File.WriteAllBytes(Path.ChangeExtension(target, ".resmeta"), resEntry.ResMeta ?? Array.Empty<byte>());
                                // BF6 MeshSet layout is not confirmed: dump every chunk whose id appears in the resource header.
                                byte[] resBytes = File.ReadAllBytes(Path.ChangeExtension(target, ".res"));
                                for (int at = 0; at + 16 <= resBytes.Length; at += 4)
                                {
                                    byte[] idBytes = new byte[16];
                                    Array.Copy(resBytes, at, idBytes, 0, 16);
                                    Guid id = new Guid(idBytes);
                                    ChunkAssetEntry chunkEntry = id == Guid.Empty ? null : assetManager.GetChunkEntry(id);
                                    if (chunkEntry == null) continue;
                                    using (Stream chunk = assetManager.GetChunk(chunkEntry))
                                    using (FileStream chunkOut = new FileStream(Path.ChangeExtension(target, "") + "chunk@" + at.ToString("x") + ".bin", FileMode.Create))
                                        chunk.CopyTo(chunkOut);
                                }
                                MeshSetPlugin.Resources.MeshSet meshSet = assetManager.GetResAs<MeshSetPlugin.Resources.MeshSet>(resEntry);
                                if (meshSet.Lods.Count == 0) throw new InvalidDataException("MeshSet reader returned no LODs; raw resource written as .res");
                                status.WriteLine(name + "\tok\t" + WriteObj(assetManager, meshSet, target));
                            }
                            catch (Exception itemError)
                            {
                                status.WriteLine(name + "\terror\t" + itemError.ToString().Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                            }
                            status.Flush();
                        }
                    }
                    Console.WriteLine(statusFile);
                    return 0;
                }

                if (exportTextures)
                {
                    Directory.CreateDirectory(outputFile);
                    string statusFile = Path.Combine(outputFile, "export-status.tsv");
                    using (StreamWriter status = new StreamWriter(statusFile, false))
                    {
                        status.WriteLine("asset\tstatus\tdetail");
                        foreach (string rawName in File.ReadAllLines(assetName))
                        {
                            string name = rawName.Trim().Replace('\\', '/').Trim('/');
                            if (name.Length == 0) continue;
                            try
                            {
                                EbxAssetEntry item = assetManager.GetEbxEntry(name);
                                if (item == null) throw new FileNotFoundException("EBX asset was not found");
                                EbxAsset ebx = assetManager.GetEbx(item);
                                // BF6 field names are hashed: take the root object's single non-zero ResourceRef field.
                                ulong[] resRids = ebx.RootObject.GetType().GetProperties()
                                    .Where(p => p.PropertyType == typeof(ResourceRef))
                                    .Select(p => (ulong)(ResourceRef)p.GetValue(ebx.RootObject))
                                    .Where(v => v != 0).Distinct().ToArray();
                                if (resRids.Length != 1) throw new InvalidDataException("Expected one ResourceRef field, found " + resRids.Length);
                                ulong resRid = resRids[0];
                                ResAssetEntry resEntry = assetManager.GetResEntry(resRid);
                                if (resEntry == null) throw new FileNotFoundException("Texture resource was not found: " + resRid.ToString("x16"));
                                string detail = ExportTextureChunk(assetManager, resEntry, Path.Combine(outputFile, name.Replace('/', Path.DirectorySeparatorChar)));
                                status.WriteLine(name + "\tok\t" + detail);
                            }
                            catch (Exception itemError)
                            {
                                status.WriteLine(name + "\terror\t" + itemError.ToString().Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
                            }
                            status.Flush();
                        }
                    }
                    Console.WriteLine(statusFile);
                    return 0;
                }

                if (scanStrings)
                {
                    string[] prefixes = args.Skip(5).Select(p => p.Replace('\\', '/').Trim('/')).ToArray();
                    int hits = ScanStringUsage(assetManager, Path.GetFullPath(args[3]), outputFile, prefixes);
                    logger.Log("Found {0} string id references", hits);
                    Console.WriteLine(outputFile);
                    return 0;
                }

                EbxAssetEntry entry = assetManager.GetEbxEntry(assetName);
                if (entry == null)
                {
                    entry = assetManager.EnumerateEbx()
                        .FirstOrDefault(candidate =>
                            candidate.Name.Equals(assetName, StringComparison.OrdinalIgnoreCase) ||
                            candidate.Filename.Equals(assetName, StringComparison.OrdinalIgnoreCase));
                }
                if (entry == null)
                    throw new FileNotFoundException("EBX asset was not found: " + assetName);

                if (exportStrings)
                {
                    int count = ExportStrings(assetManager, entry, outputFile);
                    logger.Log("Exported {0} strings from {1}", count, entry.Name);
                    Console.WriteLine(outputFile);
                    return 0;
                }

                logger.Log("DIAGNOSTIC: Starting EBX read for {0}", entry.Name);
                EbxAsset asset = assetManager.GetEbx(entry);
                logger.Log("DIAGNOSTIC: Completed EBX read for {0}; starting serialization", entry.Name);

                Directory.CreateDirectory(Path.GetDirectoryName(outputFile));
                using (FileStream stream = new FileStream(outputFile, FileMode.Create, FileAccess.Write, FileShare.None))
                using (EbxXmlWriter writer = new EbxXmlWriter(asset, stream, assetManager, 2, false))
                    writer.WriteObjects();

                logger.Log("DIAGNOSTIC: Completed serialization for {0}", entry.Name);
                Console.WriteLine(outputFile);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }

            //string basePath = args[0];
            //string command = args[1].ToLower();

            //if (command == "profile")
            //{
            //    ProfileCreator profileCreator = new ProfileCreator();
            //    profileCreator.CreateProfiles();
            //    return;
            //}

            //FileInfo baseFile = new FileInfo(basePath);
            //ProfilesLibrary.Initialize(baseFile.Name.Replace(baseFile.Extension, ""));

            //byte[] keyData = null;
            //if (ProfilesLibrary.RequiresKey)
            //{
            //    using (NativeReader reader = new NativeReader(new FileStream(ProfilesLibrary.CacheName + ".key", FileMode.Open, FileAccess.Read)))
            //        keyData = reader.ReadToEnd();

            //    // add primary encryption key
            //    byte[] key = new byte[0x10];
            //    Array.Copy(keyData, key, 0x10);
            //    KeyManager.Instance.AddKey("Key1", key);

            //    if (keyData.Length > 0x10)
            //    {
            //        // add additional encryption keys
            //        key = new byte[0x10];
            //        Array.Copy(keyData, 0x10, key, 0, 0x10);
            //        KeyManager.Instance.AddKey("Key2", key);

            //        key = new byte[0x4000];
            //        Array.Copy(keyData, 0x20, key, 0, 0x4000);
            //        KeyManager.Instance.AddKey("Key3", key);
            //    }
            //}
            //{
            //    FileSystem fs = new FileSystem(baseFile.DirectoryName);
            //    foreach (FileSystemSource source in ProfilesLibrary.Sources)
            //        fs.AddSource(source.Path, source.SubDirs);
            //    fs.Initialize(KeyManager.Instance.GetKey("Key1"));

            //    ResourceManager rm = new ResourceManager(fs);
            //    rm.SetLogger(logger);
            //    rm.Initialize();

            //    AssetManager am = new AssetManager(fs, rm);
            //    am.SetLogger(logger);
            //    am.Initialize(false);
            //}
        }

        // Headless form of LocalizedStringPlugin's usage export for BF6. Field names are hashed in this SDK,
        // so every CString is hashed like a string id and every 32-bit integer is compared with the target ids.
        // Level assets are skipped because reading them can exhaust memory.
        private static int ScanStringUsage(AssetManager assetManager, string idsFile, string outputFile, string[] prefixes)
        {
            HashSet<uint> targets = new HashSet<uint>(File.ReadAllLines(idsFile)
                .Select(line => line.Trim())
                .Where(line => line.Length == 8)
                .Select(line => Convert.ToUInt32(line, 16)));
            List<EbxAssetEntry> entries = assetManager.EnumerateEbx()
                .Where(e => prefixes.Length == 0 || prefixes.Any(p => e.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                .Where(e => e.Name.IndexOf("levels/", StringComparison.OrdinalIgnoreCase) < 0
                         && e.Name.IndexOf("materialgrid", StringComparison.OrdinalIgnoreCase) < 0)
                .ToList();
            logger.Log("Scanning {0} EBX assets for {1} string ids", entries.Count, targets.Count);

            const long memoryLimit = 12L * 1024 * 1024 * 1024;
            int hits = 0, scanned = 0, failed = 0;
            using (StreamWriter writer = new StreamWriter(outputFile, false, new System.Text.UTF8Encoding(false)))
            {
                writer.WriteLine("stringId\tmatch\tasset\tobjectType\tfieldPath\tvalue");
                foreach (EbxAssetEntry entry in entries)
                {
                    scanned++;
                    if (scanned % 500 == 0)
                    {
                        writer.Flush();
                        GC.Collect();
                        long memory = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64;
                        logger.Log("Scanned {0}/{1}, hits {2}, private memory {3} MB", scanned, entries.Count, hits, memory / (1024 * 1024));
                        if (memory > memoryLimit)
                        {
                            logger.LogWarning("Memory limit reached; stopping with partial results");
                            break;
                        }
                    }
                    try
                    {
                        EbxAsset asset = assetManager.GetEbx(entry);
                        foreach (object obj in asset.Objects)
                        {
                            string objectType = obj.GetType().Name;
                            ScanValue(obj, objectType, 0, targets, (id, kind, path, value) =>
                            {
                                writer.WriteLine(id.ToString("X8") + "\t" + kind + "\t" + entry.Name + "\t" + objectType + "\t" + path + "\t" + value);
                                hits++;
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        logger.LogWarning("Skipped {0}: {1}", entry.Name, ex.GetType().Name);
                    }
                }
            }
            logger.Log("Scanned {0} assets, {1} failed", scanned, failed);
            return hits;
        }

        private static void ScanValue(object value, string path, int depth, HashSet<uint> targets, Action<uint, string, string, string> report)
        {
            if (value == null || depth > 8)
                return;

            switch (value)
            {
                case CString cString:
                    string text = cString.ToString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        uint hash = 0xFFFFFFFF;
                        foreach (char c in text)
                            hash = unchecked((uint)(c + 33 * hash));
                        if (targets.Contains(hash))
                            report(hash, "cstring-hash", path, text);
                    }
                    return;
                case uint unsignedValue:
                    if (targets.Contains(unsignedValue))
                        report(unsignedValue, "uint", path, unsignedValue.ToString());
                    return;
                case int signedValue:
                    uint asUnsigned = unchecked((uint)signedValue);
                    if (targets.Contains(asUnsigned))
                        report(asUnsigned, "int", path, signedValue.ToString());
                    return;
                case string _:
                case Guid _:
                case Enum _:
                case PointerRef _:
                case ResourceRef _:
                case FileRef _:
                case TypeRef _:
                case BoxedValueRef _:
                    return;
            }

            Type type = value.GetType();
            if (type.IsPrimitive)
                return;
            if (value is System.Collections.IList list)
            {
                for (int n = 0; n < list.Count; n++)
                    ScanValue(list[n], path + "[" + n + "]", depth + 1, targets, report);
                return;
            }
            if (type.Namespace != "FrostySdk.Ebx")
                return;

            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0)
                    continue;
                object child;
                try { child = property.GetValue(value); }
                catch { continue; }
                ScanValue(child, path + "." + property.Name, depth + 1, targets, report);
            }
        }

        // Decodes a localized text asset the same way as FsLocalizationPlugin.AddResource.
        // BF6 field names are hashed, so the two chunk GUIDs are found by type and the
        // string chunk is identified by its 0x00039000 magic.
        // BF6 texture resource (version 12). The SDK's Texture.Read misses a 4-byte field before the chunk id
        // for this profile, so read the header here: type 0x08, format 0x0C (RenderFormat value; the enum is
        // obfuscated), flags 0x14, width/height/depth/slices 0x16-0x1D, mips 0x1E, first mip 0x1F, chunk id 0x28,
        // 15 mip sizes 0x38, chunk size 0x74. Writes <base>.bin (chunk data) and <base>.json (header fields).
        private static string ExportTextureChunk(AssetManager assetManager, ResAssetEntry resEntry, string basePath)
        {
            uint version = resEntry.ResMeta != null && resEntry.ResMeta.Length >= 4 ? BitConverter.ToUInt32(resEntry.ResMeta, 0) : 0;
            byte[] header;
            using (Stream resStream = assetManager.GetRes(resEntry))
            using (MemoryStream copy = new MemoryStream())
            {
                resStream.CopyTo(copy);
                header = copy.ToArray();
            }
            if (version != 12 || header.Length < 0x78)
                throw new InvalidDataException("Unexpected texture header: version " + version + ", " + header.Length + " bytes");

            byte[] guidBytes = new byte[16];
            Array.Copy(header, 0x28, guidBytes, 0, 16);
            Guid chunkId = new Guid(guidBytes);
            byte mips = header[0x1E];
            uint[] mipSizes = Enumerable.Range(0, mips).Select(i => BitConverter.ToUInt32(header, 0x38 + i * 4)).ToArray();
            uint chunkSize = BitConverter.ToUInt32(header, 0x74);
            if (mips < 1 || mips > 15 || mipSizes.Aggregate(0L, (sum, size) => sum + size) != chunkSize)
                throw new InvalidDataException("Mip sizes do not add up to chunk size " + chunkSize);

            ChunkAssetEntry chunkEntry = assetManager.GetChunkEntry(chunkId);
            if (chunkEntry == null)
                throw new FileNotFoundException("Texture chunk was not found: " + chunkId);
            byte[] data;
            using (Stream chunk = assetManager.GetChunk(chunkEntry))
            using (MemoryStream copy = new MemoryStream())
            {
                chunk.CopyTo(copy);
                data = copy.ToArray();
            }
            if (data.Length < chunkSize)
                throw new InvalidDataException("Chunk holds " + data.Length + " bytes, header says " + chunkSize);

            Directory.CreateDirectory(Path.GetDirectoryName(basePath));
            File.WriteAllBytes(basePath + ".bin", data);
            string json = "{\"type\": " + BitConverter.ToUInt32(header, 0x08) + ", \"format\": " + BitConverter.ToInt32(header, 0x0C)
                + ", \"flags\": " + BitConverter.ToUInt16(header, 0x14) + ", \"width\": " + BitConverter.ToUInt16(header, 0x16)
                + ", \"height\": " + BitConverter.ToUInt16(header, 0x18) + ", \"depth\": " + BitConverter.ToUInt16(header, 0x1A)
                + ", \"slices\": " + BitConverter.ToUInt16(header, 0x1C) + ", \"mips\": " + mips + ", \"firstMip\": " + header[0x1F]
                + ", \"chunkId\": \"" + chunkId + "\", \"mipSizes\": [" + string.Join(", ", mipSizes) + "], \"chunkSize\": " + chunkSize
                + ", \"dataBytes\": " + data.Length + "}";
            File.WriteAllText(basePath + ".json", json + Environment.NewLine);
            return json;
        }

        // Positions and triangles of the first LOD's renderable sections as OBJ (one object per section),
        // following the editor's FBX exporter layout: streams follow each other from VertexOffset, indices
        // start at VertexBufferSize. Returns a one-line summary.
        private static string WriteObj(AssetManager assetManager, MeshSetPlugin.Resources.MeshSet meshSet, string target)
        {
            MeshSetPlugin.Resources.MeshSetLod lod = meshSet.Lods[0];
            byte[] data;
            using (Stream chunk = lod.ChunkId != Guid.Empty ? assetManager.GetChunk(assetManager.GetChunkEntry(lod.ChunkId)) : new MemoryStream(lod.InlineData))
            using (MemoryStream copy = new MemoryStream())
            {
                chunk.CopyTo(copy);
                data = copy.ToArray();
            }
            int indexSize = lod.IndexUnitSize / 8;
            List<string> summary = new List<string>();
            int baseIndex = 1;
            using (StreamWriter obj = new StreamWriter(target, false))
            {
                obj.WriteLine("# " + meshSet.Name + " lod " + lod.Name + " lods=" + meshSet.Lods.Count + " chunkBytes=" + data.Length);
                foreach (MeshSetPlugin.Resources.MeshSetSection section in lod.Sections)
                {
                    if (!lod.IsSectionRenderable(section) || section.PrimitiveCount == 0) continue;
                    GeometryDeclarationDesc decl = section.GeometryDeclDesc[0];
                    long streamBase = section.VertexOffset;
                    long posStart = -1; int posStride = 0; VertexElementFormat posFormat = VertexElementFormat.None; int posOffset = 0;
                    for (int j = 0; j < decl.Streams.Length; j++)
                    {
                        int stride = decl.Streams[j].VertexStride;
                        if (stride == 0) continue;
                        foreach (GeometryDeclarationDesc.Element elem in decl.Elements)
                        {
                            if (elem.StreamIndex == j && elem.Usage == VertexElementUsage.Pos && posStart < 0)
                            {
                                posStart = streamBase; posStride = stride; posFormat = elem.Format; posOffset = elem.Offset;
                            }
                        }
                        streamBase += (long)stride * section.VertexCount;
                    }
                    if (posStart < 0) throw new InvalidDataException("Section " + section.Name + " has no position element");

                    obj.WriteLine("o " + section.Name);
                    for (int i = 0; i < section.VertexCount; i++)
                    {
                        long at = posStart + (long)i * posStride + posOffset;
                        float x, y, z;
                        if (posFormat == VertexElementFormat.Float3 || posFormat == VertexElementFormat.Float4)
                        {
                            x = BitConverter.ToSingle(data, (int)at); y = BitConverter.ToSingle(data, (int)at + 4); z = BitConverter.ToSingle(data, (int)at + 8);
                        }
                        else if (posFormat == VertexElementFormat.Half3 || posFormat == VertexElementFormat.Half4)
                        {
                            x = Half(data, at); y = Half(data, at + 2); z = Half(data, at + 4);
                        }
                        else throw new InvalidDataException("Unsupported position format " + posFormat);
                        obj.WriteLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "v {0} {1} {2}", x, y, z));
                    }
                    long indexAt = lod.VertexBufferSize + (long)section.StartIndex * indexSize;
                    for (int i = 0; i < section.PrimitiveCount; i++)
                    {
                        long[] tri = new long[3];
                        for (int k = 0; k < 3; k++, indexAt += indexSize)
                        {
                            tri[k] = indexSize == 2 ? BitConverter.ToUInt16(data, (int)indexAt) : BitConverter.ToUInt32(data, (int)indexAt);
                            if (tri[k] >= section.VertexCount) throw new InvalidDataException("Index " + tri[k] + " out of range in section " + section.Name);
                        }
                        obj.WriteLine("f " + (tri[0] + baseIndex) + " " + (tri[1] + baseIndex) + " " + (tri[2] + baseIndex));
                    }
                    baseIndex += (int)section.VertexCount;
                    summary.Add(section.Name + ":" + section.VertexCount + "v/" + section.PrimitiveCount + "t/" + posFormat);
                }
            }
            return string.Join(" ", summary);
        }

        private static float Half(byte[] data, long at)
        {
            int h = BitConverter.ToUInt16(data, (int)at);
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1f, mant = h & 0x3ff;
            float value = exp == 0 ? mant / 1024f * (float)Math.Pow(2, -14)
                : exp == 31 ? float.NaN
                : (1 + mant / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign == 1 ? -value : value;
        }

        private static int ExportStrings(AssetManager assetManager, EbxAssetEntry entry, string outputFile)
        {
            object root = assetManager.GetEbx(entry).RootObject;
            List<byte[]> chunks = new List<byte[]>();
            foreach (PropertyInfo property in root.GetType().GetProperties())
            {
                if (property.PropertyType != typeof(Guid))
                    continue;
                ChunkAssetEntry chunkEntry = assetManager.GetChunkEntry((Guid)property.GetValue(root));
                if (chunkEntry == null)
                    continue;
                using (Stream stream = assetManager.GetChunk(chunkEntry))
                using (MemoryStream memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    chunks.Add(memory.ToArray());
                }
            }

            byte[] binary = chunks.FirstOrDefault(c => c.Length >= 4 && BitConverter.ToUInt32(c, 0) == 0x00039000);
            byte[] histogram = chunks.FirstOrDefault(c => c != binary);
            if (binary == null || histogram == null)
                throw new InvalidDataException("Localized text chunks were not found for " + entry.Name + " (" + chunks.Count + " chunks)");

            List<ushort> values = new List<ushort>();
            using (NativeReader reader = new NativeReader(new MemoryStream(histogram)))
            {
                reader.ReadUInt();
                long size = reader.ReadUInt();
                reader.ReadUInt();
                for (int i = 0; i < (size / 2); i++)
                    values.Add(reader.ReadUShort());
            }

            int count = 0;
            using (NativeReader reader = new NativeReader(new MemoryStream(binary)))
            using (StreamWriter writer = new StreamWriter(outputFile, false, new System.Text.UTF8Encoding(false)))
            {
                reader.ReadUInt();
                reader.ReadUInt();
                reader.ReadUInt();
                uint dataOffset = reader.ReadUInt();
                uint stringsOffset = reader.ReadUInt();

                reader.Position = dataOffset + 8;
                List<uint> ids = new List<uint>();
                List<uint> offsets = new List<uint>();
                while (reader.Position != stringsOffset + 8)
                {
                    ids.Add(reader.ReadUInt());
                    offsets.Add(reader.ReadUInt());
                }

                for (int i = 0; i < ids.Count; i++)
                {
                    reader.Position = stringsOffset + offsets[i] + 8;
                    string str = reader.ReadNullTerminatedString();
                    System.Text.StringBuilder text = new System.Text.StringBuilder();
                    for (int j = 0; j < str.Length; j++)
                    {
                        byte b = (byte)str[j];
                        if (b < 0x80)
                            text.Append((char)b);
                        else
                        {
                            ushort tmp = values[b];
                            if (tmp >= 0x80)
                                text.Append((char)tmp);
                            else if (j + 1 < str.Length)
                            {
                                b = (byte)str[++j];
                                if (b >= 0x80)
                                    text.Append((char)values[(b - 0x80) + (tmp << 7)]);
                            }
                        }
                    }
                    string escaped = text.ToString().Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n");
                    writer.WriteLine(ids[i].ToString("X8") + "\t" + escaped);
                    count++;
                }
            }
            return count;
        }

        private static System.Reflection.Assembly CurrentDomain_AssemblyResolve(object sender, ResolveEventArgs args)
        {
            string dllname = args.Name.Contains(",") ? args.Name.Substring(0, args.Name.IndexOf(',')) : args.Name;
            if (dllname.Equals("EbxClasses"))
            {
                FileInfo fi = new FileInfo(Assembly.GetExecutingAssembly().FullName);
                return Assembly.LoadFile(fi.DirectoryName + "/Profiles/" + ProfilesLibrary.SDKFilename + ".dll");
            }
            return null;
        }
    }
}
