using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace TipBot
{
    [DataContract]
    public sealed class ExtensionLayout
    {
        internal ExtensionLayout(double x, double y, double width, double height, long revision)
        {
            Type = "layout";
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Revision = revision;
        }

        [DataMember(Name = "type", Order = 1)] public string Type { get; private set; }
        [DataMember(Name = "x", Order = 2)] public double X { get; private set; }
        [DataMember(Name = "y", Order = 3)] public double Y { get; private set; }
        [DataMember(Name = "width", Order = 4)] public double Width { get; private set; }
        [DataMember(Name = "height", Order = 5)] public double Height { get; private set; }
        [DataMember(Name = "revision", Order = 6)] public long Revision { get; private set; }

        internal bool SameGeometry(ExtensionLayout other)
        {
            return other != null && X.Equals(other.X) && Y.Equals(other.Y)
                && Width.Equals(other.Width) && Height.Equals(other.Height);
        }
    }

    // Reads only through Streamer.bot's existing OBS connection delegates. Invalid
    // or unavailable snapshots deliberately leave the last valid value untouched.
    internal sealed class ObsLayoutReader
    {
        internal const string SourceName = "TipButton";
        private const int MaximumRawCharacters = 1024 * 1024;
        private readonly Func<bool> _isConnected;
        private readonly Func<string, string, string> _sendRaw;
        private readonly IClock _clock;
        private readonly object _sync = new object();
        private ExtensionLayout _current;

        internal ObsLayoutReader(Func<bool> isConnected, Func<string, string, string> sendRaw, IClock clock)
        {
            _isConnected = isConnected ?? throw new ArgumentNullException("isConnected");
            _sendRaw = sendRaw ?? throw new ArgumentNullException("sendRaw");
            _clock = clock ?? throw new ArgumentNullException("clock");
        }

        internal ExtensionLayout Current
        {
            get { lock (_sync) return _current; }
        }

        internal Task<bool> TryUpdateAsync()
        {
            return Task.Run(() => TryUpdate());
        }

        internal bool TryUpdate()
        {
            try
            {
                if (!_isConnected()) return false;
                ObsVideoSettings video = Read<ObsVideoSettings>("GetVideoSettings", "{}");
                ObsCurrentScene scene = Read<ObsCurrentScene>("GetCurrentProgramScene", "{}");
                if (video == null || scene == null || !PositiveFinite(video.BaseWidth)
                    || !PositiveFinite(video.BaseHeight) || string.IsNullOrWhiteSpace(scene.CurrentProgramSceneName))
                    return false;

                string sceneRequest = SerializeRequest(new ObsSceneRequest
                {
                    SceneName = scene.CurrentProgramSceneName
                });
                ObsSceneItems items = Read<ObsSceneItems>("GetSceneItemList", sceneRequest);
                ObsSceneItem marker = FindExactlyOneMarker(items);
                if (marker == null || marker.SceneItemId <= 0) return false;

                string transformRequest = SerializeRequest(new ObsTransformRequest
                {
                    SceneName = scene.CurrentProgramSceneName,
                    SceneItemId = marker.SceneItemId
                });
                ObsTransformResponse response = Read<ObsTransformResponse>("GetSceneItemTransform", transformRequest);
                ExtensionLayout candidate = CreateLayout(video, response == null ? null : response.SceneItemTransform);
                if (candidate == null) return false;
                lock (_sync)
                {
                    if (_current != null && _current.SameGeometry(candidate)) return false;
                    long now = Math.Max(1, _clock.UtcNow.ToUnixTimeMilliseconds());
                    long previous = _current == null ? 0 : _current.Revision;
                    long revision = previous == long.MaxValue ? long.MaxValue : Math.Max(now, previous + 1);
                    _current = new ExtensionLayout(candidate.X, candidate.Y, candidate.Width, candidate.Height, revision);
                    return true;
                }
            }
            catch
            {
                // OBS/layout failures are isolated from the extension tip handler.
                return false;
            }
        }

        private static ObsSceneItem FindExactlyOneMarker(ObsSceneItems items)
        {
            if (items == null || items.SceneItems == null) return null;
            ObsSceneItem found = null;
            foreach (ObsSceneItem item in items.SceneItems)
            {
                if (item == null || !string.Equals(item.SourceName, SourceName, StringComparison.Ordinal)) continue;
                if (found != null) return null;
                found = item;
            }
            if (found == null || found.IsGroup == true
                || !string.Equals(found.InputKind, "browser_source", StringComparison.Ordinal)) return null;
            return found;
        }

        private static ExtensionLayout CreateLayout(ObsVideoSettings video, ObsSceneItemTransform transform)
        {
            if (transform == null || transform.Alignment != 5 || transform.Rotation != 0
                || transform.CropBottom != 0 || transform.CropLeft != 0 || transform.CropRight != 0
                || transform.CropTop != 0 || !string.Equals(transform.BoundsType, "OBS_BOUNDS_NONE", StringComparison.Ordinal)
                || !PositiveFinite(transform.ScaleX) || !PositiveFinite(transform.ScaleY)
                || !Finite(transform.PositionX) || !Finite(transform.PositionY)
                || transform.PositionX < 0 || transform.PositionY < 0
                || !PositiveFinite(transform.Width) || !PositiveFinite(transform.Height)
                || transform.Width > video.BaseWidth || transform.Height > video.BaseHeight
                || transform.PositionX > video.BaseWidth - transform.Width
                || transform.PositionY > video.BaseHeight - transform.Height) return null;

            double x = Canonical(transform.PositionX / video.BaseWidth);
            double y = Canonical(transform.PositionY / video.BaseHeight);
            double width = Canonical(transform.Width / video.BaseWidth);
            double height = Canonical(transform.Height / video.BaseHeight);
            if (!Finite(x) || !Finite(y) || !PositiveFinite(width) || !PositiveFinite(height)
                || x < 0 || y < 0 || x > 1 || y > 1 || width > 1 || height > 1
                || x + width > 1 || y + height > 1) return null;
            return new ExtensionLayout(x, y, width, height, 0);
        }

        private static double Canonical(double value)
        {
            double rounded = Math.Round(value, 12, MidpointRounding.AwayFromZero);
            return rounded == 0 ? 0 : rounded;
        }

        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static bool PositiveFinite(double value)
        {
            return Finite(value) && value > 0;
        }

        private T Read<T>(string requestType, string data) where T : class
        {
            string raw = _sendRaw(requestType, data);
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaximumRawCharacters) return null;
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(raw), false))
            {
                return new DataContractJsonSerializer(typeof(T)).ReadObject(stream) as T;
            }
        }

        private static string SerializeRequest<T>(T request)
        {
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(stream, request);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        [DataContract]
        private sealed class ObsVideoSettings
        {
            [DataMember(Name = "baseWidth", IsRequired = true)] internal double BaseWidth { get; set; }
            [DataMember(Name = "baseHeight", IsRequired = true)] internal double BaseHeight { get; set; }
        }

        [DataContract]
        private sealed class ObsCurrentScene
        {
            [DataMember(Name = "currentProgramSceneName", IsRequired = true)]
            internal string CurrentProgramSceneName { get; set; }
        }

        [DataContract]
        private sealed class ObsSceneRequest
        {
            [DataMember(Name = "sceneName", Order = 1)] internal string SceneName { get; set; }
        }

        [DataContract]
        private sealed class ObsTransformRequest
        {
            [DataMember(Name = "sceneName", Order = 1)] internal string SceneName { get; set; }
            [DataMember(Name = "sceneItemId", Order = 2)] internal int SceneItemId { get; set; }
        }

        [DataContract]
        private sealed class ObsSceneItems
        {
            [DataMember(Name = "sceneItems", IsRequired = true)] internal ObsSceneItem[] SceneItems { get; set; }
        }

        [DataContract]
        private sealed class ObsSceneItem
        {
            [DataMember(Name = "sceneItemId", IsRequired = true)] internal int SceneItemId { get; set; }
            [DataMember(Name = "sourceName", IsRequired = true)] internal string SourceName { get; set; }
            [DataMember(Name = "inputKind", IsRequired = true)] internal string InputKind { get; set; }
            [DataMember(Name = "isGroup")] internal bool? IsGroup { get; set; }
        }

        [DataContract]
        private sealed class ObsTransformResponse
        {
            [DataMember(Name = "sceneItemTransform", IsRequired = true)]
            internal ObsSceneItemTransform SceneItemTransform { get; set; }
        }

        [DataContract]
        private sealed class ObsSceneItemTransform
        {
            [DataMember(Name = "alignment", IsRequired = true)] internal int Alignment { get; set; }
            [DataMember(Name = "boundsType", IsRequired = true)] internal string BoundsType { get; set; }
            [DataMember(Name = "cropBottom", IsRequired = true)] internal double CropBottom { get; set; }
            [DataMember(Name = "cropLeft", IsRequired = true)] internal double CropLeft { get; set; }
            [DataMember(Name = "cropRight", IsRequired = true)] internal double CropRight { get; set; }
            [DataMember(Name = "cropTop", IsRequired = true)] internal double CropTop { get; set; }
            [DataMember(Name = "positionX", IsRequired = true)] internal double PositionX { get; set; }
            [DataMember(Name = "positionY", IsRequired = true)] internal double PositionY { get; set; }
            [DataMember(Name = "rotation", IsRequired = true)] internal double Rotation { get; set; }
            [DataMember(Name = "scaleX", IsRequired = true)] internal double ScaleX { get; set; }
            [DataMember(Name = "scaleY", IsRequired = true)] internal double ScaleY { get; set; }
            [DataMember(Name = "width", IsRequired = true)] internal double Width { get; set; }
            [DataMember(Name = "height", IsRequired = true)] internal double Height { get; set; }
        }
    }
}
