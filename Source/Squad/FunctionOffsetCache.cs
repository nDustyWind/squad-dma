using System.Text.Json;
using Offsets;
using squad_dma.Source.Misc;

namespace squad_dma.Source.Squad
{
    /// <summary>
    /// Remembers where native UFunction objects sit inside the game module, so a function is found by reading
    /// one address instead of walking its class's child list over DMA.
    ///
    /// The UFunction objects of C++ functions live inside the game image, so their distance from the module base
    /// is the same in every session of one game build. The offsets are saved per build (PE timestamp and image
    /// size); a game update starts a fresh table. A cached entry is never trusted blindly: the caller checks the
    /// name and owner of what it finds there and falls back to the full search when they do not match.
    /// Blueprint functions are created at runtime outside the image and are not cached.
    /// </summary>
    public static class FunctionOffsetCache
    {
        private const string FilePath = "Configuration/FunctionOffsets.json";
        private const uint DosNtHeaderOffset = 0x3C;   // e_lfanew
        private const uint NtTimeDateStamp = 0x08;     // IMAGE_NT_HEADERS.FileHeader.TimeDateStamp
        private const uint NtSizeOfImage = 0x50;       // IMAGE_NT_HEADERS.OptionalHeader.SizeOfImage

        private sealed class FileModel
        {
            public string Build { get; set; } = "";
            public Dictionary<string, ulong> Offsets { get; set; } = new();
        }

        private static readonly object Gate = new();
        private static FileModel _model = new();
        private static ulong _loadedBase;
        private static ulong _imageSize;

        /// <summary>Address of the cached function, or false when there is no entry for <paramref name="key"/>.</summary>
        public static bool TryGet(string key, out ulong address)
        {
            address = 0;
            lock (Gate)
            {
                if (!EnsureLoaded()) return false;
                if (!_model.Offsets.TryGetValue(key, out ulong rva)) return false;
                address = _loadedBase + rva;
                return true;
            }
        }

        /// <summary>Saves a function found by the full search, if it lies inside the game image.</summary>
        public static void Store(string key, ulong address)
        {
            lock (Gate)
            {
                if (!EnsureLoaded()) return;
                if (address < _loadedBase || address >= _loadedBase + _imageSize) return;

                ulong rva = address - _loadedBase;
                if (_model.Offsets.TryGetValue(key, out ulong existing) && existing == rva) return;

                _model.Offsets[key] = rva;
                Save();
            }
        }

        /// <summary>Removes an entry that turned out to be wrong.</summary>
        public static void Remove(string key)
        {
            lock (Gate)
            {
                if (_model.Offsets.Remove(key)) Save();
            }
        }

        private static bool EnsureLoaded()
        {
            ulong moduleBase = Memory._squadBase;
            if (moduleBase == 0) return false;
            if (_loadedBase == moduleBase) return true;

            try
            {
                ulong nt = moduleBase + Memory.ReadValue<uint>(moduleBase + DosNtHeaderOffset);
                uint stamp = Memory.ReadValue<uint>(nt + NtTimeDateStamp);
                uint size = Memory.ReadValue<uint>(nt + NtSizeOfImage);
                if (stamp == 0 || size == 0) return false;

                string build = $"{stamp:X8}-{size:X}";
                var model = new FileModel();
                try
                {
                    if (File.Exists(FilePath))
                        model = JsonSerializer.Deserialize<FileModel>(File.ReadAllText(FilePath)) ?? new FileModel();
                }
                catch (Exception ex)
                {
                    Logger.Error($"[FunctionOffsetCache] Could not read {FilePath}: {ex.Message}");
                }

                if (model.Build != build)
                {
                    if (model.Offsets.Count > 0) Logger.Info($"[FunctionOffsetCache] New game build {build}, starting a fresh offset table");
                    model = new FileModel { Build = build };
                }

                _model = model;
                Logger.Info($"[FunctionOffsetCache] Build {build}, {model.Offsets.Count} cached function(s)");
                _imageSize = size;
                _loadedBase = moduleBase;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Error($"[FunctionOffsetCache] Could not identify the game build: {ex.Message}");
                return false;
            }
        }

        private static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_model, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Logger.Error($"[FunctionOffsetCache] Could not save {FilePath}: {ex.Message}");
            }
        }
    }
}
