using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Lively.Common.Helpers.Storage
{
    /// <summary>
    /// Files a web wallpaper can keep between runs (opt-in, "--storage &lt;name&gt;" in LivelyInfo.json).
    /// WebView2's own storage (localStorage, IndexedDB) lives in a temporary profile unless the disk cache setting is on,
    /// so it is lost whenever the wallpaper restarts; this is not.
    /// <para>
    /// Layout: %LocalAppData%\Lively Wallpaper\WallpaperStorage\&lt;name&gt;\&lt;store&gt;\&lt;readable key&gt;~&lt;hash&gt;.json,
    /// each file <c>{ "key": ..., "saved": ..., "value": ... }</c>. Entries in the store named "preload" are handed to
    /// the page before its scripts run.
    /// </para>
    /// </summary>
    public sealed class WallpaperStorage
    {
        public const string PreloadStore = "preload";
        private const int MaxValueChars = 4 * 1024 * 1024;
        private const int MaxPreloadChars = 1024 * 1024;
        private readonly object fileLock = new object();

        public string Name { get; }
        public string RootDir { get; }

        public WallpaperStorage(string name)
            : this(name, Path.Combine(Constants.CommonPaths.AppDataDir, "WallpaperStorage")) { }

        public WallpaperStorage(string name, string baseDir)
        {
            Name = SafeName(name) ?? throw new ArgumentException("Invalid storage name.", nameof(name));
            RootDir = Path.Combine(baseDir, Name);
        }

        /// <summary>Returns the stored value as JSON, or null when there is none.</summary>
        public string Get(string store, string key)
        {
            var path = PathOf(store, key);
            lock (fileLock)
            {
                if (!File.Exists(path))
                    return null;
                var entry = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                // Two keys can share a file name only if their hashes collide; never return the wrong one.
                if ((string)entry["key"] != key)
                    return null;
                return entry["value"]?.ToString(Formatting.None);
            }
        }

        /// <summary>Stores a JSON value (validated) under the key.</summary>
        public void Put(string store, string key, string json)
        {
            if (json is null || json.Length > MaxValueChars)
                throw new ArgumentException("Value missing or too large.");
            var entry = new JObject
            {
                ["key"] = key,
                ["saved"] = DateTime.UtcNow.ToString("o"),
                ["value"] = JToken.Parse(json),
            };
            var path = PathOf(store, key);
            lock (fileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                // Write next to the file, then swap, so a crash never leaves a half-written entry.
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, entry.ToString(Formatting.Indented), new UTF8Encoding(false));
                if (File.Exists(path))
                    File.Replace(tmp, path, null);
                else
                    File.Move(tmp, path);
            }
        }

        public void Delete(string store, string key)
        {
            var path = PathOf(store, key);
            lock (fileLock)
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
        }

        /// <summary>All entries of the preload store as one JSON object (key -> value), "{}" when empty or too large.</summary>
        public string ReadPreload()
        {
            var result = new JObject();
            var dir = Path.Combine(RootDir, PreloadStore);
            lock (fileLock)
            {
                if (!Directory.Exists(dir))
                    return "{}";
                long total = 0;
                foreach (var file in Directory.GetFiles(dir, "*.json"))
                {
                    try
                    {
                        var text = File.ReadAllText(file, Encoding.UTF8);
                        total += text.Length;
                        if (total > MaxPreloadChars)
                            break;
                        var entry = JObject.Parse(text);
                        var key = (string)entry["key"];
                        if (key != null && entry["value"] != null)
                            result[key] = entry["value"];
                    }
                    catch
                    {
                        // A damaged entry is skipped, the rest still loads.
                    }
                }
            }
            return result.ToString(Formatting.None);
        }

        private string PathOf(string store, string key)
        {
            var safeStore = SafeName(store) ?? throw new ArgumentException("Invalid store name.", nameof(store));
            if (string.IsNullOrEmpty(key) || key.Length > 1024)
                throw new ArgumentException("Invalid key.", nameof(key));
            return Path.Combine(RootDir, safeStore, ReadableName(key) + "~" + Hash(key) + ".json");
        }

        // Store and storage names: lower case letters, digits, '-', '_' and '.', not starting with '.'.
        private static string SafeName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var s = new string(name.Trim().ToLowerInvariant().Where(c => c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c is '-' or '_' or '.').ToArray());
            s = s.TrimStart('.');
            return s.Length is > 0 and <= 64 ? s : null;
        }

        // File name part a person can read ("Artist - Title"); uniqueness comes from the hash.
        private static string ReadableName(string key)
        {
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var sb = new StringBuilder();
            foreach (var c in key.Replace("|", " - "))
            {
                sb.Append(invalid.Contains(c) || c == '~' ? '_' : c);
                if (sb.Length >= 80)
                    break;
            }
            return sb.ToString().Trim().TrimEnd('.');
        }

        private static string Hash(string key)
        {
            using var sha = SHA256.Create();
            var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
            return string.Concat(bytes.Take(6).Select(b => b.ToString("x2")));
        }
    }
}
