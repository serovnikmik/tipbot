using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace TipBot
{
    public sealed class StreamerAvatarInfo
    {
        public string Version { get; set; }
        public string Url { get; set; }
        public string OriginalUrl { get; set; }
        public int OriginalWidth { get; set; }
        public int OriginalHeight { get; set; }
        public int CropX { get; set; }
        public int CropY { get; set; }
        public int CropWidth { get; set; }
        public int CropHeight { get; set; }
    }

    public sealed class StreamerAvatarFile
    {
        public byte[] Content { get; set; }
        public string ContentType { get; set; }
    }

    public sealed class StreamerAvatarStore
    {
        private const int OutputWidth = 412;
        private const int OutputHeight = 234;
        private const int MaximumBodyBytes = 16 * 1024 * 1024;
        private const int MaximumDimension = 6000;
        private const long MaximumPixels = 20L * 1000L * 1000L;
        private const double AspectTolerance = 0.01d;
        private const int ExifOrientationId = 0x0112;

        private readonly object _sync = new object();
        private readonly string _dataRoot;
        private readonly string _fallbackPath;
        private readonly string _pointerPath;
        private StreamerAvatarInfo _current;

        public StreamerAvatarStore(string contentRoot)
        {
            if (contentRoot == null) throw new ArgumentNullException("contentRoot");
            if (string.IsNullOrWhiteSpace(contentRoot))
                throw new ArgumentException("Content root is required.", "contentRoot");

            string fullRoot = Path.GetFullPath(contentRoot);
            _dataRoot = Path.Combine(fullRoot, "data", "streamer-avatar");
            _fallbackPath = Path.Combine(fullRoot, "assets", "rakiyana_avatar_icon.png");
            _pointerPath = Path.Combine(_dataRoot, "current.txt");
            _current = LoadCurrent() ?? FallbackInfo();
        }

        public StreamerAvatarInfo Current
        {
            get { lock (_sync) return Clone(_current); }
        }

        public StreamerAvatarInfo Save(string requestId, string contentType, byte[] body,
            int x, int y, int width, int height)
        {
            Guid parsedRequestId;
            if (!Guid.TryParseExact(requestId, "D", out parsedRequestId))
                throw new ArgumentException("RequestId must be a canonical UUID.", "requestId");
            string version = parsedRequestId.ToString("D");

            lock (_sync)
            {
                if (string.Equals(_current.Version, version, StringComparison.Ordinal))
                    return Clone(_current);

                string generationPath = Path.Combine(_dataRoot, version);
                if (Directory.Exists(generationPath))
                    throw new ArgumentException("RequestId has already been used.", "requestId");

                if (body == null)
                {
                    if (_current.Version == null)
                        throw new ArgumentException("There is no uploaded avatar to recrop.", "body");
                }
                else
                {
                    ValidateBody(contentType, body);
                }

                return SaveLocked(version, body, x, y, width, height, generationPath);
            }
        }

        public StreamerAvatarFile ReadCurrent(bool original)
        {
            lock (_sync)
            {
                string path = _current.Version == null
                    ? _fallbackPath
                    : Path.Combine(Path.Combine(_dataRoot, _current.Version),
                        original ? "original.png" : "cropped.png");
                return new StreamerAvatarFile
                {
                    Content = File.ReadAllBytes(path),
                    ContentType = "image/png"
                };
            }
        }

        private StreamerAvatarInfo SaveLocked(string version, byte[] body, int x, int y,
            int width, int height, string generationPath)
        {
            string previousVersion = _current.Version;
            string previousOriginal = previousVersion == null
                ? null
                : Path.Combine(Path.Combine(_dataRoot, previousVersion), "original.png");

            using (Bitmap normalized = body == null
                ? ReadStoredOriginal(previousOriginal, _current)
                : DecodeAndNormalize(body))
            {
                ValidateCrop(x, y, width, height, normalized.Width, normalized.Height);
                var info = CustomInfo(version, normalized.Width, normalized.Height, x, y, width, height);
                string stagingPath = Path.Combine(_dataRoot, ".staging-" + Guid.NewGuid().ToString("N"));

                try
                {
                    Directory.CreateDirectory(stagingPath);
                    string stagedOriginal = Path.Combine(stagingPath, "original.png");
                    if (body == null) File.Copy(previousOriginal, stagedOriginal, false);
                    else normalized.Save(stagedOriginal, ImageFormat.Png);

                    using (Bitmap cropped = RenderCrop(normalized, x, y, width, height))
                        cropped.Save(Path.Combine(stagingPath, "cropped.png"), ImageFormat.Png);
                    WriteMetadata(Path.Combine(stagingPath, "crop.json"), info);

                    Directory.Move(stagingPath, generationPath);
                    PublishPointer(version);
                    _current = info;
                }
                finally
                {
                    if (Directory.Exists(stagingPath)) BestEffortDelete(stagingPath);
                }
            }

            if (previousVersion != null && previousVersion != version)
                BestEffortDelete(Path.Combine(_dataRoot, previousVersion));
            return Clone(_current);
        }

        private static void ValidateBody(string contentType, byte[] body)
        {
            if (body.Length > MaximumBodyBytes)
                throw new ArgumentOutOfRangeException("body", "Image body must not exceed 16 MiB.");

            bool png = string.Equals(contentType, "image/png", StringComparison.Ordinal);
            bool jpeg = string.Equals(contentType, "image/jpeg", StringComparison.Ordinal);
            if (!png && !jpeg)
                throw new ArgumentException("ContentType must be exactly image/png or image/jpeg.", "contentType");

            bool validSignature = png
                ? body.Length >= 8 && body[0] == 0x89 && body[1] == 0x50 && body[2] == 0x4e
                    && body[3] == 0x47 && body[4] == 0x0d && body[5] == 0x0a && body[6] == 0x1a
                    && body[7] == 0x0a
                : body.Length >= 3 && body[0] == 0xff && body[1] == 0xd8 && body[2] == 0xff;
            if (!validSignature)
                throw new ArgumentException("Image signature does not match ContentType.", "body");
        }

        private static Bitmap DecodeAndNormalize(byte[] body)
        {
            try
            {
                using (var stream = new MemoryStream(body, false))
                using (Image image = Image.FromStream(stream, true, true))
                {
                    ValidateDimensions(image.Width, image.Height);
                    int orientation = ReadOrientation(image);
                    if (orientation >= 2 && orientation <= 8) ApplyOrientation(image, orientation);
                    return CopyToBitmap(image);
                }
            }
            catch (ArgumentException ex)
            {
                if (ex.ParamName == "body") throw;
                throw new ArgumentException("Image body is corrupt or unsupported.", "body", ex);
            }
            catch (OutOfMemoryException ex)
            {
                throw new ArgumentException("Image body is corrupt or unsupported.", "body", ex);
            }
            catch (ExternalException ex)
            {
                throw new ArgumentException("Image body could not be decoded.", "body", ex);
            }
        }

        private static Bitmap ReadStoredOriginal(string path, StreamerAvatarInfo expected)
        {
            using (Image image = Image.FromFile(path))
            {
                if (image.Width != expected.OriginalWidth || image.Height != expected.OriginalHeight)
                    throw new InvalidDataException("Stored avatar dimensions do not match crop.json.");
                return CopyToBitmap(image);
            }
        }

        private static int ReadOrientation(Image image)
        {
            PropertyItem[] properties = image.PropertyItems;
            for (int i = 0; i < properties.Length; i++)
            {
                PropertyItem property = properties[i];
                if (property.Id == ExifOrientationId && property.Value != null && property.Value.Length >= 2)
                    return property.Value[0] | (property.Value[1] << 8);
            }
            return 1;
        }

        private static void ApplyOrientation(Image image, int orientation)
        {
            switch (orientation)
            {
                case 2: image.RotateFlip(RotateFlipType.RotateNoneFlipX); break;
                case 3: image.RotateFlip(RotateFlipType.Rotate180FlipNone); break;
                case 4: image.RotateFlip(RotateFlipType.Rotate180FlipX); break;
                case 5: image.RotateFlip(RotateFlipType.Rotate90FlipX); break;
                case 6: image.RotateFlip(RotateFlipType.Rotate90FlipNone); break;
                case 7: image.RotateFlip(RotateFlipType.Rotate270FlipX); break;
                case 8: image.RotateFlip(RotateFlipType.Rotate270FlipNone); break;
            }
        }

        private static Bitmap CopyToBitmap(Image image)
        {
            var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.DrawImageUnscaled(image, 0, 0);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static Bitmap RenderCrop(Bitmap original, int x, int y, int width, int height)
        {
            var cropped = new Bitmap(OutputWidth, OutputHeight, PixelFormat.Format32bppArgb);
            try
            {
                using (Graphics graphics = Graphics.FromImage(cropped))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.SmoothingMode = SmoothingMode.HighQuality;
                    graphics.DrawImage(original, new Rectangle(0, 0, OutputWidth, OutputHeight),
                        x, y, width, height, GraphicsUnit.Pixel);
                }
                return cropped;
            }
            catch
            {
                cropped.Dispose();
                throw;
            }
        }

        private static void ValidateDimensions(int width, int height)
        {
            if (width <= 0 || height <= 0 || width > MaximumDimension || height > MaximumDimension
                || (long)width * height > MaximumPixels)
                throw new ArgumentException("Image dimensions must be at most 6000 per side and 20 MP.", "body");
        }

        private static void ValidateCrop(int x, int y, int width, int height,
            int originalWidth, int originalHeight)
        {
            if (x < 0 || x > originalWidth)
                throw new ArgumentOutOfRangeException("x");
            if (y < 0 || y > originalHeight)
                throw new ArgumentOutOfRangeException("y");
            if (width <= 0)
                throw new ArgumentOutOfRangeException("width");
            if (height <= 0)
                throw new ArgumentOutOfRangeException("height");
            if (x > originalWidth - width || width > originalWidth)
                throw new ArgumentOutOfRangeException("width", "Crop exceeds the original image.");
            if (y > originalHeight - height || height > originalHeight)
                throw new ArgumentOutOfRangeException("height", "Crop exceeds the original image.");

            double targetRatio = (double)OutputWidth / OutputHeight;
            double actualRatio = (double)width / height;
            if (Math.Abs(actualRatio - targetRatio) > targetRatio * AspectTolerance)
                throw new ArgumentException("Crop aspect ratio must match 412:234 within 1%.", "width");
        }

        private StreamerAvatarInfo LoadCurrent()
        {
            try
            {
                if (!File.Exists(_pointerPath)) return null;
                Guid version;
                if (!Guid.TryParseExact(File.ReadAllText(_pointerPath), "D", out version)) return null;
                string id = version.ToString("D");
                string generationPath = Path.Combine(_dataRoot, id);
                if (!File.Exists(Path.Combine(generationPath, "original.png"))
                    || !File.Exists(Path.Combine(generationPath, "cropped.png"))) return null;

                CropMetadata metadata = ReadMetadata(Path.Combine(generationPath, "crop.json"));
                if (metadata == null) return null;
                ValidateDimensions(metadata.OriginalWidth, metadata.OriginalHeight);
                ValidateCrop(metadata.CropX, metadata.CropY, metadata.CropWidth, metadata.CropHeight,
                    metadata.OriginalWidth, metadata.OriginalHeight);
                return CustomInfo(id, metadata.OriginalWidth, metadata.OriginalHeight,
                    metadata.CropX, metadata.CropY, metadata.CropWidth, metadata.CropHeight);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                || ex is SerializationException || ex is ArgumentException)
            {
                return null;
            }
        }

        private void PublishPointer(string version)
        {
            string temporaryPath = Path.Combine(_dataRoot, ".current-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporaryPath, version, new UTF8Encoding(false));
                if (File.Exists(_pointerPath)) File.Replace(temporaryPath, _pointerPath, null);
                else File.Move(temporaryPath, _pointerPath);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    try { File.Delete(temporaryPath); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static void WriteMetadata(string path, StreamerAvatarInfo info)
        {
            var metadata = new CropMetadata
            {
                OriginalWidth = info.OriginalWidth,
                OriginalHeight = info.OriginalHeight,
                CropX = info.CropX,
                CropY = info.CropY,
                CropWidth = info.CropWidth,
                CropHeight = info.CropHeight
            };
            var serializer = new DataContractJsonSerializer(typeof(CropMetadata));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                serializer.WriteObject(stream, metadata);
        }

        private static CropMetadata ReadMetadata(string path)
        {
            var serializer = new DataContractJsonSerializer(typeof(CropMetadata));
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return serializer.ReadObject(stream) as CropMetadata;
        }

        private StreamerAvatarInfo FallbackInfo()
        {
            int width = 220;
            int height = 124;
            try
            {
                using (var image = Image.FromFile(_fallbackPath, false))
                {
                    width = image.Width;
                    height = image.Height;
                }
            }
            catch (Exception) { }
            return new StreamerAvatarInfo
            {
                Version = null,
                Url = "/assets/rakiyana_avatar_icon.png",
                OriginalUrl = "/assets/rakiyana_avatar_icon.png",
                OriginalWidth = width,
                OriginalHeight = height,
                CropWidth = width,
                CropHeight = height
            };
        }

        private static StreamerAvatarInfo CustomInfo(string version, int originalWidth, int originalHeight,
            int x, int y, int width, int height)
        {
            return new StreamerAvatarInfo
            {
                Version = version,
                Url = "/assets/streamer-avatar.png?v=" + version,
                OriginalUrl = "/assets/streamer-avatar-original.png?v=" + version,
                OriginalWidth = originalWidth,
                OriginalHeight = originalHeight,
                CropX = x,
                CropY = y,
                CropWidth = width,
                CropHeight = height
            };
        }

        private static StreamerAvatarInfo Clone(StreamerAvatarInfo info)
        {
            return new StreamerAvatarInfo
            {
                Version = info.Version,
                Url = info.Url,
                OriginalUrl = info.OriginalUrl,
                OriginalWidth = info.OriginalWidth,
                OriginalHeight = info.OriginalHeight,
                CropX = info.CropX,
                CropY = info.CropY,
                CropWidth = info.CropWidth,
                CropHeight = info.CropHeight
            };
        }

        private static void BestEffortDelete(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        [DataContract]
        private sealed class CropMetadata
        {
            [DataMember(Name = "originalWidth")] public int OriginalWidth { get; set; }
            [DataMember(Name = "originalHeight")] public int OriginalHeight { get; set; }
            [DataMember(Name = "cropX")] public int CropX { get; set; }
            [DataMember(Name = "cropY")] public int CropY { get; set; }
            [DataMember(Name = "cropWidth")] public int CropWidth { get; set; }
            [DataMember(Name = "cropHeight")] public int CropHeight { get; set; }
        }
    }
}
