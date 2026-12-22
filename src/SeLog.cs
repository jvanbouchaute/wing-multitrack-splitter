using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WingMultitrackSplitter
{
    public sealed class SessionMarker
    {
        public int Index { get; set; }
        public uint PositionFrames { get; set; }
        public string Name { get; set; }
    }

    public sealed class SeLogInfo
    {
        public const int ExpectedMinSize = 1052;
        public const int StandardSize = 2048;
        public const int MaxTakes = 256;
        public const int TakeSizeOffset = 28;
        public const int MarkerRegionOffset = 1052;
        public const int MaxMarkers = 125;
        public const int UserNameOffset = 1552;
        public const int UserNameMaxBytes = 20;

        public uint SessionId { get; set; }
        public uint SessionIdDup { get; set; }
        public int Channels { get; set; }
        public int SampleRate { get; set; }
        public int TakeCount { get; set; }
        public int MarkerCount { get; set; }
        public long DeclaredTotalFrames { get; set; }
        public uint[] TakeInterleavedSamples { get; set; }
        public List<SessionMarker> Markers { get; set; }
        public string UserSessionName { get; set; }
        public DateTime? RecordedTimestamp { get; set; }

        public static SeLogInfo Parse(string path)
        {
            byte[] buf = File.ReadAllBytes(path);
            return ParseBytes(buf, path);
        }

        public static SeLogInfo ParseBytes(byte[] buf, string sourceName)
        {
            if (buf == null || buf.Length < ExpectedMinSize)
            {
                throw new InvalidDataException(
                    string.Format("SE_LOG.BIN ({0}) is too small ({1} bytes; expected at least {2}).",
                        sourceName, buf == null ? 0 : buf.Length, ExpectedMinSize));
            }

            uint sessionId = ReadUInt32LE(buf, 0);
            uint channels = ReadUInt32LE(buf, 4);
            uint sampleRate = ReadUInt32LE(buf, 8);
            uint sessionIdDup = ReadUInt32LE(buf, 12);
            uint takeCount = ReadUInt32LE(buf, 16);
            uint markerCount = ReadUInt32LE(buf, 20);
            uint totalFrames = ReadUInt32LE(buf, 24);

            if (channels == 0 || channels > 64)
            {
                throw new InvalidDataException(
                    string.Format("Invalid channel count {0} in {1}.", channels, sourceName));
            }
            if (sampleRate < 8000 || sampleRate > 192000)
            {
                throw new InvalidDataException(
                    string.Format("Invalid sample rate {0} Hz in {1}.", sampleRate, sourceName));
            }
            if (takeCount > MaxTakes)
            {
                throw new InvalidDataException(
                    string.Format("Take count {0} exceeds maximum {1} in {2}.", takeCount, MaxTakes, sourceName));
            }

            uint[] takeSamples = new uint[takeCount];
            for (int i = 0; i < (int)takeCount; i++)
            {
                takeSamples[i] = ReadUInt32LE(buf, TakeSizeOffset + (i * 4));
            }

            List<SessionMarker> markers = new List<SessionMarker>();
            if (buf.Length >= MarkerRegionOffset + 4 && markerCount > 0)
            {
                int maxPossible = Math.Min((int)markerCount, MaxMarkers);
                int maxInBuffer = (buf.Length - MarkerRegionOffset) / 4;
                int countToRead = Math.Min(maxPossible, maxInBuffer);
                for (int i = 0; i < countToRead; i++)
                {
                    uint pos = ReadUInt32LE(buf, MarkerRegionOffset + (i * 4));
                    // X-Live / WING-Live terminates marker array with 0; ignore spurious 0 after marker 1
                    if (i > 0 && pos == 0)
                        continue;

                    markers.Add(new SessionMarker
                    {
                        Index = markers.Count + 1,
                        PositionFrames = pos,
                        Name = string.Format("Marker {0:D2}", markers.Count + 1)
                    });
                }
            }

            string userName = string.Empty;
            if (buf.Length > UserNameOffset)
            {
                int maxLen = Math.Min(UserNameMaxBytes, buf.Length - UserNameOffset);
                int len = 0;
                while (len < maxLen && buf[UserNameOffset + len] != 0)
                {
                    len++;
                }
                if (len > 0)
                {
                    string raw = Encoding.UTF8.GetString(buf, UserNameOffset, len).Trim();
                    StringBuilder cleaned = new StringBuilder(raw.Length);
                    foreach (char c in raw)
                    {
                        if (!char.IsControl(c))
                            cleaned.Append(c);
                    }
                    userName = cleaned.ToString().Trim();
                }
            }

            return new SeLogInfo
            {
                SessionId = sessionId,
                SessionIdDup = sessionIdDup,
                Channels = (int)channels,
                SampleRate = (int)sampleRate,
                TakeCount = (int)takeCount,
                MarkerCount = markers.Count,
                DeclaredTotalFrames = totalFrames,
                TakeInterleavedSamples = takeSamples,
                Markers = markers,
                UserSessionName = userName,
                RecordedTimestamp = DecodeFatTimestamp(sessionId)
            };
        }

        public static DateTime? DecodeFatTimestamp(uint raw)
        {
            if (raw == 0)
                return null;

            int second = (int)((raw & 0x1Fu) * 2u);
            int minute = (int)((raw >> 5) & 0x3Fu);
            int hour = (int)((raw >> 11) & 0x1Fu);
            int day = (int)((raw >> 16) & 0x1Fu);
            int month = (int)((raw >> 21) & 0x0Fu);
            int year = 1980 + (int)((raw >> 25) & 0x7Fu);

            try
            {
                if (month < 1 || month > 12 || day < 1 || day > 31 ||
                    hour > 23 || minute > 59 || second > 59)
                {
                    return null;
                }
                return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
            }
            catch
            {
                return null;
            }
        }

        public static uint EncodeFatTimestamp(DateTime dt)
        {
            uint y = (uint)Math.Max(0, dt.Year - 1980);
            return (y << 25)
                | ((uint)dt.Month << 21)
                | ((uint)dt.Day << 16)
                | ((uint)dt.Hour << 11)
                | ((uint)dt.Minute << 5)
                | ((uint)(dt.Second / 2));
        }

        private static uint ReadUInt32LE(byte[] buf, int offset)
        {
            return (uint)buf[offset]
                | ((uint)buf[offset + 1] << 8)
                | ((uint)buf[offset + 2] << 16)
                | ((uint)buf[offset + 3] << 24);
        }
    }
}
