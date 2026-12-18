using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RavenfieldLz4
{
    internal sealed class CacheStore
    {
        private readonly string root;
        private readonly string version;

        internal CacheStore(string directory, string unityVersion)
        {
            root = Path.GetFullPath(directory);
            version = "RavenfieldLZ4.1|" + unityVersion;
            if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The cache directory is a reparse point.");
        }

        internal string Root { get { return root; } }

        internal static bool Eligible(string path)
        {
            return Path.IsPathRooted(path) && string.Equals(Path.GetExtension(path), ".rfc", StringComparison.OrdinalIgnoreCase);
        }

        internal string Select(string source)
        {
            try
            {
                var entry = ReadEntry(Key(source));
                if (entry == null || entry.SourceStamp != Fingerprint(source))
                    return null;
                var blob = Path.Combine(root, entry.Blob);
                return entry.BlobStamp == Fingerprint(blob) ? blob : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (Win32Exception) { return null; }
        }

        internal FileStream AcquireBuilder()
        {
            Directory.CreateDirectory(root);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The cache directory is a reparse point.");
            return File.Open(Path.Combine(root, "builder.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        internal BuildFile Snapshot(string source)
        {
            var key = Key(source);
            string pending = Path.Combine(root, key + "." + Guid.NewGuid().ToString("N"));
            var job = new BuildFile {
                Source = source, Key = key, Input = pending + ".source-tmp", Output = pending + ".lz4-tmp"
            };
            try
            {
                using (var input = OpenRead(source))
                {
                    job.SourceStamp = Fingerprint(input);
                    var prefix = new byte[8];
                    if (input.Read(prefix, 0, prefix.Length) != prefix.Length ||
                        Encoding.ASCII.GetString(prefix) != "UnityFS\0")
                        return null;
                    input.Position = 0;
                    using (var sha = SHA256.Create())
                    using (var output = File.Open(job.Input, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var hashing = new CryptoStream(output, sha, CryptoStreamMode.Write))
                    {
                        input.CopyTo(hashing, 256 * 1024);
                        hashing.FlushFinalBlock();
                        job.Digest = Hex(sha.Hash);
                    }
                    if (Fingerprint(input) != job.SourceStamp || Fingerprint(source) != job.SourceStamp)
                        throw new IOException("Source changed while it was being copied.");
                }
                return job;
            }
            catch
            {
                job.Dispose();
                throw;
            }
        }

        internal void Publish(BuildFile job)
        {
            if (Fingerprint(job.Source) != job.SourceStamp)
                throw new IOException("Source changed during compression.");
            var old = ReadEntry(job.Key);
            string name = job.Key + "." + Guid.NewGuid().ToString("N") + ".rfc";
            string blob = Path.Combine(root, name);
            string indexTemp = Path.Combine(root, name + ".entry-tmp");
            try
            {
                File.Move(job.Output, blob);
                var newEntry = new[] { version, job.SourceStamp, job.Digest, name, Fingerprint(blob) };
                File.WriteAllLines(indexTemp, newEntry, new UTF8Encoding(false));
                if (Fingerprint(job.Source) != job.SourceStamp)
                    throw new IOException("Source changed before cache publication.");
                if (!MoveFileEx(indexTemp, EntryPath(job.Key), 1 | 8))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            catch
            {
                DeleteCacheFile(blob);
                throw;
            }
            finally
            {
                DeleteCacheFile(indexTemp);
            }
            if (old != null)
                DeleteCacheFile(Path.Combine(root, old.Blob));
        }

        internal void Reject(string source, string blob)
        {
            var key = Key(source);
            var current = ReadEntry(key);
            if (current != null && string.Equals(Path.Combine(root, current.Blob), blob, StringComparison.OrdinalIgnoreCase))
                DeleteCacheFile(blob);
        }

        private Entry ReadEntry(string key)
        {
            var index = EntryPath(key);
            if (!File.Exists(index))
                return null;
            var info = new FileInfo(index);
            if (info.Length > 1024 || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            var lines = File.ReadAllLines(index);
            if (lines.Length != 5 || lines[0] != version || !IsHex(lines[2], 64))
                return null;
            string name = lines[3];
            if (!IsBlobName(key + ".", name) && !IsBlobName(key + "." + lines[2] + ".", name))
                return null;
            return new Entry { SourceStamp = lines[1], Blob = name, BlobStamp = lines[4] };
        }

        private static bool IsBlobName(string prefix, string name)
        {
            return name.StartsWith(prefix, StringComparison.Ordinal) && name.Length == prefix.Length + 36 &&
                name.EndsWith(".rfc", StringComparison.Ordinal) && IsHex(name.Substring(prefix.Length, 32), 32);
        }

        private string EntryPath(string key)
        {
            return Path.Combine(root, key + ".entry");
        }

        private static string Key(string source)
        {
            using (var sha = SHA256.Create())
                return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(source).ToUpperInvariant())));
        }

        private static string Hex(byte[] data)
        {
            return BitConverter.ToString(data).Replace("-", "").ToLowerInvariant();
        }

        private static bool IsHex(string value, int length)
        {
            if (value.Length != length)
                return false;
            foreach (char digit in value)
                if ((digit < '0' || digit > '9') && (digit < 'a' || digit > 'f'))
                    return false;
            return true;
        }

        private static FileStream OpenRead(string path)
        {
            return File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        private static string Fingerprint(string path)
        {
            using (var stream = OpenRead(path))
                return Fingerprint(stream);
        }

        private static string Fingerprint(FileStream stream)
        {
            HandleInfo info;
            BasicInfo basic;
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out info) ||
                !GetFileInformationByHandleEx(stream.SafeFileHandle, 0, out basic, (uint)Marshal.SizeOf(typeof(BasicInfo))))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return string.Format(CultureInfo.InvariantCulture, "{0:x8}/{1:x8}{2:x8}/{3:x16}/{4:x16}/{5:x16}",
                info.VolumeSerial, info.FileIndexHigh, info.FileIndexLow, stream.Length, basic.LastWrite, basic.Change);
        }

        private static void DeleteCacheFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private sealed class Entry
        {
            internal string SourceStamp, Blob, BlobStamp;
        }

        internal sealed class BuildFile : IDisposable
        {
            internal string Source, Key, Input, Output, SourceStamp, Digest;

            public void Dispose()
            {
                DeleteCacheFile(Input);
                DeleteCacheFile(Output);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HandleInfo
        {
            internal uint Attributes, CreatedLow, CreatedHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
                VolumeSerial, SizeHigh, SizeLow, Links, FileIndexHigh, FileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo
        {
            internal long Created, LastAccess, LastWrite, Change;
            internal uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out BasicInfo info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string source, string dest, int flags);
    }
}
