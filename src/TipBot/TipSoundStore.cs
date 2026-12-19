using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TipBot
{
    public sealed class TipSoundInfo
    {
        public string Version { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Format { get; set; }
        public long Size { get; set; }
    }

    public sealed class TipSoundFile
    {
        public byte[] Content { get; set; }
        public string ContentType { get; set; }
    }

    public sealed class TipSoundStore
    {
        private const int MaximumBodyBytes = 16 * 1024 * 1024;
        private readonly object _sync = new object();
        private readonly string _dataRoot;
        private readonly string _fallbackPath;
        private readonly string _pointerPath;
        private TipSoundInfo _current;

        public TipSoundStore(string contentRoot)
        {
            if (string.IsNullOrWhiteSpace(contentRoot)) throw new ArgumentException("Content root is required.", "contentRoot");
            string fullRoot = Path.GetFullPath(contentRoot);
            _dataRoot = Path.Combine(fullRoot, "data", "tip-sound");
            _fallbackPath = Path.Combine(fullRoot, "assets", "Ui_coins.mp3");
            _pointerPath = Path.Combine(_dataRoot, "current.txt");
            _current = LoadCurrent() ?? FallbackInfo();
        }

        public TipSoundInfo Current
        {
            get { lock (_sync) return Clone(_current); }
        }

        public TipSoundInfo Save(string requestId, string format, string name, byte[] body)
        {
            Guid parsedRequestId;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId))
                throw new ArgumentException("RequestId must be a canonical UUID.", "requestId");
            string version = parsedRequestId.ToString("D");
            string canonicalFormat = CanonicalFormat(format);
            string displayName = ValidateName(name);
            ValidateBody(canonicalFormat, body);

            lock (_sync)
            {
                if (string.Equals(_current.Version, version, StringComparison.Ordinal)) return Clone(_current);
                string generationPath = Path.Combine(_dataRoot, version);
                if (Directory.Exists(generationPath)) throw new ArgumentException("RequestId has already been used.", "requestId");
                string previousVersion = _current.Version;
                string stagingPath = Path.Combine(_dataRoot, ".staging-" + Guid.NewGuid().ToString("N"));
                var info = new TipSoundInfo
                {
                    Version = version,
                    Name = displayName,
                    Url = "/assets/tip-sound?v=" + version,
                    Format = canonicalFormat,
                    Size = body.LongLength
                };
                try
                {
                    Directory.CreateDirectory(stagingPath);
                    File.WriteAllBytes(Path.Combine(stagingPath, "sound." + canonicalFormat), body);
                    WriteMetadata(Path.Combine(stagingPath, "sound.json"), info);
                    Directory.Move(stagingPath, generationPath);
                    PublishPointer(version);
                    _current = info;
                }
                finally
                {
                    if (Directory.Exists(stagingPath)) BestEffortDelete(stagingPath);
                }
                if (previousVersion != null) BestEffortDelete(Path.Combine(_dataRoot, previousVersion));
                return Clone(_current);
            }
        }

        public TipSoundInfo Reset(string requestId)
        {
            Guid parsedRequestId;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId))
                throw new ArgumentException("RequestId must be a canonical UUID.", "requestId");
            lock (_sync)
            {
                string previousVersion = _current.Version;
                if (File.Exists(_pointerPath)) File.Delete(_pointerPath);
                _current = FallbackInfo();
                if (previousVersion != null) BestEffortDelete(Path.Combine(_dataRoot, previousVersion));
                return Clone(_current);
            }
        }

        public TipSoundFile ReadCurrent()
        {
            lock (_sync)
            {
                string path = _current.Version == null
                    ? _fallbackPath
                    : Path.Combine(Path.Combine(_dataRoot, _current.Version), "sound." + _current.Format);
                return new TipSoundFile { Content = File.ReadAllBytes(path), ContentType = ContentType(_current.Format) };
            }
        }

        private TipSoundInfo LoadCurrent()
        {
            try
            {
                if (!File.Exists(_pointerPath)) return null;
                string version = File.ReadAllText(_pointerPath, Encoding.UTF8).Trim();
                Guid parsed;
                if (!Guid.TryParseExact(version, "D", out parsed) || version != parsed.ToString("D")) return null;
                string generationPath = Path.Combine(_dataRoot, version);
                var serializer = new DataContractJsonSerializer(typeof(SoundMetadata));
                SoundMetadata metadata;
                using (var stream = new FileStream(Path.Combine(generationPath, "sound.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                    metadata = serializer.ReadObject(stream) as SoundMetadata;
                if (metadata == null || metadata.Version != version) return null;
                string format = CanonicalFormat(metadata.Format);
                string path = Path.Combine(generationPath, "sound." + format);
                var file = new FileInfo(path);
                if (!file.Exists || file.Length != metadata.Size || file.Length <= 0) return null;
                return new TipSoundInfo
                {
                    Version = version,
                    Name = ValidateName(metadata.Name),
                    Url = "/assets/tip-sound?v=" + version,
                    Format = format,
                    Size = metadata.Size
                };
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                || ex is SerializationException || ex is ArgumentException)
            {
                return null;
            }
        }

        private void PublishPointer(string version)
        {
            Directory.CreateDirectory(_dataRoot);
            string temporaryPath = Path.Combine(_dataRoot, ".current-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporaryPath, version, new UTF8Encoding(false));
                if (File.Exists(_pointerPath)) File.Replace(temporaryPath, _pointerPath, null);
                else File.Move(temporaryPath, _pointerPath);
            }
            finally
            {
                if (File.Exists(temporaryPath)) BestEffortDelete(temporaryPath);
            }
        }

        private static void WriteMetadata(string path, TipSoundInfo info)
        {
            var metadata = new SoundMetadata
            {
                Version = info.Version,
                Name = info.Name,
                Format = info.Format,
                Size = info.Size
            };
            var serializer = new DataContractJsonSerializer(typeof(SoundMetadata));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                serializer.WriteObject(stream, metadata);
        }

        private TipSoundInfo FallbackInfo()
        {
            long size = 0;
            try { size = new FileInfo(_fallbackPath).Length; }
            catch (Exception) { }
            return new TipSoundInfo { Version = null, Name = "Ui_coins.mp3", Url = "/assets/Ui_coins.mp3", Format = "mp3", Size = size };
        }

        private static string CanonicalFormat(string format)
        {
            if (format == null) throw new ArgumentNullException("format");
            string value = format.Trim().ToLowerInvariant();
            if (value != "mp3" && value != "wav" && value != "ogg")
                throw new ArgumentException("Sound format must be mp3, wav, or ogg.", "format");
            return value;
        }

        private static string ValidateName(string name)
        {
            string value = string.IsNullOrWhiteSpace(name) ? "tip-sound" : Path.GetFileName(name.Trim());
            if (value.Length > 120) value = value.Substring(0, 120);
            foreach (char c in value) if (char.IsControl(c)) throw new ArgumentException("Sound name contains a control character.", "name");
            return value;
        }

        private static void ValidateBody(string format, byte[] body)
        {
            if (body == null) throw new ArgumentNullException("body");
            if (body.Length <= 0 || body.Length > MaximumBodyBytes)
                throw new ArgumentOutOfRangeException("body", "Sound body must be nonempty and not exceed 16 MiB.");
            bool valid;
            if (format == "mp3")
                valid = body.Length >= 3 && ((body[0] == (byte)'I' && body[1] == (byte)'D' && body[2] == (byte)'3')
                    || (body[0] == 0xff && (body[1] & 0xe0) == 0xe0));
            else if (format == "wav")
                valid = body.Length >= 12 && body[0] == (byte)'R' && body[1] == (byte)'I' && body[2] == (byte)'F' && body[3] == (byte)'F'
                    && body[8] == (byte)'W' && body[9] == (byte)'A' && body[10] == (byte)'V' && body[11] == (byte)'E';
            else
                valid = body.Length >= 4 && body[0] == (byte)'O' && body[1] == (byte)'g' && body[2] == (byte)'g' && body[3] == (byte)'S';
            if (!valid) throw new ArgumentException("Sound signature does not match its format.", "body");
        }

        private static string ContentType(string format)
        {
            if (format == "wav") return "audio/wav";
            if (format == "ogg") return "audio/ogg";
            return "audio/mpeg";
        }

        private static TipSoundInfo Clone(TipSoundInfo info)
        {
            return new TipSoundInfo { Version = info.Version, Name = info.Name, Url = info.Url, Format = info.Format, Size = info.Size };
        }

        private static void BestEffortDelete(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
                else if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        [DataContract]
        private sealed class SoundMetadata
        {
            [DataMember(Name = "version")] public string Version { get; set; }
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "format")] public string Format { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
        }
    }
}
