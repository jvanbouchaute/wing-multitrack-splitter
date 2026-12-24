using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace WingMultitrackSplitter
{
    public sealed class WavTakeHeader
    {
        public string FilePath { get; set; }
        public long FileSize { get; set; }
        public bool IsRf64 { get; set; }
        public ushort AudioFormat { get; set; }          // 1 = PCM, 3 = IEEE Float, 0xFFFE = Extensible
        public ushort EffectiveAudioFormat { get; set; } // 1 = PCM, 3 = IEEE Float
        public int Channels { get; set; }
        public int SampleRate { get; set; }
        public int ByteRate { get; set; }
        public int BlockAlign { get; set; }
        public int BitsPerSample { get; set; }
        public long DataOffset { get; set; }
        public long DataChunkLength { get; set; }
        public long AvailableFrames { get; set; }

        public static WavTakeHeader Read(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096))
            using (BinaryReader br = new BinaryReader(fs))
            {
                if (fs.Length < 44)
                    throw new InvalidDataException("File is too small to be a valid WAV: " + path);

                string magic = Encoding.ASCII.GetString(br.ReadBytes(4));
                uint riffSize32 = br.ReadUInt32();
                string waveId = Encoding.ASCII.GetString(br.ReadBytes(4));

                if ((magic != "RIFF" && magic != "RF64") || waveId != "WAVE")
                    throw new InvalidDataException("Not a valid RIFF/RF64 WAVE file: " + path);

                bool isRf64 = magic == "RF64";
                long rf64DataSize = -1;
                bool foundFmt = false;

                WavTakeHeader hdr = new WavTakeHeader
                {
                    FilePath = path,
                    FileSize = fs.Length,
                    IsRf64 = isRf64
                };

                while (fs.Position + 8 <= fs.Length)
                {
                    string chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
                    uint chunkSize32 = br.ReadUInt32();
                    long chunkStart = fs.Position;

                    long chunkEnd = chunkStart + (long)chunkSize32 + (chunkSize32 & 1);

                    if (chunkId == "ds64" && chunkSize32 >= 24)
                    {
                        if (chunkStart + 24 > fs.Length || chunkEnd > fs.Length || chunkEnd < chunkStart)
                            throw new InvalidDataException("Truncated ds64 chunk in " + path);
                        br.ReadInt64(); // riffSize64
                        rf64DataSize = br.ReadInt64();
                        br.ReadInt64(); // sampleCount64
                        fs.Seek(chunkEnd, SeekOrigin.Begin);
                    }
                    else if (chunkId == "fmt ")
                    {
                        if (chunkSize32 < 16 || chunkStart + chunkSize32 > fs.Length || chunkEnd > fs.Length || chunkEnd < chunkStart)
                            throw new InvalidDataException("Invalid or truncated fmt chunk in " + path);

                        hdr.AudioFormat = br.ReadUInt16();
                        hdr.Channels = br.ReadUInt16();
                        hdr.SampleRate = (int)br.ReadUInt32();
                        hdr.ByteRate = (int)br.ReadUInt32();
                        hdr.BlockAlign = br.ReadUInt16();
                        hdr.BitsPerSample = br.ReadUInt16();
                        hdr.EffectiveAudioFormat = hdr.AudioFormat;

                        if (hdr.AudioFormat == 0xFFFE && chunkSize32 >= 40)
                        {
                            br.ReadUInt16(); // cbSize
                            br.ReadUInt16(); // validBitsPerSample
                            br.ReadUInt32(); // channelMask
                            ushort subFormat = br.ReadUInt16(); // first 2 bytes of SubFormat GUID
                            hdr.EffectiveAudioFormat = subFormat;
                        }

                        foundFmt = true;
                        fs.Seek(chunkEnd, SeekOrigin.Begin);
                    }
                    else if (chunkId == "data")
                    {
                        if (!foundFmt)
                            throw new InvalidDataException("Encountered data chunk before fmt chunk in " + path);

                        hdr.DataOffset = chunkStart;
                        long dataLen = (isRf64 && chunkSize32 == 0xFFFFFFFF && rf64DataSize >= 0)
                            ? rf64DataSize
                            : (long)chunkSize32;

                        // If standard WAV had 0xFFFFFFFF due to unfinalized recording, use remaining file bytes
                        if (chunkSize32 == 0xFFFFFFFF && rf64DataSize < 0)
                        {
                            dataLen = fs.Length - chunkStart;
                        }

                        hdr.DataChunkLength = dataLen;
                        long availBytes = Math.Max(0L, Math.Min(dataLen, fs.Length - chunkStart));
                        int expectedAlign = hdr.Channels * (hdr.BitsPerSample / 8);
                        if (hdr.BlockAlign <= 0)
                            hdr.BlockAlign = expectedAlign;

                        hdr.AvailableFrames = hdr.BlockAlign > 0 ? (availBytes / hdr.BlockAlign) : 0;
                        return hdr;
                    }
                    else
                    {
                        long nextPos = chunkStart + (long)chunkSize32 + (chunkSize32 & 1);
                        if (nextPos > fs.Length || nextPos < 0)
                            break;
                        fs.Seek(nextPos, SeekOrigin.Begin);
                    }
                }

                throw new InvalidDataException("No audio data chunk found in WAV file: " + path);
            }
        }
    }

    public sealed class SessionTake
    {
        public int Index { get; set; }
        public string FilePath { get; set; }
        public WavTakeHeader Header { get; set; }
        public uint DeclaredInterleavedSamples { get; set; }
        public long EffectiveFrames { get; set; }
    }

    public sealed class WingSession
    {
        public string SessionDirectory { get; set; }
        public string FolderName { get; set; }
        public string DisplayName { get; set; }
        public bool HasSeLog { get; set; }
        public SeLogInfo SeLog { get; set; }
        public DateTime? RecordedTimestamp { get; set; }
        public int Channels { get; set; }
        public int SampleRate { get; set; }
        public int SourceBitsPerSample { get; set; }
        public ushort SourceAudioFormat { get; set; }
        public long TotalFrames { get; set; }
        public long TotalSourceBytes { get; set; }
        public List<SessionTake> Takes { get; set; }
        public List<SessionMarker> Markers { get; set; }

        public double DurationSeconds
        {
            get { return SampleRate > 0 ? (double)TotalFrames / SampleRate : 0.0; }
        }

        /// <summary>
        /// Discover multiple WING-LIVE sessions if inputPath is an X_LIVE directory or SD card root.
        /// Returns empty list if inputPath itself is a single session (use Open instead).
        /// </summary>
        public static List<WingSession> DiscoverChildSessions(string dirPath)
        {
            List<WingSession> result = new List<WingSession>();
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath))
                return result;

            // If this directory itself is directly a session, do not treat as container
            if (FindFileCaseInsensitive(dirPath, "SE_LOG.BIN") != null ||
                FindFileCaseInsensitive(dirPath, "00000001.WAV") != null)
            {
                return result;
            }

            string searchRoot = dirPath;
            string xliveChild = FindSubdirectoryCaseInsensitive(dirPath, "X_LIVE");
            if (xliveChild != null)
            {
                searchRoot = xliveChild;
            }

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(searchRoot);
            }
            catch
            {
                return result;
            }

            foreach (string sub in subDirs)
            {
                if (FindFileCaseInsensitive(sub, "SE_LOG.BIN") != null ||
                    FindFileCaseInsensitive(sub, "00000001.WAV") != null)
                {
                    try
                    {
                        result.Add(Open(sub));
                    }
                    catch
                    {
                    }
                }
            }

            result.Sort((a, b) =>
            {
                DateTime ta = a.RecordedTimestamp ?? DateTime.MinValue;
                DateTime tb = b.RecordedTimestamp ?? DateTime.MinValue;
                int cmp = ta.CompareTo(tb);
                return cmp != 0 ? cmp : string.Compare(a.FolderName, b.FolderName, StringComparison.OrdinalIgnoreCase);
            });

            return result;
        }

        public static WingSession Open(string inputPath)
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("Input path cannot be empty.");

            inputPath = inputPath.Trim().Trim('"');
            // Fix trailing backslash quote artifact from Windows Explorer "%V" on drive roots (e.g. E:")
            if (inputPath.Length == 2 && inputPath[1] == ':')
                inputPath += "\\";

            string standaloneWav = null;
            string sessionDir;

            if (File.Exists(inputPath))
            {
                string fileName = Path.GetFileName(inputPath);
                sessionDir = Path.GetDirectoryName(Path.GetFullPath(inputPath));

                if (string.Equals(fileName, "SE_LOG.BIN", StringComparison.OrdinalIgnoreCase))
                {
                    // Open parent directory as full session
                }
                else if (fileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                {
                    // Check if part of a WING-LIVE session (has SE_LOG.BIN or 8-hex-digit 00000001.WAV naming)
                    bool hasSeLog = FindFileCaseInsensitive(sessionDir, "SE_LOG.BIN") != null;
                    bool isHexTake = IsEightHexTakeName(Path.GetFileNameWithoutExtension(fileName));
                    if (!hasSeLog && !isHexTake)
                    {
                        standaloneWav = Path.GetFullPath(inputPath);
                    }
                }
                else
                {
                    throw new InvalidOperationException("Unsupported input file: " + inputPath);
                }
            }
            else if (Directory.Exists(inputPath))
            {
                sessionDir = Path.GetFullPath(inputPath);
            }
            else
            {
                throw new DirectoryNotFoundException("Input path does not exist: " + inputPath);
            }

            if (standaloneWav != null)
            {
                return OpenStandaloneWav(standaloneWav);
            }

            string seLogPath = FindFileCaseInsensitive(sessionDir, "SE_LOG.BIN");
            if (seLogPath != null)
            {
                return OpenSeLogSession(sessionDir, seLogPath);
            }

            // Fallback: sequential 00000001.WAV, 00000002.WAV... without SE_LOG.BIN
            string firstTake = FindFileCaseInsensitive(sessionDir, "00000001.WAV");
            if (firstTake != null)
            {
                return OpenSequentialTakesWithoutLog(sessionDir);
            }

            // Fallback: single multichannel WAV inside the folder
            string[] wavs = Directory.GetFiles(sessionDir, "*.wav", SearchOption.TopDirectoryOnly);
            if (wavs.Length == 1)
            {
                return OpenStandaloneWav(wavs[0]);
            }

            throw new InvalidDataException(
                "No WING multitrack session (SE_LOG.BIN / 00000001.WAV) found in: " + sessionDir);
        }

        private static WingSession OpenSeLogSession(string sessionDir, string seLogPath)
        {
            SeLogInfo log = SeLogInfo.Parse(seLogPath);
            List<SessionTake> takes = new List<SessionTake>();

            int declaredCount = log.TakeCount;
            // If takeCount in SE_LOG.BIN was 0 (e.g. abrupt power cut), scan sequential hex takes
            int maxScan = declaredCount > 0 ? declaredCount : SeLogInfo.MaxTakes;

            for (int i = 0; i < maxScan; i++)
            {
                int index1 = i + 1;
                string expectedName = string.Format(CultureInfo.InvariantCulture, "{0:X8}.WAV", index1);
                string takePath = FindFileCaseInsensitive(sessionDir, expectedName);
                if (takePath == null)
                {
                    if (declaredCount > 0)
                        throw new FileNotFoundException(
                            string.Format("Missing session take file {0} declared by SE_LOG.BIN in {1}", expectedName, sessionDir));
                    break;
                }

                WavTakeHeader hdr = WavTakeHeader.Read(takePath);
                uint declaredSamples = (log.TakeInterleavedSamples != null && i < log.TakeInterleavedSamples.Length)
                    ? log.TakeInterleavedSamples[i]
                    : 0u;

                long effectiveFrames = hdr.AvailableFrames;
                if (declaredSamples > 0 && hdr.Channels > 0)
                {
                    long declaredFrames = declaredSamples / hdr.Channels;
                    if (declaredFrames > 0 && declaredFrames <= hdr.AvailableFrames)
                    {
                        effectiveFrames = declaredFrames;
                    }
                }

                takes.Add(new SessionTake
                {
                    Index = index1,
                    FilePath = takePath,
                    Header = hdr,
                    DeclaredInterleavedSamples = declaredSamples,
                    EffectiveFrames = effectiveFrames
                });
            }

            if (takes.Count == 0)
                throw new InvalidDataException("Session contains no WAV take files: " + sessionDir);

            return BuildValidatedSession(sessionDir, log, takes);
        }

        private static WingSession OpenSequentialTakesWithoutLog(string sessionDir)
        {
            List<SessionTake> takes = new List<SessionTake>();
            for (int index1 = 1; index1 <= SeLogInfo.MaxTakes; index1++)
            {
                string name = string.Format(CultureInfo.InvariantCulture, "{0:X8}.WAV", index1);
                string takePath = FindFileCaseInsensitive(sessionDir, name);
                if (takePath == null)
                    break;

                WavTakeHeader hdr = WavTakeHeader.Read(takePath);
                takes.Add(new SessionTake
                {
                    Index = index1,
                    FilePath = takePath,
                    Header = hdr,
                    DeclaredInterleavedSamples = 0,
                    EffectiveFrames = hdr.AvailableFrames
                });
            }

            if (takes.Count == 0)
                throw new InvalidDataException("No sequential take files found in: " + sessionDir);

            return BuildValidatedSession(sessionDir, null, takes);
        }

        private static WingSession OpenStandaloneWav(string wavPath)
        {
            WavTakeHeader hdr = WavTakeHeader.Read(wavPath);
            List<SessionTake> takes = new List<SessionTake>
            {
                new SessionTake
                {
                    Index = 1,
                    FilePath = wavPath,
                    Header = hdr,
                    DeclaredInterleavedSamples = 0,
                    EffectiveFrames = hdr.AvailableFrames
                }
            };
            string dir = Path.GetDirectoryName(wavPath);
            WingSession session = BuildValidatedSession(dir, null, takes);
            session.DisplayName = Path.GetFileNameWithoutExtension(wavPath);
            session.RecordedTimestamp = File.GetLastWriteTime(wavPath);
            return session;
        }

        private static WingSession BuildValidatedSession(string sessionDir, SeLogInfo log, List<SessionTake> takes)
        {
            WavTakeHeader first = takes[0].Header;
            if (first.EffectiveAudioFormat != 1 && first.EffectiveAudioFormat != 3)
            {
                throw new NotSupportedException(
                    string.Format("Unsupported WAV audio format tag 0x{0:X4} in {1} (expected PCM or IEEE Float).",
                        first.AudioFormat, takes[0].FilePath));
            }
            if (first.BitsPerSample != 16 && first.BitsPerSample != 24 && first.BitsPerSample != 32)
            {
                throw new NotSupportedException(
                    string.Format("Unsupported source bit depth {0}-bit in {1}.",
                        first.BitsPerSample, takes[0].FilePath));
            }

            long totalFrames = 0;
            long totalBytes = 0;
            foreach (SessionTake t in takes)
            {
                if (t.Header.Channels != first.Channels ||
                    t.Header.SampleRate != first.SampleRate ||
                    t.Header.BitsPerSample != first.BitsPerSample ||
                    t.Header.EffectiveAudioFormat != first.EffectiveAudioFormat)
                {
                    throw new InvalidDataException(
                        string.Format("Take {0} audio format ({1}ch, {2}Hz, {3}-bit) does not match Take 1 ({4}ch, {5}Hz, {6}-bit).",
                            Path.GetFileName(t.FilePath),
                            t.Header.Channels, t.Header.SampleRate, t.Header.BitsPerSample,
                            first.Channels, first.SampleRate, first.BitsPerSample));
                }
                totalFrames += t.EffectiveFrames;
                totalBytes += t.Header.FileSize;
            }

            string folderName = new DirectoryInfo(sessionDir).Name;
            DateTime? recordedTs = log != null ? log.RecordedTimestamp : TryDecodeHexFolderTimestamp(folderName);

            string displayName = (log != null && !string.IsNullOrWhiteSpace(log.UserSessionName))
                ? log.UserSessionName
                : folderName;

            List<SessionMarker> markers = new List<SessionMarker>();
            if (log != null && log.Markers != null)
            {
                foreach (SessionMarker m in log.Markers)
                {
                    uint clamped = (uint)Math.Min((long)m.PositionFrames, Math.Min(totalFrames, (long)uint.MaxValue));
                    markers.Add(new SessionMarker
                    {
                        Index = m.Index,
                        PositionFrames = clamped,
                        Name = m.Name
                    });
                }
            }

            return new WingSession
            {
                SessionDirectory = sessionDir,
                FolderName = folderName,
                DisplayName = displayName,
                HasSeLog = log != null,
                SeLog = log,
                RecordedTimestamp = recordedTs,
                Channels = first.Channels,
                SampleRate = first.SampleRate,
                SourceBitsPerSample = first.BitsPerSample,
                SourceAudioFormat = first.EffectiveAudioFormat,
                TotalFrames = totalFrames,
                TotalSourceBytes = totalBytes,
                Takes = takes,
                Markers = markers
            };
        }

        private static bool IsEightHexTakeName(string stem)
        {
            if (string.IsNullOrEmpty(stem) || stem.Length != 8)
                return false;
            uint val;
            return uint.TryParse(stem, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val) &&
                   val >= 1 && val <= SeLogInfo.MaxTakes;
        }

        private static DateTime? TryDecodeHexFolderTimestamp(string folderName)
        {
            if (string.IsNullOrEmpty(folderName) || folderName.Length != 8)
                return null;
            uint raw;
            if (uint.TryParse(folderName, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out raw))
                return SeLogInfo.DecodeFatTimestamp(raw);
            return null;
        }

        internal static string FindFileCaseInsensitive(string dir, string targetName)
        {
            string direct = Path.Combine(dir, targetName);
            if (File.Exists(direct))
                return direct;

            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    if (string.Equals(Path.GetFileName(f), targetName, StringComparison.OrdinalIgnoreCase))
                        return f;
                }
            }
            catch
            {
            }
            return null;
        }

        internal static string FindSubdirectoryCaseInsensitive(string dir, string targetName)
        {
            string direct = Path.Combine(dir, targetName);
            if (Directory.Exists(direct))
                return direct;

            try
            {
                foreach (string d in Directory.GetDirectories(dir))
                {
                    if (string.Equals(Path.GetFileName(d), targetName, StringComparison.OrdinalIgnoreCase))
                        return d;
                }
            }
            catch
            {
            }
            return null;
        }
    }

    public sealed class SplitOptions
    {
        public string OutputDirectory { get; set; }
        public int OutputBitDepth { get; set; } // 16, 24 (default), or 32
        public bool SkipSilentChannels { get; set; }
        public double? SilenceThresholdDb { get; set; } // null => pure digital zero; otherwise e.g. -90.0 dBFS
        public bool PrependTrackNumbers { get; set; }
        public string FilePrefix { get; set; }
        public bool ExportMarkers { get; set; }
        public string[] CustomTrackNames { get; set; }
        public WingSession LinkedSecondCardSession { get; set; }
        public bool OverwriteExisting { get; set; }

        public SplitOptions()
        {
            OutputBitDepth = 24;
            PrependTrackNumbers = true;
            ExportMarkers = true;
            OverwriteExisting = false;
        }
    }

    public sealed class SplitProgress
    {
        public long FramesProcessed { get; set; }
        public long TotalFrames { get; set; }
        public int CurrentTakeIndex { get; set; }
        public int TotalTakes { get; set; }
        public double ThroughputMBps { get; set; }
        public double ElapsedSeconds { get; set; }
        public double? EstimatedRemainingSeconds { get; set; }
        public double Fraction
        {
            get { return TotalFrames > 0 ? (double)FramesProcessed / TotalFrames : 1.0; }
        }
    }

    public sealed class TrackExportInfo
    {
        public int TrackNumber { get; set; }
        public string TrackName { get; set; }
        public string FilePath { get; set; }
        public bool WasSilentSkipped { get; set; }
        public double PeakDbFs { get; set; }
    }

    public sealed class SplitResult
    {
        public string OutputDirectory { get; set; }
        public long FramesExported { get; set; }
        public int SampleRate { get; set; }
        public int OutputBitDepth { get; set; }
        public int TotalSourceChannels { get; set; }
        public List<TrackExportInfo> ExportedTracks { get; set; }
        public List<TrackExportInfo> SkippedSilentTracks { get; set; }
        public string MarkersCsvPath { get; set; }
        public TimeSpan Elapsed { get; set; }
    }

    public static class WavSplitter
    {
        private const int ChunkFrames = 16384; // 16,384 frames per block (~2 MB for 32ch x 32-bit)
        private const int FileWriteBufferBytes = 262144; // 256 KB sequential buffer per output FileStream

        // Exact header offsets for EBU Tech 3306 RF64-compatible BWF WAV
        //   0..11  : "RIFF" + uint32 size + "WAVE" (12)
        //  12..47  : "JUNK" + uint32(28) + 28 reserved ds64 bytes (36)
        //  48..657 : "bext" + uint32(602) + 602 BWF v1 bytes (610)
        // 658..681 : "fmt " + uint32(16) + 16 PCM fmt bytes (24)
        // 682..689 : "data" + uint32 dataSize (8)
        // 690      : first PCM sample byte
        private const int OffsetRiffId = 0;
        private const int OffsetRiffSize = 4;
        private const int OffsetJunkId = 12;
        private const int OffsetJunkPayload = 20;
        private const int OffsetDataSize = 686;
        private const int HeaderTotalBytes = 690;

        public static SplitResult Split(
            WingSession primary,
            SplitOptions options,
            Action<SplitProgress> onProgress)
        {
            if (primary == null) throw new ArgumentNullException("primary");
            if (options == null) throw new ArgumentNullException("options");

            if (options.OutputBitDepth != 16 && options.OutputBitDepth != 24 && options.OutputBitDepth != 32)
                throw new ArgumentException("OutputBitDepth must be 16, 24, or 32.");

            WingSession secondary = options.LinkedSecondCardSession;
            if (secondary != null && secondary.SampleRate != primary.SampleRate)
            {
                throw new InvalidDataException(
                    string.Format("Linked SD2 session sample rate ({0} Hz) does not match SD1 ({1} Hz).",
                        secondary.SampleRate, primary.SampleRate));
            }

            int primaryCh = primary.Channels;
            int secondaryCh = secondary != null ? secondary.Channels : 0;
            int totalChannels = primaryCh + secondaryCh;
            long targetFrames = secondary != null
                ? Math.Min(primary.TotalFrames, secondary.TotalFrames)
                : primary.TotalFrames;

            Directory.CreateDirectory(options.OutputDirectory);

            int outBytesPerSample = options.OutputBitDepth / 8;
            string[] trackLabels = new string[totalChannels];
            string[] trackPaths = new string[totalChannels];
            FileStream[] streams = new FileStream[totalChannels];
            byte[][] outBuffers = new byte[totalChannels][];
            uint[] maxPeakAbs24 = new uint[totalChannels];
            bool[] hasAnyNonZero = new bool[totalChannels];

            // Compute integer silence threshold on 24-bit scale (max = 8,388,608)
            uint silenceThreshold24 = 0;
            if (options.SilenceThresholdDb.HasValue)
            {
                double linear = Math.Pow(10.0, options.SilenceThresholdDb.Value / 20.0);
                silenceThreshold24 = (uint)Math.Max(0.0, Math.Min(8388607.0, Math.Round(linear * 8388608.0)));
            }

            Stopwatch sw = Stopwatch.StartNew();

            try
            {
                for (int ch = 0; ch < totalChannels; ch++)
                {
                    int trackNum = ch + 1;
                    string customName = (options.CustomTrackNames != null && ch < options.CustomTrackNames.Length)
                        ? options.CustomTrackNames[ch]
                        : null;

                    string cleanLabel = SanitizeFileStem(customName);
                    if (string.IsNullOrEmpty(cleanLabel))
                    {
                        cleanLabel = string.Format(CultureInfo.InvariantCulture, "Track{0:D2}", trackNum);
                    }
                    trackLabels[ch] = cleanLabel;

                    StringBuilder fileNameBuilder = new StringBuilder();
                    if (!string.IsNullOrWhiteSpace(options.FilePrefix))
                    {
                        string cleanPrefix = SanitizeFileStem(options.FilePrefix);
                        if (!string.IsNullOrEmpty(cleanPrefix))
                        {
                            fileNameBuilder.Append(cleanPrefix).Append('_');
                        }
                    }

                    if (options.PrependTrackNumbers)
                    {
                        // Avoid "01_Track01" redundancy only if user didn't want numbering; with numbering "01_Track01" or "01_Kick" sorts cleanly
                        fileNameBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:D2}_{1}", trackNum, cleanLabel);
                    }
                    else
                    {
                        fileNameBuilder.Append(cleanLabel);
                    }

                    string fileName = EnsureSafeWindowsFilename(fileNameBuilder.ToString()) + ".wav";
                    string fullPath = options.OverwriteExisting
                        ? Path.Combine(options.OutputDirectory, fileName)
                        : GetUniqueFilePath(options.OutputDirectory, fileName);

                    string fullOutRoot = Path.GetFullPath(options.OutputDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    string resolvedTrackPath = Path.GetFullPath(fullPath);
                    if (!resolvedTrackPath.StartsWith(fullOutRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("Resolved output track path escaped destination directory: " + resolvedTrackPath);
                    }

                    trackPaths[ch] = resolvedTrackPath;
                    streams[ch] = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, FileWriteBufferBytes);
                    outBuffers[ch] = new byte[ChunkFrames * outBytesPerSample];

                    WriteInitialBwfHeader(
                        streams[ch],
                        primary.SampleRate,
                        options.OutputBitDepth,
                        primary.DisplayName,
                        trackNum,
                        cleanLabel,
                        primary.RecordedTimestamp ?? DateTime.Now);
                }

                // Stream primary (and optional linked secondary) session takes sequentially
                long grandTotalWorkFrames = secondary != null ? (targetFrames * 2) : targetFrames;
                long cumulativeBytesRead = 0;

                long framesWritten = StreamCardIntoTracks(
                    primary,
                    0,
                    targetFrames,
                    0,
                    grandTotalWorkFrames,
                    ref cumulativeBytesRead,
                    options.OutputBitDepth,
                    streams,
                    outBuffers,
                    maxPeakAbs24,
                    hasAnyNonZero,
                    sw,
                    onProgress);

                if (secondary != null)
                {
                    long framesWrittenB = StreamCardIntoTracks(
                        secondary,
                        primaryCh,
                        targetFrames,
                        framesWritten,
                        grandTotalWorkFrames,
                        ref cumulativeBytesRead,
                        options.OutputBitDepth,
                        streams,
                        outBuffers,
                        maxPeakAbs24,
                        hasAnyNonZero,
                        sw,
                        onProgress);
                    framesWritten = Math.Min(framesWritten, framesWrittenB);
                }

                List<SessionMarker> validMarkers = new List<SessionMarker>();
                if (options.ExportMarkers && primary.Markers != null && primary.Markers.Count > 0)
                {
                    foreach (SessionMarker m in primary.Markers)
                    {
                        if (m.PositionFrames <= framesWritten)
                            validMarkers.Add(m);
                    }
                }

                byte[] markerChunks = validMarkers.Count > 0
                    ? BuildWavCueAndAdtlChunks(validMarkers)
                    : null;

                List<TrackExportInfo> exported = new List<TrackExportInfo>(totalChannels);
                List<TrackExportInfo> skipped = new List<TrackExportInfo>();

                for (int ch = 0; ch < totalChannels; ch++)
                {
                    bool isSilent = options.SilenceThresholdDb.HasValue
                        ? (maxPeakAbs24[ch] <= silenceThreshold24)
                        : (!hasAnyNonZero[ch]);

                    double peakDb = maxPeakAbs24[ch] == 0
                        ? double.NegativeInfinity
                        : 20.0 * Math.Log10((double)maxPeakAbs24[ch] / 8388608.0);

                    TrackExportInfo info = new TrackExportInfo
                    {
                        TrackNumber = ch + 1,
                        TrackName = trackLabels[ch],
                        FilePath = trackPaths[ch],
                        WasSilentSkipped = options.SkipSilentChannels && isSilent,
                        PeakDbFs = peakDb
                    };

                    if (options.SkipSilentChannels && isSilent)
                    {
                        streams[ch].Dispose();
                        streams[ch] = null;
                        TryDeleteFile(trackPaths[ch]);
                        skipped.Add(info);
                    }
                    else
                    {
                        FinalizeWavTrack(streams[ch], framesWritten, outBytesPerSample, markerChunks);
                        streams[ch].Dispose();
                        streams[ch] = null;
                        exported.Add(info);
                    }
                }

                string markersCsvPath = null;
                if (validMarkers.Count > 0)
                {
                    markersCsvPath = Path.Combine(options.OutputDirectory, "markers.csv");
                    WriteMarkersCsv(markersCsvPath, validMarkers, primary.SampleRate);
                }

                sw.Stop();
                if (onProgress != null)
                {
                    long finalWorkFrames = secondary != null ? (framesWritten * 2) : framesWritten;
                    onProgress(new SplitProgress
                    {
                        FramesProcessed = finalWorkFrames,
                        TotalFrames = finalWorkFrames,
                        CurrentTakeIndex = primary.Takes.Count,
                        TotalTakes = primary.Takes.Count,
                        ElapsedSeconds = sw.Elapsed.TotalSeconds,
                        EstimatedRemainingSeconds = 0.0,
                        ThroughputMBps = sw.Elapsed.TotalSeconds > 0
                            ? ((primary.TotalSourceBytes + (secondary != null ? secondary.TotalSourceBytes : 0)) / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds
                            : 0.0
                    });
                }

                return new SplitResult
                {
                    OutputDirectory = options.OutputDirectory,
                    FramesExported = framesWritten,
                    SampleRate = primary.SampleRate,
                    OutputBitDepth = options.OutputBitDepth,
                    TotalSourceChannels = totalChannels,
                    ExportedTracks = exported,
                    SkippedSilentTracks = skipped,
                    MarkersCsvPath = markersCsvPath,
                    Elapsed = sw.Elapsed
                };
            }
            finally
            {
                for (int ch = 0; ch < streams.Length; ch++)
                {
                    if (streams[ch] != null)
                    {
                        try { streams[ch].Dispose(); } catch { }
                    }
                }
            }
        }

        private static long StreamCardIntoTracks(
            WingSession session,
            int channelOffset,
            long maxFramesToRead,
            long progressFramesBase,
            long grandTotalWorkFrames,
            ref long cumulativeBytesRead,
            int outBitDepth,
            FileStream[] streams,
            byte[][] outBuffers,
            uint[] maxPeakAbs24,
            bool[] hasAnyNonZero,
            Stopwatch sw,
            Action<SplitProgress> onProgress)
        {
            int srcChannels = session.Channels;
            int srcBytesPerSample = session.SourceBitsPerSample / 8;
            int frameStride = srcChannels * srcBytesPerSample;
            int outBytesPerSample = outBitDepth / 8;

            byte[] inBuffer = new byte[ChunkFrames * frameStride];
            long totalFramesDone = 0;
            long lastProgressTickMs = -500;
            long lastRateSampleMs = sw.ElapsedMilliseconds;
            long lastRateSampleFrames = progressFramesBase;
            double smoothedFramesPerSec = 0.0;

            for (int tIdx = 0; tIdx < session.Takes.Count && totalFramesDone < maxFramesToRead; tIdx++)
            {
                SessionTake take = session.Takes[tIdx];
                long takeFramesRemaining = Math.Min(take.EffectiveFrames, maxFramesToRead - totalFramesDone);

                using (FileStream inFs = new FileStream(take.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1048576))
                {
                    inFs.Seek(take.Header.DataOffset, SeekOrigin.Begin);

                    while (takeFramesRemaining > 0)
                    {
                        int framesThisBlock = (int)Math.Min((long)ChunkFrames, takeFramesRemaining);
                        int bytesToRead = framesThisBlock * frameStride;
                        int bytesRead = ReadExactOrAvailable(inFs, inBuffer, bytesToRead);
                        int actualFrames = bytesRead / frameStride;
                        if (actualFrames <= 0)
                            break;

                        cumulativeBytesRead += (long)actualFrames * frameStride;

                        // Fast specialized demuxer for Behringer WING-LIVE 32-bit PCM source
                        if (session.SourceAudioFormat == 1 && session.SourceBitsPerSample == 32)
                        {
                            Demux32BitPcmBlock(
                                inBuffer,
                                actualFrames,
                                srcChannels,
                                channelOffset,
                                outBitDepth,
                                outBuffers,
                                maxPeakAbs24,
                                hasAnyNonZero);
                        }
                        else
                        {
                            DemuxGenericBlock(
                                inBuffer,
                                actualFrames,
                                srcChannels,
                                session.SourceBitsPerSample,
                                session.SourceAudioFormat,
                                channelOffset,
                                outBitDepth,
                                outBuffers,
                                maxPeakAbs24,
                                hasAnyNonZero);
                        }

                        int outBytesThisBlock = actualFrames * outBytesPerSample;
                        for (int c = 0; c < srcChannels; c++)
                        {
                            streams[channelOffset + c].Write(outBuffers[channelOffset + c], 0, outBytesThisBlock);
                        }

                        totalFramesDone += actualFrames;
                        takeFramesRemaining -= actualFrames;

                        if (actualFrames < framesThisBlock)
                            break; // Reached EOF early

                        long nowMs = sw.ElapsedMilliseconds;
                        if (onProgress != null && (nowMs - lastProgressTickMs >= 150))
                        {
                            lastProgressTickMs = nowMs;
                            long globalFramesDone = progressFramesBase + totalFramesDone;
                            double elapsedSec = nowMs / 1000.0;
                            double mbps = elapsedSec > 0.001
                                ? (cumulativeBytesRead / (1024.0 * 1024.0)) / elapsedSec
                                : 0.0;

                            // Update EWMA throughput every >= 250 ms for stable, responsive ETA
                            long deltaMs = nowMs - lastRateSampleMs;
                            if (deltaMs >= 250)
                            {
                                double instRate = (globalFramesDone - lastRateSampleFrames) / (deltaMs / 1000.0);
                                if (instRate > 0)
                                {
                                    smoothedFramesPerSec = smoothedFramesPerSec <= 0
                                        ? instRate
                                        : (0.25 * instRate) + (0.75 * smoothedFramesPerSec);
                                }
                                lastRateSampleMs = nowMs;
                                lastRateSampleFrames = globalFramesDone;
                            }

                            double? etaSec = null;
                            long remainingFrames = Math.Max(0L, grandTotalWorkFrames - globalFramesDone);
                            if (remainingFrames == 0)
                            {
                                etaSec = 0.0;
                            }
                            else if (elapsedSec >= 0.4)
                            {
                                double effectiveRate = smoothedFramesPerSec > 0
                                    ? smoothedFramesPerSec
                                    : (globalFramesDone / elapsedSec);
                                if (effectiveRate > 0)
                                {
                                    etaSec = remainingFrames / effectiveRate;
                                }
                            }

                            onProgress(new SplitProgress
                            {
                                FramesProcessed = globalFramesDone,
                                TotalFrames = grandTotalWorkFrames,
                                CurrentTakeIndex = tIdx + 1,
                                TotalTakes = session.Takes.Count,
                                ThroughputMBps = mbps,
                                ElapsedSeconds = elapsedSec,
                                EstimatedRemainingSeconds = etaSec
                            });
                        }
                    }
                }
            }

            return totalFramesDone;
        }

        private static void Demux32BitPcmBlock(
            byte[] inBuf,
            int frames,
            int srcChannels,
            int chOffset,
            int outBitDepth,
            byte[][] outBuffers,
            uint[] maxPeakAbs24,
            bool[] hasAnyNonZero)
        {
            int frameStride = srcChannels * 4;

            for (int c = 0; c < srcChannels; c++)
            {
                byte[] dst = outBuffers[chOffset + c];
                uint peak = maxPeakAbs24[chOffset + c];
                bool nonZero = hasAnyNonZero[chOffset + c];
                int srcPos = c * 4;

                if (outBitDepth == 24)
                {
                    int dstPos = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        byte b0 = inBuf[srcPos];
                        byte b1 = inBuf[srcPos + 1];
                        byte b2 = inBuf[srcPos + 2];
                        byte b3 = inBuf[srcPos + 3];

                        dst[dstPos] = b1;
                        dst[dstPos + 1] = b2;
                        dst[dstPos + 2] = b3;

                        if ((b0 | b1 | b2 | b3) != 0)
                        {
                            nonZero = true;
                            int s24 = (b1) | (b2 << 8) | ((sbyte)b3 << 16);
                            uint abs = (uint)(s24 < 0 ? -s24 : s24);
                            if (abs > peak) peak = abs;
                        }

                        srcPos += frameStride;
                        dstPos += 3;
                    }
                }
                else if (outBitDepth == 32)
                {
                    int dstPos = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        byte b0 = inBuf[srcPos];
                        byte b1 = inBuf[srcPos + 1];
                        byte b2 = inBuf[srcPos + 2];
                        byte b3 = inBuf[srcPos + 3];

                        dst[dstPos] = b0;
                        dst[dstPos + 1] = b1;
                        dst[dstPos + 2] = b2;
                        dst[dstPos + 3] = b3;

                        if ((b0 | b1 | b2 | b3) != 0)
                        {
                            nonZero = true;
                            int s24 = (b1) | (b2 << 8) | ((sbyte)b3 << 16);
                            uint abs = (uint)(s24 < 0 ? -s24 : s24);
                            if (abs > peak) peak = abs;
                        }

                        srcPos += frameStride;
                        dstPos += 4;
                    }
                }
                else // 16-bit
                {
                    int dstPos = 0;
                    for (int f = 0; f < frames; f++)
                    {
                        byte b0 = inBuf[srcPos];
                        byte b1 = inBuf[srcPos + 1];
                        byte b2 = inBuf[srcPos + 2];
                        byte b3 = inBuf[srcPos + 3];

                        dst[dstPos] = b2;
                        dst[dstPos + 1] = b3;

                        if ((b0 | b1 | b2 | b3) != 0)
                        {
                            nonZero = true;
                            int s24 = (b1) | (b2 << 8) | ((sbyte)b3 << 16);
                            uint abs = (uint)(s24 < 0 ? -s24 : s24);
                            if (abs > peak) peak = abs;
                        }

                        srcPos += frameStride;
                        dstPos += 2;
                    }
                }

                maxPeakAbs24[chOffset + c] = peak;
                hasAnyNonZero[chOffset + c] = nonZero;
            }
        }

        private static void DemuxGenericBlock(
            byte[] inBuf,
            int frames,
            int srcChannels,
            int srcBits,
            ushort srcFormat,
            int chOffset,
            int outBitDepth,
            byte[][] outBuffers,
            uint[] maxPeakAbs24,
            bool[] hasAnyNonZero)
        {
            int srcBytes = srcBits / 8;
            int frameStride = srcChannels * srcBytes;
            int outBytes = outBitDepth / 8;

            for (int c = 0; c < srcChannels; c++)
            {
                byte[] dst = outBuffers[chOffset + c];
                uint peak = maxPeakAbs24[chOffset + c];
                bool nonZero = hasAnyNonZero[chOffset + c];
                int srcPos = c * srcBytes;
                int dstPos = 0;

                for (int f = 0; f < frames; f++)
                {
                    // Decode source sample to signed 32-bit left-justified integer
                    int s32 = 0;
                    if (srcFormat == 3 && srcBits == 32) // IEEE 32-bit float
                    {
                        float fv = BitConverter.ToSingle(inBuf, srcPos);
                        if (fv != 0.0f)
                        {
                            if (fv > 1.0f) fv = 1.0f;
                            else if (fv < -1.0f) fv = -1.0f;
                            s32 = (int)(fv * 2147483520.0f);
                        }
                    }
                    else if (srcBits == 24)
                    {
                        s32 = (inBuf[srcPos] << 8) | (inBuf[srcPos + 1] << 16) | ((sbyte)inBuf[srcPos + 2] << 24);
                    }
                    else if (srcBits == 16)
                    {
                        s32 = (inBuf[srcPos] << 16) | ((sbyte)inBuf[srcPos + 1] << 24);
                    }
                    else
                    {
                        s32 = inBuf[srcPos] | (inBuf[srcPos + 1] << 8) | (inBuf[srcPos + 2] << 16) | (inBuf[srcPos + 3] << 24);
                    }

                    if (s32 != 0)
                    {
                        nonZero = true;
                        int s24 = s32 >> 8;
                        uint abs = (uint)(s24 < 0 ? -s24 : s24);
                        if (abs > peak) peak = abs;
                    }

                    if (outBitDepth == 24)
                    {
                        int v = s32 >> 8;
                        dst[dstPos] = (byte)v;
                        dst[dstPos + 1] = (byte)(v >> 8);
                        dst[dstPos + 2] = (byte)(v >> 16);
                    }
                    else if (outBitDepth == 32)
                    {
                        dst[dstPos] = (byte)s32;
                        dst[dstPos + 1] = (byte)(s32 >> 8);
                        dst[dstPos + 2] = (byte)(s32 >> 16);
                        dst[dstPos + 3] = (byte)(s32 >> 24);
                    }
                    else // 16
                    {
                        short v16 = (short)(s32 >> 16);
                        dst[dstPos] = (byte)v16;
                        dst[dstPos + 1] = (byte)(v16 >> 8);
                    }

                    srcPos += frameStride;
                    dstPos += outBytes;
                }

                maxPeakAbs24[chOffset + c] = peak;
                hasAnyNonZero[chOffset + c] = nonZero;
            }
        }

        private static void WriteInitialBwfHeader(
            FileStream fs,
            int sampleRate,
            int bitsPerSample,
            string sessionName,
            int trackNumber,
            string trackLabel,
            DateTime originationTime)
        {
            byte[] hdr = new byte[HeaderTotalBytes];
            using (MemoryStream ms = new MemoryStream(hdr, true))
            using (BinaryWriter bw = new BinaryWriter(ms, Encoding.ASCII))
            {
                // 0..11: RIFF header
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write((uint)0); // placeholder finalized at end
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));

                // 12..47: 28-byte JUNK chunk reserved for RF64 ds64 promotion if file > 4 GiB
                bw.Write(Encoding.ASCII.GetBytes("JUNK"));
                bw.Write((uint)28);
                bw.Write(new byte[28]);

                // 48..657: BWF "bext" v1 chunk (602 bytes payload)
                bw.Write(Encoding.ASCII.GetBytes("bext"));
                bw.Write((uint)602);
                string desc = string.Format(CultureInfo.InvariantCulture,
                    "WING Session: {0} | Track {1:D2}: {2}",
                    sessionName ?? "", trackNumber, trackLabel ?? "");
                WriteFixedAscii(bw, desc, 256);                         // Description[256]
                WriteFixedAscii(bw, "Behringer WING / wing-split", 32); // Originator[32]
                WriteFixedAscii(bw, string.Format(CultureInfo.InvariantCulture, "WING-TRK-{0:D2}", trackNumber), 32); // OriginatorReference[32]
                WriteFixedAscii(bw, originationTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 10); // OriginationDate[10]
                WriteFixedAscii(bw, originationTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture), 8);    // OriginationTime[8]
                bw.Write((ulong)0);  // TimeReference = 0 samples from timeline start (ensures DAW sync at 00:00:00.000)
                bw.Write((ushort)1); // BWF Version 1
                bw.Write(new byte[64]);  // UMID[64]
                bw.Write(new byte[190]); // Reserved[190]

                // 658..681: fmt chunk (16 bytes payload, standard PCM mono)
                int bytesPerSample = bitsPerSample / 8;
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write((uint)16);
                bw.Write((ushort)1); // PCM integer
                bw.Write((ushort)1); // 1 channel (Mono)
                bw.Write((uint)sampleRate);
                bw.Write((uint)(sampleRate * bytesPerSample)); // byteRate
                bw.Write((ushort)bytesPerSample);              // blockAlign
                bw.Write((ushort)bitsPerSample);

                // 682..689: data chunk header
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write((uint)0); // placeholder finalized at end
            }

            fs.Write(hdr, 0, hdr.Length);
        }

        private static void FinalizeWavTrack(
            FileStream fs,
            long totalFrames,
            int bytesPerSample,
            byte[] markerChunks)
        {
            long dataBytes = totalFrames * bytesPerSample;

            // RIFF word-alignment pad byte if 24-bit odd frame count produces odd dataBytes
            if ((dataBytes & 1L) == 1L)
            {
                fs.WriteByte(0);
            }

            if (markerChunks != null && markerChunks.Length > 0)
            {
                fs.Write(markerChunks, 0, markerChunks.Length);
            }

            fs.Flush();
            long totalFileBytes = fs.Length;
            long riffPayloadBytes = totalFileBytes - 8;

            using (BinaryWriter bw = new BinaryWriter(fs, Encoding.ASCII, true))
            {
                if (riffPayloadBytes <= uint.MaxValue - 64 && dataBytes <= uint.MaxValue - 64)
                {
                    // Standard 32-bit RIFF WAVE
                    fs.Seek(OffsetRiffSize, SeekOrigin.Begin);
                    bw.Write((uint)riffPayloadBytes);

                    fs.Seek(OffsetDataSize, SeekOrigin.Begin);
                    bw.Write((uint)dataBytes);
                }
                else
                {
                    // Seamless EBU Tech 3306 RF64 promotion for >4 GiB tracks
                    fs.Seek(OffsetRiffId, SeekOrigin.Begin);
                    bw.Write(Encoding.ASCII.GetBytes("RF64"));
                    bw.Write(0xFFFFFFFFu);

                    fs.Seek(OffsetJunkId, SeekOrigin.Begin);
                    bw.Write(Encoding.ASCII.GetBytes("ds64"));
                    fs.Seek(OffsetJunkPayload, SeekOrigin.Begin);
                    bw.Write((ulong)riffPayloadBytes);
                    bw.Write((ulong)dataBytes);
                    bw.Write((ulong)totalFrames);
                    bw.Write((uint)0); // tableLength = 0

                    fs.Seek(OffsetDataSize, SeekOrigin.Begin);
                    bw.Write(0xFFFFFFFFu);
                }
                bw.Flush();
            }
        }

        private static byte[] BuildWavCueAndAdtlChunks(List<SessionMarker> markers)
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter bw = new BinaryWriter(ms, Encoding.ASCII))
            {
                // 1. "cue " chunk
                uint numCues = (uint)markers.Count;
                uint cueChunkSize = 4u + (numCues * 24u);
                bw.Write(Encoding.ASCII.GetBytes("cue "));
                bw.Write(cueChunkSize);
                bw.Write(numCues);

                for (int i = 0; i < markers.Count; i++)
                {
                    uint cueId = (uint)(i + 1);
                    uint pos = markers[i].PositionFrames;
                    bw.Write(cueId);                          // dwName (unique ID)
                    bw.Write(pos);                            // dwPosition
                    bw.Write(Encoding.ASCII.GetBytes("data"));// fccChunk
                    bw.Write(0u);                             // dwChunkStart
                    bw.Write(0u);                             // dwBlockStart
                    bw.Write(pos);                            // dwSampleOffset
                }

                // 2. "LIST" ("adtl") chunk with "labl" subchunks for marker names
                using (MemoryStream adtlStream = new MemoryStream())
                using (BinaryWriter adtlWriter = new BinaryWriter(adtlStream, Encoding.ASCII))
                {
                    adtlWriter.Write(Encoding.ASCII.GetBytes("adtl"));
                    for (int i = 0; i < markers.Count; i++)
                    {
                        uint cueId = (uint)(i + 1);
                        string labelText = string.IsNullOrWhiteSpace(markers[i].Name)
                            ? string.Format(CultureInfo.InvariantCulture, "Marker {0:D2}", i + 1)
                            : markers[i].Name;

                        byte[] textBytes = Encoding.UTF8.GetBytes(labelText);
                        // Subchunk size = 4 (cueId) + textBytes.Length + 1 (null terminator)
                        uint lablSize = (uint)(4 + textBytes.Length + 1);
                        adtlWriter.Write(Encoding.ASCII.GetBytes("labl"));
                        adtlWriter.Write(lablSize);
                        adtlWriter.Write(cueId);
                        adtlWriter.Write(textBytes);
                        adtlWriter.Write((byte)0); // null terminator

                        // Word-align if lablSize is odd
                        if ((lablSize & 1u) == 1u)
                        {
                            adtlWriter.Write((byte)0);
                        }
                    }

                    adtlWriter.Flush();
                    byte[] adtlPayload = adtlStream.ToArray();
                    bw.Write(Encoding.ASCII.GetBytes("LIST"));
                    bw.Write((uint)adtlPayload.Length);
                    bw.Write(adtlPayload);
                    if ((adtlPayload.Length & 1) == 1)
                    {
                        bw.Write((byte)0);
                    }
                }

                bw.Flush();
                return ms.ToArray();
            }
        }

        private static void WriteMarkersCsv(string csvPath, List<SessionMarker> markers, int sampleRate)
        {
            using (StreamWriter sw = new StreamWriter(csvPath, false, new UTF8Encoding(false)))
            {
                // Header directly compatible with REAPER Region/Marker Manager Import + human readable
                sw.WriteLine("#,Name,Start,End,Length,Color,Seconds,SampleFrame");
                for (int i = 0; i < markers.Count; i++)
                {
                    SessionMarker m = markers[i];
                    double secs = sampleRate > 0 ? (double)m.PositionFrames / sampleRate : 0.0;
                    string tc = FormatTimecode(secs);
                    string safeName = (m.Name ?? string.Format("Marker {0:D2}", i + 1)).Replace("\"", "\"\"");
                    if (safeName.IndexOf(',') >= 0)
                        safeName = "\"" + safeName + "\"";

                    sw.WriteLine(string.Format(CultureInfo.InvariantCulture,
                        "M{0},{1},{2},,,,{3:F3},{4}",
                        i + 1, safeName, tc, secs, m.PositionFrames));
                }
            }
        }

        public static string FormatTimecode(double seconds)
        {
            if (seconds < 0) seconds = 0;
            int totalWholeSeconds = (int)Math.Floor(seconds);
            int hours = totalWholeSeconds / 3600;
            int mins = (totalWholeSeconds % 3600) / 60;
            double remSecs = seconds - (hours * 3600) - (mins * 60);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:00.000}", hours, mins, remSecs);
        }

        private static void WriteFixedAscii(BinaryWriter bw, string value, int length)
        {
            byte[] buf = new byte[length];
            if (!string.IsNullOrEmpty(value))
            {
                byte[] encoded = Encoding.ASCII.GetBytes(value);
                Buffer.BlockCopy(encoded, 0, buf, 0, Math.Min(encoded.Length, length));
            }
            bw.Write(buf);
        }

        private static int ReadExactOrAvailable(Stream s, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = s.Read(buffer, offset, count - offset);
                if (read <= 0)
                    break;
                offset += read;
            }
            return offset;
        }

        public static string SanitizeFileStem(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return string.Empty;

            const int MaxStemLength = 80;
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(Math.Min(raw.Length, MaxStemLength));
            foreach (char c in raw.Trim())
            {
                if (char.IsControl(c))
                    continue;
                if (Array.IndexOf(invalid, c) >= 0 || "/\\:*?\"<>|".IndexOf(c) >= 0)
                    sb.Append('_');
                else
                    sb.Append(c);

                if (sb.Length >= MaxStemLength)
                    break;
            }

            string res = sb.ToString().Trim().Trim('.');
            return res;
        }

        private static string EnsureSafeWindowsFilename(string stem)
        {
            if (string.IsNullOrWhiteSpace(stem))
                return "Track";

            string upper = stem.ToUpperInvariant();
            string[] reserved = {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            };
            if (Array.IndexOf(reserved, upper) >= 0)
            {
                return "_" + stem;
            }
            return stem;
        }

        private static string GetUniqueFilePath(string dir, string fileName)
        {
            string candidate = Path.Combine(dir, fileName);
            if (!File.Exists(candidate))
                return candidate;

            string stem = Path.GetFileNameWithoutExtension(fileName);
            string ext = Path.GetExtension(fileName);
            for (int n = 2; n < 10000; n++)
            {
                candidate = Path.Combine(dir, string.Format(CultureInfo.InvariantCulture, "{0} ({1}){2}", stem, n, ext));
                if (!File.Exists(candidate))
                    return candidate;
            }
            return candidate;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
